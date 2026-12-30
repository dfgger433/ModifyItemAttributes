using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ModifyItemAttributes;

internal static class WorkbenchAssets
{
    internal const string Namespace = "modifyitemattributes";
    internal const string DefaultPackRelative = "resourcepacks/default";
    internal const string TextureRoot = "assets/" + Namespace + "/textures/";
    internal const string ScreenLayoutRelative = "assets/" + Namespace + "/screens/workbench/workbench_gui.json";
    internal const string PanelsPrefix = "gui/panels/";
    internal const string SpritesPrefix = "gui/sprites/";

    private static readonly byte[] PngSignature = { 137, 80, 78, 71, 13, 10, 26, 10 };

    internal readonly struct Frame
    {
        internal readonly string ResourcePath;
        internal readonly int X, Y, Width, Height;
        internal readonly int Left, Right, Top, Bottom;

        internal Frame(string resourcePath, int x, int y, int width, int height, int left, int right, int top, int bottom)
        {
            ResourcePath = resourcePath;
            X = x;
            Y = y;
            Width = width;
            Height = height;
            Left = left;
            Right = right;
            Top = top;
            Bottom = bottom;
        }
    }

    private static readonly Dictionary<string, Frame> BuiltInFrames = new(StringComparer.Ordinal)
    {
        ["window_frame"]      = new Frame(PanelsPrefix + "window_frame.png",      0,  0, 32, 32, 6, 6, 6, 6),
        ["section_tray"]      = new Frame(PanelsPrefix + "section_tray.png",      0,  0, 24, 24, 4, 4, 4, 4),
        ["card_row"]          = new Frame(PanelsPrefix + "card_row.png",          0,  0, 24, 24, 4, 4, 4, 4),
        ["card_row_selected"] = new Frame(PanelsPrefix + "card_row_selected.png", 0,  0, 24, 24, 6, 4, 4, 4),
        ["status_banner"]     = new Frame(PanelsPrefix + "status_banner.png",     0,  0, 24, 24, 6, 4, 4, 4),
        ["button_normal"]     = new Frame(SpritesPrefix + "buttons.png",          0,  0, 48, 24, 4, 4, 4, 4),
        ["button_hover"]      = new Frame(SpritesPrefix + "buttons.png",          0, 24, 48, 24, 4, 4, 4, 4),
        ["button_blue"]       = new Frame(SpritesPrefix + "buttons.png",          0, 48, 48, 24, 4, 4, 4, 4),
        ["button_lilac"]      = new Frame(SpritesPrefix + "buttons.png",          0, 72, 48, 24, 4, 4, 4, 4),
        ["button_warning"]    = new Frame(SpritesPrefix + "buttons.png",          0, 96, 48, 24, 4, 4, 4, 4),
        ["input_normal"]      = new Frame(SpritesPrefix + "input_field.png",      0,  0, 48, 24, 4, 4, 4, 4),
        ["input_focused"]     = new Frame(SpritesPrefix + "input_field.png",      0, 24, 48, 24, 4, 4, 4, 4),
    };

    internal static bool IsPng(byte[] bytes)
    {
        if (bytes == null || bytes.Length < PngSignature.Length) return false;
        for (int i = 0; i < PngSignature.Length; i++)
            if (bytes[i] != PngSignature[i]) return false;
        return true;
    }

    internal static bool TryFindBuiltIn(string name, out Frame frame) => BuiltInFrames.TryGetValue(name, out frame);

    internal static string EmbeddedResourceName(string resourcePath) => TextureRoot + resourcePath.Replace('\\', '/');

    internal static string LooseTexturePath(string pluginDirectory, string resourcePath)
    {
        if (string.IsNullOrWhiteSpace(pluginDirectory) || string.IsNullOrWhiteSpace(resourcePath)) return null;
        return Path.Combine(pluginDirectory, DefaultPackRelative, TextureRoot, resourcePath.Replace('/', Path.DirectorySeparatorChar));
    }

    internal static bool CanCrop(Frame frame, int atlasWidth, int atlasHeight) =>
        frame.X >= 0 && frame.Y >= 0 && frame.Width > 0 && frame.Height > 0 &&
        frame.X + frame.Width <= atlasWidth && frame.Y + frame.Height <= atlasHeight;

    internal static Dictionary<string, Frame> ReadLayout(string pluginDirectory, Action<string> warn = null)
    {
        var frames = new Dictionary<string, Frame>(BuiltInFrames, StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(pluginDirectory)) return frames;
        string layoutPath = Path.Combine(pluginDirectory, DefaultPackRelative, ScreenLayoutRelative.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(layoutPath)) return frames;
        try
        {
            using var reader = File.OpenText(layoutPath);
            using var json = new JsonTextReader(reader) { DateParseHandling = DateParseHandling.None };
            var root = JObject.Load(json, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            if (root["images"] is not JObject images) return frames;
            const string prefix = Namespace + ":textures/";
            foreach (var prop in images.Properties())
            {
                if (prop.Value is not JObject entry) continue;
                string tex = entry["texture"]?.Value<string>();
                var rect = entry["srcRect"] as JArray;
                if (string.IsNullOrWhiteSpace(tex) || !tex.StartsWith(prefix, StringComparison.Ordinal) || rect == null || rect.Count != 4)
                    continue;
                string rel = tex.Substring(prefix.Length);
                if (rel.Contains("..") || Path.IsPathRooted(rel)) continue;
                var slice = entry["slice"] as JArray;
                int l = 4, r = 4, t = 4, b = 4;
                if (slice != null && slice.Count == 4)
                {
                    l = Math.Max(0, slice[0].Value<int>());
                    r = Math.Max(0, slice[1].Value<int>());
                    t = Math.Max(0, slice[2].Value<int>());
                    b = Math.Max(0, slice[3].Value<int>());
                }
                frames[prop.Name] = new Frame(rel, rect[0].Value<int>(), rect[1].Value<int>(), rect[2].Value<int>(), rect[3].Value<int>(), l, r, t, b);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or FormatException)
        {
            warn?.Invoke($"无法读取资源包布局 '{layoutPath}'，已回退默认布局：{ex.Message}");
        }
        return frames;
    }
}
