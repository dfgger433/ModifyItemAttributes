using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using CUCoreLib.Registries;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ModifyItemAttributes;

internal sealed class MaterialRow
{
    public string ItemId, QualityId, IgnoredId;
    public float? QualityAmount;
    public float MinimumCondition;
    public bool IsLiquid, DestroyItem, NoMaxCondition;
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)] public float? DurabilityRequiredPercent;
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)] public float? DurabilityCostPercent;
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)] public float? DurabilityDeltaPercent;

    internal static MaterialRow Capture(RecipeItem item) => new()
    {
        ItemId = item.specific ? item.specificId : null,
        QualityId = item.specific ? null : item.quality?.id,
        QualityAmount = item.specific ? null : item.quality?.amount,
        MinimumCondition = CraftRules.For(item)?.LegacyMinimum ?? item.minimumCondition, IsLiquid = item.isLiquid,
        DestroyItem = CraftRules.For(item)?.LegacyDestroy ?? item.destroyItem, NoMaxCondition = item.noMaxCondition,
        DurabilityRequiredPercent = CraftRules.For(item)?.RequiredPercent,
        DurabilityCostPercent = CraftRules.For(item)?.DeltaPercent is < 0f ? -CraftRules.For(item).DeltaPercent.Value
            : CraftRules.For(item)?.DeltaPercent == 0f ? 0f : (float?)null,
        DurabilityDeltaPercent = CraftRules.For(item)?.DeltaPercent,
        IgnoredId = string.IsNullOrEmpty(item.ignoredId) ? null : item.ignoredId
    };

    internal RecipeItem Build(int index, Func<string, bool, bool> exists, Func<string, bool> qualityExists)
    {
        var label = "材料 " + (index + 1) + "：";
        var specific = !string.IsNullOrWhiteSpace(ItemId);
        Check.Require(specific != !string.IsNullOrWhiteSpace(QualityId), label + "请填写物品 ID 或特性 ID，二选一。");
        Check.Range(MinimumCondition, label + "用量", 0, IsLiquid ? 10000000 : 1);
        if (specific) Check.Require(exists(ItemId, IsLiquid), label + "找不到 " + ItemId);
        else
        {
            Check.Require(qualityExists(QualityId), label + "未知特性 " + QualityId);
            Check.Require(QualityAmount > 0, label + "特性用量必须大于 0。");
            Check.Range(QualityAmount, label + "特性用量");
        }
        return CraftRules.Configure(new RecipeItem(MinimumCondition)
        {
            specific = specific, specificId = specific ? ItemId : null, isLiquid = IsLiquid,
            quality = specific ? null : new CraftingQuality(QualityId, QualityAmount.Value),
            destroyItem = DestroyItem, noMaxCondition = NoMaxCondition, ignoredId = IgnoredId ?? ""
        }, this, label);
    }
}

