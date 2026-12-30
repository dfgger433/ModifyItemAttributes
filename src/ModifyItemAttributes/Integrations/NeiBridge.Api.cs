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
    private const string CustomCategoryId = "mia:custom";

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
        if (!UsingOfficialApi || apiReplaceSource == null) return;
        try
        {
            var catList = CreateList(categoryType);
            var recList = CreateList(recipeApiType);

            if (recipes != null)
            {
                bool chinese = MiaText.IsChinese;
                bool anyCustom = false;
                int idx = 0;
                foreach (var native in recipes)
                {
                    idx++;
                    if (native?.result == null) continue;
                    if (isDeleted?.Invoke(native) == true) continue;

                    bool hasName = CraftRules.Name(native) != null;
                    var resultRule = CraftRules.ResultRule(native);
                    bool hasEditedOutput = CraftRules.IsEditedOutput(native.result);
                    bool hasItemRule = native.items?.Exists(i => CraftRules.For(i) != null) == true;
                    if (!hasName && resultRule == null && !hasEditedOutput && !hasItemRule) continue;

                    anyCustom = true;
                    string recipeId = $"{SourceId}:{idx}:{native.result.id}";
                    string recipeName = CraftRules.Name(native) ?? native.fullName ?? native.result.id;
                    string description = BuildRecipeDescription(native, resultRule, chinese);

                    var inputs = CreateList(ingredientCtor.DeclaringType);
                    if (native.items != null)
                    {
                        foreach (var item in native.items)
                        {
                            if (item == null) continue;
                            bool specific = item.specific && !string.IsNullOrWhiteSpace(item.specificId);
                            string itemId = specific ? item.specificId : string.Empty;
                            float amount = item.isLiquid ? item.minimumCondition :
                                (!specific && item.quality != null ? item.quality.amount : 1f);
                            if (amount <= 0f || float.IsNaN(amount) || float.IsInfinity(amount)) amount = 1f;
                            bool isCatalyst = !item.destroyItem;
                            string qualityId = specific ? null : item.quality?.id;
                            float minCond = item.isLiquid ? 0f : item.minimumCondition;
                            string ignoredId = string.IsNullOrEmpty(item.ignoredId) ? null : item.ignoredId;
                            var rule = CraftRules.For(item);
                            string ingLabel = BuildIngredientLabel(rule, chinese);

                            inputs.Add(ingredientCtor.Invoke(new object[]
                            {
                                itemId, amount, item.isLiquid, isCatalyst, !specific,
                                qualityId, minCond, ignoredId, ingLabel, null
                            }));
                        }
                    }

                    var outputs = CreateList(outputCtor.DeclaringType);
                    int outAmount = native.result.isLiquid
                        ? Math.Max(1, (int)Math.Round(native.result.resultCondition))
                        : Math.Max(1, native.result.amount);
                    string outLabel = resultRule != null ? SignedPercent(resultRule.DeltaPercent) : null;
                    outputs.Add(outputCtor.Invoke(new object[]
                    {
                        native.result.id, outAmount, native.result.isLiquid,
                        native.result.resultCondition, outLabel
                    }));

                    recList.Add(recipeCtor.Invoke(new object[]
                    {
                        recipeId, CustomCategoryId, inputs, outputs,
                        null, recipeName, description, SourceId
                    }));
                }

                if (anyCustom)
                {
                    string catName = chinese ? "自定义配方" : "Custom Recipes";
                    string catDesc = chinese
                        ? "由 ModifyItemAttributes 注册或修改的配方。"
                        : "Recipes registered or modified by ModifyItemAttributes.";
                    catList.Add(categoryCtor.Invoke(new object[]
                    {
                        CustomCategoryId, catName, null, catDesc, null, SourceId
                    }));
                }
            }

            apiReplaceSource.Invoke(null, new object[] { SourceId, catList, recList });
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
