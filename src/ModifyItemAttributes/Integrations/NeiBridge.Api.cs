using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using HarmonyLib;

namespace ModifyItemAttributes;

internal static partial class NeiBridge
{
    private const string SourceId = "local.modifyitemattributes";

    internal static bool UsingOfficialApi { get; private set; }

    private static Func<IEnumerable<Recipe>> getRecipes;
    private static MethodInfo apiReplaceSource;
    private static MethodInfo apiClearSource;
    private static MethodInfo apiRefresh;
    private static ConstructorInfo categoryCtor;
    private static ConstructorInfo recipeCtor;
    private static ConstructorInfo ingredientCtor;
    private static ConstructorInfo outputCtor;
    private static Type categoryType;
    private static Type recipeApiType;

    private static bool TryBindOfficialApi(Action<string> warn)
    {
        var api = AccessTools.TypeByName("NotEnoughItems.RecipeApi");
        if (api == null) return false;

        var catType = AccessTools.TypeByName("NotEnoughItems.RecipeCategory");
        var recType = AccessTools.TypeByName("NotEnoughItems.Recipe");
        var ingType = AccessTools.TypeByName("NotEnoughItems.RecipeIngredient");
        var outType = AccessTools.TypeByName("NotEnoughItems.RecipeOutput");
        if (catType == null || recType == null || ingType == null || outType == null)
        {
            warn("已检测到 NotEnoughItems.RecipeApi，但缺少必需的公开配方类型，已回退到旧版兼容。");
            return false;
        }

        var catEnumType = typeof(IEnumerable<>).MakeGenericType(catType);
        var recEnumType = typeof(IEnumerable<>).MakeGenericType(recType);
        var ingEnumType = typeof(IEnumerable<>).MakeGenericType(ingType);
        var outEnumType = typeof(IEnumerable<>).MakeGenericType(outType);

        var replace = AccessTools.Method(api, "ReplaceSource", new[] { typeof(string), catEnumType, recEnumType });
        var clear = AccessTools.Method(api, "ClearSource", new[] { typeof(string) });
        var refresh = AccessTools.Method(api, "Refresh", Type.EmptyTypes);

        var cCtor = catType.GetConstructor(new[]
        {
            typeof(string), typeof(string), typeof(string), typeof(string), typeof(UnityEngine.Sprite), typeof(string)
        });
        var rCtor = recType.GetConstructor(new[]
        {
            typeof(string), typeof(string), ingEnumType, outEnumType,
            typeof(string), typeof(string), typeof(string), typeof(string)
        });
        var iCtor = ingType.GetConstructor(new[]
        {
            typeof(string), typeof(float), typeof(bool), typeof(bool), typeof(bool),
            typeof(string), typeof(float), typeof(string), typeof(string), typeof(string)
        });
        var oCtor = outType.GetConstructor(new[]
        {
            typeof(string), typeof(int), typeof(bool), typeof(float), typeof(string)
        });

        if (replace == null || clear == null || refresh == null ||
            cCtor == null || rCtor == null || iCtor == null || oCtor == null)
        {
            warn("已检测到 NotEnoughItems.RecipeApi，但接口签名不完整，已回退到旧版兼容。");
            return false;
        }

        categoryType = catType;
        recipeApiType = recType;
        apiReplaceSource = replace;
        apiClearSource = clear;
        apiRefresh = refresh;
        categoryCtor = cCtor;
        recipeCtor = rCtor;
        ingredientCtor = iCtor;
        outputCtor = oCtor;
        UsingOfficialApi = true;
        return true;
    }

    internal static void SyncRecipes(IEnumerable<Recipe> recipes)
    {
        if (!UsingOfficialApi) return;
        try
        {
            // Keep custom/modified recipes in the game's native Recipes list so NEI shows
            // them under its normal crafting category/source instead of a separate mia:custom tab.
            if (apiClearSource != null)
                apiClearSource.Invoke(null, new object[] { SourceId });
            else if (apiReplaceSource != null && categoryType != null && recipeApiType != null)
                apiReplaceSource.Invoke(null, new object[] { SourceId, CreateList(categoryType), CreateList(recipeApiType) });
            apiRefresh?.Invoke(null, null);
        }
        catch
        {
            // Keep saving, hot reload, and multiplayer sync resilient if NEI is unavailable.
        }
    }

    private static string BuildRecipeDescription(Recipe native, CraftRules.ResultDurabilityRule resultRule, bool chinese)
    {
        var lines = new List<string>();
        int outAmount = native.result.isLiquid
            ? Math.Max(1, (int)Math.Round(native.result.resultCondition))
            : Math.Max(1, native.result.amount);
        string perCraft = native.result.isLiquid ? outAmount + " mL" : "×" + outAmount;
        lines.Add(MiaText.Get("nei.yield", chinese, perCraft));

        if (!native.result.isLiquid && resultRule != null)
        {
            string badge = SignedPercent(resultRule.DeltaPercent);
            string before = resultRule.BaseCondition.ToString("0.###%", CultureInfo.InvariantCulture);
            string after = native.result.resultCondition.ToString("0.###%", CultureInfo.InvariantCulture);
            lines.Add(MiaText.Get("nei.output_delta", chinese, badge, before, after));
        }

        if (native.items != null)
        {
            foreach (var item in native.items)
            {
                var rule = item == null ? null : CraftRules.For(item);
                if (rule?.DeltaPercent is not float delta) continue;
                string name = item.specific ? item.specificId : (item.quality?.id ?? "?");
                string key = delta > 0f ? "nei.durability_gain" : delta < 0f ? "nei.durability_cost" : "nei.durability_check_only";
                string text = delta == 0f
                    ? MiaText.Get(key, chinese)
                    : MiaText.Get(key, chinese, Math.Abs(delta).ToString("0.###", CultureInfo.InvariantCulture));
                lines.Add(name + ": " + text);
            }
        }
        return string.Join("\n", lines);
    }

    private static string BuildIngredientLabel(CraftRules rule, bool chinese)
    {
        if (rule == null) return null;
        if (rule.DeltaPercent is > 0f or < 0f)
            return SignedPercent(rule.DeltaPercent.Value);
        if (rule.RequiredPercent is > 0f)
            return "≥" + NeiSlotBadgeSpec.FormatPercent(rule.RequiredPercent.Value);
        return null;
    }

    private static IList CreateList(Type elementType) =>
        (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(elementType));

    private static void ClearOfficialApi()
    {
        if (UsingOfficialApi && apiClearSource != null)
        {
            try { apiClearSource.Invoke(null, new object[] { SourceId }); } catch { }
        }
        UsingOfficialApi = false;
        getRecipes = null;
        apiReplaceSource = null;
        apiClearSource = null;
        apiRefresh = null;
        categoryCtor = null;
        recipeCtor = null;
        ingredientCtor = null;
        outputCtor = null;
        categoryType = null;
        recipeApiType = null;
    }
}
