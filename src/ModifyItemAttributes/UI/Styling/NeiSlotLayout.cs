using System;
using System.Globalization;
using UnityEngine;

namespace ModifyItemAttributes;

// Computes non-overlapping, strictly-bounded pill regions for NEI ingredient slots so
// durability conditions never clip outside the slot or collide with "工具" / "+".
internal readonly struct NeiSlotBadgeSpec
{
    internal readonly string PrimaryText, CompactText;
    internal readonly bool IsDurabilityCost, SuppressToolCorner;

    internal NeiSlotBadgeSpec(string primaryText, string compactText, bool isDurabilityCost, bool suppressToolCorner)
    {
        PrimaryText = primaryText;
        CompactText = compactText;
        IsDurabilityCost = isDurabilityCost;
        SuppressToolCorner = suppressToolCorner;
    }

    internal static NeiSlotBadgeSpec? Create(CraftRules rule, string nativeCaption, float minimumCondition)
    {
        if (rule != null)
        {
            if (rule.DeltaPercent is > 0f)
            {
                string gain = "+" + FormatPercent(rule.DeltaPercent.Value);
                if (rule.RequiredPercent is { } req && req > 0f)
                    return new NeiSlotBadgeSpec("≥" + FormatPercent(req), FormatPercent(req), false, true);
                return new NeiSlotBadgeSpec(gain, gain, false, true);
            }
            if (rule.CostPercent is > 0f)
            {
                string cost = "-" + FormatPercent(rule.CostPercent.Value);
                if (rule.RequiredPercent is { } req && req > rule.CostPercent.Value)
                {
                    string min = "≥" + FormatPercent(req);
                    return new NeiSlotBadgeSpec(min, FormatPercent(req), true, true);
                }
                return new NeiSlotBadgeSpec(cost, cost, true, true);
            }
            if (rule.RequiredPercent is > 0f)
            {
                string min = "≥" + FormatPercent(rule.RequiredPercent.Value);
                return new NeiSlotBadgeSpec(min, FormatPercent(rule.RequiredPercent.Value), false, true);
            }
            if (minimumCondition > 0f)
            {
                string min = "≥" + FormatPercent(minimumCondition * 100f);
                return new NeiSlotBadgeSpec(min, FormatPercent(minimumCondition * 100f), false, true);
            }
            return new NeiSlotBadgeSpec(null, null, false, true);
        }
        if (string.IsNullOrWhiteSpace(nativeCaption)) return null;
        string fallback = minimumCondition > 0f ? FormatPercent(minimumCondition * 100f) : nativeCaption;
        return new NeiSlotBadgeSpec(nativeCaption, fallback, false, false);
    }

    internal static string FormatPercent(float percent) =>
        percent.ToString("0.##", CultureInfo.InvariantCulture) + "%";
}

internal readonly struct NeiSlotRegions
{
    internal const float AlertInset = 7f;
    internal readonly Rect TopToggle, TopCondition, BottomCorner, AmountSlot;

    internal NeiSlotRegions(Rect slot, bool hasAmount, bool amountIsLiquid, bool hasCorner, bool hasToggle, bool hasWarning, bool hasAlert)
    {
        float innerX = slot.x + 1f;
        float innerY = slot.y + 1f;
        float innerW = Math.Max(0f, slot.width - 2f);
        float innerH = Math.Max(0f, slot.height - 2f);
        float left = innerX + (hasWarning ? 4f : 0f);
        float right = innerX + innerW - (hasAlert ? AlertInset : 0f);
        float topWidth = Math.Max(0f, right - left);
        // Keep the top condition pill compact so the item artwork stays clearly visible below.
        float topHeight = Math.Min(10f, Math.Max(0f, innerH * (hasAmount ? 0.40f : 0.42f)));
        float toggleWidth = hasToggle ? Math.Min(8f, topWidth * 0.28f) : 0f;
        float toggleGap = hasToggle && toggleWidth > 0f ? 1f : 0f;
        // Place condition label at top-left like NEI's default, and optional toggle at top-right.
        TopCondition = new Rect(left, innerY, Math.Max(0f, topWidth - toggleWidth - toggleGap), topHeight);
        TopToggle = new Rect(right - toggleWidth, innerY, toggleWidth, topHeight);

        float remainingY = innerY + topHeight + 1f;
        float remainingH = Math.Max(0f, innerY + innerH - remainingY);
        AmountSlot = new Rect(slot.x, remainingY, slot.width, Math.Max(0f, slot.yMax - remainingY));

        if (hasCorner && !amountIsLiquid && remainingH >= 6f)
        {
            float cornerHeight = Math.Min(10f, remainingH);
            float cornerWidth = Math.Min(22f, innerW * (hasAmount ? 0.54f : 0.72f));
            BottomCorner = new Rect(innerX, innerY + innerH - cornerHeight, Math.Max(0f, cornerWidth), cornerHeight);
        }
        else
        {
            BottomCorner = default;
        }
    }

    internal static Rect FitPill(Rect region, Vector2 textSize, bool alignRight, float padX = 2f, float padY = 1f)
    {
        if (region.width <= 1f || region.height <= 1f) return default;
        float w = Math.Min(region.width, Math.Max(4f, (float)Math.Ceiling(textSize.x) + padX * 2f));
        float h = Math.Min(region.height, Math.Max(4f, (float)Math.Ceiling(textSize.y) + padY * 2f));
        float x = alignRight ? region.xMax - w : region.x;
        float y = region.y;
        return new Rect(x, y, w, h);
    }
}
