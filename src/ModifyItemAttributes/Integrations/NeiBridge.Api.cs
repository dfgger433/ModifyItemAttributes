using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;

namespace ModifyItemAttributes;

internal static partial class NeiBridge
{
    private const string SourceId = "local.modifyitemattributes";

    internal static bool UsingOfficialApi { get; private set; }

    private static Func<IEnumerable<Recipe>> getRecipes;
    private static MethodInfo apiSetRecipeOverlay;
    private static MethodInfo apiClearSource;
    private static MethodInfo apiRefresh;
    private static ConstructorInfo slotOverlayCtor;
    private static Type inputOverlayDictType;
    private static readonly List<WeakReference<Recipe>> OverlaidRecipes = new();
    private static bool hasSyncedLanguage;
    private static bool lastSyncedChinese;

    private sealed class RecipeReference : IEqualityComparer<Recipe>
    {
        internal static readonly RecipeReference Instance = new();
        public bool Equals(Recipe x, Recipe y) => ReferenceEquals(x, y);
        public int GetHashCode(Recipe obj) => RuntimeHelpers.GetHashCode(obj);
    }

    private static bool TryBindOfficialApi(Harmony harmony, Func<Recipe, bool> deletedCheck, Action<string> warn) =>
        TryBindOfficialApi(
            AccessTools.TypeByName("NotEnoughItems.RecipeApi"),
            AccessTools.TypeByName("NotEnoughItems.RecipeSlotOverlay"),
            harmony, deletedCheck, warn);

    internal static bool TryBindOfficialApi(Type api, Type overlayType, Harmony harmony,
        Func<Recipe, bool> deletedCheck, Action<string> warn)
    {
        // Older NEI (< 0.14.0) lacks RecipeSlotOverlay / SetRecipeOverlay; silently fall back to legacy compat.
        if (api == null || overlayType == null) return false;

        var oCtor = overlayType.GetConstructor(new[]
        {
            typeof(float?), typeof(float?), typeof(float?), typeof(string), typeof(string)
        });
        var dictInterface = typeof(IReadOnlyDictionary<,>).MakeGenericType(typeof(int), overlayType);
        var setOverlay = AccessTools.Method(api, "SetRecipeOverlay", new[]
        {
            typeof(string), typeof(Recipe), overlayType, dictInterface
        });
        var clear = AccessTools.Method(api, "ClearSource", new[] { typeof(string) });
        var refresh = AccessTools.Method(api, "Refresh", Type.EmptyTypes);

        if (oCtor == null || setOverlay == null || clear == null || refresh == null)
        {
            warn?.Invoke("已检测到 NotEnoughItems.RecipeSlotOverlay，但接口签名不完整，已回退到旧版兼容。");
            return false;
        }

        var neiAsm = api.Assembly;
        var pluginType = neiAsm.GetType("NotEnoughItems.Plugin");
        pluginInstance = pluginType == null ? null : AccessTools.Property(pluginType, "Instance");
        pluginChinese = pluginType == null ? null : AccessTools.Property(pluginType, "Chinese");

        isDeleted = deletedCheck;
        if (harmony != null)
        {
            var recipeType = neiAsm.GetType("NotEnoughItems.Recipe");
            var fromNative = recipeType == null ? null : AccessTools.Method(recipeType, "FromNative");
            if (fromNative != null && fromNative.IsStatic && fromNative.GetParameters().Length >= 1 &&
                fromNative.GetParameters()[0].ParameterType == typeof(Recipe))
            {
                var patchInfo = Harmony.GetPatchInfo(fromNative);
                if (patchInfo == null || !patchInfo.Owners.Contains(harmony.Id))
                {
                    harmony.Patch(fromNative,
                        prefix: new HarmonyMethod(typeof(NeiBridge), nameof(SkipDeletedNative)) { priority = Priority.First });
                }
            }
            else
            {
                warn?.Invoke("已检测到 NotEnoughItems.RecipeApi，但无法定位 Recipe.FromNative，已删除配方过滤未启用。");
            }
        }

        slotOverlayCtor = oCtor;
        inputOverlayDictType = typeof(Dictionary<,>).MakeGenericType(typeof(int), overlayType);
        apiSetRecipeOverlay = setOverlay;
        apiClearSource = clear;
        apiRefresh = refresh;
        OverlaidRecipes.Clear();
        hasSyncedLanguage = false;
        UsingOfficialApi = true;
        return true;
    }

    internal static void SyncRecipes(IEnumerable<Recipe> recipes)
    {
        if (!UsingOfficialApi) return;
        try
        {
            bool chinese = NeiChinese;
            lastSyncedChinese = chinese;
            hasSyncedLanguage = true;

            var active = new HashSet<Recipe>(RecipeReference.Instance);
            if (recipes != null && apiSetRecipeOverlay != null && slotOverlayCtor != null)
            {
                foreach (var native in recipes)
                {
                    if (native?.result == null || active.Contains(native)) continue;
                    if (isDeleted?.Invoke(native) == true) continue;

                    var outputOverlay = BuildOutputOverlay(native, chinese);
                    var inputOverlays = BuildInputOverlays(native, chinese);
                    if (outputOverlay == null && inputOverlays == null) continue;

                    apiSetRecipeOverlay.Invoke(null, new object[] { SourceId, native, outputOverlay, inputOverlays });
                    active.Add(native);
                }
            }

            if (apiSetRecipeOverlay != null)
            {
                foreach (var weak in OverlaidRecipes)
                {
                    if (weak.TryGetTarget(out var previous) && !active.Contains(previous))
                        apiSetRecipeOverlay.Invoke(null, new object[] { SourceId, previous, null, null });
                }
            }

            OverlaidRecipes.Clear();
            foreach (var recipe in active)
                OverlaidRecipes.Add(new WeakReference<Recipe>(recipe));

            apiRefresh?.Invoke(null, null);
        }
        catch
        {
            // Keep saving, hot reload, and multiplayer sync resilient if NEI is unavailable.
        }
    }

