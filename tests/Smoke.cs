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
            else if (args.Length == 2 && args[0] == "--upgrade-folders") UpgradeFolders(Path.GetFullPath(args[1]));
            else if (args.Length == 2 && args[0] == "--verify-installed") VerifyInstalled(Path.GetFullPath(args[1]));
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

    private static void UpgradeFolders(string dll)
    {
        if (!File.Exists(dll) || Path.GetFileName(dll) != "ModifyItemAttributes.dll") throw new FileNotFoundException(dll);
        var errors = new List<string>();
        var tree = new ConfigTree(ConfigTree.BesidePlugin(dll), errors.Add);
        if (errors.Count != 0) throw new InvalidDataException(string.Join("; ", errors.Take(3)));
        foreach (var pair in tree.Products)
        {
            var file = new JsonCatalog<RecipeRow>(pair.Key);
            RecipeMarker.Ensure(file, pair.Value);
            file.SaveIfChanged();
        }
        VerifyInstalled(dll);
    }

    private static void VerifyInstalled(string dll)
    {
        if (!File.Exists(dll)) throw new FileNotFoundException(dll);
        string root = ConfigTree.BesidePlugin(dll);
        var items = new Dictionary<string, ItemInfo>();
        var covered = new HashSet<string>();
        var withRecipe = new HashSet<string>();
        var markers = new HashSet<string>();
        var expected = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int recipeCount = 0, files = 0;
        foreach (string path in Directory.EnumerateFiles(Path.Combine(root, "Attributes"), "*.json", SearchOption.AllDirectories))
        {
            var row = new JsonCatalog<ItemRow>(path, "item").GetOrAdd("item", null);
            items.Add(row.Id, new ItemInfo { fullName = row.Name, weight = row.Weight ?? 0 });
            expected.Add(Path.Combine(root, "Recipes", Path.GetFileName(Path.GetDirectoryName(path)), Path.GetFileName(path)), row.Id);
        }
        foreach (string path in Directory.EnumerateFiles(Path.Combine(root, "Recipes"), "*.json", SearchOption.AllDirectories))
        {
            var source = new JsonCatalog<RecipeRow>(path);
            files++;
            if (source.Contains("$item"))
            {
                var marker = source.Raw("$item");
                if (expected[path] != (string)marker["id"] || (bool?)marker["placeholder"] != true || marker["recipe"]?.Type != JTokenType.Null)
                    throw new InvalidDataException(path);
                markers.Add(expected[path]);
                covered.Add(expected[path]);
            }
            foreach (string key in source.Keys)
            {
                var row = source.GetOrAdd(key, null);
                if (string.IsNullOrWhiteSpace(row.ResultId)) throw new InvalidDataException(path);
                if (!row.IsLiquid)
                {
                    withRecipe.Add(row.ResultId);
                    if (expected.TryGetValue(path, out var id) && id == row.ResultId) covered.Add(id);
                }
                recipeCount++;
            }
        }
        Expect(covered.SetEquals(items.Keys) && expected.Keys.All(File.Exists), $"paired item paths and IDs: {covered.Count} of {items.Count}");
        Expect(items.Keys.Except(withRecipe).All(markers.Contains), $"no recipe: {items.Keys.Except(withRecipe).Count()}, markers: {markers.Count}, other-source matches: {markers.Count(withRecipe.Contains)}");
        Expect(items.Count > 0 && recipeCount > 0, $"installed JSON: {items.Count} items, {recipeCount} recipes in {files} files");
        var strings = new Dictionary<string, string>();
        Locale.currentLang = new Language { other = strings };
        var courses = TutorialHandler.availableCourses;
        var warnings = new List<string>();
        int added = ItemLessons.Sync(items, strings, courses, warnings.Add);
        Expect(warnings.Count == 0 && added > 0 && !ItemLessons.Ids.Contains("bandage") && ItemLessons.Ids.All(id =>
            Locale.GetTutorial(ItemLessons.Prefix + id) == strings["tut" + ItemLessons.Prefix + id]),
            $"native courses + empty test language: {items.Count - added} already covered, {added} generated and resolved");
        Expect(ItemLessons.Sync(items, strings, courses, warnings.Add) == 0 && courses.Count(c => c.type == typeof(ItemGuideCourse)) == 1,
            "second scan: zero duplicates and one guide course");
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
        EnglishFolders(Path.Combine(dir, "upgrade"));
        TutorialTest(dir);
        var option = ModSettings.DebugOption(_ => { });
        var validate = typeof(CUCoreLib.Registries.ModOptionsRegistry).GetMethod("Validate",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
        object Property(string name) => typeof(ModOptionDefinition).GetProperty(name,
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public).GetValue(option);
        Expect(validate.Invoke(null, new object[] { option }) == null && Property("CustomTab") != null &&
            !(bool)Property("BoolDefault") && (bool)Property("IsLocal"),
            "CCL accepts local debug option and custom tab with debug off");
        Items(Path.Combine(dir, "items.json"));
        PlaceholderTest(Path.Combine(dir, "placeholder"));
        RecipesTest(Path.Combine(dir, "recipes.json"));
        Console.WriteLine($"{passed} checks passed");
    }

    private static void EnglishFolders(string root)
    {
        const string item = "{\"id\":\"pack\",\"weight\":1.25,\"custom\":true}";
        const string recipe = "{\"pack:0123456789abcdef01234567\":{\"resultId\":\"pack\",\"amount\":3}}";
        string name = Path.Combine("测试模组", "测试背包.json");
        foreach (string old in new[] { "属性", "配方" })
        {
            Directory.CreateDirectory(Path.Combine(root, old, "测试模组"));
            File.WriteAllText(Path.Combine(root, old, name), old == "属性" ? item : recipe);
        }
        var warnings = new List<string>();
        _ = new ConfigTree(root, warnings.Add);
        _ = new ConfigTree(root, warnings.Add);
        Expect(File.ReadAllText(Path.Combine(root, "Attributes", name)) == item &&
            File.ReadAllText(Path.Combine(root, "Recipes", name)) == recipe, "English migration preserves child names and JSON contents");
        Expect(warnings.Count == 0 && Directory.GetDirectories(root).Length == 2 && !Directory.Exists(Path.Combine(root, "属性")) &&
            !Directory.Exists(Path.Combine(root, "配方")), "reload does not recreate Chinese directories");
    }

    private static void TutorialTest(string dir)
    {
        string plugin = Path.Combine(dir, "插件目录", "ModifyItemAttributes.dll");
        var root = ConfigTree.BesidePlugin(plugin);
        Expect(root == Path.GetDirectoryName(plugin), "data root is the DLL parent, not config or working directory");
        var errors = new List<string>();
        var tree = new ConfigTree(root, errors.Add);
        var sample = new ItemRow { Id = "addon", Name = "测试背包", ModId = "addon.test", Mod = "测试模组" };
        var path = tree.ItemPath(sample);
        Expect(path == Path.Combine(root, "Attributes", "测试模组", "测试背包.json") && Directory.Exists(Path.Combine(root, "Recipes")), "DLL sibling layout");
        var courses = TutorialHandler.availableCourses;
        int originalCount = courses.Count;
        var language = new Dictionary<string, string> { ["tutitem.existing"] = "existing guide" };
        Locale.currentLang = new Language { other = language };
        var items = new Dictionary<string, ItemInfo>
        {
            ["bandage"] = new ItemInfo(), ["existing"] = new ItemInfo(),
            ["addon"] = new CustomItemInfo { fullName = "测试背包", description = "收纳材料" }
        };
        int Sync() => ItemLessons.Sync(items, language, courses, errors.Add);
        int added = Sync();
        if (errors.Count > 0) throw new Exception(string.Join("; ", errors));
        Expect(added == 1 && ItemLessons.Ids.SequenceEqual(new[] { "addon" }) && language["tutitem.existing"] == "existing guide", "skip native bandage and existing tutorial entries");
        Expect(courses.Count == originalCount + 1 && courses.Last().type == typeof(ItemGuideCourse) &&
            Locale.GetOther(courses.Last().localeName) == "物品教程" && Locale.GetTutorial(ItemLessons.Prefix + "addon") == "收纳材料", "game course registry and Locale.GetTutorial resolve new item");
        items.Add("late", new CustomItemInfo { fullName = "新物品" });
        Expect(Sync() == 1 && Sync() == 0 && courses.Count == originalCount + 1 && ItemLessons.Ids.Contains("late"), "late item added once without duplicate courses");
        Expect(ItemLessons.Details("addon", items["addon"], Array.Empty<Recipe>()).Contains("收纳材料"), "lesson displays registered item instructions");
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

    private static void PlaceholderTest(string root)
    {
        var errors = new List<string>();
        var tree = new ConfigTree(root, errors.Add);
        Item.GlobalItems = new Dictionary<string, ItemInfo> { ["milk"] = new ItemInfo { fullName = "牛奶盒" } };
        var row = ItemRow.Capture("milk", Item.GlobalItems["milk"], null, "milk", null);
        var attr = new JsonCatalog<ItemRow>(tree.ItemPath(row), row.Id);
        attr.GetOrAdd(row.Id, row);
        attr.SaveIfChanged();
        var catalog = new RecipeCatalog(tree);
        Recipes.recipes = new List<Recipe>();
        catalog.Load(Recipes.recipes, errors.Add);
        var slot = catalog.Display.Single();
        var path = Path.Combine(root, "Recipes", "原版", "牛奶盒.json");
        var marker = JObject.Parse(File.ReadAllText(path));
        Expect(slot.Path == path && slot.Target == null && catalog.Entries.Count == 0 && Recipes.recipes.Count == 0 &&
            (string)marker["$item"]["id"] == "milk" && marker["$item"]["recipe"].Type == JTokenType.Null, "placeholder is searchable but never craftable");
        Reject<InvalidDataException>(() => catalog.Save(slot, new RecipeRow()), "cannot save an empty slot as a recipe");
        marker["$item"]["note"] = "测试备注";
        File.WriteAllText(path, marker.ToString());
        catalog.Refresh(path);
        Expect(catalog.Paths.Contains(path) && slot.Search.Contains("测试备注") && Recipes.recipes.Count == 0, "placeholder note hot reload");
        var milk = new Recipe { result = new RecipeResult { id = "milk", isLiquid = true }, items = new List<RecipeItem>() };
        Recipes.recipes.Add(milk);
        catalog.Load(Recipes.recipes, errors.Add);
        Expect(catalog.Display.Count() == 2 && catalog.Entries.Count == 1 && catalog.Entries.Single().Target == milk,
            "same-ID liquid coexists with non-craftable item placeholder");
        Recipes.recipes.Add(new Recipe { result = new RecipeResult { id = "milk" }, items = new List<RecipeItem>() });
        catalog.Load(Recipes.recipes, errors.Add);
        var updated = new JsonCatalog<RecipeRow>(path);
        Expect(errors.Count == 0 && !updated.Contains("$item") && updated.Keys.Count() == 2 && catalog.Display.All(e => e.Target != null),
            "late registration replaces only the placeholder");
        var again = new RecipeCatalog(new ConfigTree(root, errors.Add));
        again.Load(Recipes.recipes, errors.Add);
        Expect(errors.Count == 0 && again.Display.Count() == 2 && again.Paths.Single() == path, "no duplicate markers or paths after restart");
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
        int before = catalog.Entries.Count;
        var late = new Recipe { result = new RecipeResult { id = "newitem" }, items = new List<RecipeItem> { new RecipeItem { specific = true, specificId = "rope" } } };
        Item.GlobalItems["newitem"] = new ItemInfo { fullName = "新增物品" };
        Recipes.recipes.Add(late);
        catalog.Load(Recipes.recipes, errors.Add);
        catalog.Load(Recipes.recipes, errors.Add);
        Expect(catalog.Entries.Count == before + 1 && File.Exists(Path.Combine(root, "Recipes", "原版", "新增物品.json")), "late recipe generated once without re-keying existing edits");
    }
}
