using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using BepInEx.Bootstrap;
using CUCoreLib.Data;
using CUCoreLib.Registries;
using UnityEngine;

namespace ModifyItemAttributes;

internal static class Origin
{
    internal static string Name(string guid, string fallback) =>
        string.IsNullOrWhiteSpace(guid) ? fallback :
        Chainloader.PluginInfos.TryGetValue(guid, out var plugin) && !string.IsNullOrWhiteSpace(plugin.Metadata.Name)
            ? plugin.Metadata.Name : guid;
}

internal sealed class ItemRow
{
    internal ItemRow Copy() => (ItemRow)MemberwiseClone();

    public string Id, Name, Mod, ModId, Category;
    public float? Weight, DecayMinutes, RotSpeed, LiquidCapacity;
    public bool? ScaleWeightWithCondition, Wearable, WearableCanBeHeld;
    public string WearSlotId, DesiredWearLimb;
    public float? Insulation, Armor, HitDurabilityLossMultiplier, JumpHeightMultChange;
    public float? Capacity, MaxWeightPerItem, EncumbranceReductionPercent;
    public int? Value;
    public bool? Combineable, Untradeable;

    internal static ItemRow Capture(string id, ItemInfo info, string guid, string owner, ContainerProperties bag)
    {
        var liquid = info as LiquidItemInfo;
        return new ItemRow
        {
            Id = id, Name = info.fullName, Mod = owner, ModId = guid, Category = info.category,
            Weight = info.weight, ScaleWeightWithCondition = info.scaleWeightWithCondition,
            DecayMinutes = info.decayMinutes > 0 ? info.decayMinutes : null,
            RotSpeed = info.rotSpeed != 0 ? info.rotSpeed : null,
            LiquidCapacity = liquid?.capacity > 0 ? liquid.capacity : null,
            Wearable = info.wearable, WearableCanBeHeld = info.wearable ? info.wearableCanBeHeld : null,
            WearSlotId = EmptyToNull(info.wearSlotId), DesiredWearLimb = EmptyToNull(info.desiredWearLimb),
            Insulation = info.wearable ? info.wearableIsolation : null,
            Armor = info.wearable ? info.wearableArmor : null,
            HitDurabilityLossMultiplier = info.wearable ? info.wearableHitDurabilityLossMultiplier : null,
            JumpHeightMultChange = info.wearable ? info.jumpHeightMultChange : null,
            Capacity = bag?.Capacity, MaxWeightPerItem = bag?.MaxWeightPerItem,
            EncumbranceReductionPercent = bag == null ? null : (float)Math.Round((1d - bag.EncumbranceReduction) * 100, 5),
            Value = info.value, Combineable = info.combineable, Untradeable = info.untradeable
        };
    }

    private static string EmptyToNull(string s) => string.IsNullOrWhiteSpace(s) ? null : s;

    internal void Validate(ItemRow original)
    {
        Check.Require(Id == original.Id, "请勿修改物品 id。");
        Check.Range(Weight, "重量", original.Weight < 0 ? float.MinValue : 0);
        Check.Range(DecayMinutes, "腐坏分钟数", 0, 1e9f);
        if (DecayMinutes > 0) Check.Range(1.666f / DecayMinutes, "腐坏速度");
        Check.Range(RotSpeed, "腐坏速度", float.MinValue);
        Check.Range(Capacity, "容量");
        Check.Range(MaxWeightPerItem, "单件重量上限");
        Check.Range(LiquidCapacity, "液体容量");
        if (EncumbranceReductionPercent != original.EncumbranceReductionPercent)
            Check.Range(EncumbranceReductionPercent, "负重减免百分比", 0, 100);
        Check.Range(Insulation, "保温", float.MinValue);
        Check.Range(Armor, "护甲", float.MinValue);
        Check.Range(HitDurabilityLossMultiplier, "受击耐久倍率", float.MinValue);
        Check.Range(JumpHeightMultChange, "跳跃倍率", float.MinValue);
        if (Wearable == true && original.Wearable != true)
            Check.Require(EmptyToNull(WearSlotId) != null && EmptyToNull(DesiredWearLimb) != null, "新增穿戴属性需要槽位和部位。");
    }

