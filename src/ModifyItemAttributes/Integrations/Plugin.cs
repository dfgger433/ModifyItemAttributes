using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx;
using CUCoreLib;
using CUCoreLib.Data;
using CUCoreLib.Registries;
using HarmonyLib;
using UnityEngine;

namespace ModifyItemAttributes;

/// <summary>在世界注册完成后加载物品与配方目录，并提供本地背包调试入口。</summary>
[BepInPlugin(Id, "Modify Item Attributes", BuildVersion.Value)]
[BepInDependency(CUCoreLibPlugin.GUID, "1.2.1")]
[BepInDependency(OtherConfig, BepInDependency.DependencyFlags.SoftDependency)]
[BepInDependency("CasualtiesMP", BepInDependency.DependencyFlags.SoftDependency)]
[BepInDependency(NeiBridge.Guid, BepInDependency.DependencyFlags.SoftDependency)]
[HarmonyPatch]
public sealed class Plugin : BaseUnityPlugin
{
    private const string Id = "local.modifyitemattributes";
    private const string OtherConfig = "com.opencode.librecipeconfig";
    private static Plugin instance;
    private readonly ItemCatalog items = new();
    private readonly Harmony harmony = new(Id);
    private readonly RecipeEditor editor = new();
    private bool debug;
    private string folder;
    private RecipeCatalog recipes;
    private LiveFiles live;
    private float nextPoll;
    private float nextItemCheck;
    private ConfigTree tree;
    private readonly Dictionary<string, ItemInfo> known = new(StringComparer.Ordinal);
    private int recipeCount;
    private TogetherSync sync;
    private bool remote;
    private RecipeCatalog localCatalog;
    private static System.Reflection.FieldInfo claimCondition;
    private static bool togetherValidation;

    private void Awake()
    {
        instance = this;
        folder = ConfigTree.BesidePlugin(string.IsNullOrEmpty(Info.Location) ? typeof(Plugin).Assembly.Location : Info.Location);
        MiaText.Initialize(folder, Logger.LogWarning);
        WorkbenchSkin.Initialize(folder, Logger.LogWarning);
        try { ConfigTree.UpgradeExisting(folder, Logger.LogWarning); }
        catch (Exception ex) { Logger.LogError("目录升级失败，进入世界时将重试：" + ex.Message); }
        sync = new TogetherSync(Logger.LogInfo, RefreshCrafting);
        sync.Register();
        editor.ReloadRequested = ManualReload;
        editor.Attributes = items;
        editor.Saved = path =>
        {
            live?.Accept(path);
            sync.Modified(Time.realtimeSinceStartup);
            Logger.LogInfo("配置已保存并应用：" + path);
            RefreshCrafting();
        };
        editor.Failed = ex => Logger.LogError("配置保存失败：" + ex);
        harmony.PatchAll(typeof(Plugin));
        NeiBridge.Install(harmony, IsDeleted, Logger.LogWarning, () => Recipes.recipes);
        // HarmonyX can run other prefixes even when the original method is skipped.
        // Together submits from its own prefix, so guard its actual click handler as well.
        var commit = AccessTools.TypeByName("Together.CraftCommit");
        if (commit != null)
        {
            var click = AccessTools.Method(commit, "TryClick", new[] { typeof(PlayerCamera) });
            if (click != null) harmony.Patch(click, prefix: new HarmonyMethod(typeof(Plugin), nameof(GuardTogetherClick)));
            else Logger.LogWarning("无法找到 Together 制作提交入口，请核对 Together 版本。");
            var handle = AccessTools.Method(commit, "HandleServer");
            if (handle?.GetParameters().Any(p => p.Name == "recipeIndex" && p.ParameterType == typeof(ushort)) == true)
                harmony.Patch(handle, prefix: new HarmonyMethod(typeof(Plugin), nameof(GuardServerRecipe)));
            var validator = AccessTools.TypeByName("Together.PlayerCamera_TryCraft_MultiplayerPatch");
            var check = validator == null ? null : AccessTools.Method(validator, "CheckIfTheseItemsAreEnoughForTheRecipe", new[] { typeof(Recipe), typeof(List<Item>) });
            var fill = AccessTools.Method(commit, "FillCondition");
            if (check != null && check.ReturnType == typeof(List<Item>))
            {
                harmony.Patch(check, postfix: new HarmonyMethod(typeof(Plugin), nameof(ValidateHostMatch)) { priority = Priority.Last });
                togetherValidation = true;
            }
            else Logger.LogError("无法安装 Together 房主材料校验，已禁用自定义耐久制作。请核对联机版本。");
            if (fill?.GetParameters().Length == 3)
            {
                claimCondition = AccessTools.Field(fill.GetParameters()[2].ParameterType, "condition");
                if (claimCondition?.FieldType == typeof(float))
                    harmony.Patch(fill, postfix: new HarmonyMethod(typeof(Plugin), nameof(ReserveCost)));
            }
        }
        var option = ModSettings.DebugOption(value => { debug = value; if (!debug) editor.Close(); });
        if (!ModOptionsRegistry.Register(option)) Logger.LogError("CCL 设置页注册失败。");
        Logger.LogInfo("物品与配方目录：" + folder);
    }

