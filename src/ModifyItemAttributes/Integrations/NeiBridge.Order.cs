using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace ModifyItemAttributes;

internal static partial class NeiBridge
{
    // Keep the signed setting with the NEI snapshot. A clamped result (e.g. 100%)
    // cannot tell us what was requested, and two recipes can make the same item.
    private static ConditionalWeakTable<object, RecipeDisplay> RecipeDisplays = new();
    private static PropertyInfo outputs, outputId, outputAmount, rowRecipe, steps, stepRecipe, amountId, plannedSupply, ingredient;
    private static MethodInfo resolvePattern;
    private static FieldInfo previewPlan, previewLanguage;
    private static PropertyInfo pluginInstance, pluginChinese;

    private static bool NeiChinese => pluginInstance?.GetValue(null) is { } plugin && pluginChinese?.GetValue(plugin) is bool chinese
        ? chinese : MiaText.IsChinese;

    private static void AttachOutput(Recipe native, object recipe)
    {
        // FromNative has one output. Use NEI's typed ID and normalized yield
        // (in mL for liquids), never the inventory count or order target.
        if (outputs?.GetValue(recipe) is not IList { Count: 1 } list || list[0] == null ||
            outputId?.GetValue(list[0]) is not string id || outputAmount?.GetValue(list[0]) is not int amount) return;
        RecipeDisplays.Add(recipe, new RecipeDisplay(native, id, amount));
    }

    internal sealed class RecipeDisplay
    {
        internal readonly string Id, Badge;
        private readonly string name, perCraft, before, after;
        private string englishDetails, chineseDetails;

        internal RecipeDisplay(Recipe native, string id, int amount)
        {
            Id = id;
            name = CraftRules.Name(native);
            perCraft = native.result.isLiquid ? amount + " mL" : "×" + amount;
            if (!native.result.isLiquid && CraftRules.ResultRule(native) is { } rule)
            {
                Badge = SignedPercent(rule.DeltaPercent);
                before = rule.BaseCondition.ToString("0.###%", CultureInfo.InvariantCulture);
                after = native.result.resultCondition.ToString("0.###%", CultureInfo.InvariantCulture);
            }
        }

        internal string Details(bool chinese) => chinese
            ? chineseDetails ??= FormatDetails(true) : englishDetails ??= FormatDetails(false);

        internal string FormatDetails(bool chinese, bool includeName = true)
        {
            string text = MiaText.Get("nei.yield", chinese, perCraft);
            if (includeName && name != null) text = name + "\n" + text;
            if (Badge != null) text += "\n" + MiaText.Get("nei.output_delta", chinese, Badge, before, after);
            return text;
        }
    }

    internal static RecipeDisplay DisplayFor(object recipe) =>
        recipe != null && RecipeDisplays.TryGetValue(recipe, out var display) ? display : null;

    private static string SignedPercent(float delta) => delta.ToString("+0.###;-0.###;±0", CultureInfo.InvariantCulture) + "%";

    // NEI builds both the pattern tooltip and the plan's grouped input limits
    // from Caption, skipping nulls (including a gain with no minimum).
    private static void AddInputChange(object __0, ref string __result)
    {
        if (__0 == null || !IngredientRules.TryGetValue(__0, out var rule) || rule.DeltaPercent is not float delta) return;
        string change = SignedPercent(delta);
        __result = string.IsNullOrEmpty(__result) ? change : __result + " / " + change;
    }

    // IMGUI passes only the product ID to ItemSlot. Scope the recipe to its
    // enclosing draw call; finalizers also restore state on Unity's ExitGUI.
    [ThreadStatic] private static RecipeDisplay slotDisplay;
    [ThreadStatic] private static RecipeDisplay storageDisplay;
    [ThreadStatic] private static Dictionary<string, RecipeDisplay> planOutputs;

    private static void BeginDiagram(object __2, out RecipeDisplay __state) => BeginSlots(__2, out __state);
    private static void BeginStrip(object __1, out RecipeDisplay __state) => BeginSlots(__1, out __state);
    private static void BeginSlots(object recipe, out RecipeDisplay previous)
    {
        previous = slotDisplay;
        slotDisplay = DisplayFor(recipe);
    }

