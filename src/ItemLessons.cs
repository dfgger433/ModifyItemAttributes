using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;

namespace ModifyItemAttributes;

internal static class ItemLessons
{
    internal const string CourseKey = "mia.itemguide";
    internal const string Prefix = "mia.item.";
    internal static string[] Ids { get; private set; } = Array.Empty<string>();
    private static readonly Dictionary<Type, HashSet<string>> References = new();
    private static readonly Dictionary<string, string> Written = new(StringComparer.Ordinal);
    private static Dictionary<string, string> previousLanguage;

    // Course sequences store the items they demonstrate as string literals in iterator types.
    private static readonly Dictionary<short, OpCode> Codes = typeof(OpCodes).GetFields(BindingFlags.Static | BindingFlags.Public)
        .Where(f => f.FieldType == typeof(OpCode)).Select(f => (OpCode)f.GetValue(null)).ToDictionary(op => op.Value);

    private static void ReadLiterals(Type type, HashSet<string> result)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic;
        foreach (var method in type.GetMethods(flags | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
        {
            var il = method.GetMethodBody()?.GetILAsByteArray();
            if (il == null) continue;
            for (int pos = 0; pos < il.Length; )
            {
                short code = il[pos++];
                if (code == 0xfe) code = unchecked((short)(0xfe00 | il[pos++]));
                var op = Codes[code];
                if (op == OpCodes.Ldstr) result.Add(method.Module.ResolveString(BitConverter.ToInt32(il, pos)));
                pos += op.OperandType switch
                {
                    OperandType.InlineNone => 0,
                    OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                    OperandType.InlineVar => 2,
                    OperandType.InlineI8 or OperandType.InlineR => 8,
                    OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(il, pos),
                    _ => 4
                };
            }
        }
        foreach (var nested in type.GetNestedTypes(flags)) ReadLiterals(nested, result);
    }

    private static HashSet<string> Covered(IEnumerable<(string localeName, int depthReq, Type type)> courses, Action<string> warn)
    {
        var covered = new HashSet<string>(StringComparer.Ordinal);
        var existing = courses.Where(c => c.type != null && c.type != typeof(ItemGuideCourse)).ToArray();
        foreach (var c in existing) covered.Add(c.localeName);
        foreach (var type in existing.Select(c => c.type).Distinct().Where(t => !References.ContainsKey(t)))
        {
            var literals = new HashSet<string>(StringComparer.Ordinal);
            try { ReadLiterals(type, literals); }
            catch (Exception ex) { warn($"无法核对 {type.Name} 的所有引用，将按教程词条检查：{ex.Message}"); }
            References[type] = literals;
        }
        foreach (var course in existing)
            if (References.TryGetValue(course.type, out var ids)) covered.UnionWith(ids);
        return covered;
    }

    internal static int Sync(IDictionary<string, ItemInfo> items, Dictionary<string, string> other,
        List<(string localeName, int depthReq, Type type)> courses, Action<string> warn)
    {
        if (other != previousLanguage) { Written.Clear(); previousLanguage = other; }
        var covered = Covered(courses, warn);
        var ids = new List<string>();
        int added = 0;
        foreach (var pair in items)
        {
            var id = pair.Key;
            var info = pair.Value;
            if (info == null || string.IsNullOrWhiteSpace(id) || covered.Contains(id) || other.ContainsKey("tut" + id) ||
                other.ContainsKey("tutitem." + id) || other.ContainsKey("tutitem_" + id) || other.ContainsKey("tutitem" + id)) continue;
            string key = "tut" + Prefix + id;
            ids.Add(id);
            if (other.TryGetValue(key, out var existing))
            {
                if (!Written.TryGetValue(key, out var ours) || ours != existing) continue;
            }
            else added++;
            string description = info.description;
            if (string.IsNullOrWhiteSpace(description) || description == id + "dsc") description = "在背包中查看物品状态和可用操作。";
            other[key] = Written[key] = description;
        }
        Ids = ids.OrderBy(id => items[id].fullName ?? id, StringComparer.CurrentCulture).ThenBy(id => id, StringComparer.Ordinal).ToArray();
        if (Ids.Length > 0 && !courses.Any(c => c.type == typeof(ItemGuideCourse) || c.localeName == CourseKey))
            courses.Add((CourseKey, 0, typeof(ItemGuideCourse)));
        if (!other.ContainsKey(CourseKey)) other.Add(CourseKey, "物品教程");
        return added;
    }

    internal static string Details(string id, ItemInfo info, IEnumerable<Recipe> recipes)
    {
        string Name(string key) => key != null && Item.GlobalItems.TryGetValue(key, out var value) ? value?.fullName ?? key : key;
        string Describe(RecipeItem input) => input.specific
            ? Name(input.specificId) + (input.isLiquid ? $" {input.minimumCondition:0.##} mL" : "")
            : $"特性 {input.quality?.id} × {input.quality?.amount:0.##}";
        var lines = new List<string> { Locale.GetTutorial(Prefix + id), "", $"重量：{info.weight:0.###} u" };
        if (info.wearable) lines.Add($"穿戴：{info.desiredWearLimb} / {info.wearSlotId}    保温：{info.wearableIsolation:0.##}");
        if (info.decayMinutes > 0) lines.Add($"基础腐坏时间：{info.decayMinutes:0.##} 分钟");
        if (info.usableOnLimb) lines.Add("对身体部位使用：选择目标部位后应用此物品。");
        foreach (var recipe in recipes.Where(r => r?.result?.id == id && !r.result.isLiquid && r.items != null))
        {
            lines.Add("");
            lines.Add($"{(recipe.isRepair ? "维修" : "制作")} × {recipe.result.amount}    智力：{recipe.INT}");
            lines.Add(string.Join(" + ", recipe.items.Where(m => m != null).Select(Describe)));
        }
        return string.Join("\n", lines);
    }
}
