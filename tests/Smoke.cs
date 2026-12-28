using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CUCoreLib.Data;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ModifyItemAttributes;

internal static class Smoke
{
    private static int passed;

    private static void Expect(bool result, string what)
    {
        if (!result) throw new Exception(what);
        Console.WriteLine("PASS " + what);
        passed++;
    }

    private static void Reject<T>(Action action, string what) where T : Exception
    {
        try { action(); }
        catch (T) { Expect(true, what); return; }
        throw new Exception("Expected rejection: " + what);
    }

    private static int Main(string[] args)
    {
        try
        {
            if (args.Length == 2 && args[0] == "--migrate") Migrate(Path.GetFullPath(args[1]));
            else Run();
            return 0;
        }
        catch (Exception ex)
        {
            for (; ex != null; ex = ex.InnerException)
            {
                Console.Error.WriteLine(ex.GetType().FullName);
                Console.Error.WriteLine(ex.Message);
                Console.Error.WriteLine(ex.StackTrace);
            }
            return 1;
        }
    }

    private static void Migrate(string dir)
    {
        var errors = new List<string>();
        var tree = new ConfigTree(dir, errors.Add);
        tree.ImportLegacy(errors.Add);
        var index = new ConfigTree(dir, errors.Add);
        var oldItems = new JsonCatalog<ItemRow>(Path.Combine(dir, "items.json"));
        var oldRecipes = new JsonCatalog<RecipeRow>(Path.Combine(dir, "recipes.json"));
        foreach (var id in oldItems.Keys)
        {
            var path = index.ItemPath(oldItems.GetOrAdd(id, null));
            if (!JToken.DeepEquals(oldItems.Raw(id), new JsonCatalog<ItemRow>(path, id).Raw(id))) errors.Add(id);
        }
        foreach (var key in oldRecipes.Keys)
        {
            var path = index.RecipePath(key, null, oldRecipes.GetOrAdd(key, null));
            if (!JToken.DeepEquals(oldRecipes.Raw(key), new JsonCatalog<RecipeRow>(path).Raw(key))) errors.Add(key);
        }
        Expect(errors.Count == 0, $"verified {oldItems.Keys.Count()} items and {oldRecipes.Keys.Count()} recipes: " + string.Join(";", errors.Take(5)));
        foreach (string kind in new[] { ConfigTree.Attributes, ConfigTree.Formulas })
            foreach (var folder in Directory.GetDirectories(Path.Combine(dir, kind)))
                Console.WriteLine($"{kind}/{Path.GetFileName(folder)}: {Directory.GetFiles(folder, "*.json").Length}");
    }

