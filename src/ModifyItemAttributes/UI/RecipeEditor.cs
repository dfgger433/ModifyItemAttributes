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
    private bool creating, blankCreating, removed, confirmDelete;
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
    private GUIStyle text, title, field, button, buttonBlue, buttonLilac, buttonWarning, caption;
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
        creating = blankCreating = removed = dirty = confirmDelete = conflict = confirm = error = false;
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
                status = MiaText.Get("msg.conflict");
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
        field = WorkbenchSkin.CreateFieldStyle(font, 16, Ink);
        button = WorkbenchSkin.CreateButtonStyle(font, 15, "button_normal", "button_hover", Ink);
        buttonBlue = WorkbenchSkin.CreateButtonStyle(font, 15, "button_blue", "button_hover", Ink);
        buttonLilac = WorkbenchSkin.CreateButtonStyle(font, 15, "button_lilac", "button_hover", Ink);
        buttonWarning = WorkbenchSkin.CreateButtonStyle(font, 15, "button_warning", "button_hover", Ink);
    }

    private static void Fill(Rect r, Color color)
    {
        var old = GUI.color;
        GUI.color = color;
        GUI.DrawTexture(r, Texture2D.whiteTexture);
        GUI.color = old;
    }

    private static void Panel(Rect r, string frame, Color fallback)
    {
        if (!WorkbenchSkin.TryDrawPanel(r, frame)) Fill(r, fallback);
    }

    private void Label(float x, float y, float width, string value, Color color, GUIStyle style = null)
    {
        var s = style ?? text;
        s.normal.textColor = color;
        GUI.Label(new Rect(x, y, width, 28), value, s);
    }

    private bool Button(float x, float y, float width, string value, Color? color = null)
    {
        GUIStyle style = button;
        if (color.HasValue)
        {
            if (color.Value == Blue) style = buttonBlue;
            else if (color.Value == Lilac) style = buttonLilac;
            else if (color.Value == Warning) style = buttonWarning;
        }
        var old = GUI.backgroundColor;
        GUI.backgroundColor = style.normal.background != null ? Color.white : (color ?? Color.white);
        var clicked = GUI.Button(new Rect(x, y, width, 32), value, style);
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
            throw new InvalidDataException(MiaText.Get("msg.invalid_number", label));
        return number;
    }

    private int ReadInt(string key, string label)
    {
        if (!numbers.TryGetValue(key, out var raw) || !int.TryParse(raw, NumberStyles.Integer, Invariant, out var value))
            throw new InvalidDataException(MiaText.Get("msg.invalid_int", label));
        return value;
    }

    private void OptionalNumber(float x, float y, float width, string key, float? value)
    {
        if (!numbers.TryGetValue(key, out var raw)) raw = value?.ToString("R", Invariant) ?? "";
        numbers[key] = Field(x, y, width, raw);
    }

    private float? OptionalValue(string key, string label) =>
        !numbers.TryGetValue(key, out var raw) || string.IsNullOrWhiteSpace(raw) ? null : ReadNumber(key, label);

    private void OptionalSigned(float x, float y, float width, string key, float? value)
    {
        if (!numbers.TryGetValue(key, out var raw))
            raw = !value.HasValue ? "" : value.Value > 0f ? "+" + value.Value.ToString("R", Invariant) : value.Value.ToString("R", Invariant);
        numbers[key] = Field(x, y, width, raw);
    }

    private float? ReadSigned(string key, string label) =>
        !numbers.TryGetValue(key, out var raw) ? null : CraftRules.ParseSignedPercent(raw, label);

    private void Choose(RecipeEntry entry, bool focus = true)
    {
        if (focus) GUI.FocusControl(null);
        selected = entry;
        creating = blankCreating = confirmDelete = false;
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
        Panel(new Rect(16, 15, width, 38), "status_banner", Ground);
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
                Panel(r, "status_banner", Ground);
                Fill(new Rect(r.x, r.y, 4, r.height), Lilac);
                if (Button(r.x + 5, r.y + 2, r.width - 6, MiaText.Get("launcher.button"), Blue))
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
            Panel(new Rect(0, 0, 1080, 686), "window_frame", Ground);
            Fill(new Rect(0, 0, 1080, 4), Blue);
            if (Button(12, 14, 146, MiaText.Get("tab.recipes"), attributePage ? Color.white : Blue)) SwitchPage(false);
            if (Button(166, 14, 147, MiaText.Get("tab.attributes"), attributePage ? Blue : Color.white)) SwitchPage(true);
            Fill(new Rect(attributePage ? 167 : 13, 47, 144, 3), Lilac);
            if (Button(832, 14, 126, MiaText.Get("action.reload"), Blue)) ReloadRequested?.Invoke();
            if (Button(969, 14, 94, MiaText.Get("action.close"))) { Close(); return; }
            if (catalog == null)
            {
                Label(24, 85, 980, MiaText.Get("status.catalog_failed"), Warning);
                return;
            }
            DrawList();
            if (attributePage) DrawAttributes();
            else if (blankCreating && draft != null)
            {
                DrawVariantBar();
                DrawForm();
            }
            else if (selected != null)
            {
                DrawVariantBar();
                if (draft == null) DrawPlaceholder();
                else DrawForm();
            }
            else
            {
                Label(349, 85, 700, MiaText.Get(removed ? "hint.select_restore" : "hint.select_recipe"), Ink);
                Label(349, 132, 700, message, error ? Warning : Lilac);
                if (!removed && Button(349, 178, 178, MiaText.Get("variant.new_blank"), Lilac) && CanLeave())
                    StartBlankRecipe();
            }
        }
        finally { GUI.matrix = matrix; GUI.depth = depth; GUI.enabled = enabled; }
    }

    private void StartBlankRecipe()
    {
        Choose(null);
        draft = RecipeCatalog.NewBlankDraft();
        nameFirst = false;
        creating = blankCreating = dirty = true;
        message = MiaText.Get("variant.blank_hint");
    }

    private void DrawList()
    {
        Panel(new Rect(12, 59, 301, 613), "section_tray", Tray);
        Label(20, 62, 168, MiaText.Get(removed ? "list.header.deleted" : "list.header.items", browser.ItemCount), Blue, caption);
        if (!attributePage && Button(196, 60, 107, MiaText.Get(removed ? "list.toggle.items" : "list.toggle.deleted")) && CanLeave())
        {
            removed = !removed;
            Choose(null);
            Filter();
            listScroll = Vector2.zero;
        }
        string next = Field(21, 95, 229, query, false);
        if (Button(255, 94, 48, MiaText.Get("list.clear"))) next = "";
        if (next != query) { query = next; Filter(); listScroll = Vector2.zero; }
        var rows = browser.Rows;
        if (rows.Count == 0) Label(23, 149, 275, MiaText.Get(removed ? "list.empty.deleted" : "list.empty.items"), Ink);
        bool showBlankButton = !attributePage && !removed;
        float listHeight = showBlankButton ? 485 : 525;
        listScroll = GUI.BeginScrollView(new Rect(18, 139, 290, listHeight), listScroll, new Rect(0, 0, 267, rows.Count * 56));
        int first = Mathf.Max(0, (int)(listScroll.y / 56));
        for (int i = first; i < Mathf.Min(first + 11, rows.Count); i++)
        {
            var row = rows[i];
            float y = i * 56;
            var rect = new Rect(0, y, 267, 53);
            if (row.Choices == null)
            {
                Panel(rect, "card_row", Ground);
                Label(7, y + 11, 24, row.Open ? "−" : "+", Lilac, title);
                Label(33, y + 1, 230, row.Label == "原版" ? MiaText.Get("list.mod.vanilla") : row.Label, Ink, caption);
                Label(33, y + 23, 230, MiaText.Get("list.group.meta", row.Count, MiaText.Get(row.Open ? "list.group.collapse" : "list.group.expand")), Blue, caption);
                if (GUI.Button(rect, GUIContent.none, GUIStyle.none))
                {
                    browser.Toggle(row.Mod);
                    Filter();
                    break;
                }
                continue;
            }
            bool current = row.Choices.Contains(selected);
            if (current) Panel(rect, "card_row_selected", Ground);
            else if (rect.Contains(Event.current.mousePosition)) Panel(rect, "card_row", Ground);
            if (current) Fill(new Rect(0, y, 4, 53), Lilac);
            Label(18, y, 241, row.Label, Ink);
            var entry = current ? selected : row.Choices[0];
            string count = row.Count == 0 ? MiaText.Get("list.count.none") : MiaText.Get(entry.Liquid ? "list.count.liquid" : "list.count.item", row.Count);
            Label(18, y + 24, 241, attributePage ? entry.ResultId : count + "   ·   " + entry.InputLabel, Blue, caption);
            var match = row.Choices[0];
            if (GUI.Button(rect, GUIContent.none, GUIStyle.none) && (!current || (query.Length != 0 && selected != match)) && CanLeave()) Choose(match);
        }
        GUI.EndScrollView();
        if (showBlankButton && Button(18, 632, 285, MiaText.Get("variant.new_blank"), Lilac) && CanLeave())
            StartBlankRecipe();
    }

    private bool CanLeave()
    {
        if (!dirty || confirm) return true;
        confirm = error = true;
        message = MiaText.Get("msg.leave_confirm");
        return false;
    }

    private void DrawVariantBar()
    {
        if (blankCreating) { Label(335, 16, 480, MiaText.Get("variant.blank_creating"), Lilac); return; }
        if (creating) { Label(335, 16, 480, MiaText.Get("variant.creating", selected.InputLabel), Lilac); return; }
        int pos = Array.IndexOf(variants, selected);
        if (variants.Length > 1 && pos >= 0)
        {
            if (Button(330, 14, 37, "<") && CanLeave()) Choose(variants[(pos + variants.Length - 1) % variants.Length]);
            if (Button(477, 14, 37, ">") && CanLeave()) Choose(variants[(pos + 1) % variants.Length]);
        }
        if (selected.Target != null)
        {
            Label(371, 16, 105, MiaText.Get("variant.position", Array.IndexOf(variants, selected) + 1, variants.Length), Ink, caption);
            Label(521, 16, 159, selected.Disabled ? MiaText.Get("variant.tag.deleted") : selected.RecipeName ?? (selected.Custom ? MiaText.Get("variant.tag.custom") : selected.Original.Mod), Blue, caption);
        }
        if (!removed && Button(683, 14, 137, MiaText.Get("variant.add"), Lilac) && CanLeave())
        {
            Choose(selected);
            draft = catalog.NewDraft(selected);
            creating = dirty = true;
            message = MiaText.Get("variant.add_hint");
        }
    }

    private void ChangeDeletion()
    {
        var entry = selected;
        if (!removed && !confirmDelete)
        {
            confirmDelete = error = true;
            message = MiaText.Get("msg.delete_confirm");
            return;
        }
        try
        {
            Check.Require(!conflict, MiaText.Get("msg.conflict_delete"));
            catalog.SetDeleted(entry, !removed);
            var target = catalog.Display.FirstOrDefault(e => e.ResultId == entry.ResultId && e.Liquid == entry.Liquid);
            removed = false;
            Choose(entry.Disabled ? target : entry);
            Filter();
            message = MiaText.Get(entry.Disabled ? "msg.deleted" : "msg.restored");
        }
        catch (Exception ex) { error = true; message = ex.Message; Failed?.Invoke(ex); return; }
        Saved?.Invoke(entry.Path);
    }

    private void DrawPlaceholder()
    {
        var item = selected.Product;
        Label(335, 80, 705, selected.Title, Ink, title);
        Label(335, 125, 705, item.Id + "   /   " + item.Mod, Blue);
        Label(335, 190, 705, MiaText.Get("placeholder.title"), Lilac, title);
        Label(335, 230, 705, MiaText.Get("placeholder.guide"), Ink);
        Label(335, 275, 705, MiaText.Get("placeholder.note", string.IsNullOrEmpty(selected.Note) ? MiaText.Get("placeholder.note_empty") : selected.Note), Blue);
        Label(335, 601, 720, message, error ? Warning : Lilac);
    }

    private void DrawForm()
    {
        bool enabled = GUI.enabled;
        GUI.enabled = enabled && !removed;
        Label(335, 62, 270, MiaText.Get(nameFirst ? "recipe.field.name" : "recipe.field.result_id"), nameFirst ? Lilac : Blue);
        Label(611, 62, 90, MiaText.Get("recipe.field.amount"), Blue);
        Label(705, 62, 149, MiaText.Get(draft.IsLiquid ? "recipe.field.volume" : "recipe.field.condition"), Blue);
        Label(859, 62, 85, MiaText.Get("recipe.field.intelligence"), Blue);
        if (nameFirst) draft.RecipeName = Field(335, 94, 266, draft.RecipeName);
        else DrawResultId(335, 94, 266);
        Number(611, 94, 85, "count", draft.Amount);
        Number(705, 94, 144, "condition", draft.ResultCondition);
        Number(859, 94, 85, "int", draft.Intelligence);
        string kindText = MiaText.Get(draft.IsLiquid ? "recipe.kind.liquid" : "recipe.kind.item");
        if (creating || selected.Custom) Label(953, 94, 107, kindText, Ink);
        else if (Button(953, 94, 107, kindText)) { draft.IsLiquid = !draft.IsLiquid; Edited(); }
        Label(335, 137, 52, MiaText.Get("recipe.field.category"), Ink);
        draft.Category = Field(390, 137, 166, draft.Category);
        Toggle(566, 137, 110, MiaText.Get("recipe.flag.repair"), ref draft.IsRepair);
        Toggle(685, 137, 164, MiaText.Get("recipe.flag.special_known"), ref draft.SpecialKnown);
        Toggle(859, 137, 201, MiaText.Get("recipe.flag.keep_liquid"), ref draft.DontDrainResultLiquid);
        if (nameFirst)
        {
            Label(335, 184, 79, MiaText.Get((creating && !blankCreating) || selected?.Custom == true ? "recipe.field.product" : "recipe.field.result_id"), Blue);
            float productWidth = draft.IsLiquid ? 492 : 244;
            if ((creating && !blankCreating) || selected?.Custom == true) Label(414, 184, productWidth, selected.Title, Ink);
            else DrawResultId(414, 184, productWidth);
        }
        else
        {
            Label(335, 184, 79, MiaText.Get("recipe.field.name"), Lilac);
            draft.RecipeName = Field(414, 184, draft.IsLiquid ? 492 : 244, draft.RecipeName);
        }
        if (!draft.IsLiquid)
        {
            Label(668, 184, 132, MiaText.Get("recipe.field.result_durability_delta"), Blue, caption);
            OptionalSigned(802, 184, 104, "resdelta", draft.ResultDurabilityDeltaPercent);
        }
        if (Button(918, 184, 142, MiaText.Get("recipe.add_material"), Blue))
        {
            draft.Ingredients.Add(new MaterialRow { ItemId = "", MinimumCondition = 1, DestroyItem = true });
            materialScroll.y = draft.Ingredients.Count * 143;
            Edited();
        }
        DrawMaterials();
        GUI.enabled = enabled;
        Label(335, 574, 718, MiaText.Get("recipe.durability_hint"), Blue, caption);
        Label(335, 601, 720, message.Length > 0 ? message : dirty ? MiaText.Get("msg.unsaved") : "", error ? Warning : Lilac);
        if (removed)
        {
            if (Button(868, 635, 192, MiaText.Get("recipe.action.restore"), Blue)) ChangeDeletion();
            return;
        }
        if (Button(335, 635, 130, MiaText.Get(creating ? "recipe.action.cancel_add" : "recipe.action.revert")))
        {
            if (blankCreating) Choose(null);
            else Choose(catalog.Display.Contains(selected) ? selected : catalog.Display.FirstOrDefault(e => e.ResultId == selected.ResultId && e.Liquid == selected.Liquid));
            return;
        }
        if (!creating && Button(475, 635, 151, MiaText.Get("recipe.action.load_original")))
        {
            Choose(selected);
            draft = Newtonsoft.Json.JsonConvert.DeserializeObject<RecipeRow>(Newtonsoft.Json.JsonConvert.SerializeObject(selected.Original));
            nameFirst = !string.IsNullOrWhiteSpace(draft.RecipeName);
            draft.Disabled = false;
            dirty = true;
        }
        if (!creating && Button(636, 635, 150, MiaText.Get(confirmDelete ? "recipe.action.confirm_delete" : "recipe.action.delete"), Warning)) { ChangeDeletion(); return; }
        if (Button(868, 635, 192, MiaText.Get(creating ? "recipe.action.save_new" : "recipe.action.save"), Lilac)) Save();
    }

    private void DrawResultId(float x, float y, float width)
    {
        if (!blankCreating && (creating || selected?.Custom == true)) Label(x, y, width, draft.ResultId, Ink);
        else draft.ResultId = Field(x, y, width, draft.ResultId);
    }

    private void Toggle(float x, float y, float w, string label, ref bool value)
    {
        if (Button(x, y, w, MiaText.Get(value ? "toggle.yes" : "toggle.no", label), value ? Blue : Color.white))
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
            Panel(new Rect(0, y, 704, 137), "card_row", Tray);
            Label(8, y + 8, 44, (i + 1).ToString("00"), Lilac);
            if (Button(48, y + 8, 94, MiaText.Get(m.QualityId == null ? "material.mode.item" : "material.mode.quality")))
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
            Toggle(404, y + 8, 100, MiaText.Get("material.liquid"), ref m.IsLiquid);
            if (wasLiquid != m.IsLiquid) { m.MinimumCondition = 0; numbers.Remove("m" + i); }
            Label(509, y + 8, 60, MiaText.Get(m.IsLiquid ? "material.unit.ml" : "material.unit.legacy"), Ink, caption);
            Number(564, y + 8, 64, "m" + i, m.MinimumCondition);
            if (Button(636, y + 8, 60, MiaText.Get("material.remove"), Warning))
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
            bool explicitCost = !m.IsLiquid && (numbers.TryGetValue("cost" + i, out var rawCost) ? !string.IsNullOrWhiteSpace(rawCost) : (m.DurabilityDeltaPercent.HasValue || m.DurabilityCostPercent.HasValue));
            if (explicitCost) Label(48, y + 50, 117, MiaText.Get("material.by_durability"), Lilac);
            else Toggle(48, y + 50, 117, MiaText.Get("material.destroy"), ref m.DestroyItem);
            Toggle(172, y + 50, 145, MiaText.Get("material.no_max"), ref m.NoMaxCondition);
            if (m.QualityId != null)
            {
                Label(327, y + 50, 84, MiaText.Get("material.quality_amount"), Ink);
                Number(404, y + 50, 100, "q" + i, m.QualityAmount ?? 1);
            }
            else if (m.ItemId != null && Item.GlobalItems.TryGetValue(m.ItemId, out var info))
                Label(334, y + 50, 355, info.fullName, Blue);
            if (m.IsLiquid) Label(48, y + 92, 460, MiaText.Get("material.liquid_hint"), Blue, caption);
            else
            {
                Label(48, y + 92, 106, MiaText.Get("material.durability_min"), Blue);
                OptionalNumber(155, y + 92, 78, "req" + i, m.DurabilityRequiredPercent);
                Label(247, y + 92, 80, MiaText.Get("material.durability_cost"), Blue);
                OptionalSigned(325, y + 92, 78, "cost" + i, m.DurabilityDeltaPercent ?? (m.DurabilityCostPercent.HasValue ? -Math.Abs(m.DurabilityCostPercent.Value) : (float?)null));
                Label(410, y + 92, 135, MiaText.Get(explicitCost ? "material.durability_mode_cost" : "material.durability_mode_legacy"), Lilac, caption);
            }
            if (i > 0 && Button(551, y + 92, 68, MiaText.Get("material.move_up"))) { MoveMaterial(i, i - 1); break; }
            if (i + 1 < list.Count && Button(626, y + 92, 70, MiaText.Get("material.move_down"))) { MoveMaterial(i, i + 1); break; }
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
            Check.Require(!conflict, MiaText.Get("msg.conflict_recipe"));
            draft.ResultId = draft.ResultId.Trim();
            draft.RecipeName = string.IsNullOrWhiteSpace(draft.RecipeName) ? null : draft.RecipeName.Trim();
            draft.Amount = ReadInt("count", MiaText.Get("validate.amount"));
            draft.Intelligence = ReadInt("int", MiaText.Get("validate.intelligence"));
            draft.ResultCondition = ReadNumber("condition", MiaText.Get("validate.result_condition"));
            draft.ResultDurabilityDeltaPercent = draft.IsLiquid ? draft.ResultDurabilityDeltaPercent : ReadSigned("resdelta", MiaText.Get("validate.result_durability_delta"));
            for (int i = 0; i < draft.Ingredients.Count; i++)
            {
                var m = draft.Ingredients[i];
                m.ItemId = m.ItemId?.Trim();
                m.QualityId = m.QualityId?.Trim();
                m.MinimumCondition = ReadNumber("m" + i, MiaText.Get("validate.material_amount"));
                m.DurabilityRequiredPercent = m.IsLiquid ? null : OptionalValue("req" + i, MiaText.Get("validate.durability_min"));
                if (m.IsLiquid)
                {
                    m.DurabilityCostPercent = null;
                    m.DurabilityDeltaPercent = null;
                }
                else
                {
                    var signedCost = ReadSigned("cost" + i, MiaText.Get("validate.durability_cost"));
                    m.DurabilityDeltaPercent = signedCost;
                    m.DurabilityCostPercent = signedCost is < 0f ? -signedCost.Value : (signedCost == 0f ? 0f : (float?)null);
                }
                m.QualityAmount = m.QualityId == null ? null : ReadNumber("q" + i, MiaText.Get("validate.quality_amount"));
                if (m.IgnoredId == null || (selected != null && m.IgnoredId == selected.ResultId))
                    m.IgnoredId = draft.IsRepair ? null : draft.ResultId;
            }
            bool added = creating || blankCreating;
            if (blankCreating) selected = catalog.AddBlank(draft);
            else if (creating) selected = catalog.Add(selected, draft);
            else catalog.Save(selected, draft);
            Filter();
            Choose(selected);
            message = added ? MiaText.Get("msg.saved_new_recipe", variants.Length) : MiaText.Get("msg.saved_recipe");
        }
        catch (Exception e) { error = true; message = MiaText.Get("msg.save_failed", e.Message); Failed?.Invoke(e); return; }
        Saved?.Invoke(selected.Path);
    }

    public void Dispose() { if (font) UnityEngine.Object.Destroy(font); }
}