    [HarmonyPatch(typeof(Recipes), nameof(Recipes.SetUpRecipes)), HarmonyPostfix]
    [HarmonyAfter(CUCoreLibPlugin.GUID, OtherConfig), HarmonyPriority(Priority.Last)]
    private static void Ready()
    {
        if (!instance || Item.GlobalItems == null || Recipes.recipes == null) return;
        instance.Reload();
    }

    private void Reload()
    {
        remote = TogetherSync.IsClient;
        localCatalog = null;
        editor.Bind(null);
        live = null;
        recipes = null;
        try
        {
            // Read the game registries after CCL, before checking for individual files.
            var gameItems = Item.GlobalItems.ToArray();
            var gameRecipes = Recipes.recipes.ToArray();
            known.Clear();
            foreach (var pair in gameItems) known[pair.Key] = pair.Value;
            tree = remote ? null : new ConfigTree(folder, Logger.LogWarning);
            items.Load(tree, gameItems, Logger.LogWarning, remote: remote);
            Logger.LogInfo($"已扫描 {Item.GlobalItems.Count} 件物品。");
            recipes = new RecipeCatalog(tree);
            if (remote) recipes.BindRemote(gameRecipes);
            else recipes.Load(gameRecipes, Logger.LogWarning);
            recipeCount = Recipes.recipes.Count;
            if (!remote)
            {
                editor.Bind(recipes);
                live = new LiveFiles(items.Paths.Concat(recipes.Paths));
            }
            sync.Bind(items, recipes, remote);
            Logger.LogInfo($"已扫描 {recipes.Entries.Count} 条配方。");
        }
        catch (Exception ex) { Logger.LogError("配置加载失败：" + ex); }
        NeiBridge.Invalidate();
    }

    private void CheckForNewItems()
    {
        if (Item.GlobalItems == null || tree == null || recipes == null) return;
        var added = Item.GlobalItems.Where(p => p.Value != null && (!known.TryGetValue(p.Key, out var old) || !ReferenceEquals(old, p.Value))).ToArray();
        if (added.Length != 0)
        {
            items.Load(tree, added, Logger.LogWarning, true);
            foreach (var pair in added) known[pair.Key] = pair.Value;
        }
        bool moreRecipes = Recipes.recipes != null && Recipes.recipes.Count > recipeCount;
        if (moreRecipes || added.Length != 0)
        {
            recipes.Load(Recipes.recipes?.ToArray() ?? Array.Empty<Recipe>(), Logger.LogWarning);
            live.Track(items.Paths.Concat(recipes.Paths));
        }
        recipeCount = Recipes.recipes?.Count ?? 0;
        bool reordered = recipes.FollowGameOrder();
        if (added.Length != 0 || moreRecipes || reordered)
        {
            editor.Refreshed("", MiaText.Get(reordered ? "msg.reordered" : "msg.checked_new"), false);
            sync.Modified(Time.realtimeSinceStartup);
            NeiBridge.Invalidate();
        }
        if (known.Count != Item.GlobalItems.Count)
            foreach (var key in known.Keys.Where(id => !Item.GlobalItems.ContainsKey(id)).ToArray()) known.Remove(key);
    }

    private void RefreshCrafting()
    {
        NeiBridge.Invalidate();
        try
        {
            if (Recipes.recipes != null && recipes?.Entries.Count == Recipes.recipes.Count) recipeCount = Recipes.recipes.Count;
            var camera = PlayerCamera.main;
            if (!camera || Recipes.recipes == null) return;
            if (camera.pinnedRecipe is int pinned && !UsableIndex(pinned))
                AccessTools.PropertySetter(typeof(PlayerCamera), "pinnedRecipe")?.Invoke(camera, new object[] { null });
            if (!camera.craftingPanel || !camera.craftingPanel.activeInHierarchy) return;
            if (camera.selectedRecipe >= 0 && !UsableIndex(camera.selectedRecipe)) camera.selectedRecipe = -1;
            camera.RefreshRecipeList();
            if (camera.selectedRecipe >= 0 && camera.selectedRecipe < Recipes.recipes.Count)
                camera.RefreshCurrentlySelectedRecipe();
        }
        catch (Exception ex) { Logger.LogWarning("制作面板刷新失败：" + ex.Message); }
    }

