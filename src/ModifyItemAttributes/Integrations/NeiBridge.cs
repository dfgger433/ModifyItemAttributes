using System;
using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace ModifyItemAttributes;

// Optional NotEnoughItems compatibility via reflection so the mod works cleanly without NEI.
internal static class NeiBridge
{
    internal const string Guid = "casualtiesunknown.notenoughitems";
    private static readonly ConditionalWeakTable<object, CraftRules> IngredientRules = new();
    // Match NEI's default OverlayInk (0xF4F2FB) and Shadow (0x191827).
    private static readonly Color32 OverlayInk = new(0xF4, 0xF2, 0xFB, 255);
    private static readonly Color32 ShadowInk = new(0x19, 0x18, 0x27, 255);
    private static Func<Recipe, bool> isDeleted;
    private static PropertyInfo sharedCatalog, recipeInputs, ingredientMinCondition, quantityLiquid;
    private static MethodInfo invalidateCatalog, inputCaption, slotAmountMethod;
    private static Font badgeFont;
    private static GUIStyle[] badgeStyles;
    private static readonly GUIContent MeasureContent = new();

    internal static bool Installed { get; private set; }
    internal static bool HandlesIngredient(object ingredient) => ingredient != null && IngredientRules.TryGetValue(ingredient, out _);

    internal static void Install(Harmony harmony, Func<Recipe, bool> deletedCheck, Action<string> warn)
    {
        Reset();
        var catalogType = AccessTools.TypeByName("NotEnoughItems.Catalog");
        if (catalogType == null) return;
        try
        {
            isDeleted = deletedCheck;
            sharedCatalog = AccessTools.Property(catalogType, "Shared");
            invalidateCatalog = AccessTools.Method(catalogType, "Invalidate", Type.EmptyTypes);
            if (sharedCatalog == null || invalidateCatalog == null)
            {
                warn("已检测到 NotEnoughItems，但无法定位 Catalog.Shared.Invalidate，请核对 NEI 版本。");
                Reset();
                return;
            }

            var recipeType = AccessTools.TypeByName("NotEnoughItems.Recipe");
            var fromNative = recipeType == null ? null : AccessTools.Method(recipeType, "FromNative");
            if (fromNative == null || !fromNative.IsStatic || fromNative.GetParameters().Length < 1 ||
                fromNative.GetParameters()[0].ParameterType != typeof(Recipe))
            {
                warn("已检测到 NotEnoughItems，但无法定位 Recipe.FromNative，已删除配方过滤未启用。");
            }
            else
            {
                recipeInputs = AccessTools.Property(recipeType, "Inputs");
                harmony.Patch(fromNative,
                    prefix: new HarmonyMethod(typeof(NeiBridge), nameof(SkipDeletedNative)) { priority = Priority.First },
                    postfix: new HarmonyMethod(typeof(NeiBridge), nameof(AttachIngredientRules)));
            }

            var ingredientType = AccessTools.TypeByName("NotEnoughItems.RecipeIngredient");
            var conditionCost = ingredientType == null ? null : AccessTools.Method(ingredientType, "ConditionCost");
            if (conditionCost != null && conditionCost.ReturnType == typeof(double))
                harmony.Patch(conditionCost, prefix: new HarmonyMethod(typeof(NeiBridge), nameof(OverrideConditionCost)));
            ingredientMinCondition = ingredientType == null ? null : AccessTools.Property(ingredientType, "MinimumCondition");

            var conditionsType = AccessTools.TypeByName("NotEnoughItems.InputConditions");
            inputCaption = conditionsType == null ? null : AccessTools.Method(conditionsType, "Caption");
            var quantityType = AccessTools.TypeByName("NotEnoughItems.SlotQuantity");
            quantityLiquid = quantityType == null ? null : AccessTools.Property(quantityType, "Liquid");

            var skinType = AccessTools.TypeByName("NotEnoughItems.NeiSkin");
            slotAmountMethod = skinType == null ? null : AccessTools.Method(skinType, "SlotAmount");
            var slotLabels = skinType == null ? null : AccessTools.Method(skinType, "SlotLabels");
            if (slotLabels != null && slotLabels.GetParameters().Length == 7 && inputCaption != null)
                harmony.Patch(slotLabels, prefix: new HarmonyMethod(typeof(NeiBridge), nameof(DrawReadableSlotLabels)) { priority = Priority.First });

            var windowType = AccessTools.TypeByName("NotEnoughItems.NeiWindow");
            var conditionDetails = windowType == null ? null : AccessTools.Method(windowType, "ConditionDetails");
            if (conditionDetails != null && conditionDetails.GetParameters().Length == 2 && conditionDetails.ReturnType == typeof(string))
                harmony.Patch(conditionDetails, postfix: new HarmonyMethod(typeof(NeiBridge), nameof(FormatConditionDetails)));

            Installed = true;
        }
        catch (Exception ex)
        {
            warn("NotEnoughItems 兼容初始化失败：" + ex.Message);
            Reset();
        }
    }