    internal static void RefreshIfLanguageChanged()
    {
        if (!Installed || !UsingOfficialApi || !hasSyncedLanguage) return;
        if (NeiChinese == lastSyncedChinese) return;
        Invalidate();
    }

    private static object BuildOutputOverlay(Recipe native, bool chinese)
    {
        if (native?.result == null) return null;
        string customName = CraftRules.Name(native);
        var resultRule = native.result.isLiquid ? null : CraftRules.ResultRule(native);
        bool editedOutput = CraftRules.IsEditedOutput(native.result);
        if (customName == null && resultRule == null && !editedOutput) return null;

        int outAmount = native.result.isLiquid && native.result.amount > 0
            ? (int)Math.Max(0d, Math.Min(int.MaxValue, Math.Round((double)native.result.resultCondition)))
            : native.result.amount;
        string perCraft = native.result.isLiquid ? outAmount + " mL" : "×" + outAmount;

        var lines = new List<string>(2);
        if (customName != null) lines.Add(customName);
        lines.Add(MiaText.Get("nei.yield", chinese, perCraft));
        string tooltipExtra = string.Join("\n", lines);

        float? deltaPercent = null;
        float? baseCondition = null;
        string badge = null;
        if (resultRule != null && !float.IsNaN(resultRule.DeltaPercent) && !float.IsInfinity(resultRule.DeltaPercent))
        {
            deltaPercent = resultRule.DeltaPercent;
            baseCondition = Clamp01(resultRule.BaseCondition);
            if (resultRule.DeltaPercent == 0f)
                badge = "±0%";
        }

        return CreateOverlay(deltaPercent, baseCondition, null, badge, tooltipExtra);
    }

    private static IDictionary BuildInputOverlays(Recipe native, bool chinese)
    {
        if (native?.items == null || inputOverlayDictType == null) return null;
        IDictionary map = null;
        int slotIndex = 0;
        foreach (var item in native.items)
        {
            if (item == null) continue;
            var overlay = BuildInputOverlay(item, chinese);
            if (overlay != null)
            {
                map ??= (IDictionary)Activator.CreateInstance(inputOverlayDictType);
                map[slotIndex] = overlay;
            }
            slotIndex++;
        }
        return map;
    }

    private static object BuildInputOverlay(RecipeItem item, bool chinese)
    {
        if (item == null || item.isLiquid) return null;
        var rule = CraftRules.For(item);
        if (rule == null) return null;

        if (rule.DeltaPercent is float delta && !float.IsNaN(delta) && !float.IsInfinity(delta))
        {
            if (delta < 0f)
            {
                string tooltip = MiaText.Get("nei.durability_cost", chinese,
                    Math.Abs(delta).ToString("0.###", CultureInfo.InvariantCulture));
                return CreateOverlay(delta, null, Clamp01(rule.Cost), null, tooltip);
            }
            if (delta > 0f)
            {
                string tooltip = MiaText.Get("nei.durability_gain", chinese,
                    delta.ToString("0.###", CultureInfo.InvariantCulture));
                return CreateOverlay(delta, null, 0f, null, tooltip);
            }
            // Explicit 0%: check-only, no wear; empty badge suppresses redundant "0%" on the slot.
            return CreateOverlay(0f, null, 0f, string.Empty, MiaText.Get("nei.durability_check_only", chinese));
        }

        // Only RequiredPercent is set (DeltaPercent is null).
        // When destroyItem is false, CraftRules.UseOriginal checks minimum without wearing the item.
        if (!item.destroyItem)
            return CreateOverlay(0f, null, 0f, string.Empty, MiaText.Get("nei.durability_check_only", chinese));

        // Whole-item consumed with MinimumCondition is represented natively by NEI.
        return null;
    }

    private static float Clamp01(float value) =>
        float.IsNaN(value) || value < 0f ? 0f : value > 1f ? 1f : value;

    private static object CreateOverlay(float? conditionDeltaPercent, float? baseCondition,
        float? conditionCost, string badge, string tooltipExtra) =>
        slotOverlayCtor.Invoke(new object[]
        {
            conditionDeltaPercent, baseCondition, conditionCost, badge, tooltipExtra
        });

    private static void ClearOfficialApi()
    {
        if (UsingOfficialApi && apiClearSource != null)
        {
            try { apiClearSource.Invoke(null, new object[] { SourceId }); } catch { }
        }
        UsingOfficialApi = false;
        getRecipes = null;
        apiSetRecipeOverlay = null;
        apiClearSource = null;
        apiRefresh = null;
        slotOverlayCtor = null;
        inputOverlayDictType = null;
        OverlaidRecipes.Clear();
        hasSyncedLanguage = false;
        lastSyncedChinese = false;
    }
}