internal sealed class RecipeRow
{
    public string Mod, ModId, ResultId, Category;
    public string RecipeName;
    public bool IsLiquid, DontDrainResultLiquid, IsRepair, SpecialKnown;
    public bool Disabled;
    public int Amount, Intelligence;
    public float ResultCondition;
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)] public float? ResultDurabilityDeltaPercent;
    public List<MaterialRow> Ingredients;

    internal static RecipeRow Capture(Recipe recipe, string guid, string owner) => new()
    {
        ModId = guid, Mod = owner, ResultId = recipe.result.id, Amount = recipe.result.amount,
        RecipeName = CraftRules.Name(recipe),
        ResultCondition = CraftRules.ResultRule(recipe)?.BaseCondition ?? recipe.result.resultCondition,
        ResultDurabilityDeltaPercent = CraftRules.ResultRule(recipe)?.DeltaPercent,
        IsLiquid = recipe.result.isLiquid,
        DontDrainResultLiquid = recipe.result.dontDrainResultLiquid, Category = recipe.category.ToString(),
        IsRepair = recipe.isRepair, SpecialKnown = recipe.specialKnown, Intelligence = recipe.INT,
        Ingredients = recipe.items?.Select(MaterialRow.Capture).ToList()
    };

    // Bind to the unedited recipe, not its position or the localized display name.
    internal string NetworkKey()
    {
        // CCL may not know a snapshot-only registration's owner GUID on a joining client.
        var row = (RecipeRow)MemberwiseClone();
        row.ModId = null;
        return row.Key();
    }

    internal string Key()
    {
        var identity = JsonConvert.SerializeObject(new { ModId, ResultId, Amount, ResultCondition, IsLiquid,
            DontDrainResultLiquid, Category, IsRepair, Intelligence, Ingredients });
        using var digest = SHA256.Create();
        var bytes = digest.ComputeHash(Encoding.UTF8.GetBytes(identity));
        return ResultId + ":" + BitConverter.ToString(bytes, 0, 12).Replace("-", "").ToLowerInvariant();
    }

    internal Action Prepare(Recipe target, Func<string, bool, bool> exists, Func<string, bool> qualityExists,
        RecipeRow original = null)
    {
        Check.Require(!string.IsNullOrWhiteSpace(ResultId) && exists(ResultId, IsLiquid), "找不到产物：" + ResultId);
        Check.Require(RecipeName == null || (RecipeName.Length <= 80 && RecipeName.IndexOfAny(new[] { '<', '>', '\r', '\n', '\0' }) < 0),
            "配方名最多 80 字，不能含换行或尖括号。");
        var name = RecipeName;
        Check.Require(Amount >= 1 && Amount <= 9999, "产量范围为 1–9999。");
        Check.Require(Intelligence >= 0 && Intelligence <= 999, "智力范围为 0–999。");
        Check.Range(ResultCondition, "产物状态或毫升数", 0, IsLiquid ? 10000000 : 1);
        if (ResultDurabilityDeltaPercent.HasValue)
        {
            Check.Require(!IsLiquid, "液体产物不支持耐久增减，请清空产出耐久 ±%。");
            Check.Range(ResultDurabilityDeltaPercent, "产出耐久 ±%", -100, 100);
        }
        Check.Require(Enum.TryParse<Recipes.RecipeCategory>(Category, true, out var category) &&
            (Enum.IsDefined(typeof(Recipes.RecipeCategory), category) || category == target.category), "无效分类：" + Category);
        Check.Require(Ingredients != null && Ingredients.Count > 0 && Ingredients.Count <= 256, "请保留 1–256 行材料。");
        var items = new List<RecipeItem>();
        for (int i = 0; i < Ingredients.Count; i++)
        {
            Check.Require(Ingredients[i] != null, "材料行不能为空。");
            items.Add(Ingredients[i].Build(i, exists, qualityExists));
        }
        float baseCondition = ResultCondition;
        float? delta = ResultDurabilityDeltaPercent;
        float effectiveCondition = !IsLiquid && delta.HasValue ? CraftRules.ApplyDelta(baseCondition, delta.Value) : baseCondition;
        var result = new RecipeResult { id = ResultId, amount = Amount, resultCondition = effectiveCondition,
            isLiquid = IsLiquid, dontDrainResultLiquid = DontDrainResultLiquid };
        if (original == null || original.Amount != Amount || original.ResultId != ResultId ||
            original.IsLiquid != IsLiquid || original.ResultCondition != ResultCondition)
            CraftRules.MarkOutput(result);
        return () =>
        {
            // Keep reference-based unlock checks, discovery state and save indices intact.
            target.result = result;
            target.items = items;
            target.category = category;
            target.INT = Intelligence;
            target.isRepair = IsRepair;
            target.specialKnown = SpecialKnown;
            CraftRules.Rename(target, name);
            CraftRules.SetResultRule(target, baseCondition, !IsLiquid ? delta : null);
        };
    }
}

// A reserved metadata property, never a Recipe, even in a file with same-ID liquid recipes.
internal static class RecipeMarker
{
    internal static void Ensure(JsonCatalog<RecipeRow> file, ItemRow product)
    {
        if (file.Keys.Any(key => !RecipeEntry.IsCustomKey(key) && (bool?)file.Raw(key)["isLiquid"] != true && (string)file.Raw(key)["resultId"] == product.Id))
        {
            file.RemoveMarker();
            return;
        }
        if (!file.Contains("$item"))
            file.Seed("$item", new JObject
            {
                ["id"] = product.Id, ["name"] = product.Name, ["mod"] = product.Mod, ["modId"] = product.ModId,
                ["placeholder"] = true, ["recipe"] = null, ["note"] = null
            });
        var marker = file.Raw("$item");
        Check.Require((string)marker?["id"] == product.Id && (bool?)marker?["placeholder"] == true &&
            marker["recipe"]?.Type == JTokenType.Null, "无效的物品占位标记：" + product.Id);
        Check.Require(marker["note"] == null || marker["note"].Type == JTokenType.Null || marker["note"].Type == JTokenType.String,
            "占位备注必须是字符串或 null。");
    }
}