    private void Update()
    {
        if (recipes == null || Time.realtimeSinceStartup < nextPoll) return;
        nextPoll = Time.realtimeSinceStartup + .04f;
        try
        {
            NeiBridge.RefreshIfLanguageChanged();
            if (sync.Tick(Time.realtimeSinceStartup))
            {
                if (!remote)
                {
                    remote = true;
                    editor.Bind(null);
                    localCatalog = recipes;
                    sync.Bind(items, recipes, true);
                }
                else
                {
                    sync.Restore();
                    remote = false;
                    if (localCatalog == null) Reload();
                    else
                    {
                        recipes = localCatalog;
                        localCatalog = null;
                        editor.Bind(recipes);
                        sync.Bind(items, recipes, false);
                        ManualReload();
                    }
                }
                return;
            }
            if (remote)
            {
                if (Time.realtimeSinceStartup >= nextItemCheck && Item.GlobalItems != null && Recipes.recipes != null)
                {
                    nextItemCheck = Time.realtimeSinceStartup + 1f;
                    var added = Item.GlobalItems.Where(p => !known.TryGetValue(p.Key, out var info) || !ReferenceEquals(info, p.Value)).ToArray();
                    if (added.Length > 0 || recipeCount != Recipes.recipes.Count || recipes.FollowGameOrder())
                    {
                        items.Load(null, added, Logger.LogWarning, true, true);
                        foreach (var pair in added) known[pair.Key] = pair.Value;
                        recipes.BindRemote(Recipes.recipes);
                        recipeCount = Recipes.recipes.Count;
                        sync.Modified(Time.realtimeSinceStartup);
                        NeiBridge.Invalidate();
                    }
                }
                return;
            }
            if (live == null) return;
            foreach (string path in live.Poll()) RefreshFile(path, false);
            if (Time.realtimeSinceStartup >= nextItemCheck)
            {
                nextItemCheck = Time.realtimeSinceStartup + 2f;
                CheckForNewItems();
            }
        }
        catch (Exception ex) { Logger.LogWarning("检测配置更改失败：" + ex.Message); }
    }

    private bool RefreshFile(string path, bool manual)
    {
        try
        {
            items.Refresh(path);
            recipes.Refresh(path);
            live.Accept(path);
            if (!manual)
            {
                sync.Modified(Time.realtimeSinceStartup);
                editor.Refreshed(path, MiaText.Get("msg.reload_file_ok", Path.GetFileName(path)), false);
                RefreshCrafting();
                Logger.LogInfo("热重载成功：" + path);
            }
            return true;
        }
        catch (Exception ex)
        {
            Logger.LogWarning($"热重载失败，保留生效值：{path}：{ex.Message}");
            if (!manual) editor.Refreshed(path, MiaText.Get("msg.reload_file_failed", ex.Message), true);
            return false;
        }
    }

    private void ManualReload()
    {
        if (remote || TogetherSync.IsClient) return;
        if (live == null) { Reload(); return; }
        int failed = items.Paths.Concat(recipes.Paths).Count(path => !RefreshFile(path, true));
        sync.Modified(Time.realtimeSinceStartup);
        RefreshCrafting();
        editor.Refreshed(null, failed == 0 ? MiaText.Get("msg.reload_all_ok") : MiaText.Get("msg.reload_all_partial", failed), failed != 0);
    }

    [HarmonyPatch(typeof(Item), "Start"), HarmonyPostfix]
    [HarmonyAfter(CUCoreLibPlugin.GUID, OtherConfig), HarmonyPriority(Priority.Last)]
    private static void ApplyBag(Item __instance) => instance?.items.ApplyContainer(__instance);

    [HarmonyPatch(typeof(PlayerCamera), "TryCraft"), HarmonyPrefix, HarmonyPriority(Priority.First)]
    [HarmonyBefore("CasualtiesMP")]
    private static bool PermitCraft(PlayerCamera __instance) => GuardTogetherClick(__instance);

    private static bool UsableIndex(int index) => Recipes.recipes != null && index >= 0 && index < Recipes.recipes.Count &&
        !IsDeleted(Recipes.recipes[index]);

    private static bool IsDeleted(Recipe recipe) => instance && instance.recipes?.IsDisabled(recipe) == true;

    private static bool GuardTogetherClick(PlayerCamera __0) => (!instance || instance.sync == null || !instance.sync.BlockCraft) &&
        __0 && UsableIndex(__0.selectedRecipe) && CanValidate(__0.selectedRecipe);

