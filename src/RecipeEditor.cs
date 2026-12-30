using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEngine;

namespace ModifyItemAttributes;

internal sealed partial class RecipeEditor : IDisposable
{
    private static readonly Color Ground = new Color32(26, 36, 47, 255);
    private static readonly Color Tray = new Color32(42, 57, 71, 255);
    private static readonly Color Blue = new Color32(145, 209, 255, 255);
    private static readonly Color Lilac = new Color32(227, 169, 211, 255);
    private static readonly Color Ink = new Color32(234, 240, 243, 255);
    private static readonly Color Warning = new Color32(255, 184, 129, 255);
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private readonly RecipeBrowser browser = new();
    private RecipeEntry[] variants = Array.Empty<RecipeEntry>();
    private bool creating, removed, confirmDelete;
    private readonly Dictionary<string, string> numbers = new();
    private RecipeCatalog catalog;
    private RecipeEntry selected;
    private RecipeRow draft;
    private bool nameFirst;
    private Vector2 listScroll, materialScroll;
    private string query = "", message = "";
    private bool error, dirty, confirm;
    private bool conflict;
    internal Action ReloadRequested;
    internal Action<string> Saved;
    internal Action<Exception> Failed;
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
        draft = null;
        attributePage = false;
        attributeDraft = null;
        creating = removed = dirty = confirmDelete = conflict = confirm = error = false;
        message = "";
        browser.Reset();
        query = "";
        listScroll = Vector2.zero;
        Filter();
    }

    internal void Close() => IsOpen = false;

    internal void Refreshed(string path, string status, bool failed)
    {
        Filter();
        if (!dirty && selected != null && !(removed ? catalog.Removed : catalog.Display).Contains(selected))
        {
            var real = (removed ? catalog.Removed : catalog.Display).FirstOrDefault(e => e.Liquid == selected.Liquid && e.ResultId == selected.ResultId);
            if (real != null) Choose(real, false);
            else selected = null;
        }
        if (selected != null && (path == null || (attributePage ? Attributes.PathFor(selected.ResultId) : selected.Path) == path))
        {
            if (dirty)
            {
                conflict = true;
                status = "已保留草稿。文件已重载或出错，请撤销编辑后核对最新值。";
                failed = true;
            }
            else if (path == null || !failed) Choose(selected, false);
        }
        error = failed;
        message = status;
    }

    private void Edited()
    {
        dirty = true;
        confirmDelete = false;
        confirm = false;
        if (!conflict) { error = false; message = ""; }
    }

    private void Filter()
    {
        browser.Build(catalog, query, removed, attributePage);
        if (selected != null) variants = RecipeBrowser.Variants(catalog, selected);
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

    private string Field(float x, float y, float width, string value, bool edit = true)
    {
        string old = value ?? "";
        string current = GUI.TextField(new Rect(x, y, width, 31), old, 128, field);
        if (edit && current != old) Edited();
        return current;
    }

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

    private void OptionalNumber(float x, float y, float width, string key, float? value)
    {
        if (!numbers.TryGetValue(key, out var raw)) raw = value?.ToString("R", Invariant) ?? "";
        numbers[key] = Field(x, y, width, raw);
    }

    private float? OptionalValue(string key, string label) =>
        !numbers.TryGetValue(key, out var raw) || string.IsNullOrWhiteSpace(raw) ? null : ReadNumber(key, label);

    private void Choose(RecipeEntry entry, bool focus = true)
    {
        if (focus) GUI.FocusControl(null);
        selected = entry;
        creating = confirmDelete = false;
        variants = entry == null ? Array.Empty<RecipeEntry>() : RecipeBrowser.Variants(catalog, entry);
        draft = entry?.Target == null ? null : entry.Snapshot();
        // Keep the field binding stable while typing, even when clearing the final character.
        nameFirst = entry?.RecipeName != null;
        attributeDraft = attributePage && entry != null ? Attributes.Draft(entry.ResultId) : null;
        numbers.Clear();
        materialScroll = Vector2.zero;
        dirty = confirm = error = conflict = false;
        message = "";
    }

    internal void DrawNetworkStatus(string status)
    {
        Styles();
        var width = Mathf.Min(820, Screen.width - 32);
        Fill(new Rect(16, 15, width, 38), Ground);
        Label(26, 20, width - 18, status, Warning);
    }

    internal void Draw()
    {
        Styles();
        var matrix = GUI.matrix;
        bool enabled = GUI.enabled;
        int depth = GUI.depth;
        GUI.depth = -9000;
        try
        {
            if (!IsOpen)
            {
                var r = Launcher;
                Fill(r, Ground);
                Fill(new Rect(r.x, r.y, 4, r.height), Lilac);
                if (Button(r.x + 5, r.y + 2, r.width - 6, "物品与配方", Blue))
                {
                    IsOpen = true;
                    confirmDelete = false;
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
            if (Button(12, 14, 146, "配方编辑", attributePage ? Color.white : Blue)) SwitchPage(false);
            if (Button(166, 14, 147, "属性设置", attributePage ? Blue : Color.white)) SwitchPage(true);
            Fill(new Rect(attributePage ? 167 : 13, 47, 144, 3), Lilac);
            if (Button(832, 14, 126, "热重载", Blue)) ReloadRequested?.Invoke();
            if (Button(969, 14, 94, "关闭  Esc")) { Close(); return; }
            if (catalog == null)
            {
                Label(24, 85, 980, "配方目录加载失败。请检查配置和 BepInEx 日志后点击热重载。", Warning);
                return;
            }
            DrawList();
            if (attributePage) DrawAttributes();
            else if (selected != null)
            {
                DrawVariantBar();
                if (draft == null) DrawPlaceholder();
                else DrawForm();
            }
            else
            {
                Label(349, 85, 700, removed ? "展开 Mod，选择要恢复的配方。" : "展开左侧 Mod，选择物品后查看或新增配方。", Ink);
                Label(349, 132, 700, message, error ? Warning : Lilac);
            }
        }
        finally { GUI.matrix = matrix; GUI.depth = depth; GUI.enabled = enabled; }
    }

    private void DrawList()
    {
        Fill(new Rect(12, 59, 301, 613), Tray);
        Label(20, 62, 168, $"{(removed ? "已删除" : "物品")}   ·   {browser.ItemCount} 件", Blue, caption);
        if (!attributePage && Button(196, 60, 107, removed ? "返回物品" : "已删除") && CanLeave())
        {
            removed = !removed;
            Choose(null);
            Filter();
            listScroll = Vector2.zero;
        }
        string next = Field(21, 95, 229, query, false);
        if (Button(255, 94, 48, "清空")) next = "";
        if (next != query) { query = next; Filter(); listScroll = Vector2.zero; }
        var rows = browser.Rows;
        if (rows.Count == 0) Label(23, 149, 275, removed ? "没有匹配的已删除配方。" : "没有匹配项，试试更短的 ID。", Ink);
        listScroll = GUI.BeginScrollView(new Rect(18, 139, 290, 525), listScroll, new Rect(0, 0, 267, rows.Count * 56));
        int first = Mathf.Max(0, (int)(listScroll.y / 56));
        for (int i = first; i < Mathf.Min(first + 11, rows.Count); i++)
        {
            var row = rows[i];
            float y = i * 56;
            var rect = new Rect(0, y, 267, 53);
            if (row.Choices == null)
            {
                Fill(rect, Ground);
                Label(7, y + 11, 24, row.Open ? "−" : "+", Lilac, title);
                Label(33, y + 1, 230, row.Label, Ink, caption);
                Label(33, y + 23, 230, $"{row.Count} 件    ·    {(row.Open ? "收起" : "展开")}", Blue, caption);
                if (GUI.Button(rect, GUIContent.none, GUIStyle.none))
                {
                    browser.Toggle(row.Mod);
                    Filter();
                    break;
                }
                continue;
            }
            bool current = row.Choices.Contains(selected);
            if (current || rect.Contains(Event.current.mousePosition)) Fill(rect, Ground);
            if (current) Fill(new Rect(0, y, 4, 53), Lilac);
            Label(18, y, 241, row.Label, Ink);
            var entry = current ? selected : row.Choices[0];
            string count = row.Count == 0 ? "暂无配方" : $"{row.Count} 种{(entry.Liquid ? "液体" : "")}配方";
            Label(18, y + 24, 241, attributePage ? entry.ResultId : count + "   ·   " + entry.InputLabel, Blue, caption);
            var match = row.Choices[0];
            if (GUI.Button(rect, GUIContent.none, GUIStyle.none) && (!current || (query.Length != 0 && selected != match)) && CanLeave()) Choose(match);
        }
        GUI.EndScrollView();
    }

    private bool CanLeave()
    {
        if (!dirty || confirm) return true;
        confirm = error = true;
        message = "当前草稿未保存。再点一次将放弃草稿。";
        return false;
    }

    private void DrawVariantBar()
    {
        if (creating) { Label(335, 16, 480, "新增配方   /   " + selected.InputLabel, Lilac); return; }
        int pos = Array.IndexOf(variants, selected);
        if (variants.Length > 1 && pos >= 0)
        {
            if (Button(330, 14, 37, "<") && CanLeave()) Choose(variants[(pos + variants.Length - 1) % variants.Length]);
            if (Button(477, 14, 37, ">") && CanLeave()) Choose(variants[(pos + 1) % variants.Length]);
        }
        if (selected.Target != null)
        {
            Label(371, 16, 105, $"配方 {Array.IndexOf(variants, selected) + 1}/{variants.Length}", Ink, caption);
            Label(521, 16, 159, selected.Disabled ? "已删除" : selected.RecipeName ?? (selected.Custom ? "自定义" : selected.Original.Mod), Blue, caption);
        }
        if (!removed && Button(683, 14, 137, "+ 新增配方", Lilac) && CanLeave())
        {
            Choose(selected);
            draft = catalog.NewDraft(selected);
            creating = dirty = true;
            message = "正在新增独立配方，保存不会覆盖原配方。";
        }
    }

    private void ChangeDeletion()
    {
        var entry = selected;
        if (!removed && !confirmDelete)
        {
            confirmDelete = error = true;
            message = "再次确认将删除当前配方并放弃这条草稿。之后可从「已删除」恢复。";
            return;
        }
        try
        {
            Check.Require(!conflict, "请撤销编辑并核对最新内容。");
            catalog.SetDeleted(entry, !removed);
            var target = catalog.Display.FirstOrDefault(e => e.ResultId == entry.ResultId && e.Liquid == entry.Liquid);
            removed = false;
            Choose(entry.Disabled ? target : entry);
            Filter();
            message = entry.Disabled ? "已删除这条配方。可在「已删除」中恢复。" : "配方已恢复。";
        }
        catch (Exception ex) { error = true; message = ex.Message; Failed?.Invoke(ex); return; }
        Saved?.Invoke(entry.Path);
    }

    private void DrawPlaceholder()
    {
        var item = selected.Product;
        Label(335, 80, 705, selected.Title, Ink, title);
        Label(335, 125, 705, item.Id + "   /   " + item.Mod, Blue);
        Label(335, 190, 705, "暂无配方", Lilac, title);
        Label(335, 230, 705, "点击上方「新增配方」，填写材料并保存，即可添加第一种做法。", Ink);
        Label(335, 275, 705, "备注：" + (string.IsNullOrEmpty(selected.Note) ? "可在 JSON 的 note 中填写" : selected.Note), Blue);
        Label(335, 601, 720, message, error ? Warning : Lilac);
    }

    private void DrawForm()
    {
        bool enabled = GUI.enabled;
        GUI.enabled = enabled && !removed;
        Label(335, 62, 270, nameFirst ? "配方名" : "产物 ID", nameFirst ? Lilac : Blue);
        Label(611, 62, 90, "数量", Blue);
        Label(705, 62, 149, draft.IsLiquid ? "体积 (mL)" : "状态 (0–1)", Blue);
        Label(859, 62, 85, "智力", Blue);
        if (nameFirst) draft.RecipeName = Field(335, 94, 266, draft.RecipeName);
        else DrawResultId(335, 94, 266);
        Number(611, 94, 85, "count", draft.Amount);
        Number(705, 94, 144, "condition", draft.ResultCondition);
        Number(859, 94, 85, "int", draft.Intelligence);
        if (creating || selected.Custom) Label(953, 94, 107, draft.IsLiquid ? "液体" : "物品", Ink);
        else if (Button(953, 94, 107, draft.IsLiquid ? "液体" : "物品")) { draft.IsLiquid = !draft.IsLiquid; Edited(); }
        Label(335, 137, 52, "分类", Ink);
        draft.Category = Field(390, 137, 166, draft.Category);
        Toggle(566, 137, 110, "维修", ref draft.IsRepair);
        Toggle(685, 137, 164, "特殊已知", ref draft.SpecialKnown);
        Toggle(859, 137, 201, "保留产物内液体", ref draft.DontDrainResultLiquid);
        if (nameFirst)
        {
            Label(335, 184, 79, creating || selected.Custom ? "产物" : "产物 ID", Blue);
            if (creating || selected.Custom) Label(414, 184, 492, selected.Title, Ink);
            else DrawResultId(414, 184, 492);
        }
        else
        {
            Label(335, 184, 79, "配方名", Lilac);
            draft.RecipeName = Field(414, 184, 492, draft.RecipeName);
        }
        if (Button(918, 184, 142, "+  添加材料", Blue))
        {
            draft.Ingredients.Add(new MaterialRow { ItemId = "", MinimumCondition = 1, DestroyItem = true });
            materialScroll.y = draft.Ingredients.Count * 143;
            Edited();
        }
        DrawMaterials();
        GUI.enabled = enabled;
        Label(335, 574, 718, "耐久两栏留空沿用旧规则。消耗填 20 扣满耐久的 20%，不足则拒绝；填 0 仅检查。", Blue, caption);
        Label(335, 601, 720, message.Length > 0 ? message : dirty ? "尚未保存" : "", error ? Warning : Lilac);
        if (removed)
        {
            if (Button(868, 635, 192, "恢复这条配方", Blue)) ChangeDeletion();
            return;
        }
        if (Button(335, 635, 130, creating ? "取消新增" : "撤销编辑"))
        {
            Choose(catalog.Display.Contains(selected) ? selected : catalog.Display.FirstOrDefault(e => e.ResultId == selected.ResultId && e.Liquid == selected.Liquid));
            return;
        }
        if (!creating && Button(475, 635, 151, "载入初始配方"))
        {
            Choose(selected);
            draft = Newtonsoft.Json.JsonConvert.DeserializeObject<RecipeRow>(Newtonsoft.Json.JsonConvert.SerializeObject(selected.Original));
            nameFirst = !string.IsNullOrWhiteSpace(draft.RecipeName);
            draft.Disabled = false;
            dirty = true;
        }
        if (!creating && Button(636, 635, 150, confirmDelete ? "确认删除" : "删除此配方", Warning)) { ChangeDeletion(); return; }
        if (Button(868, 635, 192, creating ? "保存新配方" : "保存并应用", Lilac)) Save();
    }

    private void DrawResultId(float x, float y, float width)
    {
        if (creating || selected.Custom) Label(x, y, width, draft.ResultId, Ink);
        else draft.ResultId = Field(x, y, width, draft.ResultId);
    }

    private void Toggle(float x, float y, float w, string label, ref bool value)
    {
        if (Button(x, y, w, label + (value ? " · 是" : " · 否"), value ? Blue : Color.white))
        { value = !value; Edited(); }
    }

    private void DrawMaterials()
    {
        var list = draft.Ingredients;
        materialScroll = GUI.BeginScrollView(new Rect(335, 226, 728, 345), materialScroll, new Rect(0, 0, 705, list.Count * 143));
        for (int i = 0; i < list.Count; i++)
        {
            var m = list[i];
            float y = i * 143;
            Fill(new Rect(0, y, 704, 137), Tray);
            Label(8, y + 8, 44, (i + 1).ToString("00"), Lilac);
            if (Button(48, y + 8, 94, m.QualityId == null ? "物品 ID" : "特性 ID"))
            {
                bool toQuality = m.QualityId == null;
                m.QualityId = toQuality ? "" : null;
                m.ItemId = toQuality ? null : "";
                m.QualityAmount = toQuality ? 1 : null;
                numbers.Remove("q" + i);
                Edited();
            }
            if (m.QualityId == null) m.ItemId = Field(149, y + 8, 248, m.ItemId);
            else m.QualityId = Field(149, y + 8, 248, m.QualityId);
            bool wasLiquid = m.IsLiquid;
            Toggle(404, y + 8, 100, "液体", ref m.IsLiquid);
            if (wasLiquid != m.IsLiquid) { m.MinimumCondition = 0; numbers.Remove("m" + i); }
            Label(509, y + 8, 60, m.IsLiquid ? "mL" : "旧用量", Ink, caption);
            Number(564, y + 8, 64, "m" + i, m.MinimumCondition);
            if (Button(636, y + 8, 60, "移除", Warning))
            {
                list.RemoveAt(i);
                foreach (var prefix in new[] { "m", "q", "req", "cost" })
                {
                    for (int j = i; j < list.Count; j++)
                        if (numbers.TryGetValue(prefix + (j + 1), out var n)) numbers[prefix + j] = n;
                        else numbers.Remove(prefix + j);
                    numbers.Remove(prefix + list.Count);
                }
                Edited();
                GUI.FocusControl(null);
                break;
            }
            bool explicitCost = !m.IsLiquid && (numbers.TryGetValue("cost" + i, out var rawCost) ? !string.IsNullOrWhiteSpace(rawCost) : m.DurabilityCostPercent.HasValue);
            if (explicitCost) Label(48, y + 50, 117, "按耐久消耗", Lilac);
            else Toggle(48, y + 50, 117, "销毁", ref m.DestroyItem);
            Toggle(172, y + 50, 145, "排除满状态", ref m.NoMaxCondition);
            if (m.QualityId != null)
            {
                Label(327, y + 50, 84, "特性值", Ink);
                Number(404, y + 50, 100, "q" + i, m.QualityAmount ?? 1);
            }
            else if (m.ItemId != null && Item.GlobalItems.TryGetValue(m.ItemId, out var info))
                Label(334, y + 50, 355, info.fullName, Blue);
            if (m.IsLiquid) Label(48, y + 92, 460, "液体按毫升或特性值消耗，不使用耐久。", Blue, caption);
            else
            {
                Label(48, y + 92, 106, "最低耐久 %", Blue);
                OptionalNumber(155, y + 92, 78, "req" + i, m.DurabilityRequiredPercent);
                Label(247, y + 92, 80, "消耗 %", Blue);
                OptionalNumber(325, y + 92, 78, "cost" + i, m.DurabilityCostPercent);
                Label(410, y + 92, 135, explicitCost ? "按满耐久扣除" : "两栏空用旧规则", Lilac, caption);
            }
            if (i > 0 && Button(551, y + 92, 68, "上移")) { MoveMaterial(i, i - 1); break; }
            if (i + 1 < list.Count && Button(626, y + 92, 70, "下移")) { MoveMaterial(i, i + 1); break; }
        }
        GUI.EndScrollView();
    }

    private void MoveMaterial(int a, int b)
    {
        (draft.Ingredients[a], draft.Ingredients[b]) = (draft.Ingredients[b], draft.Ingredients[a]);
        foreach (var prefix in new[] { "m", "q", "req", "cost" })
        {
            bool hasA = numbers.TryGetValue(prefix + a, out var va);
            bool hasB = numbers.TryGetValue(prefix + b, out var vb);
            if (hasB) numbers[prefix + a] = vb; else numbers.Remove(prefix + a);
            if (hasA) numbers[prefix + b] = va; else numbers.Remove(prefix + b);
        }
        GUI.FocusControl(null);
        Edited();
    }

    private void Save()
    {
        try
        {
            Check.Require(!conflict, "请先撤销编辑，核对重载后的配方。");
            draft.ResultId = draft.ResultId.Trim();
            draft.RecipeName = string.IsNullOrWhiteSpace(draft.RecipeName) ? null : draft.RecipeName.Trim();
            draft.Amount = ReadInt("count", "数量");
            draft.Intelligence = ReadInt("int", "智力");
            draft.ResultCondition = ReadNumber("condition", "产物状态或体积");
            for (int i = 0; i < draft.Ingredients.Count; i++)
            {
                var m = draft.Ingredients[i];
                m.ItemId = m.ItemId?.Trim();
                m.QualityId = m.QualityId?.Trim();
                m.MinimumCondition = ReadNumber("m" + i, "材料用量");
                m.DurabilityRequiredPercent = m.IsLiquid ? null : OptionalValue("req" + i, "最低耐久 %");
                m.DurabilityCostPercent = m.IsLiquid ? null : OptionalValue("cost" + i, "消耗 %");
                m.QualityAmount = m.QualityId == null ? null : ReadNumber("q" + i, "特性值");
                if (m.IgnoredId == null || m.IgnoredId == selected.ResultId)
                    m.IgnoredId = draft.IsRepair ? null : draft.ResultId;
            }
            bool added = creating;
            if (added) selected = catalog.Add(selected, draft);
            else catalog.Save(selected, draft);
            Filter();
            Choose(selected);
            message = added ? $"已新增配方，此物品现在有 {variants.Length} 种做法。" : "已保存并应用。";
        }
        catch (Exception e) { error = true; message = "保存失败：" + e.Message; Failed?.Invoke(e); return; }
        Saved?.Invoke(selected.Path);
    }

    public void Dispose() { if (font) UnityEngine.Object.Destroy(font); }
}