internal sealed class RecipeEntry
{
    internal string Key, Title, Search, Path;
    internal ItemRow Product;
    internal string Note;
    internal Recipe Target;
    internal RecipeRow Original;
    internal bool Disabled;
    internal const string Prefix = "custom:";
    internal static bool IsCustomKey(string key) => key != null && key.StartsWith(Prefix, StringComparison.Ordinal);
    internal bool Custom => IsCustomKey(Key);
    internal string Identity => Custom ? Key : Original.NetworkKey();
    internal string ResultId => Product?.Id ?? Target.result.id;
    internal bool Liquid => Target?.result.isLiquid == true;
    internal string RecipeName => Target == null ? null : CraftRules.Name(Target);
    internal string InputLabel => RecipeName ?? ResultId;
    internal RecipeRow Snapshot()
    {
        var row = RecipeRow.Capture(Target, Original.ModId, Original.Mod);
        row.Disabled = Disabled;
        return row;
    }

    internal void UpdateLabel()
    {
        string Label(string id) => id != null && Item.GlobalItems.TryGetValue(id, out var info) ? info?.fullName ?? id : id;
        var id = Target.result.id;
        Title = (Target.result.isLiquid ? id : Label(id)) + "  ×" + Target.result.amount;
        Search = string.Join(" ", Title, id, RecipeName, Original.Mod, Original.ModId, Target.category.ToString(),
            string.Join(" ", Target.items.Select(i => i.specific ? i.specificId + " " + Label(i.specificId) : i.quality?.id)));
    }
}

internal sealed class RecipeCatalog
{
    internal readonly List<RecipeEntry> Entries = new();
    private readonly Dictionary<string, RecipeEntry> empty = new(StringComparer.OrdinalIgnoreCase);
    internal IEnumerable<RecipeEntry> Display => Entries.Where(e => !e.Disabled).Concat(empty.Values);
    internal IEnumerable<RecipeEntry> Removed => Entries.Where(e => e.Disabled);
    private readonly Dictionary<string, RecipeEntry> custom = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ItemRow> owners = new(StringComparer.Ordinal);
    internal bool IsDisabled(Recipe recipe)
    {
        if (recipe == null) return false;
        if (recipe.index >= 0 && recipe.index < Entries.Count && ReferenceEquals(Entries[recipe.index].Target, recipe))
            return Entries[recipe.index].Disabled;
        return Entries.Any(e => ReferenceEquals(e.Target, recipe) && e.Disabled);
    }
    internal string Owner(RecipeEntry entry)
    {
        if (!entry.Liquid && owners.TryGetValue(entry.ResultId, out var product))
            return string.IsNullOrEmpty(product.ModId) ? "原版" : product.Mod ?? product.ModId;
        return string.IsNullOrEmpty(entry.Original?.ModId) ? "原版" : entry.Original.Mod ?? entry.Original.ModId;
    }
    private readonly HashSet<string> craftable = new(StringComparer.Ordinal);
    private readonly HashSet<string> qualities = new(StringComparer.Ordinal);
    private readonly Dictionary<string, JsonCatalog<RecipeRow>> files = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<RecipeEntry>> groups = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConfigTree tree;
    private readonly Dictionary<string, int> duplicates = new();
    private readonly HashSet<Recipe> known = new();
    internal IEnumerable<string> Paths => groups.Keys;
    internal RecipeCatalog(ConfigTree tree) => this.tree = tree;

    internal bool FollowGameOrder()
    {
        var current = Recipes.recipes;
        if (current == null || current.Count != Entries.Count) return false;
        int i = 0;
        while (i < current.Count && ReferenceEquals(current[i], Entries[i].Target) && current[i].index == i) i++;
        if (i == current.Count) return false;
        var byObject = Entries.ToDictionary(e => e.Target);
        if (current.Distinct().Count() != current.Count || current.Any(r => r == null || !byObject.ContainsKey(r))) return false;
        for (i = 0; i < current.Count; i++)
        {
            Entries[i] = byObject[current[i]];
            current[i].index = i;
        }
        return true;
    }