    private static void BeginOrder(object ____orderPatterns, string ____orderProduct, object ____catalog, out RecipeDisplay __state)
    {
        var recipe = ____orderPatterns == null || ____orderProduct == null ? null :
            resolvePattern?.Invoke(____orderPatterns, new[] { ____orderProduct, ____catalog });
        BeginSlots(recipe, out __state);
    }

    private static void EndSlots(RecipeDisplay __state) => slotDisplay = __state;

    private static void OutputSlot(string id, bool diagram, bool iconOnly, object requirementIngredient,
        ref string details, out string __state)
    {
        __state = null;
        if (slotDisplay == null || !diagram || iconOnly || requirementIngredient != null ||
            !string.Equals(slotDisplay.Id, id, StringComparison.OrdinalIgnoreCase)) return;
        __state = slotDisplay.Badge;
        details = Append(details, slotDisplay.Details(NeiChinese));
    }

    private static void PaintOutput(Rect __0, string __state)
    {
        if (string.IsNullOrEmpty(__state) || Event.current?.type != EventType.Repaint) return;
        var regions = new NeiSlotRegions(__0, true, false, false, false, false, false);
        DrawTextBadge(regions.TopCondition, __state, __state, CurrentOverlayInk, alignRight: false);
    }

    private static void BeginStorage(object __2, out RecipeDisplay __state)
    {
        __state = storageDisplay;
        storageDisplay = DisplayFor(rowRecipe.GetValue(__2));
    }

    private static void PaintStorage(Rect __0) => PaintOutput(__0, storageDisplay?.Badge);
    private static void EndStorage(RecipeDisplay __state) => storageDisplay = __state;

    // Library uses ItemHover; management uses Tip. Both already contain the
    // recipe name, stock, requirements and shortcuts -- keep them all intact.
    private static void StorageHover(ref string __3) => StorageTip(ref __3);
    private static void StorageTip(ref string __1)
    {
        if (storageDisplay != null) __1 = Append(__1, storageDisplay.FormatDetails(NeiChinese, includeName: false));
    }

    private static string Append(string text, string extra) => string.IsNullOrEmpty(text) ? extra : text + "\n" + extra;

    // Plan cards are cached by NEI. Index only actual producers in this order,
    // not all recipes for a product, and never change the planner's quantities.
    private static void BeginPreview(object __0, object __1, object __2, out Dictionary<string, RecipeDisplay> __state)
    {
        __state = planOutputs;
        planOutputs = null;
        if (__2 != null || ReferenceEquals(previewPlan.GetValue(__0), __1) &&
            previewLanguage.GetValue(__0) is bool chinese && chinese == NeiChinese) return; // bookmark or cached preview
        foreach (var step in (IEnumerable)steps.GetValue(__1))
        {
            var display = DisplayFor(stepRecipe.GetValue(step));
            if (display?.Id == null) continue;
            planOutputs ??= new Dictionary<string, RecipeDisplay>(StringComparer.OrdinalIgnoreCase);
            planOutputs[display.Id] = display;
        }
    }

    private static void EndPreview(Dictionary<string, RecipeDisplay> __state) => planOutputs = __state;

    private static void PlanCard(object __0, ref string __2, string[] __3, ref string __6)
    {
        // Only request/material cards show a quantity breakdown. Stock-only
        // ingredients and the operation icons must not inherit an output badge.
        if (planOutputs == null || __3.Length == 0 || !planOutputs.TryGetValue((string)amountId.GetValue(__0), out var display)) return;
        if (ingredient.GetValue(__0) != null && (double)plannedSupply.GetValue(__0) <= 0) return;
        __2 = Append(__2, display.Details(NeiChinese));
        __6 ??= display.Badge;
    }