    private static void Run()
    {
        var dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "cases", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var option = ModSettings.DebugOption(_ => { });
        var validate = typeof(CUCoreLib.Registries.ModOptionsRegistry).GetMethod("Validate",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
        object Property(string name) => typeof(ModOptionDefinition).GetProperty(name,
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public).GetValue(option);
        Expect(validate.Invoke(null, new object[] { option }) == null && Property("CustomTab") != null &&
            !(bool)Property("BoolDefault") && (bool)Property("IsLocal"),
            "CCL accepts local debug option and custom tab with debug off");
        Items(Path.Combine(dir, "items.json"));
        RecipesTest(Path.Combine(dir, "recipes.json"));
        Console.WriteLine($"{passed} checks passed");
    }

    private static void Items(string path)
    {
        var info = new ItemInfo { weight = 1.5f, fullName = "测试" };
        var row = ItemRow.Capture("plain", info, null, "plain", null);
        var file = new JsonCatalog<ItemRow>(path);
        file.GetOrAdd("plain", row);
        file.SaveIfChanged();
        var json = JObject.Parse(File.ReadAllText(path));
        Expect(json["plain"]["capacity"].Type == JTokenType.Null && json["plain"]["insulation"].Type == JTokenType.Null &&
            json["plain"]["decayMinutes"].Type == JTokenType.Null && (string)json["plain"]["mod"] == "plain", "null and fallback id");
        json["plain"]["weight"] = 0;
        json["plain"]["decayMinutes"] = 20;
        json["plain"]["other"] = true;
        File.WriteAllText(path, json.ToString());
        file = new JsonCatalog<ItemRow>(path);
        var modified = file.GetOrAdd("plain", row);
        modified.Apply(info, row);
        Expect(info.weight == 0 && info.rotSpeed == 1.666f / 20, "zero weight and effective decay speed");
        modified.Weight = -1;
        Reject<InvalidDataException>(() => modified.Apply(info, row), "reject invalid weight");
        var custom = new CustomItemInfo { Container = new ContainerProperties { Capacity = 6, MaxWeightPerItem = 4, EncumbranceReduction = .8f } };
        ((ItemInfo)custom).wearable = true;
        var bag = ItemRow.Capture("kit", custom, "kit.mod", "Kit", custom.Container);
        Expect(bag.EncumbranceReductionPercent == 20 && bag.Insulation == 0, "CCL container and zero wearable insulation");
        file.GetOrAdd("kit", bag);
        file.SaveIfChanged();
        var update = new ItemRow { Id = "kit", Insulation = .7f, WearSlotId = "newslot", Capacity = 96,
            MaxWeightPerItem = 19, EncumbranceReductionPercent = 75 };
        update.Apply(custom, bag);
        update.ApplyBag(custom.Container, bag);
        Expect(custom.Container.Capacity == 96 && custom.Container.MaxWeightPerItem == 19 && custom.Container.EncumbranceReduction == .25f &&
            custom.wearSlotId == "newslot" && custom.wearableIsolation == .7f, "wear slot, capacity, reduction and insulation");
        Expect(File.Exists(path + ".bak") && (bool)JObject.Parse(File.ReadAllText(path))["plain"]["other"], "backup and unknown fields");
        File.AppendAllText(path, " ");
        Reject<IOException>(() => file.SaveRow("kit", bag), "external edits are not overwritten");
        File.WriteAllText(path, "{ \"x\": 1, \"x\": 2 }");
        Reject<JsonReaderException>(() => new JsonCatalog<ItemRow>(path), "reject duplicate keys");
        File.WriteAllText(path, "{");
        Reject<JsonReaderException>(() => new JsonCatalog<ItemRow>(path), "reject broken files");
    }

    private static void RecipesTest(string path)
    {
        Recipes.SetUpRecipes();
        var all = Recipes.recipes;
        Expect(all.Count > 10, "game initialized " + all.Count + " vanilla recipes");
        Item.GlobalItems = new Dictionary<string, ItemInfo>();
        foreach (var recipe in all)
        {
            Item.GlobalItems[recipe.result.id] = new ItemInfo();
            foreach (var m in recipe.items.Where(i => i.specific)) Item.GlobalItems[m.specificId] = new ItemInfo();
            var data = RecipeRow.Capture(recipe, null, recipe.result.id);
            var copy = new Recipe();
            data.Prepare(copy, (_, _) => true, _ => true)();
            var next = RecipeRow.Capture(copy, null, recipe.result.id);
            if (data.Key() != next.Key()) throw new Exception("Mismatch: " + recipe.result.id);
        }
        Expect(all.Any(r => r.items.Any(i => i.isLiquid)) && all.Any(r => r.items.Any(i => !i.specific)), "liquid and quality recipes round-trip");
        var errors = new List<string>();
        var root = Path.Combine(Path.GetDirectoryName(path), "split");
        var tree = new ConfigTree(root, errors.Add);
        var catalog = new RecipeCatalog(tree);
        catalog.Load(all, errors.Add);
        Expect(catalog.Entries.Count == all.Count && errors.Count == 0 && catalog.Paths.Sum(p => JObject.Parse(File.ReadAllText(p)).Count) == all.Count, "independent keys for all recipes");
        var entry = catalog.Entries.First(e => !e.Target.result.isLiquid && e.Target.items.All(i => !i.isLiquid));
        path = entry.Path;
        var draft = entry.Snapshot();
        var amount = entry.Target.result.amount;
        var index = entry.Target.index;
        entry.Target.hasMadeBefore = true;
        draft.Amount = amount + 1;
        draft.Ingredients.Add(new MaterialRow { ItemId = "bad-id", MinimumCondition = .25f });
        Reject<InvalidDataException>(() => catalog.Save(entry, draft), "invalid ingredient rejected before write");
        Expect(entry.Target.result.amount == amount && !File.Exists(path + ".bak"), "failed save leaves game and disk unchanged");
        draft.Ingredients.RemoveAt(draft.Ingredients.Count - 1);
        catalog.Save(entry, draft);
        Expect(entry.Target.result.amount == amount + 1 && entry.Target.index == index && entry.Target.hasMadeBefore, "live save retains progress and index");
        var live = new LiveFiles(catalog.Paths);
        var disk = JObject.Parse(File.ReadAllText(path));
        disk[entry.Key]["amount"] = amount + 20;
        File.WriteAllText(path, disk.ToString());
        Expect(!live.Poll(1000).Any() && live.Poll(1000).Single() == path, "debounced external change detection");
        catalog.Refresh(path);
        Expect(entry.Target.result.amount == amount + 20, "hot reload applies to existing game recipe");
        File.WriteAllText(path, "{");
        Reject<JsonReaderException>(() => catalog.Refresh(path), "bad hot reload rejected");
        Expect(entry.Target.result.amount == amount + 20, "bad reload retains active recipe");
        File.WriteAllText(path, disk.ToString());
        catalog.Refresh(path);
        catalog.Save(entry, draft);
        Recipes.SetUpRecipes();
        Recipes.recipes.Reverse();
        catalog = new RecipeCatalog(new ConfigTree(root, errors.Add));
        catalog.Load(Recipes.recipes, errors.Add);
        Expect(errors.Count == 0 && catalog.Entries.Single(e => e.Key == entry.Key).Target.result.amount == amount + 1,
            "saved change follows original recipe across reordering: " + string.Join(";", errors));
    }
}
