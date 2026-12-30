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
        ConfigTree.UpgradeExisting(ConfigTree.BesidePlugin(dll), errors.Add);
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
        var allRows = new List<RecipeRow>();
        var expected = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int recipeCount = 0, files = 0;
        foreach (string path in Directory.EnumerateFiles(Path.Combine(root, "Attributes"), "*.json", SearchOption.AllDirectories))
        {
            var row = new JsonCatalog<ItemRow>(path, "item").GetOrAdd("item", null);
            var info = new CustomItemInfo();
            if (row.Capacity.HasValue)
                info.Container = new ContainerProperties { Capacity = row.Capacity.Value, MaxWeightPerItem = row.MaxWeightPerItem.Value,
                    EncumbranceReduction = 1f - row.EncumbranceReductionPercent.Value / 100f };
            ((ItemInfo)info).fullName = row.Name;
            ((LiquidItemInfo)info).capacity = row.LiquidCapacity ?? 0;
            row.Apply(info, row);
            items.Add(row.Id, info);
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
                allRows.Add(row);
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
        Item.GlobalItems = items;
        Recipes.recipes = new List<Recipe>();
        Liquids.Registry = new Dictionary<string, LiquidType>();
        foreach (var row in allRows)
        {
            if (row.IsLiquid) Liquids.Registry[row.ResultId] = default;
            foreach (var mat in row.Ingredients.Where(m => m.IsLiquid && m.ItemId != null)) Liquids.Registry[mat.ItemId] = default;
            var recipe = new Recipe { index = Recipes.recipes.Count, category = Enum.Parse<Recipes.RecipeCategory>(row.Category) };
            row.Prepare(recipe, (_, _) => true, _ => true)();
            Recipes.recipes.Add(recipe);
        }
        var catalog = new RecipeCatalog(null);
        catalog.BindRemote(Recipes.recipes);
        var defs = new ItemCatalog();
        var packet = RoomState.Capture(defs, catalog, "full-test", 1);
        var encoded = JsonConvert.SerializeObject(packet);
        JsonConvert.DeserializeObject<RoomState>(encoded).Apply(defs, catalog);
        Expect(Recipes.recipes.Count == recipeCount && JsonConvert.SerializeObject(RoomState.Capture(defs, catalog, "full-test", 1)) == encoded,
            "complete installed data round-trips without adding placeholder recipes");
        var named = allRows.Select((row, index) => (row, index)).Where(x => !string.IsNullOrWhiteSpace(x.row.RecipeName)).ToList();
        Expect(named.All(x => catalog.Entries[x.index].InputLabel == x.row.RecipeName.Trim() &&
            catalog.Entries[x.index].Snapshot().RecipeName == x.row.RecipeName.Trim()),
            $"installed named variants retain their exact input text after snapshot replay: {named.Count}");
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
        PluginLayoutTest(dir);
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
        DurabilityTest(Path.Combine(dir, "durability"));
        AttributePageTest(Path.Combine(dir, "attribute-page"));
        MultipleVariants(Path.Combine(dir, "variants"));
        RoomTest();
        NeiCompatibilityTest(Path.Combine(dir, "nei"));
        ResourcesAndLayoutTest(Path.Combine(dir, "resources"));
        Console.WriteLine($"{passed} checks passed");
    }

    private static void ResourcesAndLayoutTest(string root)
    {
        string projectRoot = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", ".."));
        string langDir = Path.Combine(projectRoot, "Lang");
        using var zhReader = File.OpenText(Path.Combine(langDir, "zh_cn.json"));
        using var enReader = File.OpenText(Path.Combine(langDir, "en_us.json"));
        var langWarnings = new List<string>();
        var zh = MiaText.Read(zhReader, "zh_cn.json", langWarnings.Add);
        var en = MiaText.Read(enReader, "en_us.json", langWarnings.Add);
        Expect(langWarnings.Count == 0 && zh.Count > 80 && zh.Keys.OrderBy(k => k, StringComparer.Ordinal).SequenceEqual(en.Keys.OrderBy(k => k, StringComparer.Ordinal)),
            $"language files zh_cn/en_us share identical {zh.Count} keys with zero warnings");

        var embeddedOnly = MiaText.Load(Path.Combine(root, "missing-dir"));
        Expect(embeddedOnly.Resolve("tab.recipes", true) == "配方编辑" && embeddedOnly.Resolve("tab.recipes", false) == "Recipes",
            "embedded language resources resolve both Chinese and English without loose files");

        Directory.CreateDirectory(Path.Combine(root, "Lang"));
        File.WriteAllText(Path.Combine(root, "Lang", "zh_cn.json"), "{\"tab.recipes\":\"自定义配方页\"}");
        var overrideText = MiaText.Load(root);
        Expect(overrideText.Resolve("tab.recipes", true) == "自定义配方页" && overrideText.Resolve("tab.attributes", true) == "属性设置",
            "loose language file overrides individual keys while falling back to embedded defaults");

        var packWarnings = new List<string>();
        var frames = WorkbenchAssets.ReadLayout(projectRoot, packWarnings.Add);
        Expect(packWarnings.Count == 0 && frames.Count >= 12, $"resourcepacks/default layout loaded {frames.Count} frames cleanly");
        foreach (var pair in frames)
        {
            string pngPath = WorkbenchAssets.LooseTexturePath(projectRoot, pair.Value.ResourcePath);
            var bytes = File.ReadAllBytes(pngPath);
            if (!WorkbenchAssets.IsPng(bytes) || bytes.Length < 24) throw new InvalidDataException("Invalid PNG: " + pngPath);
            int w = (bytes[16] << 24) | (bytes[17] << 16) | (bytes[18] << 8) | bytes[19];
            int h = (bytes[20] << 24) | (bytes[21] << 16) | (bytes[22] << 8) | bytes[23];
            if (!WorkbenchAssets.CanCrop(pair.Value, w, h))
                throw new InvalidDataException($"Frame {pair.Key} exceeds {pngPath} ({w}x{h})");
        }
        Expect(true, "every workbench_gui.json srcRect fits its loose PNG texture");

        var costItem = new MaterialRow { ItemId = "rawcopperore", DurabilityCostPercent = 10 }.Build(0, (_, _) => true, _ => true);
        var costRule = CraftRules.For(costItem);
        var costSpec = NeiSlotBadgeSpec.Create(costRule, "≥10%", 0.1f);
        Expect(costSpec.HasValue && costSpec.Value.PrimaryText == "-10%" && costSpec.Value.IsDurabilityCost && costSpec.Value.SuppressToolCorner,
            "durability-cost ingredient shows compact -10% pill and suppresses misleading tool badge");
        string zhTip = NeiBridge.DescribeDurabilityTooltip("工具／不消耗\n最低耐久：10%", costRule, true);
        Expect(zhTip.Contains("按耐久消耗") && !zhTip.Contains("工具／不消耗") && zhTip.Contains("消耗耐久：10% 最大耐久"),
            "NEI tooltip replaces tool-not-consumed text with durability cost explanation");

        var minAndCost = new MaterialRow { ItemId = "rawcopperore", DurabilityRequiredPercent = 60, DurabilityCostPercent = 20 }.Build(0, (_, _) => true, _ => true);
        var minCostSpec = NeiSlotBadgeSpec.Create(CraftRules.For(minAndCost), "≥60%", 0.6f);
        Expect(minCostSpec.HasValue && minCostSpec.Value.PrimaryText == "≥60%" && minCostSpec.Value.CompactText == "60%" && minCostSpec.Value.IsDurabilityCost && minCostSpec.Value.SuppressToolCorner,
            "higher minimum requirement + cost keeps requirement badge and compact fallback");

        var checkOnly = new MaterialRow { ItemId = "tool", DurabilityRequiredPercent = 30, DurabilityCostPercent = 0 }.Build(0, (_, _) => true, _ => true);
        var checkSpec = NeiSlotBadgeSpec.Create(CraftRules.For(checkOnly), "≥30%", 0.3f);
        Expect(checkSpec.HasValue && checkSpec.Value.PrimaryText == "≥30%" && !checkSpec.Value.IsDurabilityCost && checkSpec.Value.SuppressToolCorner,
            "zero-cost check-only tool keeps numeric badge only and suppresses tool corner");
        var checkNoMin = new MaterialRow { ItemId = "tool", DurabilityCostPercent = 0 }.Build(0, (_, _) => true, _ => true);
        var checkNoMinSpec = NeiSlotBadgeSpec.Create(CraftRules.For(checkNoMin), "工具／不消耗", 0f);
        Expect(checkNoMinSpec.HasValue && checkNoMinSpec.Value.PrimaryText == null && checkNoMinSpec.Value.SuppressToolCorner,
            "zero-cost rule without minimum suppresses tool corner and omits text label");
        Expect(NeiBridge.DescribeDurabilityTooltip("工具／不消耗", CraftRules.For(checkOnly), true).Contains("不消耗耐久"),
            "check-only tool tooltip states no durability is consumed");

        var nativeFull = NeiSlotBadgeSpec.Create(null, "≥100%", 1f);
        Expect(nativeFull.HasValue && nativeFull.Value.PrimaryText == "≥100%" && nativeFull.Value.CompactText == "100%",
            "native 100% condition falls back to 100% when tight");

        Expect(!NeiBridge.HandlesIngredient(new object()) && !NeiBridge.HandlesIngredient(null),
            "NeiBridge leaves native and other mods' NEI ingredients untouched");

        foreach (float size in new[] { 22f, 28.6f, 32f })
        {
            var slot = new UnityEngine.Rect(10f, 20f, size, size);
            var regions = new NeiSlotRegions(slot, hasAmount: false, amountIsLiquid: false, hasCorner: true, hasToggle: true, hasWarning: false, hasAlert: false);
            bool insideTop = regions.TopCondition.xMin >= slot.xMin + 1f && regions.TopCondition.xMax <= slot.xMax - 1f &&
                             regions.TopCondition.yMin >= slot.yMin + 1f && regions.TopCondition.yMax <= slot.yMax - 1f;
            bool noHorizontalCollision = regions.TopCondition.xMax <= regions.TopToggle.xMin;
            bool noVerticalCollision = regions.BottomCorner.yMin >= regions.TopCondition.yMax;
            var pill = NeiSlotRegions.FitPill(regions.TopCondition, new UnityEngine.Vector2(16f, 7f), alignRight: false);
            bool pillInside = pill.xMin >= regions.TopCondition.xMin && pill.xMax <= regions.TopCondition.xMax &&
                              pill.yMin >= regions.TopCondition.yMin && pill.yMax <= regions.TopCondition.yMax;
            if (!insideTop || !noHorizontalCollision || !noVerticalCollision || !pillInside)
                throw new Exception($"Slot badge layout overflow or overlap at size {size}");
        }
        Expect(true, "NEI slot badge regions keep toggle, condition pill, and bottom tool corner strictly inside bounds without overlap");
    }

    private static void NeiCompatibilityTest(string root)
    {
        var warnings = new List<string>();
        var harmony = new HarmonyLib.Harmony("smoke.nei.compat");
        NeiBridge.Install(harmony, _ => false, warnings.Add);
        Expect(!NeiBridge.Installed && warnings.Count == 0, "without NEI loaded, NeiBridge stays inactive with zero warnings");
        NeiBridge.Invalidate();

        string gameDir = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", "..", ".."));
        string neiDll = Environment.GetEnvironmentVariable("MIA_TEST_NEI_DLL") ??
            Path.Combine(gameDir, "BepInEx", "plugins", "NotEnoughItems", "NotEnoughItems.dll");
        if (!File.Exists(neiDll)) throw new FileNotFoundException("Expected installed NEI assembly for compatibility check", neiDll);
        var neiAssembly = System.Reflection.Assembly.LoadFrom(neiDll);
        Expect(neiAssembly != null, "loaded NotEnoughItems.dll dynamically: " + neiAssembly.GetName().Version);

        var errors = new List<string>();
        var tree = new ConfigTree(root, errors.Add);
        Locale.currentLang = new Language
        {
            main = new Dictionary<string, string>
            {
                ["bag"] = "背包", ["rope"] = "绳子", ["fiber"] = "纤维", ["tool"] = "工具", ["inert"] = "无配方石"
            },
            other = new Dictionary<string, string>()
        };
        Item.GlobalItems = new Dictionary<string, ItemInfo>
        {
            ["bag"] = new ItemInfo { fullName = "背包" },
            ["rope"] = new ItemInfo { fullName = "绳子" },
            ["fiber"] = new ItemInfo { fullName = "纤维", category = "material" },
            ["tool"] = new ItemInfo { fullName = "工具" },
            ["inert"] = new ItemInfo { fullName = "无配方石" }
        };
        Liquids.Registry = new Dictionary<string, LiquidType>();
        foreach (var pair in Item.GlobalItems)
        {
            var row = ItemRow.Capture(pair.Key, pair.Value, null, pair.Key, null);
            var file = new JsonCatalog<ItemRow>(tree.ItemPath(row), row.Id);
            file.GetOrAdd(row.Id, row);
            file.SaveIfChanged();
        }
        var nativeRecipe = new Recipe
        {
            index = 0,
            items = new List<RecipeItem> { new RecipeItem(.5f) { specific = true, specificId = "rope" } },
            result = new RecipeResult { id = "bag" }
        };
        Recipes.recipes = new List<Recipe> { nativeRecipe };
        var catalog = new RecipeCatalog(tree);
        catalog.Load(Recipes.recipes, errors.Add);
        Expect(errors.Count == 0, "NEI fixture initialized cleanly");

        var simpleNameMethod = HarmonyLib.AccessTools.PropertyGetter(typeof(Recipe), "simpleName");
        var namePatch = typeof(Smoke).GetMethod(nameof(ApplyNameForNeiTest), System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
        harmony.Patch(simpleNameMethod, postfix: new HarmonyLib.HarmonyMethod(namePatch));
        NeiBridge.Install(harmony, catalog.IsDisabled, warnings.Add, () => Recipes.recipes);
        Expect(NeiBridge.Installed && warnings.Count == 0, "NeiBridge binds to installed NotEnoughItems without warnings: " + string.Join("; ", warnings));

        try
        {
            var catalogType = neiAssembly.GetType("NotEnoughItems.Catalog", true);
            var shared = catalogType.GetProperty("Shared").GetValue(null);
            var revProp = catalogType.GetProperty("Revision");
            var producing = catalogType.GetMethod("GetRecipesProducing", new[] { typeof(string) });
            var usingMethod = catalogType.GetMethod("GetRecipesUsing", new[] { typeof(string) });

            object[] Producing(string id) => ((System.Collections.IEnumerable)producing.Invoke(shared, new object[] { id })).Cast<object>().ToArray();
            object[] Using(string id) => ((System.Collections.IEnumerable)usingMethod.Invoke(shared, new object[] { id })).Cast<object>().ToArray();
            string PropStr(object obj, string name) => (string)HarmonyLib.AccessTools.Property(obj.GetType(), name).GetValue(obj);

            if (NeiBridge.UsingOfficialApi)
            {
                VerifyOfficialNeiApi(root, neiAssembly, shared, catalog, harmony, Producing, Using, PropStr);
                return;
            }

            NeiBridge.Invalidate();
            Expect(Producing("item:inert").Length == 0, "placeholder JSON item has zero recipes in NEI");
            Expect(Producing("item:bag").Length == 1 && Using("item:rope").Length == 1, "NEI indexes initial native recipe");

            var fromNative = HarmonyLib.AccessTools.Method(neiAssembly.GetType("NotEnoughItems.Recipe"), "FromNative");
            NeiBridge.RecipeDisplay Convert(Recipe source) => NeiBridge.DisplayFor(fromNative.Invoke(null, new object[] { source, 0, null }));
            var liquid = new Recipe { result = new RecipeResult { id = "bag", amount = 2, resultCondition = 125, isLiquid = true } };
            CraftRules.Rename(liquid, "装瓶");
            var liquidInfo = Convert(liquid);
            Expect(liquidInfo.Id == "liquid:bag" && liquidInfo.Badge == null && liquidInfo.Details(false) == "装瓶\nOutput per craft: 125 mL",
                "liquids retain NEI millilitres rather than a delivery count or durability label");
            var zero = new Recipe { result = new RecipeResult { id = "bag", amount = 1, resultCondition = .5f } };
            CraftRules.SetResultRule(zero, .5f, 0);
            Expect(Convert(zero).Badge == "±0%" && Convert(zero).Details(true).Contains("50% → 50%"),
                "an explicit zero adjustment differs from an unconfigured recipe");

            var nativeEntry = catalog.Entries.Single();
            var secondDraft = catalog.NewDraft(nativeEntry);
            secondDraft.RecipeName = "纤维编包";
            secondDraft.Amount = 3;
            secondDraft.ResultCondition = .9f;
            secondDraft.ResultDurabilityDeltaPercent = 20;
            secondDraft.Ingredients[0].ItemId = "fiber";
            secondDraft.Ingredients[0].DurabilityRequiredPercent = 60;
            secondDraft.Ingredients[0].DurabilityCostPercent = 20;
            secondDraft.Ingredients.Add(new MaterialRow { ItemId = "tool", DurabilityDeltaPercent = 12.5f });
            var second = catalog.Add(nativeEntry, secondDraft);
            int revBefore = (int)revProp.GetValue(shared);
            NeiBridge.Invalidate();
            var bagRecipes = Producing("item:bag");
            int revAfter = (int)revProp.GetValue(shared);
            Expect(revAfter > revBefore && bagRecipes.Length == 2 && Using("item:fiber").Length == 1,
                "NEI refreshes and lists multiple recipes for the same product");
            var addedNei = bagRecipes.Single(r => PropStr(r, "Name").Contains("纤维编包"));
            var inputs = ((System.Collections.IEnumerable)addedNei.GetType().GetProperty("Inputs").GetValue(addedNei)).Cast<object>().ToArray();
            var costMethod = inputs[0].GetType().GetMethod("ConditionCost", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
            double wear = (double)costMethod.Invoke(inputs[0], new object[] { null });
            Expect(Math.Abs(wear - 0.2) < 1e-6, "NEI ConditionCost reflects 20% durability cost instead of 60% minimum");
            var nativeNei = bagRecipes.Single(r => !PropStr(r, "Name").Contains("纤维编包"));
            var nativeInputs = ((System.Collections.IEnumerable)nativeNei.GetType().GetProperty("Inputs").GetValue(nativeNei)).Cast<object>().ToArray();
            Expect(NeiBridge.HandlesIngredient(inputs[0]) && !NeiBridge.HandlesIngredient(nativeInputs[0]),
                "NeiBridge targets only this mod's durability-managed ingredients, leaving native ingredients untouched");
            var display = NeiBridge.DisplayFor(addedNei);
            Expect(NeiBridge.DisplayFor(nativeNei) == null && display.Id == "item:bag" && display.Badge == "+20%" &&
                display.Details(true) == "纤维编包\n每次产出：×3\n产出耐久：+20%（90% → 100%）" &&
                display.Details(false).Contains("Output durability: +20% (90% → 100%)"),
                "output badge uses configured delta even when capped; same-product native variant stays untouched");
            OrderDisplayTest(root, neiAssembly, shared, addedNei);

            var edit = nativeEntry.Snapshot();
            edit.Amount = 4;
            catalog.Save(nativeEntry, edit);
            NeiBridge.Invalidate();
            var amountOnly = NeiBridge.DisplayFor(Using("item:rope").Single());
            Expect(amountOnly?.Badge == null && amountOnly?.Details(false) == "Output per craft: ×4",
                "quantity-only edit shows the per-craft amount without inventing a durability change");
            catalog.Save(nativeEntry, nativeEntry.Original);
            NeiBridge.Invalidate();
            Expect(NeiBridge.DisplayFor(Using("item:rope").Single()) == null,
                "restoring original output removes this mod's extra display");
            edit.RecipeName = "旧绳改包";
            edit.Ingredients[0].ItemId = "tool";
            catalog.Save(nativeEntry, edit);
            NeiBridge.Invalidate();
            Expect(Using("item:rope").Length == 0 && Using("item:tool").Length == 2 &&
                Using("item:tool").Any(r => PropStr(r, "Name").Contains("旧绳改包")),
                "in-place recipe edit updates NEI ingredient index and recipe name without count change");

            catalog.SetDeleted(second, true);
            NeiBridge.Invalidate();
            Expect(Producing("item:bag").Length == 1 && Using("item:fiber").Length == 0,
                "deleted recipe is hidden from NEI producing and usage queries");

            catalog.SetDeleted(second, false);
            NeiBridge.Invalidate();
            Expect(Producing("item:bag").Length == 2 && Using("item:fiber").Length == 1,
                "restored recipe returns to NEI queries");

            var disk = JObject.Parse(File.ReadAllText(nativeEntry.Path));
            disk[second.Key]["recipeName"] = "热重载做法";
            disk[second.Key]["resultDurabilityDeltaPercent"] = -25.5;
            File.WriteAllText(nativeEntry.Path, disk.ToString());
            catalog.Refresh(nativeEntry.Path);
            NeiBridge.Invalidate();
            Expect(Producing("item:bag").Any(r => PropStr(r, "Name").Contains("热重载做法")),
                "hot reload updates NEI display name after invalidation");
            var reloaded = NeiBridge.DisplayFor(Using("item:fiber").Single());
            Expect(reloaded.Badge == "-25.5%" && reloaded.Details(true).Contains("90% → 64.5%") && display.Badge == "+20%",
                "negative delta and effective durability refresh without mutating old NEI snapshots");

            var inertSlot = catalog.Display.Single(e => e.ResultId == "inert");
            var inertDraft = catalog.NewDraft(inertSlot);
            inertDraft.Ingredients[0].ItemId = "rope";
            catalog.Add(inertSlot, inertDraft);
            NeiBridge.Invalidate();
            Expect(Producing("item:inert").Length == 1 && Using("item:rope").Length == 1,
                "first recipe added from placeholder appears in NEI");
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
            NeiBridge.Reset();
        }
    }

    private static void ApplyNameForNeiTest(Recipe __instance, ref string __result) =>
        __result = CraftRules.DisplayName(__instance, __result);

    private static void VerifyOfficialNeiApi(string root, System.Reflection.Assembly nei, object shared,
        RecipeCatalog catalog, HarmonyLib.Harmony harmony, Func<string, object[]> Producing,
        Func<string, object[]> Using, Func<object, string, string> PropStr)
    {
        Type T(string name) => nei.GetType("NotEnoughItems." + name, true);
        object Prop(object obj, string name) => HarmonyLib.AccessTools.Property(obj.GetType(), name).GetValue(obj);
        object Field(object instance, string name) => HarmonyLib.AccessTools.Field(instance.GetType(), name).GetValue(instance);
        void SetField(object instance, string name, object value) => HarmonyLib.AccessTools.Field(instance.GetType(), name).SetValue(instance, value);
        object Call(object obj, string name, params object[] args) => HarmonyLib.AccessTools.Method(obj.GetType(), name).Invoke(obj, args);
        object[] ListProp(object obj, string name) => ((System.Collections.IEnumerable)Prop(obj, name)).Cast<object>().ToArray();

        var slotDecorationType = T("SlotDecoration");
        var decForOutput = HarmonyLib.AccessTools.Method(slotDecorationType, "For", new[] { T("RecipeOutput") });
        var decForInput = HarmonyLib.AccessTools.Method(slotDecorationType, "For", new[] { T("RecipeIngredient") });
        var inputCaption = HarmonyLib.AccessTools.Method(T("InputConditions"), "Caption", new[] { T("RecipeIngredient") });
        var getCost = HarmonyLib.AccessTools.Method(T("RecipeIngredient"), "GetConditionCost", new[] { T("CatalogItem") });

        // Verify official API mode does not patch NEI's UI drawing methods.
        var uiTargets = new[] { "DrawStorageCell", "DrawPatternStrip", "DrawRecipeDiagram", "ItemSlot", "PreparePlanPreview" };
        Expect(uiTargets.All(name => HarmonyLib.Harmony.GetPatchInfo(HarmonyLib.AccessTools.Method(T("NeiWindow"), name))?
            .Owners.Contains(harmony.Id) != true) &&
            HarmonyLib.Harmony.GetPatchInfo(HarmonyLib.AccessTools.Method(T("NeiSkin"), "SlotLabels"))?
            .Owners.Contains(harmony.Id) != true,
            "official RecipeApi mode leaves NEI UI drawing methods unpatched");

        Expect(NeiBridge.UsingOfficialApi, "NeiBridge uses official NotEnoughItems.RecipeApi with RecipeSlotOverlay");
        NeiBridge.Invalidate();
        Expect(Producing("item:inert").Length == 0, "placeholder JSON item has zero recipes in NEI");
        Expect(Producing("item:bag").Length == 1 && Using("item:rope").Length == 1, "NEI indexes initial native recipe");

        // Configure NEI Plugin.Instance so language-aware overlays can be verified end-to-end.
        var pluginType = T("Plugin");
        var pluginInstanceProp = HarmonyLib.AccessTools.Property(pluginType, "Instance");
        var prevPluginInstance = pluginInstanceProp.GetValue(null);
        var plugin = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(pluginType);
        var config = new BepInEx.Configuration.ConfigFile(Path.Combine(root, "nei-official-test.cfg"), false);
        var langEntry = config.Bind("NEI", "Language", "zh-CN");
        SetField(plugin, "_language", langEntry);
        pluginInstanceProp.SetValue(null, plugin);

        try
        {
            // Add a custom recipe exercising every MIA metadata dimension.
            var nativeEntry = catalog.Entries.Single();
            var draft = catalog.NewDraft(nativeEntry);
            draft.RecipeName = "纤维编包";
            draft.Amount = 3;
            draft.ResultCondition = .9f;
            draft.ResultDurabilityDeltaPercent = 20f;
            draft.Ingredients[0].ItemId = "fiber";
            draft.Ingredients[0].DurabilityRequiredPercent = 60f;
            draft.Ingredients[0].DurabilityCostPercent = 20f;
            draft.Ingredients.Add(new MaterialRow { ItemId = "tool", DurabilityDeltaPercent = 12.5f });
            draft.Ingredients.Add(new MaterialRow { ItemId = "rope", DurabilityRequiredPercent = 30f, DurabilityCostPercent = 0f });
            var added = catalog.Add(nativeEntry, draft);
            NeiBridge.Invalidate();

            var customTabs = ListProp(shared, "RecipeCategories")
                .Where(c => PropStr(c, "Id") == "mia:custom" || PropStr(c, "Source") == "local.modifyitemattributes")
                .ToArray();
            Expect(customTabs.Length == 0, "official RecipeApi does not create a separate category tab");

            var bagRecipes = Producing("item:bag");
            Expect(bagRecipes.Length == 2 && bagRecipes.All(r => (bool)Prop(r, "IsNative") && PropStr(r, "Source") == "native"),
                "both original and added recipes remain in NEI native crafting category");
            Expect(Using("item:fiber").Length == 1 && Using("item:tool").Length == 1 && Using("item:rope").Length == 2,
                "NEI indexes usage for every ingredient of the added recipe");

            var addedNei = bagRecipes.Single(r => PropStr(r, "Name").Contains("纤维编包"));
            var nativeNei = bagRecipes.Single(r => !PropStr(r, "Name").Contains("纤维编包"));

            // Verify output overlay (pre-clamp delta, base condition, clamped condition, custom name, per-craft yield).
            var addedOut = ListProp(addedNei, "Outputs").Single();
            var nativeOut = ListProp(nativeNei, "Outputs").Single();
            var outDec = decForOutput.Invoke(null, new[] { addedOut });
            Expect((int)Prop(addedOut, "Amount") == 3 &&
                Math.Abs((float)Prop(addedOut, "Condition") - 1f) < 1e-6f &&
                Math.Abs((float)Prop(addedOut, "BaseCondition") - 0.9f) < 1e-6f &&
                Math.Abs((float)Prop(addedOut, "ConditionDeltaPercent") - 20f) < 1e-6f &&
                PropStr(outDec, "Badge") == "+20%" &&
                PropStr(outDec, "Details").Contains("90% → 100% (+20%)") &&
                PropStr(outDec, "Details").Contains("纤维编包") &&
                PropStr(outDec, "Details").Contains("每次产出：×3"),
                "output SlotOverlay supplies pre-clamp +20%, 90% → 100%, custom name, and per-craft yield");
            Expect(Prop(nativeOut, "ConditionDeltaPercent") == null && Prop(nativeOut, "BaseCondition") == null &&
                Prop(nativeOut, "Badge") == null && Prop(nativeOut, "TooltipExtra") == null,
                "untouched native sibling output receives no overlay");

            // Verify input overlays (separate min+cost, repair gain, check-only zero wear).
            var inputs = ListProp(addedNei, "Inputs");
            Expect(inputs.Length == 3, "custom recipe exposes all three normalized inputs");
            var fiberIn = inputs[0];
            var toolIn = inputs[1];
            var ropeIn = inputs[2];
            var fiberDec = decForInput.Invoke(null, new[] { fiberIn });
            var toolDec = decForInput.Invoke(null, new[] { toolIn });
            var ropeDec = decForInput.Invoke(null, new[] { ropeIn });

            Expect(Math.Abs((float)Prop(fiberIn, "MinimumCondition") - 0.6f) < 1e-6f &&
                Math.Abs((float)Prop(fiberIn, "ConditionDeltaPercent") - (-20f)) < 1e-6f &&
                Math.Abs((float)Prop(fiberIn, "ConditionCost") - 0.2f) < 1e-6f &&
                (bool)Prop(fiberIn, "UsesCondition") &&
                Math.Abs((double)getCost.Invoke(fiberIn, new object[] { null }) - 0.2) < 1e-6 &&
                (string)inputCaption.Invoke(null, new[] { fiberIn }) == "≥60%" &&
                PropStr(fiberDec, "Badge") == "-20%" &&
                PropStr(fiberDec, "Details").Contains("消耗耐久：20% 最大耐久"),
                "durability-cost input preserves 60% minimum separately from 20% wear and shows -20% badge");

            Expect(Math.Abs((float)Prop(toolIn, "ConditionDeltaPercent") - 12.5f) < 1e-6f &&
                Math.Abs((float)Prop(toolIn, "ConditionCost") - 0f) < 1e-6f &&
                !(bool)Prop(toolIn, "UsesCondition") && (bool)Prop(toolIn, "IsCatalyst") &&
                PropStr(toolDec, "Badge") == "+12.5%" &&
                PropStr(toolDec, "Details").Contains("增加耐久：+12.5% 最大耐久"),
                "durability-repair input shows +12.5% badge with zero wear and repair tooltip");

            Expect(Math.Abs((float)Prop(ropeIn, "MinimumCondition") - 0.3f) < 1e-6f &&
                Math.Abs((float)Prop(ropeIn, "ConditionDeltaPercent") - 0f) < 1e-6f &&
                Math.Abs((float)Prop(ropeIn, "ConditionCost") - 0f) < 1e-6f &&
                !(bool)Prop(ropeIn, "UsesCondition") && (bool)Prop(ropeIn, "IsCatalyst") &&
                (string)inputCaption.Invoke(null, new[] { ropeIn }) == "≥30%" &&
                PropStr(ropeDec, "Badge") == string.Empty &&
                PropStr(ropeDec, "Details").Contains("不消耗耐久"),
                "check-only input suppresses redundant 0% badge while keeping ≥30% minimum and check-only tooltip");

            // Verify real NEI pattern encoding, durability-aware order planning, and plan preview cards.
            var library = HarmonyLib.AccessTools.Constructor(T("RecipePatternLibrary"), new[] { typeof(string) })
                .Invoke(new object[] { Path.Combine(root, "official-patterns") });
            Expect((bool)Call(library, "TrySave", addedNei, "item:bag", null) &&
                ReferenceEquals(Call(library, "Resolve", "item:bag", shared), addedNei),
                "NEI pattern library encodes and resolves the overlaid custom recipe");

            var planner = T("PatternOrderPlanner").GetMethods(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
                .Single(m => m.Name == "Plan" && m.GetParameters().Length == 5);
            var plan9 = planner.Invoke(null, new object[] { shared, library, "item:bag", 9, new Dictionary<string, int>() });
            var plan12 = planner.Invoke(null, new object[] { shared, library, "item:bag", 12, new Dictionary<string, int>() });
            double MissingQty(object plan, string id) =>
                ListProp(plan, "Missing").Where(r => PropStr(r, "ItemId") == id).Sum(r => (double)Prop(r, "Quantity"));
            Expect(Math.Abs(MissingQty(plan9, "item:fiber") - 1d) < 1e-6 &&
                Math.Abs(MissingQty(plan12, "item:fiber") - 2d) < 1e-6 &&
                Math.Abs(MissingQty(plan12, "item:tool") - 1d) < 1e-6 &&
                Math.Abs(MissingQty(plan12, "item:rope") - 1d) < 1e-6,
                "NEI order planner bills 60% min + 20% wear as 3 draws per copy and treats repair/check-only as retained");

            // Also verify BookmarkChainBalance.Calculate bills overlaid durability wear on the same recipe.
            var entryType = T("BookmarkChainBalanceEntry");
            var balanceCalc = HarmonyLib.AccessTools.Method(T("BookmarkChainBalance"), "Calculate");
            object BalancePlan(int batches)
            {
                var entry = Activator.CreateInstance(entryType,
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic,
                    null, new object[] { "item:bag", batches, addedNei, true, null }, null);
                var arr = Array.CreateInstance(entryType, 1);
                arr.SetValue(entry, 0);
                return balanceCalc.Invoke(null, new object[] { shared, arr, new Dictionary<string, int>(), null });
            }
            Expect(Math.Abs(MissingQty(BalancePlan(3), "item:fiber") - 1d) < 1e-6 &&
                Math.Abs(MissingQty(BalancePlan(4), "item:fiber") - 2d) < 1e-6 &&
                Math.Abs(MissingQty(BalancePlan(4), "item:tool") - 1d) < 1e-6 &&
                Math.Abs(MissingQty(BalancePlan(4), "item:rope") - 1d) < 1e-6,
                "NEI bookmark chain balance bills 60% min + 20% wear as 3 draws per copy and retains repair/check-only tools");

            var window = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(T("NeiWindow"));
            SetField(window, "_plugin", plugin);
            SetField(window, "_catalog", shared);
            var conditions = (Array)Call(window, "OrderConditions", addedNei);
            string condSummary = (string)Call(window, "OrderConditionDetails", conditions);
            Expect(conditions.Length == 3 && condSummary.Contains("≥60%") && condSummary.Contains("-20%") &&
                condSummary.Contains("+12.5%") && condSummary.Contains("≥30%"),
                "NEI OrderConditionDetails renders minimum, wear, repair, and check-only metadata");

            var previewState = Activator.CreateInstance(T("NeiWindow+PlanPreviewState"), true);
            Call(window, "PreparePlanPreview", previewState, plan9, null);
            foreach (string view in new[] { "Materials", "Nodes" })
            {
                var cards = ((Array)Field(previewState, view)).Cast<object>()
                    .Where(c => view == "Materials" || ((string[])Field(c, "Lines")).Length > 0)
                    .ToArray();
                var productCard = cards.Single(c => (string)Field(c, "Badge") == "+20%");
                var fiberCard = cards.Single(c => (string)Field(c, "Badge") == "-20%");
                var toolCard = cards.Single(c => (string)Field(c, "Badge") == "+12.5%");
                var ropeCard = cards.Single(c => (string)Field(c, "Condition") == "≥30%");
                Expect(((string)Field(productCard, "Note")).Contains("90% → 100% (+20%)") &&
                    ((string)Field(productCard, "Note")).Contains("纤维编包") &&
                    ((string)Field(productCard, "Note")).Contains("×3") &&
                    (string)Field(fiberCard, "Condition") == "≥60%" &&
                    ((string)Field(fiberCard, "Note")).Contains("消耗耐久：20% 最大耐久") &&
                    ((string)Field(toolCard, "Note")).Contains("增加耐久：+12.5% 最大耐久") &&
                    string.IsNullOrEmpty((string)Field(ropeCard, "Badge")),
                    $"real NEI order preview {view} shows output delta/yield/name and all input durability badges");
            }

            // Verify language toggle refreshes localized overlay tooltips.
            langEntry.Value = "en";
            NeiBridge.RefreshIfLanguageChanged();
            var enAdded = Producing("item:bag").Single(r => PropStr(r, "Name").Contains("纤维编包"));
            var enOut = ListProp(enAdded, "Outputs").Single();
            var enInputs = ListProp(enAdded, "Inputs");
            Expect(PropStr(enOut, "TooltipExtra").Contains("Output per craft: ×3") &&
                PropStr(enInputs[0], "TooltipExtra").Contains("Durability cost: 20% max durability") &&
                PropStr(enInputs[1], "TooltipExtra").Contains("Durability gain: +12.5% max durability") &&
                PropStr(enInputs[2], "TooltipExtra").Contains("No durability consumed"),
                "switching NEI language refreshes RecipeSlotOverlay tooltips to English");
            langEntry.Value = "zh-CN";
            NeiBridge.RefreshIfLanguageChanged();

            // Verify quantity-only edit and restoring original clears overlay.
            var edit = nativeEntry.Snapshot();
            edit.Amount = 4;
            catalog.Save(nativeEntry, edit);
            NeiBridge.Invalidate();
            var qtyOnly = Producing("item:bag").Single(r => !PropStr(r, "Name").Contains("纤维编包"));
            var qtyOut = ListProp(qtyOnly, "Outputs").Single();
            Expect((int)Prop(qtyOut, "Amount") == 4 && Prop(qtyOut, "Badge") == null &&
                PropStr(qtyOut, "TooltipExtra") == "每次产出：×4",
                "quantity-only edit provides per-craft yield without inventing a durability badge");
            catalog.Save(nativeEntry, nativeEntry.Original);
            NeiBridge.Invalidate();
            var restoredNative = Producing("item:bag").Single(r => !PropStr(r, "Name").Contains("纤维编包"));
            var restoredNativeOut = ListProp(restoredNative, "Outputs").Single();
            Expect(Prop(restoredNativeOut, "TooltipExtra") == null && Prop(restoredNativeOut, "Badge") == null,
                "restoring original recipe clears its RecipeSlotOverlay");

            // Verify explicit 0% output delta and liquid custom recipe.
            var zeroDraft = catalog.NewDraft(nativeEntry);
            zeroDraft.RecipeName = "零变包";
            zeroDraft.ResultCondition = .5f;
            zeroDraft.ResultDurabilityDeltaPercent = 0f;
            var zeroEntry = catalog.Add(nativeEntry, zeroDraft);
            var liquidRecipe = new Recipe
            {
                index = Recipes.recipes.Count,
                items = new List<RecipeItem> { new RecipeItem { specific = true, specificId = "rope" } },
                result = new RecipeResult { id = "bag", amount = 2, resultCondition = 125f, isLiquid = true }
            };
            CraftRules.Rename(liquidRecipe, "装瓶");
            Recipes.recipes.Add(liquidRecipe);
            NeiBridge.Invalidate();
            var zeroNei = Producing("item:bag").Single(r => PropStr(r, "Name").Contains("零变包"));
            var zeroOut = ListProp(zeroNei, "Outputs").Single();
            var zeroDec = decForOutput.Invoke(null, new[] { zeroOut });
            Expect(PropStr(zeroOut, "Badge") == "±0%" && PropStr(zeroDec, "Details").Contains("50% → 50%"),
                "explicit zero output delta displays ±0% badge and 50% → 50% range");
            var liquidNei = Producing("liquid:bag").Single();
            var liquidOut = ListProp(liquidNei, "Outputs").Single();
            Expect((int)Prop(liquidOut, "Amount") == 125 && Prop(liquidOut, "Badge") == null &&
                PropStr(liquidOut, "TooltipExtra") == "装瓶\n每次产出：125 mL",
                "liquid output keeps mL yield without durability badge");
            Recipes.recipes.Remove(liquidRecipe);
            catalog.SetDeleted(zeroEntry, true);
            NeiBridge.Invalidate();

            // Verify delete hides recipe from NEI and restore brings it back with overlays intact.
            catalog.SetDeleted(added, true);
            NeiBridge.Invalidate();
            Expect(Producing("item:bag").Length == 1 && Using("item:fiber").Length == 0,
                "deleted recipe is hidden from NEI producing and usage queries in official API mode");
            catalog.SetDeleted(added, false);
            NeiBridge.Invalidate();
            Expect(Producing("item:bag").Length == 2 && Using("item:fiber").Length == 1,
                "restored recipe returns to NEI queries with overlays");

            // Verify hot reload negative delta updates overlay without mutating prior snapshot.
            var disk = JObject.Parse(File.ReadAllText(nativeEntry.Path));
            disk[added.Key]["recipeName"] = "热重载做法";
            disk[added.Key]["resultDurabilityDeltaPercent"] = -25.5;
            File.WriteAllText(nativeEntry.Path, disk.ToString());
            catalog.Refresh(nativeEntry.Path);
            NeiBridge.Invalidate();
            var hotNei = Using("item:fiber").Single();
            var hotOut = ListProp(hotNei, "Outputs").Single();
            var hotDec = decForOutput.Invoke(null, new[] { hotOut });
            Expect(PropStr(hotNei, "Name").Contains("热重载做法") &&
                PropStr(hotDec, "Badge") == "-25.5%" &&
                PropStr(hotDec, "Details").Contains("90% → 64.5% (-25.5%)") &&
                PropStr(outDec, "Badge") == "+20%",
                "hot reload updates negative delta and name via SetRecipeOverlay without mutating old snapshot");

            // Verify first recipe added from placeholder appears in NEI.
            var inertSlot = catalog.Display.Single(e => e.ResultId == "inert");
            var inertDraft = catalog.NewDraft(inertSlot);
            inertDraft.Ingredients[0].ItemId = "rope";
            catalog.Add(inertSlot, inertDraft);
            NeiBridge.Invalidate();
            Expect(Producing("item:inert").Length == 1, "first recipe added from placeholder appears in NEI");

            // Verify Reset clears all overlays cleanly via ClearSource.
            NeiBridge.Reset();
            var afterReset = Using("item:fiber").Single();
            var afterResetOut = ListProp(afterReset, "Outputs").Single();
            var afterResetIn = ListProp(afterReset, "Inputs")[0];
            Expect(Prop(afterResetOut, "Badge") == null && Prop(afterResetOut, "TooltipExtra") == null &&
                Prop(afterResetIn, "ConditionCost") == null && Prop(afterResetIn, "ConditionDeltaPercent") == null,
                "NeiBridge.Reset clears all RecipeSlotOverlay registrations via RecipeApi.ClearSource");

            // Verify fallback detection when RecipeSlotOverlay is absent (older NEI < 0.14.0).
            var fallbackWarnings = new List<string>();
            bool boundOld = NeiBridge.TryBindOfficialApi(T("RecipeApi"), null, null, _ => false, fallbackWarnings.Add);
            Expect(!boundOld && fallbackWarnings.Count == 0,
                "older NEI without RecipeSlotOverlay silently falls back to legacy compatibility");
        }
        finally
        {
            pluginInstanceProp.SetValue(null, prevPluginInstance);
        }
    }

    private static void OrderDisplayTest(string root, System.Reflection.Assembly nei, object catalog, object recipe)
    {
        Type T(string name) => nei.GetType("NotEnoughItems." + name, true);
        object Field(object instance, string name) => HarmonyLib.AccessTools.Field(instance.GetType(), name).GetValue(instance);
        void Set(object instance, string name, object value) => HarmonyLib.AccessTools.Field(instance.GetType(), name).SetValue(instance, value);
        object Call(object obj, string name, params object[] args) => HarmonyLib.AccessTools.Method(obj.GetType(), name).Invoke(obj, args);
        object Bridge(string name, params object[] args) => HarmonyLib.AccessTools.Method(typeof(NeiBridge), name).Invoke(null, args);
        var window = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(T("NeiWindow"));
        var drawHooks = new[] { "DrawStorageCell", "DrawPatternStrip", "DrawRecipeDiagram", "DrawOrderAmount", "DrawOrderPlanPage",
            "ItemSlot", "ItemHover", "Tip", "PreparePlanPreview" };
        Expect(drawHooks.All(name => HarmonyLib.Harmony.GetPatchInfo(HarmonyLib.AccessTools.Method(T("NeiWindow"), name))?
            .Owners.Contains("smoke.nei.compat") == true), "all NEI order and output drawing hooks installed");
        var plugin = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(T("Plugin"));
        var config = new BepInEx.Configuration.ConfigFile(Path.Combine(root, "nei-test.cfg"), false);
        Set(plugin, "_language", config.Bind("NEI", "Language", "zh-CN"));
        Set(window, "_plugin", plugin);
        Set(window, "_catalog", catalog);
        var library = HarmonyLib.AccessTools.Constructor(T("RecipePatternLibrary"), new[] { typeof(string) })
            .Invoke(new object[] { Path.Combine(root, "test-patterns") });
        Expect((bool)Call(library, "TrySave", recipe, "item:bag", null) &&
            ReferenceEquals(Call(library, "Resolve", "item:bag", catalog), recipe),
            "NEI encoded pattern resolves the selected recipe, not another recipe for the same item");
        var conditions = (Array)Call(window, "OrderConditions", recipe);
        string summary = (string)Call(window, "OrderConditionDetails", conditions);
        Expect(conditions.Length == 2 && summary.Contains("≥60%") && summary.Contains("-20%") && summary.Contains("+12.5%"),
            "order pattern conditions include both minimum and cost, and a gain with no minimum");

        var row = Activator.CreateInstance(T("OrderPatternRow"), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance,
            null, new object[] { Call(library, "Find", "item:bag"), 17d, catalog, null }, null);
        object[] storage = { row, null };
        Bridge("BeginStorage", storage);
        object[] info = { "随身库存：17\n纤维编包 · 背包\n" + summary };
        Bridge("StorageHover", info);
        Call(window, "Tip", "背包", "管理样板");
        Bridge("EndStorage", storage[1]);
        Expect(((string)info[0]).StartsWith("随身库存：17") && ((string)info[0]).Contains("×3") &&
            ((string)info[0]).Contains("+20%") && ((string)info[0]).Split("纤维编包").Length == 2,
            "pattern hover keeps stock and existing custom name separate from yield and output delta");
        Expect(((string)Field(window, "_tipBody")).Contains("+20%"), "management tooltip uses the same signed output adjustment");
        Call(window, "Tip", "背包", "不相关");
        Expect((string)Field(window, "_tipBody") == "不相关", "leaving the cell clears its management tooltip context");
        object[] order = { library, "item:bag", catalog, null };
        Bridge("BeginOrder", order);
        object[] slot = { "item:bag", true, false, null, "existing", null };
        Bridge("OutputSlot", slot);
        Expect((string)slot[5] == "+20%" && ((string)slot[4]).Contains("existing\n纤维编包") && ((string)slot[4]).Contains("×3"),
            "order target slot gets signed badge and keeps the original tooltip");
        object[] input = { "item:bag", true, false, conditions.GetValue(0), "input", null };
        Bridge("OutputSlot", input);
        Bridge("EndSlots", order[3]);
        object[] unrelated = { "item:bag", true, false, null, null, null };
        Bridge("OutputSlot", unrelated);
        Expect(input[5] == null && (string)input[4] == "input" && unrelated[4] == null && unrelated[5] == null,
            "input slots and subsequent unrelated slots cannot inherit output details");

        var planner = T("PatternOrderPlanner").GetMethods(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
            .Single(m => m.Name == "Plan" && m.GetParameters().Length == 5);
        var plan = planner.Invoke(null, new object[] { catalog, library, "item:bag", 5, null });
        var state = Activator.CreateInstance(T("NeiWindow+PlanPreviewState"), true);
        Call(window, "PreparePlanPreview", state, plan, null);
        foreach (string view in new[] { "Materials", "Nodes" })
        {
            var cards = ((Array)Field(state, view)).Cast<object>().ToArray();
            var product = cards.Single(c => (string)Field(c, "Condition") == "+20%");
            Expect(((string)Field(product, "Note")).Contains("纤维编包") && ((string)Field(product, "Note")).Contains("×3") &&
                cards.Any(c => ((string)Field(c, "Condition"))?.Contains("-20%") == true) &&
                cards.Any(c => (string)Field(c, "Condition") == "+12.5%"),
                $"real NEI order preview {view} shows per-craft yield, output delta and input changes");
        }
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

    private static void PluginLayoutTest(string dir)
    {
        string plugin = Path.Combine(dir, "插件目录", "ModifyItemAttributes.dll");
        var root = ConfigTree.BesidePlugin(plugin);
        Expect(root == Path.GetDirectoryName(plugin), "data root is the DLL parent, not config or working directory");
        var errors = new List<string>();
        var tree = new ConfigTree(root, errors.Add);
        var sample = new ItemRow { Id = "addon", Name = "测试背包", ModId = "addon.test", Mod = "测试模组" };
        var path = tree.ItemPath(sample);
        Expect(path == Path.Combine(root, "Attributes", "测试模组", "测试背包.json") && Directory.Exists(Path.Combine(root, "Recipes")), "DLL sibling layout");
        if (errors.Count > 0) throw new Exception(string.Join("; ", errors));
    }

    private static void AttributePageTest(string root)
    {
        var errors = new List<string>();
        var tree = new ConfigTree(root, errors.Add);
        var bag = new CustomItemInfo { Container = new ContainerProperties { Capacity = 5, MaxWeightPerItem = 3, EncumbranceReduction = 1 } };
        ((ItemInfo)bag).weight = 1;
        Item.GlobalItems = new Dictionary<string, ItemInfo> { ["pack"] = bag };
        var items = new ItemCatalog();
        items.Load(tree, Item.GlobalItems, errors.Add);
        if (errors.Count != 0) throw new Exception(string.Join("; ", errors));
        var row = items.Draft("pack");
        row.Weight = 2;
        row.Capacity = 30;
        row.EncumbranceReductionPercent = 20;
        var path = items.Save(row);
        Expect(((ItemInfo)bag).weight == 2 && bag.Container.Capacity == 30 && bag.Container.EncumbranceReduction == .8f &&
            (float)JObject.Parse(File.ReadAllText(path))["weight"] == 2, "attribute page writes and applies bag and item fields");
        row.Weight = -1;
        Reject<InvalidDataException>(() => items.Save(row), "attribute page rejects invalid weight");
        Expect(items.Draft("pack").Weight == 2 && ((ItemInfo)bag).weight == 2, "rejected attribute stays out of memory and disk");
        var external = JObject.Parse(File.ReadAllText(path));
        external["weight"] = 4;
        File.WriteAllText(path, external.ToString());
        Reject<IOException>(() => items.Save(items.Original("pack").Copy()), "stale attribute draft cannot overwrite external file");
        items.Refresh(path);
        Expect(items.Draft("pack").Weight == 4 && ((ItemInfo)bag).weight == 4, "attribute hot reload refreshes draft and effective value");
        items.Save(items.Original("pack").Copy());
        Expect(((ItemInfo)bag).weight == 1 && bag.Container.Capacity == 5, "attribute page can restore original values");
    }

    private static void DurabilityTest(string root)
    {
        static Item Tool(float condition)
        {
            var tool = (Item)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(Item));
            tool.condition = condition;
            return tool;
        }
        static Recipe Source() => new Recipe { result = new RecipeResult { id = "bag" }, items = new List<RecipeItem>
        { new RecipeItem(.9f) { specific = true, specificId = "tool", destroyItem = true } } };
        var errors = new List<string>();
        Item.GlobalItems = new Dictionary<string, ItemInfo> { ["bag"] = new ItemInfo(), ["tool"] = new ItemInfo() };
        Recipes.recipes = new List<Recipe> { Source() };
        var catalog = new RecipeCatalog(new ConfigTree(root, errors.Add));
        catalog.Load(Recipes.recipes, errors.Add);
        var entry = catalog.Entries.Single();
        var recipe = entry.Target;
        var row = entry.Snapshot();
        var material = row.Ingredients[0];
        var tool = Tool(.75f);
        var match = new List<Item> { tool };
        Expect(CraftRules.UseOriginal(recipe.items[0], tool) && recipe.items[0].destroyItem && recipe.items[0].minimumCondition == .9f,
            "legacy ingredient without percent fields still uses vanilla behavior");
        row.RecipeName = "缝制背包";
        material.DurabilityCostPercent = 20;
        catalog.Save(entry, row);
        Expect(CraftRules.DisplayName(recipe, "背包") == "缝制背包 · 背包" && entry.Search.Contains("缝制背包") &&
            entry.Snapshot().Ingredients[0].DurabilityCostPercent == 20 && !recipe.items[0].destroyItem,
            "name and 20% cost apply without consuming the entire tool");
        Expect(CraftRules.CanSpend(recipe, match) && !CraftRules.UseOriginal(recipe.items[0], tool) && tool.condition == .55f,
            "75 percent becomes 55, not 60 or 35");
        tool.condition = .19f;
        Expect(!CraftRules.CanSpend(recipe, match) && tool.condition == .19f, "host rejects insufficient durability before any spend");
        tool.condition = .20f;
        Expect(CraftRules.CanSpend(recipe, match) && !CraftRules.UseOriginal(recipe.items[0], tool) && tool.condition == 0,
            "exact 20 percent succeeds and leaves zero");
        tool.condition = 1;
        for (int i = 0; i < 5; i++)
        {
            if (!CraftRules.CanSpend(recipe, match)) throw new Exception("incorrect 20 percent boundary");
            CraftRules.UseOriginal(recipe.items[0], tool);
        }
        Expect(tool.condition == 0 && !CraftRules.CanSpend(recipe, match), "five uses of 20 percent then reject");
        material.DurabilityRequiredPercent = 60;
        catalog.Save(entry, row);
        tool.condition = .59f;
        Expect(!CraftRules.CanSpend(recipe, match), "separate 60 percent requirement rejects 59");
        tool.condition = .6f;
        Expect(CraftRules.CanSpend(recipe, match) && !CraftRules.UseOriginal(recipe.items[0], tool) && tool.condition == .4f,
            "requirement is not the cost");
        var disk = JObject.Parse(File.ReadAllText(entry.Path));
        disk[entry.Key]["recipeName"] = "备用做法";
        disk[entry.Key]["ingredients"][0]["durabilityRequiredPercent"] = 5;
        disk[entry.Key]["ingredients"][0]["durabilityCostPercent"] = 25;
        File.WriteAllText(entry.Path, disk.ToString());
        catalog.Refresh(entry.Path);
        Expect(recipe.items[0].minimumCondition == .25f && CraftRules.Name(recipe) == "备用做法", "hot reload uses max of minimum and cost");
        row = entry.Snapshot();
        row.Ingredients.Add(row.Ingredients[0]);
        catalog.Save(entry, row);
        match.Add(tool);
        tool.condition = .49f;
        Expect(!CraftRules.CanSpend(recipe, match) && tool.condition == .49f, "two rows sharing a tool reserve total cost before spending");
        tool.condition = .5f;
        Expect(CraftRules.CanSpend(recipe, match), "shared tool can pay both at exact boundary");
        foreach (var part in recipe.items) CraftRules.UseOriginal(part, tool);
        Expect(tool.condition == 0, "shared item costs paid once per row");
        row.Ingredients[0].DurabilityCostPercent = 101;
        Reject<InvalidDataException>(() => catalog.Save(entry, row), "invalid durability percentage rejected before save");
        row = entry.Snapshot();
        row.Ingredients[0].IsLiquid = true;
        Reject<InvalidDataException>(() => catalog.Save(entry, row), "liquid cannot also pay durability");
        var quality = new MaterialRow { QualityId = "cutting", QualityAmount = 1, DurabilityRequiredPercent = 30, DurabilityCostPercent = 0 };
        var qualityItem = quality.Build(0, (_, _) => true, _ => true);
        tool.condition = .3f;
        Expect(!CraftRules.UseOriginal(qualityItem, tool) && tool.condition == .3f, "zero cost on quality tool checks only");
        Recipes.recipes = new List<Recipe> { Source() };
        catalog = new RecipeCatalog(new ConfigTree(root, errors.Add));
        catalog.Load(Recipes.recipes, errors.Add);
        var restored = catalog.Entries.Single();
        Expect(errors.Count == 0 && restored.Key == entry.Key && CraftRules.Name(restored.Target) == "备用做法" &&
            restored.Snapshot().Ingredients.All(m => m.DurabilityCostPercent == 25), "restart preserves names and both costs under original key");
        var extra = new Recipe { index = 1, result = new RecipeResult { id = "tool" }, items = new List<RecipeItem>
        { new RecipeItem { specific = true, specificId = "bag" } } };
        Recipes.recipes.Add(extra);
        catalog.Load(Recipes.recipes, errors.Add);
        var defs = new ItemCatalog();
        var state = JsonConvert.DeserializeObject<RoomState>(JsonConvert.SerializeObject(RoomState.Capture(defs, catalog, "room", 2)));
        var clientRecipe = Source();
        clientRecipe.index = 1;
        extra.index = 0;
        Recipes.recipes = new List<Recipe> { extra, clientRecipe };
        var joining = new RecipeCatalog(null);
        joining.BindRemote(Recipes.recipes);
        state.Apply(defs, joining);
        Expect(Recipes.recipes[0] == clientRecipe && clientRecipe.index == 0 && extra.index == 1 && CraftRules.Name(clientRecipe) == "备用做法" &&
            CraftRules.For(clientRecipe.items[1]).CostPercent == 25, "late client with reversed order applies host recipe IDs, names and costs");
        tool.condition = .49f;
        Expect(!CraftRules.CanSpend(clientRecipe, match), "client and server agree on repeated-tool refusal");
        state.Recipes[0].Ingredients[0].DurabilityCostPercent = -1;
        Reject<InvalidDataException>(() => state.Apply(defs, joining), "network rejects malformed durability atomically");
        Expect(CraftRules.For(clientRecipe.items[0]).CostPercent == 25, "bad packet does not replace last valid rule");
        Recipes.recipes.Reverse();
        Expect(joining.FollowGameOrder() && joining.Entries[0].Target == extra && clientRecipe.index == 1 && extra.index == 0,
            "live recipe reorder updates both identities and indices");
        var original = restored.Original;
        original.Prepare(clientRecipe, (_, _) => true, _ => true)();
        Expect(CraftRules.Name(clientRecipe) == null && CraftRules.For(clientRecipe.items[0]) == null && clientRecipe.items[0].destroyItem,
            "clearing custom settings restores native matching and consumption");

        // Signed percentage parser: unsigned defaults to +, +/- supported, invalid rejected.
        Expect(CraftRules.ParseSignedPercent("+20", "t") == 20f &&
               CraftRules.ParseSignedPercent("-20", "t") == -20f &&
               CraftRules.ParseSignedPercent("20", "t") == 20f &&
               CraftRules.ParseSignedPercent("0", "t") == 0f &&
               CraftRules.ParseSignedPercent("  ", "t") == null,
            "signed percent parser treats unsigned as positive and handles zero/blank");
        Reject<InvalidDataException>(() => CraftRules.ParseSignedPercent("++20", "t"), "signed parser rejects double sign");
        Reject<InvalidDataException>(() => CraftRules.ParseSignedPercent("abc", "t"), "signed parser rejects non-numeric");
        Reject<InvalidDataException>(() => CraftRules.ParseSignedPercent("101", "t"), "signed parser rejects > 100");
        Reject<InvalidDataException>(() => CraftRules.ParseSignedPercent("-101", "t"), "signed parser rejects < -100");

        // Output durability delta (+ increases, - decreases, clamped to [0, 1]).
        Expect(Math.Abs(CraftRules.ApplyDelta(0.5f, 20f) - 0.7f) < 1e-6f &&
               Math.Abs(CraftRules.ApplyDelta(0.8f, -20f) - 0.6f) < 1e-6f &&
               CraftRules.ApplyDelta(0.9f, 30f) == 1f &&
               CraftRules.ApplyDelta(0.1f, -30f) == 0f,
            "output durability delta adds/subtracts and clamps to [0, 1]");
        var deltaRow = new RecipeRow
        {
            ResultId = "bag", Amount = 1, ResultCondition = 0.5f, ResultDurabilityDeltaPercent = 20f,
            Category = "Materials", Ingredients = new List<MaterialRow> { new MaterialRow { ItemId = "tool", MinimumCondition = 0f, DestroyItem = true } }
        };
        var deltaTarget = new Recipe();
        deltaRow.Prepare(deltaTarget, (_, _) => true, _ => true)();
        Expect(Math.Abs(deltaTarget.result.resultCondition - 0.7f) < 1e-6f &&
               CraftRules.ResultRule(deltaTarget)?.BaseCondition == 0.5f &&
               CraftRules.ResultRule(deltaTarget)?.DeltaPercent == 20f,
            "recipe prepare applies output durability delta while preserving base condition");
        deltaRow.IsLiquid = true;
        Reject<InvalidDataException>(() => deltaRow.Prepare(deltaTarget, (_, _) => true, _ => true), "liquid output rejects durability delta");

        // Blank recipe creation & save.
        var blankDraft = RecipeCatalog.NewBlankDraft();
        Expect(blankDraft.ResultId == "" && blankDraft.Ingredients.Count == 1 && blankDraft.Ingredients[0].ItemId == "",
            "NewBlankDraft starts truly blank with empty product ID and empty ingredient");
        Reject<InvalidDataException>(() => catalog.AddBlank(blankDraft), "AddBlank rejects empty product ID");
        blankDraft.ResultId = "nonexistent_item";
        Reject<InvalidDataException>(() => catalog.AddBlank(blankDraft), "AddBlank rejects unknown product ID");
        blankDraft.ResultId = "bag";
        blankDraft.Ingredients[0].ItemId = "tool";
        blankDraft.ResultDurabilityDeltaPercent = -20f;
        var blankAdded = catalog.AddBlank(blankDraft);
        Expect(blankAdded.Custom && blankAdded.ResultId == "bag" && Math.Abs(blankAdded.Target.result.resultCondition - 0.8f) < 1e-6f,
            "AddBlank saves valid blank recipe to target item file with output durability delta");

        // Material durability increase (+20% repairs/increases, clamped to 1.0, check-only threshold respected).
        var repairRow = new MaterialRow { ItemId = "tool", DurabilityDeltaPercent = 20f };
        var repairItem = repairRow.Build(0, (_, _) => true, _ => true);
        tool.condition = 0.5f;
        var repairRecipe = new Recipe { result = new RecipeResult { id = "bag" }, items = new List<RecipeItem> { repairItem } };
        Expect(CraftRules.CanSpend(repairRecipe, new List<Item> { tool }) && !CraftRules.UseOriginal(repairItem, tool) && Math.Abs(tool.condition - 0.7f) < 1e-6f,
            "material +20% durability delta increases 50% to 70%");
        tool.condition = 0.9f;
        Expect(!CraftRules.UseOriginal(repairItem, tool) && tool.condition == 1f,
            "material +20% durability delta clamps to 100%");
        var repairWithMin = new MaterialRow { ItemId = "tool", DurabilityRequiredPercent = 40f, DurabilityDeltaPercent = 20f }.Build(0, (_, _) => true, _ => true);
        var repairMinRecipe = new Recipe { result = new RecipeResult { id = "bag" }, items = new List<RecipeItem> { repairWithMin } };
        tool.condition = 0.3f;
        Expect(!CraftRules.CanSpend(repairMinRecipe, new List<Item> { tool }), "material +20% with 40% minimum rejects 30%");
        tool.condition = 0.4f;
        Expect(CraftRules.CanSpend(repairMinRecipe, new List<Item> { tool }) && !CraftRules.UseOriginal(repairWithMin, tool) && Math.Abs(tool.condition - 0.6f) < 1e-6f,
            "material +20% with 40% minimum succeeds at 40% and leaves 60%");
        var gainSpec = NeiSlotBadgeSpec.Create(CraftRules.For(repairItem), "≥0%", 0f);
        Expect(gainSpec.HasValue && gainSpec.Value.PrimaryText == "+20%" && !gainSpec.Value.IsDurabilityCost && gainSpec.Value.SuppressToolCorner,
            "NEI badge shows +20% for material durability increase");
        Expect(NeiBridge.DescribeDurabilityTooltip("工具／不消耗", CraftRules.For(repairItem), true).Contains("+20%"),
            "NEI tooltip shows durability gain for positive material delta");
        RecipeOrder.Clear();
    }

    private static void MultipleVariants(string root)
    {
        var errors = new List<string>();
        var tree = new ConfigTree(root, errors.Add);
        Item.GlobalItems = new Dictionary<string, ItemInfo>
        {
            ["bag"] = new ItemInfo { fullName = "背包" }, ["rope"] = new ItemInfo { fullName = "绳子" },
            ["fiber"] = new ItemInfo { fullName = "纤维" }, ["kit"] = new ItemInfo { fullName = "新工具" }
        };
        foreach (var pair in Item.GlobalItems)
        {
            bool addon = pair.Key == "kit";
            var item = ItemRow.Capture(pair.Key, pair.Value, addon ? "example.addon" : null, addon ? "示例模组" : pair.Key, null);
            var file = new JsonCatalog<ItemRow>(tree.ItemPath(item), item.Id);
            file.GetOrAdd(item.Id, item);
            file.SaveIfChanged();
        }
        Recipe Native() => new Recipe { index = 0, items = new List<RecipeItem> { new RecipeItem(.5f) { specific = true, specificId = "rope" } }, result = new RecipeResult { id = "bag" } };
        Recipes.recipes = new List<Recipe> { Native() };
        var catalog = new RecipeCatalog(tree);
        catalog.Load(Recipes.recipes, errors.Add);
        var native = catalog.Entries.Single();
        var nativeJson = JObject.Parse(File.ReadAllText(native.Path))[native.Key];
        var row = catalog.NewDraft(native);
        row.Ingredients[0].ItemId = "fiber";
        var first = catalog.Add(native, row);
        var secondDraft = catalog.NewDraft(first);
        secondDraft.Amount = 3;
        var second = catalog.Add(first, secondDraft);
        Expect(first.Key != second.Key && first.Custom && second.Custom && Recipes.recipes.Count == 3 &&
            JToken.DeepEquals(nativeJson, JObject.Parse(File.ReadAllText(native.Path))[native.Key]), "two independent recipes added without rewriting the native row");
        var edit = first.Snapshot();
        native.Target.INT = 13;
        edit.Amount = 4;
        catalog.Save(first, edit);
        Expect(native.Target.INT == 13 && native.Target.result.amount == 1 && first.Target.result.amount == 4 && second.Target.result.amount == 3,
            "edit touches only the chosen variant");
        var browser = new RecipeBrowser();
        browser.Build(catalog, "", false);
        Expect(browser.Rows.Count == 2 && browser.Rows.All(r => !r.Open && r.Choices == null), "default collapsed vanilla and mod headers");
        browser.Toggle("原版");
        browser.Build(catalog, "", false);
        Expect(browser.Rows.Count(r => r.Choices != null) == 3 && browser.Rows.Single(r => r.Label == "背包").Count == 3,
            "one product row for three recipes in expanded mod");
        browser.Build(catalog, "纤维", false);
        Expect(browser.Rows.Single(r => r.Label == "背包").Choices[0] == first, "ingredient search focuses matching recipe");
        var named = second.Snapshot();
        named.RecipeName = "测试";
        catalog.Save(second, named);
        browser.Build(catalog, "", false);
        var preferred = browser.Rows.Single(r => r.Label == "背包").Choices[0];
        Expect(preferred == second && preferred.InputLabel == "测试" && preferred.Snapshot().RecipeName == "测试" && preferred.ResultId == "bag",
            "named sibling opens first and input uses name rather than product ID or internal key");
        Expect(native.InputLabel == "bag" && first.InputLabel == "bag", "unnamed siblings keep their original fallback");
        browser.Build(catalog, "绳子", false);
        Expect(browser.Rows.Single(r => r.Label == "背包").Choices[0] == native, "specific ingredient search outranks unrelated named sibling");
        named.RecipeName = "  ";
        catalog.Save(second, named);
        Expect(second.InputLabel == "bag" && second.Snapshot().RecipeName == null && second.ResultId == "bag", "clearing name restores ID without changing product");
        browser.Build(catalog, "示例模组", false);
        Expect(browser.Rows.Count == 2 && browser.Rows[1].Label == "新工具", "search opens matching mod");
        browser.Toggle("示例模组");
        browser.Build(catalog, "示例模组", false);
        Expect(browser.Rows.Count == 1 && !browser.Rows[0].Open, "matching mod can collapse during search");
        browser.Build(catalog, "", false);
        Expect(browser.Rows.Single(r => r.Label == "原版").Open && !browser.Rows.Single(r => r.Label == "示例模组").Open,
            "clearing search restores normal folds");
        var slot = catalog.Display.Single(e => e.ResultId == "kit");
        var blank = catalog.NewDraft(slot);
        Reject<InvalidDataException>(() => catalog.Add(slot, blank), "invalid custom draft leaves placeholder intact");
        blank.Ingredients[0].ItemId = "rope";
        var kit = catalog.Add(slot, blank);
        Expect(catalog.Display.Single(e => e.ResultId == "kit") == kit && kit.Path == slot.Path, "first recipe added from placeholder");
        catalog.SetDeleted(first, true);
        Expect(catalog.IsDisabled(first.Target) && !catalog.Display.Contains(first) && second.Target.index == 2 &&
            RecipeBrowser.Variants(catalog, native).Length == 2, "single deletion retains all other indices");
        catalog.SetDeleted(kit, true);
        Expect(catalog.Display.Single(e => e.ResultId == "kit").Product != null, "last deletion restores no-recipe view");
        catalog.SetDeleted(kit, false);
        var data = JObject.Parse(File.ReadAllText(native.Path));
        data[second.Key]["amount"] = 7;
        data[second.Key]["recipeName"] = "重载做法";
        File.WriteAllText(native.Path, data.ToString());
        catalog.Refresh(native.Path);
        catalog.Refresh(native.Path);
        Expect(catalog.Entries.Count == 4 && first.Disabled && second.Target.result.amount == 7, "hot reload updates one variant without duplication");
        Expect(second.InputLabel == "重载做法" && second.Snapshot().RecipeName == "重载做法" && native.InputLabel == "bag",
            "hot reload changes only the named input");
        data[first.Key]["amount"] = -1;
        data[second.Key]["amount"] = 99;
        File.WriteAllText(native.Path, data.ToString());
        Reject<InvalidDataException>(() => catalog.Refresh(native.Path), "invalid sibling prevents partial reload");
        Expect(second.Target.result.amount == 7, "invalid sibling cannot alter active recipe");
        data[first.Key]["amount"] = 4;
        data[second.Key]["amount"] = 7;
        File.WriteAllText(native.Path, data.ToString());
        catalog.Refresh(native.Path);
        var defs = new ItemCatalog();
        var packet = RoomState.Capture(defs, catalog, "variants", 1);
        Recipes.recipes = new List<Recipe> { Native() };
        var client = new RecipeCatalog(null);
        client.BindRemote(Recipes.recipes);
        var backup = RoomState.Capture(defs, client, "backup", 1);
        packet.Apply(defs, client);
        packet.Apply(defs, client);
        Expect(client.Entries.Count == 4 && client.Entries[1].Disabled && Recipes.recipes[2].result.amount == 7 &&
            client.Entries[3].Key == kit.Key, "late join and replay keep distinct IDs and deletion state");
        Expect(client.Entries[2].InputLabel == "重载做法" && client.Entries[2].Search.Contains("重载做法") &&
            client.Entries[2].Snapshot().RecipeName == "重载做法", "late client receives refreshed name for display, input and search");
        packet.Recipes[1].Disabled = false;
        packet.Recipes[2].Amount = 8;
        packet.Apply(defs, client);
        Expect(!client.Entries[1].Disabled && client.Entries[1].Target.result.amount == 4 && Recipes.recipes[2].result.amount == 8,
            "host restoration and edit synchronize independently");
        backup.Apply(defs, client);
        RecipeOrder.Clear();
        Expect(Recipes.recipes.Count == 1 && Recipes.recipes[0].result.amount == 1, "disconnect removes remote-only additions");
        Recipes.recipes = new List<Recipe> { Native() };
        catalog = new RecipeCatalog(new ConfigTree(root, errors.Add));
        catalog.Load(Recipes.recipes, errors.Add);
        Expect(errors.Count == 0 && catalog.Entries.Count == 4 && catalog.Entries[1].Key == first.Key && catalog.Entries[1].Disabled &&
            catalog.Entries[2].Target.result.amount == 7 && catalog.Entries[3].Key == kit.Key, "restart restores all variants in stable order: " + string.Join(";", errors));
        catalog.SetDeleted(catalog.Entries[1], false);
        catalog.SetDeleted(catalog.Entries[0], true);
        Expect(catalog.Removed.Single().Key == native.Key && catalog.Display.Count(e => e.ResultId == "bag") == 2, "restore and remove native recipe independently");
    }

    private static void RoomTest()
    {
        var hostInfo = new CustomItemInfo { Container = new ContainerProperties { Capacity = 72, MaxWeightPerItem = 13, EncumbranceReduction = .25f } };
        ((ItemInfo)hostInfo).weight = 3;
        var items = new ItemCatalog();
        Item.GlobalItems = new Dictionary<string, ItemInfo> { ["bag"] = hostInfo, ["rope"] = new ItemInfo { weight = 0.5f } };
        Recipe NewRecipe() => new Recipe { index = 0, items = new List<RecipeItem> { new RecipeItem(.5f) { specific = true, specificId = "rope" } }, result = new RecipeResult { id = "bag" } };
        Recipes.recipes = new List<Recipe> { NewRecipe() };
        var host = new RecipeCatalog(null);
        host.BindRemote(Recipes.recipes);
        Recipes.recipes[0].result.amount = 5;
        Recipes.recipes[0].items[0].minimumCondition = .2f;
        var packet = JObject.FromObject(RoomState.Capture(items, host, "test-room", 1));
        var clientInfo = new CustomItemInfo { Container = new ContainerProperties { Capacity = 5, MaxWeightPerItem = 1, EncumbranceReduction = 1f } };
        Item.GlobalItems["bag"] = clientInfo;
        Recipes.recipes = new List<Recipe> { NewRecipe() };
        var client = new RecipeCatalog(null);
        client.BindRemote(Recipes.recipes);
        var local = RoomState.Capture(items, client, "local", 1);
        var snapshot = JObject.Parse(packet.ToString()).ToObject<RoomState>();
        snapshot.Apply(items, client);
        Expect(Recipes.recipes[0].result.amount == 5 && Recipes.recipes[0].items[0].minimumCondition == .2f &&
            ((ItemInfo)clientInfo).weight == 3 && clientInfo.Container.Capacity == 72 && clientInfo.Container.EncumbranceReduction == .25f,
            "host state applied to client gameplay objects, including bag and material");
        var indexMethod = typeof(CUCoreLib.Registries.RecipeRegistry).GetMethod("TryGetHostRecipeIndex", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        object[] args = { 0, (ushort)99 };
        Expect((bool)indexMethod.Invoke(null, args) && (ushort)args[1] == 0, "CCL maps edited recipe back to host index");
        snapshot.Revision++;
        snapshot.Recipes[0].Amount = 9;
        snapshot.Apply(items, client);
        Expect(Recipes.recipes[0].result.amount == 9, "host hot edit uses stable pre-edit recipe identity");
        snapshot.Items[0].Weight = 11;
        snapshot.Identities[0] = "wrong";
        Reject<InvalidDataException>(() => snapshot.Apply(items, client), "mismatched recipe definition rejected");
        Expect(((ItemInfo)clientInfo).weight == 3, "bad snapshot does not partially apply items");
        local.Apply(items, client);
        RecipeOrder.Clear();
        Expect(Recipes.recipes[0].result.amount == 1 && clientInfo.Container.Capacity == 5, "leaving room restores local data");
        var clientRecipes = Recipes.recipes;
        var hostRecipes = new List<Recipe> { host.Entries[0].Target };
        JObject lastHint = null;
        var server = new TogetherSync(Console.WriteLine, () => { }, () => false, () => true, () => true,
            broadcast: hint => { lastHint = (JObject)hint.DeepClone(); return true; });
        server.Bind(items, host, false);
        bool connected = false;
        JToken Fetch(JObject request)
        {
            Item.GlobalItems["bag"] = hostInfo;
            Recipes.recipes = hostRecipes;
            try { return JToken.Parse(server.Reply(request).ToString(Formatting.None)); }
            finally { Item.GlobalItems["bag"] = clientInfo; Recipes.recipes = clientRecipes; }
        }
        TogetherSync JoiningPlayer() => new TogetherSync(Console.WriteLine, () => { }, () => true, () => false,
            () => connected, (query, callback) => { callback(Fetch(query)); return true; });
        var peer = JoiningPlayer();
        peer.Bind(items, client, true);
        peer.Tick(1);
        Expect(peer.BlockCraft && clientRecipes[0].result.amount == 1, "not connected: no local craft before sync");
        connected = true;
        peer.Tick(2);
        Expect(!peer.BlockCraft && clientRecipes[0].result.amount == 5, "join receives host state through request/response");
        hostRecipes[0].result.amount = 7;
        var updated = host.Entries[0].Snapshot();
        updated.RecipeName = "修补背包";
        updated.Ingredients[0].DurabilityRequiredPercent = 35;
        updated.Ingredients[0].DurabilityCostPercent = 20;
        updated.Prepare(hostRecipes[0], (_, _) => true, _ => true)();
        server.Modified(3);
        server.Tick(4);
        peer.ReceiveHint(lastHint);
        Expect(peer.BlockCraft, "host revision invalidates client until refreshed");
        peer.Tick(5);
        Expect(!peer.BlockCraft && clientRecipes[0].result.amount == 7, "reliable host hint refreshes connected client");
        Expect(CraftRules.Name(clientRecipes[0]) == "修补背包" && CraftRules.For(clientRecipes[0].items[0]).CostPercent == 20 &&
            clientRecipes[0].items[0].minimumCondition == .35f && !clientRecipes[0].items[0].destroyItem,
            "host hot edit sends name, minimum, cost and retention to connected client");
        peer.Restore();
        Expect(CraftRules.Name(clientRecipes[0]) == null && CraftRules.For(clientRecipes[0].items[0]) == null,
            "leaving a session removes host-only name and durability rules");
        var late = JoiningPlayer();
        late.Bind(items, client, true);
        late.Tick(10);
        Expect(!late.BlockCraft && clientRecipes[0].result.amount == 7, "late join receives latest cached revision");
        Expect(CraftRules.Name(clientRecipes[0]) == "修补背包" && CraftRules.For(clientRecipes[0].items[0]).RequiredPercent == 35,
            "late join receives named recipe and durability requirement");
        hostRecipes[0].result.amount = 8;
        server.Modified(11);
        late.Tick(19);
        Expect(!late.BlockCraft && clientRecipes[0].result.amount == 8, "periodic check recovers missed broadcast");
        late.Restore();
        Expect(clientRecipes[0].result.amount == 1 && clientInfo.Container.Capacity == 5, "session exit restores pre-join gameplay data");
        Expect(Fetch(new JObject { ["protocol"] = -1 })["error"] != null, "unsupported protocol rejected");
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
        Expect(RecipeRow.Capture(all[0], null, "rope").Key() == "rope:ede0bc119c212dd5ea52cccc", "existing 1.4.1 vanilla JSON key remains stable");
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
        Expect(NeiBridge.MaxBadgeFontSize(0) == 4 && NeiBridge.MaxBadgeFontSize(10) == 10 && NeiBridge.MaxBadgeFontSize(20) == 13, "NEI slot label size clamped cleanly to 4..13");
    }
}