    internal void BindRemote(IEnumerable<Recipe> recipes)
    {
        foreach (var info in Item.GlobalItems.Values)
            if (info?.qualities != null) foreach (var q in info.qualities) if (q != null) qualities.Add(q.id);
        foreach (var recipe in recipes)
        {
            if (recipe?.result == null || recipe.items == null || !known.Add(recipe)) continue;
            foreach (var item in recipe.items) if (item?.quality != null) qualities.Add(item.quality.id);
            var snapshot = RecipeRow.Capture(recipe, null, null);
            Entries.Add(new RecipeEntry { Original = snapshot, Target = recipe, Key = snapshot.Key() });
        }
    }

    internal Action PrepareRemote(RecipeRow[] values, string[] identities)
    {
        var native = Entries.Where(e => !e.Custom).ToArray();
        Check.Require(values != null && identities != null && values.Length <= ushort.MaxValue && identities.Length == values.Length &&
            Recipes.recipes.Count == Entries.Count && identities.Count(id => !RecipeEntry.IsCustomKey(id)) == native.Length,
            "基础配方数量与房主不一致");
        var operations = new List<Action>();
        var next = new List<RecipeEntry>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var byIdentity = native.GroupBy(e => e.Identity, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => new Queue<RecipeEntry>(g), StringComparer.Ordinal);
        for (int i = 0; i < values.Length; i++)
        {
            var value = values[i];
            Check.Require(value != null, "房主配方数据缺失");
            string id = identities[i];
            RecipeEntry entry;
            if (RecipeEntry.IsCustomKey(id))
            {
                Check.Require(id.Length <= 100 && seen.Add(id), "重复或无效的自定义配方 ID");
                if (!custom.TryGetValue(id, out entry))
                {
                    var target = new Recipe();
                    if (Enum.TryParse<Recipes.RecipeCategory>(value.Category, true, out var category) &&
                        native.Any(e => e.Target.category == category)) target.category = category;
                    entry = new RecipeEntry { Key = id, Original = value, Target = target };
                }
            }
            else
            {
                Check.Require(byIdentity.TryGetValue(id, out var candidates) && candidates.Count > 0,
                    "缺少房主的基础配方或定义不一致：#" + i);
                entry = candidates.Dequeue();
                Check.Require(Recipes.recipes.Contains(entry.Target), "配方表正在变更");
            }
            next.Add(entry);
            operations.Add(value.Prepare(entry.Target, Exists, qualities.Contains, entry.Custom ? null : entry.Original));
            operations.Add(() => entry.Disabled = value.Disabled);
        }
        return () =>
        {
            foreach (var apply in operations) apply();
            foreach (var stale in custom.Where(p => p.Value.Path == null && !seen.Contains(p.Key)).Select(p => p.Key).ToArray())
                custom.Remove(stale);
            foreach (var entry in next.Where(e => e.Custom)) custom[entry.Key] = entry;
            SetOrder(next);
            foreach (var entry in next) entry.UpdateLabel();
        };
    }

    private void SetOrder(List<RecipeEntry> next)
    {
        Entries.Clear();
        Entries.AddRange(next);
        Recipes.recipes.Clear();
        known.Clear();
        foreach (var entry in Entries)
        {
            entry.Target.index = Recipes.recipes.Count;
            Recipes.recipes.Add(entry.Target);
            known.Add(entry.Target);
        }
    }

