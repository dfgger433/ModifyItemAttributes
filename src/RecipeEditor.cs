using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEngine;

namespace ModifyItemAttributes;

internal sealed class RecipeEditor : IDisposable
{
    private static readonly Color Ground = new Color32(26, 36, 47, 255);
    private static readonly Color Tray = new Color32(42, 57, 71, 255);
    private static readonly Color Blue = new Color32(145, 209, 255, 255);
    private static readonly Color Lilac = new Color32(227, 169, 211, 255);
    private static readonly Color Ink = new Color32(234, 240, 243, 255);
    private static readonly Color Warning = new Color32(255, 184, 129, 255);
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private readonly List<RecipeEntry> matches = new();
    private readonly Dictionary<string, string> numbers = new();
    private RecipeCatalog catalog;
    private RecipeEntry selected;
    private RecipeRow draft;
    private Vector2 listScroll, materialScroll;
    private string query = "", message = "";
    private bool error, dirty, confirm;
    private Font font;
    private GUIStyle text, title, field, button, caption;
    private static Rect Launcher => new(Screen.width - 163, 76, 143, 36);
    internal bool IsOpen { get; private set; }
    internal bool CapturesMouse => IsOpen || Launcher.Contains(new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y));

    internal void Bind(RecipeCatalog value)
    {
        Close();
        catalog = value;
        selected = null;
        query = "";
        listScroll = Vector2.zero;
        Filter();
    }

    internal void Close() => IsOpen = false;

    private void Filter()
    {
        matches.Clear();
        if (catalog != null)
            matches.AddRange(catalog.Entries.Where(e => e.Search.IndexOf(query.Trim(), StringComparison.OrdinalIgnoreCase) >= 0));
    }

    private void Styles()
    {
        if (text != null && font) return;
        font = Font.CreateDynamicFontFromOSFont(new[] { "Microsoft YaHei UI", "Microsoft YaHei", "SimHei", "Arial" }, 16);
        text = new GUIStyle(GUI.skin.label) { font = font, fontSize = 16, alignment = TextAnchor.MiddleLeft,
            wordWrap = false, richText = false, clipping = TextClipping.Clip };
        title = new GUIStyle(text) { fontSize = 22, fontStyle = FontStyle.Bold };
        caption = new GUIStyle(text) { fontSize = 14 };
        field = new GUIStyle(GUI.skin.textField) { font = font, fontSize = 16, alignment = TextAnchor.MiddleLeft,
            padding = new RectOffset(8, 6, 2, 2), richText = false };
        button = new GUIStyle(GUI.skin.button) { font = font, fontSize = 15, richText = false, wordWrap = false };
    }

    private static void Fill(Rect r, Color color)
    {
        var old = GUI.color;
        GUI.color = color;
        GUI.DrawTexture(r, Texture2D.whiteTexture);
        GUI.color = old;
    }

    private void Label(float x, float y, float width, string value, Color color, GUIStyle style = null)
    {
        var s = style ?? text;
        s.normal.textColor = color;
        GUI.Label(new Rect(x, y, width, 28), value, s);
    }

    private bool Button(float x, float y, float width, string value, Color? color = null)
    {
        var old = GUI.backgroundColor;
        GUI.backgroundColor = color ?? Color.white;
        var clicked = GUI.Button(new Rect(x, y, width, 32), value, button);
        GUI.backgroundColor = old;
        return clicked;
    }

    private string Field(float x, float y, float width, string value) =>
        GUI.TextField(new Rect(x, y, width, 31), value ?? "", 128, field);

    private void Number(float x, float y, float width, string key, float value)
    {
        if (!numbers.TryGetValue(key, out var v)) v = value.ToString("R", Invariant);
        numbers[key] = Field(x, y, width, v);
    }

    private float ReadNumber(string key, string label)
    {
        if (!numbers.TryGetValue(key, out var raw) || !float.TryParse(raw, NumberStyles.Float, Invariant, out var number))
            throw new InvalidDataException(label + "：请输入数字，小数点用 .");
        return number;
    }

    private int ReadInt(string key, string label)
    {
        if (!numbers.TryGetValue(key, out var raw) || !int.TryParse(raw, NumberStyles.Integer, Invariant, out var value))
            throw new InvalidDataException(label + "：请输入整数。");
        return value;
    }

    private void Choose(RecipeEntry entry)
    {
        GUI.FocusControl(null);
        selected = entry;
        draft = entry.Snapshot();
        numbers.Clear();
        materialScroll = Vector2.zero;
        dirty = confirm = error = false;
        message = "";
    }

    internal void Draw()
    {
        Styles();
        var matrix = GUI.matrix;
        int depth = GUI.depth;
        GUI.depth = -9000;
        try
        {
            if (!IsOpen)
            {
                var r = Launcher;
                Fill(r, Ground);
                Fill(new Rect(r.x, r.y, 4, r.height), Lilac);
                if (Button(r.x + 5, r.y + 2, r.width - 6, "配置配方", Blue))
                {
                    IsOpen = true;
                    if (selected == null && matches.Count > 0) Choose(matches[0]);
                }
                return;
            }
            if (Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.Escape)
            {
                Event.current.Use();
                Close();
                return;
            }
            float scale = Mathf.Min(Screen.width / 1120f, Screen.height / 726f, 1.45f);
            var offset = new Vector3((Screen.width - 1080 * scale) / 2, (Screen.height - 686 * scale) / 2, 0);
            GUI.matrix = Matrix4x4.TRS(offset, Quaternion.identity, new Vector3(scale, scale, 1));
            Fill(new Rect(0, 0, 1080, 686), Ground);
            Fill(new Rect(0, 0, 1080, 4), Blue);
            Label(18, 16, 320, "配方工作台", Ink, title);
            if (Button(969, 14, 94, "关闭  Esc")) { Close(); return; }
            if (catalog == null)
            {
                Label(24, 85, 980, "配方目录加载失败。请检查 recipes.json 和 BepInEx 日志后重新进入世界。", Warning);
                return;
            }
            DrawList();
            if (selected != null) DrawForm();
            else Label(349, 85, 700, "当前世界尚无可用配方。", Ink);
        }
        finally { GUI.matrix = matrix; GUI.depth = depth; }
    }

    private void DrawList()
    {
        Fill(new Rect(12, 59, 301, 613), Tray);
        Label(20, 64, 282, $"产物 / 材料 / Mod   ·   {matches.Count} 条", Blue, caption);
        string next = Field(21, 95, 229, query);
        if (Button(255, 94, 48, "清空")) next = "";
        if (next != query) { query = next; Filter(); listScroll = Vector2.zero; }
        if (matches.Count == 0) Label(23, 149, 275, "没有匹配项，试试更短的 ID。", Ink);
        listScroll = GUI.BeginScrollView(new Rect(18, 139, 290, 525), listScroll, new Rect(0, 0, 267, matches.Count * 61));
        int first = Mathf.Max(0, (int)(listScroll.y / 61));
        for (int i = first; i < Mathf.Min(first + 10, matches.Count); i++)
        {
            var entry = matches[i];
            float y = i * 61;
            var rect = new Rect(0, y, 267, 58);
            if (entry == selected || rect.Contains(Event.current.mousePosition)) Fill(rect, Ground);
            if (entry == selected) Fill(new Rect(0, y, 4, 58), Lilac);
            Label(10, y + 2, 250, entry.Title, Ink);
            Label(10, y + 27, 250, $"#{entry.Target.index}   {entry.Original.Mod}", Blue, caption);
            if (GUI.Button(rect, GUIContent.none, GUIStyle.none) && entry != selected)
            {
                if (!dirty || confirm) Choose(entry);
                else { confirm = true; error = true; message = "有未保存的改动。再次选择其他配方将放弃改动。"; }
            }
        }
        GUI.EndScrollView();
    }

    private void DrawForm()
    {
        Label(335, 16, 618, selected.Title + "   /   " + selected.Original.Mod, Lilac);
        bool oldChanged = GUI.changed;
        GUI.changed = false;
        Label(335, 62, 270, "产物 ID", Blue);
        Label(611, 62, 90, "数量", Blue);
        Label(705, 62, 149, draft.IsLiquid ? "体积 (mL)" : "状态 (0–1)", Blue);
        Label(859, 62, 85, "智力", Blue);
        draft.ResultId = Field(335, 94, 266, draft.ResultId);
        Number(611, 94, 85, "count", draft.Amount);
        Number(705, 94, 144, "condition", draft.ResultCondition);
        Number(859, 94, 85, "int", draft.Intelligence);
        if (Button(953, 94, 107, draft.IsLiquid ? "液体" : "物品")) { draft.IsLiquid = !draft.IsLiquid; dirty = true; }
        Label(335, 137, 52, "分类", Ink);
        draft.Category = Field(390, 137, 166, draft.Category);
        Toggle(566, 137, 110, "维修", ref draft.IsRepair);
        Toggle(685, 137, 164, "特殊已知", ref draft.SpecialKnown);
        Toggle(859, 137, 201, "保留产物内液体", ref draft.DontDrainResultLiquid);
        Label(335, 188, 525, $"材料清单   →   {draft.ResultId}     ·     同种材料可重复添加", Lilac);
        if (Button(918, 184, 142, "+  添加材料", Blue))
        {
            draft.Ingredients.Add(new MaterialRow { ItemId = "", MinimumCondition = 1, DestroyItem = true });
            materialScroll.y = draft.Ingredients.Count * 100;
            dirty = true;
        }
        DrawMaterials();
        if (GUI.changed) { dirty = true; confirm = false; message = ""; }
        GUI.changed |= oldChanged;
        Label(335, 574, 718, "物品用量按状态比例填写；液体按 mL 填写。特性模式另填所需特性值。", Blue, caption);
        Label(335, 601, 720, message.Length > 0 ? message : dirty ? "尚未保存" : "", error ? Warning : Lilac);
        if (Button(335, 635, 130, "撤销编辑")) Choose(selected);
        if (Button(475, 635, 151, "载入初始配方"))
        {
            Choose(selected);
            draft = Newtonsoft.Json.JsonConvert.DeserializeObject<RecipeRow>(Newtonsoft.Json.JsonConvert.SerializeObject(selected.Original));
            dirty = true;
        }
        if (Button(868, 635, 192, "保存并应用", Lilac)) Save();
    }

    private void Toggle(float x, float y, float w, string label, ref bool value)
    {
        if (Button(x, y, w, label + (value ? " · 是" : " · 否"), value ? Blue : Color.white))
        { value = !value; dirty = true; message = ""; confirm = false; }
    }

    private void DrawMaterials()
    {
        var list = draft.Ingredients;
        materialScroll = GUI.BeginScrollView(new Rect(335, 226, 728, 345), materialScroll, new Rect(0, 0, 705, list.Count * 100));
        for (int i = 0; i < list.Count; i++)
        {
            var m = list[i];
            float y = i * 100;
            Fill(new Rect(0, y, 704, 94), Tray);
            Label(8, y + 8, 44, (i + 1).ToString("00"), Lilac);
            if (Button(48, y + 8, 94, m.QualityId == null ? "物品 ID" : "特性 ID"))
            {
                bool toQuality = m.QualityId == null;
                m.QualityId = toQuality ? "" : null;
                m.ItemId = toQuality ? null : "";
                m.QualityAmount = toQuality ? 1 : null;
                dirty = true;
            }
            if (m.QualityId == null) m.ItemId = Field(149, y + 8, 248, m.ItemId);
            else m.QualityId = Field(149, y + 8, 248, m.QualityId);
            Toggle(404, y + 8, 100, "液体", ref m.IsLiquid);
            Label(511, y + 8, 46, m.IsLiquid ? "mL" : "用量", Ink, caption);
            Number(556, y + 8, 72, "m" + i, m.MinimumCondition);
            if (Button(636, y + 8, 60, "移除", Warning))
            {
                list.RemoveAt(i);
                foreach (var prefix in new[] { "m", "q" })
                {
                    for (int j = i; j < list.Count; j++)
                        if (numbers.TryGetValue(prefix + (j + 1), out var n)) numbers[prefix + j] = n;
                        else numbers.Remove(prefix + j);
                    numbers.Remove(prefix + list.Count);
                }
                dirty = true;
                GUI.FocusControl(null);
                break;
            }
            Toggle(48, y + 50, 117, "销毁", ref m.DestroyItem);
            Toggle(172, y + 50, 145, "排除满状态", ref m.NoMaxCondition);
            if (m.QualityId != null)
            {
                Label(327, y + 50, 84, "特性值", Ink);
                Number(404, y + 50, 100, "q" + i, m.QualityAmount ?? 1);
            }
            else if (m.ItemId != null && Item.GlobalItems.TryGetValue(m.ItemId, out var info))
                Label(334, y + 50, 355, info.fullName, Blue);
        }
        GUI.EndScrollView();
    }

    private void Save()
    {
        try
        {
            draft.ResultId = draft.ResultId.Trim();
            draft.Amount = ReadInt("count", "数量");
            draft.Intelligence = ReadInt("int", "智力");
            draft.ResultCondition = ReadNumber("condition", "产物状态或体积");
            for (int i = 0; i < draft.Ingredients.Count; i++)
            {
                var m = draft.Ingredients[i];
                m.ItemId = m.ItemId?.Trim();
                m.QualityId = m.QualityId?.Trim();
                m.MinimumCondition = ReadNumber("m" + i, "材料用量");
                m.QualityAmount = m.QualityId == null ? null : ReadNumber("q" + i, "特性值");
                if (m.IgnoredId == null || m.IgnoredId == selected.Target.result.id)
                    m.IgnoredId = draft.IsRepair ? null : draft.ResultId;
            }
            catalog.Save(selected, draft);
            Filter();
            Choose(selected);
            message = "已保存并应用。";
        }
        catch (Exception e) { error = true; message = e.Message; }
    }

    public void Dispose() { if (font) UnityEngine.Object.Destroy(font); }
}