    internal void Apply(ItemInfo info, ItemRow original)
    {
        Validate(original);
        info.weight = Weight ?? original.Weight.Value;
        info.scaleWeightWithCondition = ScaleWeightWithCondition ?? original.ScaleWeightWithCondition.Value;
        info.decayMinutes = original.DecayMinutes ?? 0;
        info.rotSpeed = original.RotSpeed ?? 0;
        if (DecayMinutes.HasValue && DecayMinutes != original.DecayMinutes)
        {
            info.decayMinutes = DecayMinutes.Value;
            info.rotSpeed = info.decayMinutes > 0 ? 1.666f / info.decayMinutes : 0;
        }
        else if (RotSpeed.HasValue && RotSpeed != original.RotSpeed) info.rotSpeed = RotSpeed.Value;
        if (info is LiquidItemInfo liquid && original.LiquidCapacity.HasValue)
            liquid.capacity = LiquidCapacity > 0 ? LiquidCapacity.Value : original.LiquidCapacity.Value;
        info.wearable = Wearable ?? original.Wearable.Value;
        info.wearableCanBeHeld = WearableCanBeHeld ?? original.WearableCanBeHeld ?? false;
        info.wearSlotId = EmptyToNull(WearSlotId) ?? original.WearSlotId;
        info.desiredWearLimb = EmptyToNull(DesiredWearLimb) ?? original.DesiredWearLimb;
        info.wearableIsolation = Insulation ?? original.Insulation ?? 0;
        info.wearableArmor = Armor ?? original.Armor ?? 0;
        info.wearableHitDurabilityLossMultiplier = HitDurabilityLossMultiplier ?? original.HitDurabilityLossMultiplier ?? 0;
        info.jumpHeightMultChange = JumpHeightMultChange ?? original.JumpHeightMultChange ?? 0;
        info.value = Value ?? original.Value.Value;
        info.combineable = Combineable ?? original.Combineable.Value;
        info.untradeable = Untradeable ?? original.Untradeable.Value;
    }

    internal void ApplyBag(ContainerProperties bag, ItemRow original)
    {
        bag.Capacity = Capacity ?? original.Capacity.Value;
        bag.MaxWeightPerItem = MaxWeightPerItem ?? original.MaxWeightPerItem.Value;
        bag.EncumbranceReduction = 1f - (EncumbranceReductionPercent ?? original.EncumbranceReductionPercent.Value) / 100f;
    }
}

internal sealed class ItemCatalog
{
    private readonly Dictionary<string, ContainerProperties> bags = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ContainerProperties> definitions = new(StringComparer.Ordinal);
    private readonly ConditionalWeakTable<ItemInfo, ItemRow> originals = new();

    private readonly Dictionary<string, Action> reload = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, JsonCatalog<ItemRow>> files = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ItemRow> defaults = new(StringComparer.Ordinal);
    internal ItemRow Original(string id) => defaults.TryGetValue(id, out var original) ? original : null;
    internal string PathFor(string id) => files.TryGetValue(id, out var file) ? file.PathName : null;
    internal ItemRow Draft(string id) => files.TryGetValue(id, out var file) ? file.GetOrAdd(id, null) : null;
    internal string Save(ItemRow row)
    {
        Check.Require(row != null && files.ContainsKey(row.Id) && defaults.ContainsKey(row.Id), "此物品的属性未加载。");
        var file = files[row.Id];
        row.Validate(defaults[row.Id]);
        Check.Require(!row.LiquidCapacity.HasValue || row.LiquidCapacity > 0, "液体容量必须大于 0。");
        file.SaveRow(row.Id, row);
        Refresh(file.PathName);
        return file.PathName;
    }
    internal IEnumerable<string> Paths => reload.Keys;
    internal void Refresh(string path)
    {
        if (reload.TryGetValue(path, out var load)) load();
    }

    internal void Load(ConfigTree tree, IEnumerable<KeyValuePair<string, ItemInfo>> gameItems, Action<string> warn, bool append = false, bool remote = false)
    {
        if (!append) { bags.Clear(); definitions.Clear(); reload.Clear(); files.Clear(); defaults.Clear(); }
        foreach (var pair in gameItems.OrderBy(x => x.Key, StringComparer.Ordinal))
        {
            var id = pair.Key;
            var info = pair.Value;
            if (info == null) continue;
            try
            {
                ItemRegistry.TryGetOwnerModGuid(id, out var guid);
                var bag = ReadBag(id, info);
                if (bag != null) definitions[id] = bag;
                else definitions.Remove(id);
                var original = originals.GetValue(info, i => ItemRow.Capture(id, i, guid, Origin.Name(guid, id), bag));
                if (remote) continue;
                defaults[id] = original;
                var path = tree.ItemPath(original);
                void Read(bool hot)
                {
                    var file = new JsonCatalog<ItemRow>(path, id);
                    var row = file.GetOrAdd(id, original);
                    file.SaveIfChanged();
                    files[id] = file;
                    if (!hot && ReferenceEquals(row, original)) return;
                    row.Apply(info, original);
                    if (bag == null) return;
                    row.ApplyBag(bag, original);
                    bool changed = bag.Capacity != original.Capacity || bag.MaxWeightPerItem != original.MaxWeightPerItem ||
                        row.EncumbranceReductionPercent.HasValue && row.EncumbranceReductionPercent != original.EncumbranceReductionPercent;
                    bags[id] = bag;
                    if (hot && Item.allItems != null)
                        foreach (var item in Item.allItems) if (item && item.id == id) ApplyContainer(item);
                    if (!changed) bags.Remove(id);
                }
                reload[path] = () => Read(true);
                Read(false);
            }
            catch (Exception e) { warn($"物品 {id} 未应用：{e.Message}"); }
        }
        if (bags.Count > 0 && Item.allItems != null)
            foreach (var item in Item.allItems) ApplyContainer(item);
    }