    internal static void Invalidate()
    {
        if (!Installed) return;
        try
        {
            var catalog = sharedCatalog?.GetValue(null);
            if (catalog != null) invalidateCatalog?.Invoke(catalog, null);
        }
        catch
        {
            // Keep saving, hot reload, and multiplayer sync resilient if NEI is unavailable.
        }
    }

    internal static void Reset()
    {
        Installed = false;
        isDeleted = null;
        sharedCatalog = null;
        recipeInputs = null;
        ingredientMinCondition = null;
        quantityLiquid = null;
        invalidateCatalog = null;
        inputCaption = null;
        slotAmountMethod = null;
        badgeStyles = null;
        if (badgeFont) UnityEngine.Object.Destroy(badgeFont);
        badgeFont = null;
    }

    private static bool SkipDeletedNative(Recipe __0, ref object __result)
    {
        if (__0 == null || isDeleted?.Invoke(__0) != true) return true;
        __result = null;
        return false;
    }

    private static void AttachIngredientRules(Recipe __0, object __result)
    {
        if (__0?.items == null || __result == null || recipeInputs == null) return;
        if (recipeInputs.GetValue(__result) is not IEnumerable inputs) return;
        var it = inputs.GetEnumerator();
        try
        {
            foreach (var nativeItem in __0.items)
            {
                if (nativeItem == null) continue;
                if (!it.MoveNext()) break;
                var rule = CraftRules.For(nativeItem);
                if (rule != null && it.Current != null)
                {
                    IngredientRules.Remove(it.Current);
                    IngredientRules.Add(it.Current, rule);
                }
            }
        }
        finally { (it as IDisposable)?.Dispose(); }
    }

    private static bool OverrideConditionCost(object __instance, ref double __result)
    {
        if (__instance == null || !IngredientRules.TryGetValue(__instance, out var rule)) return true;
        __result = rule.CostPercent.HasValue ? (double)(decimal)rule.CostPercent.Value / 100.0 : 0.0;
        return false;
    }