    internal void Load(IEnumerable<Recipe> recipes, Action<string> warn)
    {
        var newPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var info in Item.GlobalItems.Values)
            if (info?.qualities != null) foreach (var q in info.qualities) if (q != null) qualities.Add(q.id);
        foreach (var recipe in recipes)
        {
            if (known.Contains(recipe)) continue;
            if (recipe?.result?.id == null || recipe.items == null || recipe.items.Any(i => i == null))
            {
                warn("跳过缺失产物或材料的配方。");
                continue;
            }
            foreach (var item in recipe.items) if (item.quality != null) qualities.Add(item.quality.id);
            RecipeRegistry.TryGetOwnerModGuid(recipe, out var guid);
            var original = RecipeRow.Capture(recipe, guid, Origin.Name(guid, recipe.result.id));
            var key = original.Key();
            duplicates.TryGetValue(key, out var n);
            duplicates[key] = n + 1;
            if (n > 0) key += ":" + n.ToString(CultureInfo.InvariantCulture);
            Item.GlobalItems.TryGetValue(original.ResultId, out var product);
            string path = tree.RecipePath(key, original.IsLiquid ? null : product?.fullName, original);
            var entry = new RecipeEntry { Key = key, Original = original, Target = recipe, Path = path };
            entry.UpdateLabel();
            known.Add(recipe);
            newPaths.Add(path);
            Entries.Add(entry);
            if (!groups.TryGetValue(path, out var group)) groups[path] = group = new List<RecipeEntry>();
            group.Add(entry);
        }
        foreach (var product in tree.Products)
        {
            owners[product.Value.Id] = product.Value;
            if (groups.ContainsKey(product.Key)) continue;
            groups.Add(product.Key, new List<RecipeEntry>());
            newPaths.Add(product.Key);
        }
        bool initial = files.Count == 0;
        foreach (var path in newPaths)
            try { Refresh(path, files.ContainsKey(path)); }
            catch (Exception e) { warn($"配方 {path} 未应用：{e.Message}"); }
        // Creation order must not depend on filesystem enumeration or translated filenames.
        if (initial && custom.Count > 0 && Entries.Count == Recipes.recipes.Count)
            SetOrder(Entries.Where(e => !e.Custom).Concat(Entries.Where(e => e.Custom).OrderBy(e => e.Key, StringComparer.Ordinal)).ToList());
        UpdateAvailability();
    }

    private void UpdateAvailability()
    {
        craftable.Clear();
        foreach (var entry in Entries)
            if (!entry.Disabled && !entry.Target.result.isLiquid) craftable.Add(entry.Target.result.id);
        foreach (var slot in tree.Products)
        {
            var product = slot.Value;
            if (!Item.GlobalItems.ContainsKey(product.Id) || craftable.Contains(product.Id)) { empty.Remove(slot.Key); continue; }
            if (!empty.TryGetValue(slot.Key, out var placeholder))
                empty[slot.Key] = placeholder = new RecipeEntry { Path = slot.Key, Product = product, Title = product.Name ?? product.Id };
            UpdateNote(placeholder);
        }
    }

    private void UpdateNote(RecipeEntry slot)
    {
        slot.Note = files.TryGetValue(slot.Path, out var file) && file.Contains("$item")
            ? (string)file.Raw("$item")["note"] : null;
        slot.Search = string.Join(" ", slot.Title, slot.Product.Id, slot.Product.Mod, slot.Product.ModId, slot.Note, "暂无配方");
    }

    internal void Refresh(string path, bool hot = true)
    {
        if (!groups.ContainsKey(path)) return;
        Commit(path, new JsonCatalog<RecipeRow>(path), hot);
    }

    private void Commit(string path, JsonCatalog<RecipeRow> file, bool hot, string editedKey = null)
    {
        var group = groups[path];
        var pending = new List<Action>();
        var additions = new List<RecipeEntry>();
        foreach (var entry in group)
        {
            if (editedKey != null && entry.Key != editedKey) continue;
            if (entry.Custom && !file.Contains(entry.Key))
            {
                pending.Add(() => entry.Disabled = true);
                continue;
            }
            var row = file.GetOrAdd(entry.Key, entry.Original);
            var baseline = hot ? entry.Snapshot() : entry.Original;
            if (JsonConvert.SerializeObject(row) != JsonConvert.SerializeObject(baseline))
            {
                pending.Add(row.Prepare(entry.Target, Exists, qualities.Contains, entry.Custom ? null : entry.Original));
                pending.Add(() => entry.Disabled = row.Disabled);
            }
        }
        foreach (var key in file.Keys.Where(RecipeEntry.IsCustomKey))
        {
            if (custom.TryGetValue(key, out var existing))
            {
                Check.Require(existing.Path == path, "自定义配方 ID 与其他文件重复：" + key);
                continue;
            }
            Check.Require(key.Length <= 100 && key.Length > RecipeEntry.Prefix.Length, "无效自定义配方 ID");
            var row = file.GetOrAdd(key, null);
            var target = new Recipe();
            if (Enum.TryParse<Recipes.RecipeCategory>(row.Category, true, out var category) &&
                Entries.Any(e => e.Target.category == category)) target.category = category;
            pending.Add(row.Prepare(target, Exists, qualities.Contains));
            additions.Add(new RecipeEntry { Key = key, Path = path, Original = row, Target = target, Disabled = row.Disabled });
        }
        Check.Require(Recipes.recipes.Count + additions.Count <= ushort.MaxValue, "配方数量达到游戏上限。");
        if (tree.Products.TryGetValue(path, out var product)) RecipeMarker.Ensure(file, product);
        file.SaveIfChanged();
        foreach (var apply in pending) apply();
        foreach (var entry in additions)
        {
            entry.Target.index = Recipes.recipes.Count;
            Recipes.recipes.Add(entry.Target);
            known.Add(entry.Target);
            custom.Add(entry.Key, entry);
            group.Add(entry);
            Entries.Add(entry);
        }
        foreach (var entry in group) entry.UpdateLabel();
        files[path] = file;
        if (hot && pending.Count != 0) UpdateAvailability();
        else if (hot && empty.TryGetValue(path, out var slot)) UpdateNote(slot);
    }

    private static bool Exists(string id, bool liquid) => liquid ? Liquids.Registry?.ContainsKey(id) == true : Item.GlobalItems.ContainsKey(id);

    internal RecipeRow NewDraft(RecipeEntry source)
    {
        if (source.Target != null)
        {
            var row = source.Snapshot();
            row.Disabled = false;
            return row;
        }
        return new RecipeRow { ResultId = source.Product.Id, Mod = source.Product.Mod, ModId = source.Product.ModId,
            Amount = 1, ResultCondition = 1, Category = "Materials", Ingredients = new List<MaterialRow>
            { new MaterialRow { ItemId = "", MinimumCondition = 1, DestroyItem = true, IgnoredId = source.Product.Id } } };
    }

    internal static RecipeRow NewBlankDraft() => new()
    {
        ResultId = "",
        Amount = 1,
        ResultCondition = 1,
        Category = "Materials",
        Ingredients = new List<MaterialRow>
        {
            new MaterialRow { ItemId = "", MinimumCondition = 0, DestroyItem = true }
        }
    };

    internal RecipeEntry AddBlank(RecipeRow row)
    {
        Check.Require(row != null && !string.IsNullOrWhiteSpace(row.ResultId), "请填写产物 ID。");
        row.ResultId = row.ResultId.Trim();
        Check.Require(Exists(row.ResultId, row.IsLiquid), "找不到产物：" + row.ResultId);
        var target = Display.FirstOrDefault(e => e.ResultId == row.ResultId && e.Liquid == row.IsLiquid);
        if (target == null)
            target = Removed.FirstOrDefault(e => e.ResultId == row.ResultId && e.Liquid == row.IsLiquid);
        JsonCatalog<RecipeRow> file = null;
        Check.Require(target != null && files.TryGetValue(target.Path, out file), "找不到该产物的配方文件，请先热重载。");
        row.Mod = target.Product?.Mod ?? target.Original?.Mod ?? row.ResultId;
        row.ModId = target.Product?.ModId ?? target.Original?.ModId;
        string key = RecipeEntry.Prefix + DateTime.UtcNow.Ticks.ToString("D19", CultureInfo.InvariantCulture) + ":" + Guid.NewGuid().ToString("N");
        row.Disabled = false;
        Commit(target.Path, file.Stage(key, row, true), true, key);
        return custom[key];
    }

    internal RecipeEntry Add(RecipeEntry source, RecipeRow row)
    {
        Check.Require(Display.Contains(source) && row.ResultId == source.ResultId && row.IsLiquid == source.Liquid,
            "新增配方必须属于所选物品，请重新选择。");
        Check.Require(files.TryGetValue(source.Path, out var file), "请先修复此配方文件并热重载。");
        string key = RecipeEntry.Prefix + DateTime.UtcNow.Ticks.ToString("D19", CultureInfo.InvariantCulture) + ":" + Guid.NewGuid().ToString("N");
        row.Disabled = false;
        Commit(source.Path, file.Stage(key, row, true), true, key);
        return custom[key];
    }

    internal void SetDeleted(RecipeEntry entry, bool deleted)
    {
        Check.Require(entry?.Target != null && Entries.Contains(entry), "配方已变更，请重新选择。");
        var row = entry.Snapshot();
        row.Disabled = deleted;
        Save(entry, row);
    }

    internal void Save(RecipeEntry entry, RecipeRow row)
    {
        Check.Require(entry?.Target != null, "占位文件不是制作配方。");
        Check.Require(Recipes.recipes.Contains(entry.Target), "配方表已刷新，请重新进入世界。");
        Check.Require(files.TryGetValue(entry.Path, out var file), "请先修复此配方文件并热重载。");
        Commit(entry.Path, file.Stage(entry.Key, row, false), true, entry.Key);
    }
}