    internal ItemRow[] CaptureActive()
    {
        return Item.GlobalItems.Where(p => p.Value != null).OrderBy(p => p.Key, StringComparer.Ordinal).Select(p =>
        {
            definitions.TryGetValue(p.Key, out var bag);
            if (p.Value is CustomItemInfo custom) bag = custom.Container;
            var row = ItemRow.Capture(p.Key, p.Value, null, null, bag);
            // Send effective values, including zero decay (null means no override on disk).
            row.Name = null;
            row.DecayMinutes = p.Value.decayMinutes;
            row.RotSpeed = p.Value.rotSpeed;
            return row;
        }).ToArray();
    }

    internal Action PrepareRemote(ItemRow[] values)
    {
        var current = CaptureActive().ToDictionary(r => r.Id, StringComparer.Ordinal);
        Check.Require(values != null && values.Length == current.Count, "物品数量与房主不一致");
        var operations = new List<Action>();
        foreach (var row in values)
        {
            Check.Require(row?.Id != null && current.ContainsKey(row.Id), "缺失或重复的物品：" + row?.Id);
            var before = current[row.Id];
            current.Remove(row.Id);
            var info = Item.GlobalItems[row.Id];
            var baseline = originals.TryGetValue(info, out var original) ? original : before;
            row.Validate(baseline);
            Check.Require(row.Weight.HasValue && row.Wearable.HasValue && row.DecayMinutes.HasValue && row.RotSpeed.HasValue &&
                row.LiquidCapacity.HasValue == before.LiquidCapacity.HasValue && row.Capacity.HasValue == before.Capacity.HasValue &&
                row.MaxWeightPerItem.HasValue == row.Capacity.HasValue && row.EncumbranceReductionPercent.HasValue == row.Capacity.HasValue,
                "物品组件不一致：" + row.Id);
            definitions.TryGetValue(row.Id, out var container);
            if (info is CustomItemInfo custom) container = custom.Container;
            operations.Add(() =>
            {
                row.Apply(info, baseline);
                info.decayMinutes = row.DecayMinutes.Value;
                info.rotSpeed = row.RotSpeed.Value;
                info.wearSlotId = row.WearSlotId;
                info.desiredWearLimb = row.DesiredWearLimb;
                if (container == null) return;
                row.ApplyBag(container, before);
                bags[row.Id] = container;
            });
        }
        return () =>
        {
            foreach (var apply in operations) apply();
            if (Item.allItems != null) foreach (var item in Item.allItems) ApplyContainer(item);
        };
    }

    private static ContainerProperties ReadBag(string id, ItemInfo info)
    {
        if (info is CustomItemInfo custom) return custom.Container;
        var prefab = Resources.Load<GameObject>(id);
        if (!prefab || !prefab.TryGetComponent<Container>(out var bag)) return null;
        return new ContainerProperties
        {
            Capacity = bag.maxWeight, MaxWeightPerItem = bag.maxWeightPerItem,
            EncumbranceReduction = bag.encumberanceMult
        };
    }

    internal void ApplyContainer(Item item)
    {
        if (!item || item.id == null || !bags.TryGetValue(item.id, out var settings) ||
            !item.TryGetComponent<Container>(out var bag)) return;
        // Vanilla adds this comparison tolerance in Container.Awake; CCL sets exact values afterwards.
        var tolerance = Item.GlobalItems.TryGetValue(item.id, out var info) && info is CustomItemInfo ? 0f : .001f;
        bag.maxWeight = settings.Capacity + tolerance;
        bag.maxWeightPerItem = settings.MaxWeightPerItem + tolerance;
        bag.encumberanceMult = settings.EncumbranceReduction;
    }
}
