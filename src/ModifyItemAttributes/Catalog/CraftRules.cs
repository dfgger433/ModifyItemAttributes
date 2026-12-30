using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;

namespace ModifyItemAttributes;

// Metadata lives on the actual game objects, never on transient list indices. Replacing a
// recipe's materials on reload or on a network update replaces the associated rules too.
internal sealed class CraftRules
{
    private static readonly ConditionalWeakTable<RecipeItem, CraftRules> Rules = new();
    private static readonly ConditionalWeakTable<Recipe, string> Names = new();
    private static readonly ConditionalWeakTable<Recipe, ResultDurabilityRule> ResultRules = new();
    private static readonly ConditionalWeakTable<RecipeResult, object> EditedOutputs = new();
    private static readonly ConditionalWeakTable<List<Item>, Budget> Matching = new();
    [ThreadStatic] private static bool findingAlternative;

    internal sealed class ResultDurabilityRule
    {
        internal readonly float BaseCondition;
        internal readonly float DeltaPercent;

        internal ResultDurabilityRule(float baseCondition, float deltaPercent)
        {
            BaseCondition = baseCondition;
            DeltaPercent = deltaPercent;
        }
    }

    internal readonly float? RequiredPercent, CostPercent;
    internal readonly float? DeltaPercent;
    internal readonly float LegacyMinimum;
    internal readonly bool LegacyDestroy;
    internal float Cost => DeltaPercent is < 0f ? -DeltaPercent.Value / 100f : 0f;
    internal float Threshold => Math.Max(RequiredPercent ?? 0f, DeltaPercent is < 0f ? -DeltaPercent.Value : 0f) / 100f;

    private CraftRules(MaterialRow row)
    {
        RequiredPercent = row.DurabilityRequiredPercent;
        // Legacy durabilityCostPercent is positive (= consume). Signed durabilityDeltaPercent takes precedence.
        DeltaPercent = row.DurabilityDeltaPercent ?? (row.DurabilityCostPercent.HasValue ? -Math.Abs(row.DurabilityCostPercent.Value) : (float?)null);
        CostPercent = DeltaPercent is < 0f ? -DeltaPercent.Value : (DeltaPercent == 0f ? 0f : (float?)null);
        LegacyMinimum = row.MinimumCondition;
        LegacyDestroy = row.DestroyItem;
    }

    internal static string Name(Recipe recipe) => Names.TryGetValue(recipe, out var name) ? name : null;
    internal static void Rename(Recipe recipe, string name)
    {
        Names.Remove(recipe);
        if (!string.IsNullOrWhiteSpace(name)) Names.Add(recipe, name.Trim());
    }

    internal static ResultDurabilityRule ResultRule(Recipe recipe) =>
        recipe != null && ResultRules.TryGetValue(recipe, out var rule) ? rule : null;

    // Mark only results created by our own edits. A later replacement by a
    // different mod, or restoring the original output, drops the association.
    internal static void MarkOutput(RecipeResult result) => EditedOutputs.Add(result, new object());
    internal static bool IsEditedOutput(RecipeResult result) => EditedOutputs.TryGetValue(result, out _);

    internal static void SetResultRule(Recipe recipe, float baseCondition, float? deltaPercent)
    {
        ResultRules.Remove(recipe);
        if (deltaPercent.HasValue)
            ResultRules.Add(recipe, new ResultDurabilityRule(baseCondition, deltaPercent.Value));
    }

    internal static float ApplyDelta(float baseCondition, float deltaPercent) =>
        Math.Max(0f, Math.Min(1f, (float)((decimal)baseCondition + (decimal)deltaPercent / 100m)));