    private static void InstallOrderDisplay(Harmony harmony, Type window, Action<string> warn)
    {
        Type Nei(string type) => window.Assembly.GetType("NotEnoughItems." + type);
        HarmonyMethod Hook(string name) => name == null ? null : new HarmonyMethod(typeof(NeiBridge), name);
        void Patch(MethodBase target, string prefix, string postfix = null, string finalizer = null)
        {
            if (target == null) return;
            try { harmony.Patch(target, Hook(prefix), Hook(postfix), finalizer: Hook(finalizer)); }
            catch (Exception ex) { warn($"NEI 显示适配 {target.Name} 未启用：{ex.Message}"); }
        }

        pluginInstance = AccessTools.Property(Nei("Plugin"), "Instance");
        pluginChinese = AccessTools.Property(Nei("Plugin"), "Chinese");
        outputs = AccessTools.Property(Nei("Recipe"), "Outputs");
        outputId = AccessTools.Property(Nei("RecipeOutput"), "BrowseId");
        outputAmount = AccessTools.Property(Nei("RecipeOutput"), "Amount");
        if (inputCaption?.ReturnType == typeof(string) && inputCaption.GetParameters().Length == 1)
            Patch(inputCaption, null, nameof(AddInputChange));
        if (outputs == null || outputId == null || outputAmount == null) return;

        Patch(AccessTools.Method(window, "ItemSlot"), nameof(OutputSlot), nameof(PaintOutput));
        Patch(AccessTools.Method(window, "DrawRecipeDiagram"), nameof(BeginDiagram), finalizer: nameof(EndSlots));
        Patch(AccessTools.Method(window, "DrawPatternStrip"), nameof(BeginStrip), finalizer: nameof(EndSlots));
        rowRecipe = AccessTools.Property(Nei("OrderPatternRow"), "Recipe");
        if (rowRecipe != null)
        {
            Patch(AccessTools.Method(window, "ItemHover"), nameof(StorageHover));
            Patch(AccessTools.Method(window, "Tip"), nameof(StorageTip));
            Patch(AccessTools.Method(window, "DrawStorageCell"), nameof(BeginStorage), nameof(PaintStorage), nameof(EndStorage));
        }
        resolvePattern = AccessTools.Method(Nei("RecipePatternLibrary"), "Resolve", new[] { typeof(string), Nei("Catalog") });
        if (resolvePattern != null)
        {
            Patch(AccessTools.Method(window, "DrawOrderAmount"), nameof(BeginOrder), finalizer: nameof(EndSlots));
            Patch(AccessTools.Method(window, "DrawOrderPlanPage"), nameof(BeginOrder), finalizer: nameof(EndSlots));
        }

        var amount = Nei("BookmarkChainBalanceAmount");
        previewPlan = AccessTools.Field(Nei("NeiWindow+PlanPreviewState"), "Plan");
        previewLanguage = AccessTools.Field(Nei("NeiWindow+PlanPreviewState"), "Chinese");
        steps = AccessTools.Property(Nei("BookmarkChainBalanceResult"), "Steps");
        stepRecipe = AccessTools.Property(Nei("BookmarkChainBalanceStep"), "Recipe");
        amountId = AccessTools.Property(amount, "ItemId");
        ingredient = AccessTools.Property(amount, "Ingredient");
        plannedSupply = AccessTools.Property(amount, "PlannedSupply");
        if (previewPlan != null && previewLanguage != null && steps != null && stepRecipe != null && amountId != null &&
            ingredient != null && plannedSupply?.PropertyType == typeof(double))
        {
            var card = AccessTools.Constructor(Nei("NeiWindow+PlanCard"), new[] { amount, typeof(string), typeof(string),
                typeof(string[]), Nei("BookmarkSlotAlert"), typeof(string), typeof(string) });
            Patch(card, nameof(PlanCard));
            Patch(AccessTools.Method(window, "PreparePlanPreview"), nameof(BeginPreview), finalizer: nameof(EndPreview));
        }
    }

    private static void ResetOrderDisplay()
    {
        RecipeDisplays = new();
        slotDisplay = storageDisplay = null;
        planOutputs = null;
        outputs = outputId = outputAmount = rowRecipe = steps = stepRecipe = amountId = ingredient = plannedSupply = null;
        resolvePattern = null;
        pluginInstance = pluginChinese = null;
        previewPlan = previewLanguage = null;
    }
}
