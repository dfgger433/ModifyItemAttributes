using System;
using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;

namespace ModifyItemAttributes;

// Optional NotEnoughItems compatibility via reflection so the mod works cleanly without NEI.
internal static class NeiBridge
{
    internal const string Guid = "casualtiesunknown.notenoughitems";
    private static readonly ConditionalWeakTable<object, CraftRules> IngredientRules = new();
    private static Func<Recipe, bool> isDeleted;
    private static PropertyInfo sharedCatalog, recipeInputs;
    private static MethodInfo invalidateCatalog;

    internal static bool Installed { get; private set; }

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
        invalidateCatalog = null;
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
}