    /// <summary>Parses a signed percentage string like "+20", "-20", or "20" (unsigned defaults to positive).</summary>
    internal static float? ParseSignedPercent(string raw, string label)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string text = raw.Trim();
        int sign = 1;
        if (text[0] == '+')
        {
            text = text.Substring(1);
        }
        else if (text[0] == '-')
        {
            sign = -1;
            text = text.Substring(1);
        }
        if (text.Length == 0 || text[0] == '+' || text[0] == '-' ||
            !float.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var magnitude) ||
            float.IsNaN(magnitude) || float.IsInfinity(magnitude) || magnitude > 100f)
        {
            throw new InvalidDataException(label + "：请输入 -100 到 +100 的数字，未填符号默认为 +。");
        }
        return magnitude == 0f ? 0f : sign * magnitude;
    }

    internal static CraftRules For(RecipeItem item) => item != null && Rules.TryGetValue(item, out var rule) ? rule : null;

    internal static RecipeItem Configure(RecipeItem ingredient, MaterialRow row, string label)
    {
        if (!row.DurabilityRequiredPercent.HasValue && !row.DurabilityCostPercent.HasValue && !row.DurabilityDeltaPercent.HasValue) return ingredient;
        Check.Require(!row.IsLiquid, label + "液体按毫升或特性值消耗，请清空耐久设置。");
        Check.Range(row.DurabilityRequiredPercent, label + "最低耐久 %", 0, 100);
        Check.Range(row.DurabilityCostPercent, label + "消耗 %", 0, 100);
        Check.Range(row.DurabilityDeltaPercent, label + "耐久 ±%", -100, 100);
        var rule = new CraftRules(row);
        ingredient.minimumCondition = rule.Threshold;
        if (rule.DeltaPercent.HasValue) ingredient.destroyItem = false;
        Rules.Add(ingredient, rule);
        return ingredient;
    }

    internal static string DisplayName(Recipe recipe, string original)
    {
        var name = Name(recipe);
        return name == null ? original : name + " · " + original;
    }

    internal static string Describe(Recipe recipe)
    {
        string text = "";
        for (int i = 0; i < recipe.items.Count; i++)
        {
            var ingredient = recipe.items[i];
            var rule = For(ingredient);
            if (rule == null) continue;
            string cost = ingredient.destroyItem ? "整件消耗"
                : rule.DeltaPercent is > 0f ? $"增加 {rule.DeltaPercent.Value:0.###}%"
                : rule.DeltaPercent is < 0f ? $"扣除 {-rule.DeltaPercent.Value:0.###}%"
                : "仅检查";
            text += $"\n<color=#91d1ff>材料 {i + 1}  耐久 ≥ {rule.Threshold * 100:0.###}% · {cost}</color>";
        }
        return text;
    }

    private sealed class ItemReference : IEqualityComparer<Item>
    {
        internal static readonly ItemReference Instance = new();
        public bool Equals(Item x, Item y) => ReferenceEquals(x, y);
        public int GetHashCode(Item item) => RuntimeHelpers.GetHashCode(item);
    }

    private sealed class Budget
    {
        private readonly Dictionary<Item, decimal> spent = new(ItemReference.Instance);

        internal bool Reserve(RecipeItem ingredient, Item item)
        {
            var rule = For(ingredient);
            if (rule == null) return !spent.ContainsKey(item);
            if (ReferenceEquals(item, null) || !(item.condition >= rule.Threshold) || item.condition > 1f) return false;
            spent.TryGetValue(item, out var used);
            if (ingredient.destroyItem && spent.ContainsKey(item)) return false;
            decimal cost = rule.DeltaPercent is < 0f ? (decimal)(-rule.DeltaPercent.Value) : 0m;
            decimal total = used + cost;
            if (total > (decimal)item.condition * 100m) return false;
            spent[item] = ingredient.destroyItem ? 101m : total;
            return true;
        }
    }

    // The game, CCL and Together allocate one exclusion list per match pass. If the same
    // tool is selected twice, try an alternative before reporting insufficient durability.
    internal static void Match(RecipeItem ingredient, List<Item> pool, List<Item> exclusions, ref Item result)
    {
        if (findingAlternative || ReferenceEquals(result, null) || exclusions == null || ingredient.isLiquid) return;
        if (!Matching.TryGetValue(exclusions, out var budget))
        {
            if (For(ingredient) == null) return;
            Matching.Add(exclusions, budget = new Budget());
        }
        List<Item> skip = null;
        while (!ReferenceEquals(result, null) && !budget.Reserve(ingredient, result))
        {
            skip ??= new List<Item>(exclusions);
            if (skip.Contains(result)) { result = null; break; }
            skip.Add(result);
            findingAlternative = true;
            try { result = ingredient.GetMatchingItem(pool, skip); }
            finally { findingAlternative = false; }
        }
    }

    // This runs on the host's own matched instances before Together spawns a result.
    // Never rely on the condition or resource claims reported by the joining player.
    internal static bool CanSpend(Recipe recipe, List<Item> matched)
    {
        if (recipe?.items == null || matched == null || matched.Count != recipe.items.Count) return false;
        if (!recipe.items.Exists(i => For(i) != null)) return true;
        var budget = new Budget();
        var legacy = new HashSet<Item>(ItemReference.Instance);
        for (int i = 0; i < matched.Count; i++)
        {
            var item = matched[i];
            var ingredient = recipe.items[i];
            if (ReferenceEquals(item, null)) return false;
            if (For(ingredient) == null) legacy.Add(item);
            else if (legacy.Contains(item)) return false;
            if (!budget.Reserve(ingredient, item)) return false;
        }
        return true;
    }

    internal static bool UseOriginal(RecipeItem ingredient, Item item)
    {
        var rule = For(ingredient);
        if (rule == null || ingredient.destroyItem) return true;
        // Minimum is a preflight check, not the charge. Subtract once, before Together
        // records the final condition in its existing reliable spend receipt.
        if (ReferenceEquals(item, null) || !(item.condition >= rule.Threshold) || !(item.condition >= rule.Cost))
            throw new InvalidOperationException("材料耐久不足。");
        if (rule.DeltaPercent.HasValue && rule.DeltaPercent.Value != 0f)
            item.condition = ApplyDelta(item.condition, rule.DeltaPercent.Value);
        return false;
    }
}
