using System;
using System.Linq;
using UnityEngine;

namespace ModifyItemAttributes;

internal sealed partial class RecipeEditor
{
    internal ItemCatalog Attributes;
    private bool attributePage;
    private ItemRow attributeDraft;

    private void SwitchPage(bool attributes)
    {
        if (attributePage == attributes || !CanLeave()) return;
        attributePage = attributes;
        removed = false;
        var previous = selected;
        Choose(previous == null || previous.Liquid ? null : catalog.Display.Contains(previous) ? previous :
            catalog.Display.FirstOrDefault(e => !e.Liquid && e.ResultId == previous.ResultId));
        Filter();
        listScroll = Vector2.zero;
    }

    private void Stat(float x, float y, string label, string key, float? value, bool enabled = true)
    {
        Label(x, y, 170, label, Ink);
        if (enabled) OptionalNumber(x + 177, y, 150, key, value);
        else Label(x + 177, y, 150, MiaText.Get("attr.na"), Blue, caption);
    }

    private void DrawAttributes()
    {
        if (attributeDraft == null)
        {
            Label(343, 86, 706, MiaText.Get(selected == null ? "hint.select_attribute" : "hint.attribute_unloaded"), Ink);
            return;
        }
        var row = attributeDraft;
        var original = Attributes.Original(row.Id);
        Label(335, 15, 478, row.Name ?? row.Id, Lilac, title);
        string owner = catalog.Owner(selected);
        Label(335, 63, 720, row.Id + "   /   " + (owner == "原版" ? MiaText.Get("list.mod.vanilla") : owner), Blue);
        Panel(new Rect(331, 101, 731, 151), "section_tray", Tray);
        Stat(345, 110, MiaText.Get("attr.weight"), "weight", row.Weight);
        Stat(711, 110, MiaText.Get("attr.value"), "price", row.Value);
        Stat(345, 154, MiaText.Get("attr.decay_minutes"), "minutes", row.DecayMinutes);
        Stat(711, 154, MiaText.Get("attr.rot_speed"), "speed", row.RotSpeed);
        AttributeToggle(345, 202, 221, MiaText.Get("attr.scale_weight"), ref row.ScaleWeightWithCondition, original.ScaleWeightWithCondition);
        AttributeToggle(579, 202, 217, MiaText.Get("attr.combineable"), ref row.Combineable, original.Combineable);
        AttributeToggle(810, 202, 228, MiaText.Get("attr.untradeable"), ref row.Untradeable, original.Untradeable);
        bool wearable = AttributeToggle(345, 267, 216, MiaText.Get("attr.wearable"), ref row.Wearable, original.Wearable);
        if (wearable)
        {
            AttributeToggle(711, 267, 217, MiaText.Get("attr.wearable_held"), ref row.WearableCanBeHeld, original.WearableCanBeHeld);
            Label(345, 311, 168, MiaText.Get("attr.wear_slot"), Ink);
            row.WearSlotId = Field(522, 311, 150, row.WearSlotId);
            Label(711, 311, 168, MiaText.Get("attr.wear_limb"), Ink);
            row.DesiredWearLimb = Field(888, 311, 150, row.DesiredWearLimb);
            Stat(345, 352, MiaText.Get("attr.insulation"), "isolation", row.Insulation);
            Stat(711, 352, MiaText.Get("attr.armor"), "armor", row.Armor);
            Stat(345, 394, MiaText.Get("attr.hit_durability"), "hit", row.HitDurabilityLossMultiplier);
            Stat(711, 394, MiaText.Get("attr.jump_mult"), "jump", row.JumpHeightMultChange);
        }
        else Label(345, 333, 663, MiaText.Get("attr.wearable_hint"), Blue);
        Panel(new Rect(331, 441, 731, 110), "section_tray", Tray);
        bool bag = original.Capacity.HasValue;
        Stat(345, 453, MiaText.Get("attr.capacity"), "capacity", row.Capacity, bag);
        Stat(711, 453, MiaText.Get("attr.max_item_weight"), "single", row.MaxWeightPerItem, bag);
        Stat(345, 500, MiaText.Get("attr.encumbrance_reduction"), "reduction", row.EncumbranceReductionPercent, bag);
        Stat(711, 500, MiaText.Get("attr.liquid_capacity"), "liquid", row.LiquidCapacity, original.LiquidCapacity.HasValue);
        Label(335, 562, 718, MiaText.Get("attr.footer_hint"), Blue, caption);
        Label(335, 601, 720, message.Length > 0 ? message : dirty ? MiaText.Get("msg.unsaved") : "", error ? Warning : Lilac);
        if (Button(335, 635, 130, MiaText.Get("recipe.action.revert"))) Choose(selected);
        if (Button(475, 635, 165, MiaText.Get("attr.action.load_original")))
        {
            Choose(selected);
            attributeDraft = original.Copy();
            Edited();
        }
        if (Button(868, 635, 192, MiaText.Get("recipe.action.save"), Lilac)) SaveAttributes();
    }

    private bool AttributeToggle(float x, float y, float width, string label, ref bool? fieldValue, bool? fallback)
    {
        bool before = fieldValue ?? fallback ?? false;
        bool after = before;
        Toggle(x, y, width, label, ref after);
        if (before != after) fieldValue = after;
        return after;
    }

    private void SaveAttributes()
    {
        string path;
        try
        {
            Check.Require(!conflict, MiaText.Get("msg.conflict_attr"));
            var row = attributeDraft.Copy();
            row.Weight = OptionalValue("weight", MiaText.Get("validate.weight"));
            row.Value = string.IsNullOrWhiteSpace(numbers["price"]) ? null : ReadInt("price", MiaText.Get("validate.value"));
            row.DecayMinutes = OptionalValue("minutes", MiaText.Get("validate.decay_minutes"));
            row.RotSpeed = OptionalValue("speed", MiaText.Get("validate.rot_speed"));
            if (row.Wearable ?? Attributes.Original(row.Id).Wearable == true)
            {
                row.WearSlotId = string.IsNullOrWhiteSpace(row.WearSlotId) ? null : row.WearSlotId.Trim();
                row.DesiredWearLimb = string.IsNullOrWhiteSpace(row.DesiredWearLimb) ? null : row.DesiredWearLimb.Trim();
                row.Insulation = OptionalValue("isolation", MiaText.Get("validate.insulation"));
                row.Armor = OptionalValue("armor", MiaText.Get("validate.armor"));
                row.HitDurabilityLossMultiplier = OptionalValue("hit", MiaText.Get("validate.hit_durability"));
                row.JumpHeightMultChange = OptionalValue("jump", MiaText.Get("validate.jump_mult"));
            }
            row.Capacity = OptionalValue("capacity", MiaText.Get("validate.capacity"));
            row.MaxWeightPerItem = OptionalValue("single", MiaText.Get("validate.max_item_weight"));
            row.EncumbranceReductionPercent = OptionalValue("reduction", MiaText.Get("validate.encumbrance_reduction"));
            row.LiquidCapacity = OptionalValue("liquid", MiaText.Get("validate.liquid_capacity"));
            path = Attributes.Save(row);
            Choose(selected);
            message = MiaText.Get("msg.saved_attr");
        }
        catch (Exception ex) { error = true; message = MiaText.Get("msg.save_failed", ex.Message); Failed?.Invoke(ex); return; }
        Saved?.Invoke(path);
    }
}