    private static bool CanValidate(int index) => togetherValidation || !CUCoreLib.Networking.MultiplayerApi.IsRunning ||
        !Recipes.recipes[index].items.Exists(i => CraftRules.For(i) != null);

    private static bool GuardServerRecipe(ushort recipeIndex) => UsableIndex(recipeIndex) && CanValidate(recipeIndex);

    private static void ValidateHostMatch(Recipe __0, ref List<Item> __result)
    {
        if (__result != null && (IsDeleted(__0) || !CraftRules.CanSpend(__0, __result))) __result = null;
    }

    private static void ReserveCost(RecipeItem __0, object __2)
    {
        var rule = CraftRules.For(__0);
        if (rule != null && !__0.destroyItem) claimCondition.SetValue(__2, rule.Cost);
    }

    [HarmonyPatch(typeof(RecipeItem), nameof(RecipeItem.GetMatchingItem)), HarmonyPostfix, HarmonyPriority(Priority.Last)]
    private static void MatchBudget(RecipeItem __instance, List<Item> __0, List<Item> __1, ref Item __result) =>
        CraftRules.Match(__instance, __0, __1, ref __result);

    [HarmonyPatch(typeof(Recipe), nameof(Recipe.GetItemsForRecipe)), HarmonyPostfix, HarmonyPriority(Priority.Last)]
    private static void ValidateMatch(Recipe __instance, ref List<Item> __result) => ValidateHostMatch(__instance, ref __result);

    [HarmonyPatch(typeof(RecipeItem), nameof(RecipeItem.UseItem)), HarmonyPrefix, HarmonyPriority(Priority.First)]
    private static bool Spend(RecipeItem __instance, Item __0) => CraftRules.UseOriginal(__instance, __0);

    [HarmonyPatch(typeof(Recipe), "get_fullName"), HarmonyPostfix]
    private static void RecipeTitle(Recipe __instance, ref string __result) => __result = CraftRules.DisplayName(__instance, __result);

    [HarmonyPatch(typeof(Recipe), "get_simpleName"), HarmonyPostfix]
    private static void RecipeSearch(Recipe __instance, ref string __result) => __result = CraftRules.DisplayName(__instance, __result);

    [HarmonyPatch(typeof(PlayerCamera), nameof(PlayerCamera.IngredientTextForRecipe)), HarmonyPostfix]
    private static void ShowCosts(Recipe __0, ref string __result) => __result += CraftRules.Describe(__0);

    [HarmonyPatch(typeof(Recipe), "get_visible"), HarmonyPostfix, HarmonyPriority(Priority.Last)]
    private static void ExcludeDeleted(Recipe __instance, ref bool __result)
    {
        if (__result && IsDeleted(__instance)) __result = false;
    }

    [HarmonyPatch(typeof(Recipe), nameof(Recipe.TryMake)), HarmonyPrefix]
    private static bool GuardRecipe(Recipe __instance) => !IsDeleted(__instance);

    private bool Visible(PlayerCamera camera) => debug && !remote && !TogetherSync.IsClient && camera && camera.body && camera.radialOpen &&
        camera.radialMenu && camera.radialMenu.gameObject.activeInHierarchy && !PauseHandler.paused &&
        !camera.dragItem && (!camera.tradeMenu || !camera.tradeMenu.activeSelf);

    [HarmonyPatch(typeof(PlayerCamera), nameof(PlayerCamera.HandleInput)), HarmonyPrefix]
    private static bool AllowInput(PlayerCamera __instance) => !instance || !instance.Visible(__instance) || !instance.editor.IsOpen;

    [HarmonyPatch(typeof(PlayerCamera), "HandleDragging"), HarmonyPrefix]
    private static bool AllowDrag(PlayerCamera __instance) => !instance || !instance.Visible(__instance) || !instance.editor.CapturesMouse;

    private void OnGUI()
    {
        if (remote && sync != null && (sync.Status != null || (debug && PlayerCamera.main && PlayerCamera.main.radialOpen)))
            editor.DrawNetworkStatus(sync.Status ?? MiaText.Get("status.network_readonly"));
        if (!Visible(PlayerCamera.main)) { editor.Close(); return; }
        editor.Draw();
    }

    private void OnDestroy()
    {
        harmony.UnpatchSelf();
        togetherValidation = false;
        claimCondition = null;
        sync?.Restore();
        NeiBridge.Invalidate();
        NeiBridge.Reset();
        WorkbenchSkin.Release();
        editor.Dispose();
        instance = null;
    }
}
