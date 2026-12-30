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
        else Label(x + 177, y, 150, "不适用", Blue, caption);
    }

    private void DrawAttributes()
    {
        if (attributeDraft == null)
        {
            Label(343, 86, 706, selected == null ? "展开左侧 Mod，选择物品以修改属性。" : "该物品的属性未加载，请检查文件并热重载。", Ink);
            return;
        }
        var row = attributeDraft;
        var original = Attributes.Original(row.Id);
        Label(335, 15, 478, row.Name ?? row.Id, Lilac, title);
        Label(335, 63, 720, row.Id + "   /   " + catalog.Owner(selected), Blue);
        Fill(new Rect(331, 101, 731, 151), Tray);
        Stat(345, 110, "重量 (u)", "weight", row.Weight);
        Stat(711, 110, "价值", "price", row.Value);
        Stat(345, 154, "腐坏时间 (分钟)", "minutes", row.DecayMinutes);
        Stat(711, 154, "腐坏速度", "speed", row.RotSpeed);
        AttributeToggle(345, 202, 221, "重量随状态变化", ref row.ScaleWeightWithCondition, original.ScaleWeightWithCondition);
        AttributeToggle(579, 202, 217, "可合并", ref row.Combineable, original.Combineable);
        AttributeToggle(810, 202, 228, "禁止交易", ref row.Untradeable, original.Untradeable);
        bool wearable = AttributeToggle(345, 267, 216, "可穿戴", ref row.Wearable, original.Wearable);
        if (wearable)
        {
            AttributeToggle(711, 267, 217, "穿戴物可手持", ref row.WearableCanBeHeld, original.WearableCanBeHeld);
            Label(345, 311, 168, "穿戴槽位 ID", Ink);
            row.WearSlotId = Field(522, 311, 150, row.WearSlotId);
            Label(711, 311, 168, "身体部位 ID", Ink);
            row.DesiredWearLimb = Field(888, 311, 150, row.DesiredWearLimb);
            Stat(345, 352, "保温", "isolation", row.Insulation);
            Stat(711, 352, "护甲", "armor", row.Armor);
            Stat(345, 394, "受击耐久损耗倍率", "hit", row.HitDurabilityLossMultiplier);
            Stat(711, 394, "跳跃倍率变化", "jump", row.JumpHeightMultChange);
        }
        else Label(345, 333, 663, "开启穿戴后可编辑槽位、身体部位、保温与护甲。", Blue);
        Fill(new Rect(331, 441, 731, 110), Tray);
        bool bag = original.Capacity.HasValue;
        Stat(345, 453, "容器总重上限 (u)", "capacity", row.Capacity, bag);
        Stat(711, 453, "单件重量上限 (u)", "single", row.MaxWeightPerItem, bag);
        Stat(345, 500, "负重减免 %", "reduction", row.EncumbranceReductionPercent, bag);
        Stat(711, 500, "液体容量 (mL)", "liquid", row.LiquidCapacity, original.LiquidCapacity.HasValue);
        Label(335, 562, 718, "数值留空恢复初始值。腐坏时间优先于速度；设为 0 可关闭腐坏。", Blue, caption);
        Label(335, 601, 720, message.Length > 0 ? message : dirty ? "尚未保存" : "", error ? Warning : Lilac);
        if (Button(335, 635, 130, "撤销编辑")) Choose(selected);
        if (Button(475, 635, 165, "载入初始属性"))
        {
            Choose(selected);
            attributeDraft = original.Copy();
            Edited();
        }
        if (Button(868, 635, 192, "保存并应用", Lilac)) SaveAttributes();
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
            Check.Require(!conflict, "请先撤销编辑，再核对最新属性。");
            var row = attributeDraft.Copy();
            row.Weight = OptionalValue("weight", "重量");
            row.Value = string.IsNullOrWhiteSpace(numbers["price"]) ? null : ReadInt("price", "价值");
            row.DecayMinutes = OptionalValue("minutes", "腐坏时间");
            row.RotSpeed = OptionalValue("speed", "腐坏速度");
            if (row.Wearable ?? Attributes.Original(row.Id).Wearable == true)
            {
                row.WearSlotId = string.IsNullOrWhiteSpace(row.WearSlotId) ? null : row.WearSlotId.Trim();
                row.DesiredWearLimb = string.IsNullOrWhiteSpace(row.DesiredWearLimb) ? null : row.DesiredWearLimb.Trim();
                row.Insulation = OptionalValue("isolation", "保温");
                row.Armor = OptionalValue("armor", "护甲");
                row.HitDurabilityLossMultiplier = OptionalValue("hit", "受击耐久损耗倍率");
                row.JumpHeightMultChange = OptionalValue("jump", "跳跃倍率变化");
            }
            row.Capacity = OptionalValue("capacity", "容器总重上限");
            row.MaxWeightPerItem = OptionalValue("single", "单件重量上限");
            row.EncumbranceReductionPercent = OptionalValue("reduction", "负重减免");
            row.LiquidCapacity = OptionalValue("liquid", "液体容量");
            path = Attributes.Save(row);
            Choose(selected);
            message = "属性已保存并应用。";
        }
        catch (Exception ex) { error = true; message = "保存失败：" + ex.Message; Failed?.Invoke(ex); return; }
        Saved?.Invoke(path);
    }
}
