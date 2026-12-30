using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEngine;

namespace ModifyItemAttributes;

// Loads replaceable 9-slice UI textures from resourcepacks/default with embedded fallback.
internal static class WorkbenchSkin
{
    private static readonly Dictionary<string, Texture2D> Sources = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, (Texture2D Texture, WorkbenchAssets.Frame Frame)> Frames = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, GUIStyle> Panels = new(StringComparer.Ordinal);
    private static Dictionary<string, WorkbenchAssets.Frame> layout;
    private static string pluginDirectory;
    private static Action<string> warn;

    internal static void Initialize(string directory, Action<string> logWarning)
    {
        Release();
        pluginDirectory = directory;
        warn = logWarning;
        layout = WorkbenchAssets.ReadLayout(directory, logWarning);
    }

    internal static void Release()
    {
        Panels.Clear();
        foreach (var entry in Frames.Values)
            if (entry.Texture) UnityEngine.Object.Destroy(entry.Texture);
        Frames.Clear();
        foreach (var tex in Sources.Values)
            if (tex) UnityEngine.Object.Destroy(tex);
        Sources.Clear();
        layout = null;
        pluginDirectory = null;
        warn = null;
    }

    internal static bool TryDrawPanel(Rect rect, string frameName)
    {
        if (Event.current == null || Event.current.type != EventType.Repaint || rect.width <= 0 || rect.height <= 0) return false;
        var style = GetPanelStyle(frameName);
        if (style == null) return false;
        style.Draw(rect, GUIContent.none, false, false, false, false);
        return true;
    }

    internal static GUIStyle CreateButtonStyle(Font font, int fontSize, string normalFrame, string hoverFrame, Color ink)
    {
        var style = new GUIStyle(GUI.skin.button)
        {
            font = font,
            fontSize = fontSize,
            richText = false,
            wordWrap = false,
            alignment = TextAnchor.MiddleCenter,
            padding = new RectOffset(6, 6, 2, 2)
        };
        var normal = GetFrame(normalFrame);
        var hover = GetFrame(hoverFrame);
        if (normal.Texture != null)
        {
            style.border = new RectOffset(normal.Frame.Left, normal.Frame.Right, normal.Frame.Top, normal.Frame.Bottom);
            ApplyStates(style, normal.Texture, hover.Texture ?? normal.Texture, ink);
        }
        return style;
    }

    internal static GUIStyle CreateFieldStyle(Font font, int fontSize, Color ink)
    {
        var style = new GUIStyle(GUI.skin.textField)
        {
            font = font,
            fontSize = fontSize,
            alignment = TextAnchor.MiddleLeft,
            padding = new RectOffset(8, 6, 2, 2),
            richText = false
        };
        var normal = GetFrame("input_normal");
        var focused = GetFrame("input_focused");
        if (normal.Texture != null)
        {
            style.border = new RectOffset(normal.Frame.Left, normal.Frame.Right, normal.Frame.Top, normal.Frame.Bottom);
            ApplyStates(style, normal.Texture, focused.Texture ?? normal.Texture, ink);
        }
        return style;
    }

    private static void ApplyStates(GUIStyle style, Texture2D normal, Texture2D active, Color ink)
    {
        style.normal.background = normal;
        style.hover.background = active;
        style.active.background = active;
        style.focused.background = active;
        style.onNormal.background = normal;
        style.onHover.background = active;
        style.onActive.background = active;
        style.onFocused.background = active;
        style.normal.textColor = ink;
        style.hover.textColor = ink;
        style.active.textColor = ink;
        style.focused.textColor = ink;
        style.onNormal.textColor = ink;
        style.onHover.textColor = ink;
        style.onActive.textColor = ink;
        style.onFocused.textColor = ink;
    }

    private static GUIStyle GetPanelStyle(string name)
    {
        if (Panels.TryGetValue(name, out var cached)) return cached;
        var frame = GetFrame(name);
        if (frame.Texture == null)
        {
            Panels[name] = null;
            return null;
        }
        var style = new GUIStyle
        {
            border = new RectOffset(frame.Frame.Left, frame.Frame.Right, frame.Frame.Top, frame.Frame.Bottom)
        };
        style.normal.background = frame.Texture;
        Panels[name] = style;
        return style;
    }

    private static (Texture2D Texture, WorkbenchAssets.Frame Frame) GetFrame(string name)
    {
        if (Frames.TryGetValue(name, out var cached)) return cached;
        layout ??= WorkbenchAssets.ReadLayout(pluginDirectory, warn);
        if (!layout.TryGetValue(name, out var frame) && !WorkbenchAssets.TryFindBuiltIn(name, out frame))
            return Frames[name] = default;
        var atlas = GetAtlas(frame.ResourcePath);
        if (!atlas || !WorkbenchAssets.CanCrop(frame, atlas.width, atlas.height))
            return Frames[name] = default;
        int bottom = atlas.height - frame.Y - frame.Height;
        var pixels = atlas.GetPixels(frame.X, bottom, frame.Width, frame.Height);
        var tex = NewTexture(frame.Width, frame.Height, "MIA:" + name);
        tex.SetPixels(pixels);
        tex.Apply(false, true);
        return Frames[name] = (tex, frame);
    }

    private static Texture2D GetAtlas(string resourcePath)
    {
        if (Sources.TryGetValue(resourcePath, out var cached)) return cached;
        Texture2D texture = TryLoadLoose(resourcePath) ?? TryLoadEmbedded(resourcePath);
        Sources[resourcePath] = texture;
        return texture;
    }

    private static Texture2D TryLoadLoose(string resourcePath)
    {
        string path = WorkbenchAssets.LooseTexturePath(pluginDirectory, resourcePath);
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
        try
        {
            var bytes = File.ReadAllBytes(path);
            if (WorkbenchAssets.IsPng(bytes)) return Decode(bytes, "MIA:" + Path.GetFileName(path));
            warn?.Invoke($"无法解码贴图 '{path}'，已回退内置贴图。");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or UnityException)
        {
            warn?.Invoke($"加载贴图 '{path}' 失败：{ex.Message}");
        }
        return null;
    }

    private static Texture2D TryLoadEmbedded(string resourcePath)
    {
        string name = WorkbenchAssets.EmbeddedResourceName(resourcePath);
        try
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
            if (stream == null) return null;
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            var bytes = ms.ToArray();
            return WorkbenchAssets.IsPng(bytes) ? Decode(bytes, "MIA:" + name) : null;
        }
        catch
        {
            return null;
        }
    }

    private static Texture2D Decode(byte[] bytes, string label)
    {
        var tex = NewTexture(2, 2, label);
        bool ok = false;
        try
        {
            ok = ImageConversion.LoadImage(tex, bytes, false);
            return ok ? tex : null;
        }
        finally
        {
            if (!ok) UnityEngine.Object.Destroy(tex);
        }
    }

    private static Texture2D NewTexture(int w, int h, string label) => new(w, h, TextureFormat.RGBA32, false)
    {
        name = label,
        hideFlags = HideFlags.HideAndDontSave,
        filterMode = FilterMode.Point,
        wrapMode = TextureWrapMode.Clamp
    };
}