    internal static string DescribeDurabilityTooltip(string existingDetails, CraftRules rule, bool chinese)
    {
        if (rule == null) return existingDetails;
        string result = existingDetails ?? string.Empty;
        if (rule.DeltaPercent is > 0f)
        {
            string replacement = MiaText.Get("nei.by_durability", chinese);
            if (result.StartsWith("工具／不消耗", StringComparison.Ordinal))
                result = replacement + result.Substring("工具／不消耗".Length);
            else if (result.StartsWith("Tool / not consumed", StringComparison.Ordinal))
                result = replacement + result.Substring("Tool / not consumed".Length);
            string gainLine = MiaText.Get("nei.durability_gain", chinese, rule.DeltaPercent.Value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));
            result = string.IsNullOrEmpty(result) ? gainLine : result + "\n" + gainLine;
        }
        else if (rule.CostPercent is > 0f)
        {
            string replacement = MiaText.Get("nei.by_durability", chinese);
            if (result.StartsWith("工具／不消耗", StringComparison.Ordinal))
                result = replacement + result.Substring("工具／不消耗".Length);
            else if (result.StartsWith("Tool / not consumed", StringComparison.Ordinal))
                result = replacement + result.Substring("Tool / not consumed".Length);
            string costLine = MiaText.Get("nei.durability_cost", chinese, rule.CostPercent.Value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));
            result = string.IsNullOrEmpty(result) ? costLine : result + "\n" + costLine;
        }
        else if (rule.CostPercent == 0f)
        {
            string checkLine = MiaText.Get("nei.durability_check_only", chinese);
            result = string.IsNullOrEmpty(result) ? checkLine : result + "\n" + checkLine;
        }
        return result;
    }

    private static void FormatConditionDetails(object __1, ref string __result)
    {
        if (__1 == null || !IngredientRules.TryGetValue(__1, out var rule)) return;
        __result = DescribeDurabilityTooltip(__result, rule, MiaText.IsChinese);
    }

    private static bool DrawReadableSlotLabels(Rect __0, object __1, object __2, object __3, string __4, string __5, bool __6)
    {
        if (__1 == null || Event.current == null || Event.current.type != EventType.Repaint || __0.width <= 0f || __0.height <= 0f)
            return true;
        // Only customize ingredients managed by this mod; leave native and other mods' NEI slots untouched.
        if (!IngredientRules.TryGetValue(__1, out var rule)) return true;
        string nativeCaption = null;
        try { nativeCaption = inputCaption?.Invoke(null, new[] { __1 }) as string; } catch { }
        float minCondition = 0f;
        try { if (ingredientMinCondition?.GetValue(__1) is float f) minCondition = f; } catch { }
        var spec = NeiSlotBadgeSpec.Create(rule, nativeCaption, minCondition);
        if (!spec.HasValue) return true;

        bool hasAmount = __2 != null;
        bool amountIsLiquid = false;
        if (hasAmount && quantityLiquid != null)
        {
            try { amountIsLiquid = quantityLiquid.GetValue(__2) is bool b && b; } catch { }
        }
        bool hasAlert = __3 != null && Convert.ToInt32(__3) != 0;
        string corner = spec.Value.SuppressToolCorner ? null : __4;
        bool hasCorner = !string.IsNullOrEmpty(corner);
        bool hasToggle = !string.IsNullOrEmpty(__5);

        var regions = new NeiSlotRegions(__0, hasAmount, amountIsLiquid, hasCorner, hasToggle, __6, hasAlert);
        if (hasToggle)
            DrawTextBadge(regions.TopToggle, __5, __5, OverlayInk, alignRight: true);
        DrawTextBadge(regions.TopCondition, spec.Value.PrimaryText, spec.Value.CompactText,
            OverlayInk, alignRight: false);
        if (hasCorner && regions.BottomCorner.width > 1f)
            DrawTextBadge(regions.BottomCorner, corner, corner, OverlayInk, alignRight: false);
        if (hasAmount && slotAmountMethod != null)
        {
            try { slotAmountMethod.Invoke(null, new[] { (object)regions.AmountSlot, __2 }); } catch { }
        }
        return false;
    }

    private static void EnsureBadgeStyles()
    {
        if (badgeStyles != null && badgeFont) return;
        badgeFont = Font.CreateDynamicFontFromOSFont(new[] { "Microsoft YaHei UI", "Microsoft YaHei", "SimHei", "Arial" }, 12);
        badgeStyles = new GUIStyle[10];
        for (int size = 4; size <= 8; size++)
        {
            badgeStyles[size] = new GUIStyle
            {
                font = badgeFont,
                fontSize = size,
                alignment = TextAnchor.MiddleCenter,
                wordWrap = false,
                richText = false,
                clipping = TextClipping.Clip,
                padding = new RectOffset(0, 0, 0, 0),
                margin = new RectOffset(0, 0, 0, 0)
            };
        }
    }

    private static void DrawTextBadge(Rect region, string primary, string compact, Color ink, bool alignRight)
    {
        if (region.width <= 2f || region.height <= 2f || string.IsNullOrEmpty(primary)) return;
        EnsureBadgeStyles();
        if (TryFitText(region, primary, out int size, out Vector2 measured))
        {
            PaintText(region, primary, size, measured, ink, alignRight);
            return;
        }
        if (!string.IsNullOrEmpty(compact) && compact != primary && TryFitText(region, compact, out size, out measured))
            PaintText(region, compact, size, measured, ink, alignRight);
    }

    private static bool TryFitText(Rect region, string text, out int chosenSize, out Vector2 chosenMeasure)
    {
        MeasureContent.text = text;
        float maxTextW = Math.Max(0f, region.width - 3f);
        float maxTextH = Math.Max(0f, region.height);
        for (int size = 7; size >= 4; size--)
        {
            var style = badgeStyles[size];
            var measured = style.CalcSize(MeasureContent);
            if (measured.x <= maxTextW && measured.y <= maxTextH)
            {
                chosenSize = size;
                chosenMeasure = measured;
                return true;
            }
        }
        chosenSize = 0;
        chosenMeasure = default;
        return false;
    }

    private static void PaintText(Rect region, string text, int size, Vector2 measured, Color ink, bool alignRight)
    {
        var bounds = NeiSlotRegions.FitPill(region, measured, alignRight, padX: 0f, padY: 0f);
        if (bounds.width <= 1f || bounds.height <= 1f) return;
        var style = badgeStyles[size];
        MeasureContent.text = text;
        var shadowRect = new Rect(bounds.x + 1f, bounds.y + 1f, bounds.width, bounds.height);
        style.normal.textColor = ShadowInk;
        style.Draw(shadowRect, MeasureContent, false, false, false, false);
        style.normal.textColor = ink;
        style.Draw(bounds, MeasureContent, false, false, false, false);
    }
}
