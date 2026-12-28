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
[BepInPlugin(Id, "Modify Item Attributes", "1.2.1")]
[BepInDependency(CUCoreLibPlugin.GUID, "1.2.1")]
[BepInDependency(OtherConfig, BepInDependency.DependencyFlags.SoftDependency)]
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
    private Language language;
    private int recipeCount;

    private void Awake()
    {
        instance = this;
        folder = ConfigTree.BesidePlugin(string.IsNullOrEmpty(Info.Location) ? typeof(Plugin).Assembly.Location : Info.Location);
        editor.ReloadRequested = ManualReload;
        editor.Saved = path =>
        {
            live?.Accept(path);
            Logger.LogInfo("配方已保存并应用：" + path);
            RefreshCrafting();
        };
        editor.Failed = ex => Logger.LogError("配方保存失败：" + ex);
        harmony.PatchAll(typeof(Plugin));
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
            tree = new ConfigTree(folder, Logger.LogWarning);
            items.Load(tree, gameItems, Logger.LogWarning);
            Logger.LogInfo($"已扫描 {Item.GlobalItems.Count} 件物品。");
            recipes = new RecipeCatalog(tree);
            recipes.Load(gameRecipes, Logger.LogWarning);
            recipeCount = gameRecipes.Length;
            editor.Bind(recipes);
            live = new LiveFiles(items.Paths.Concat(recipes.Paths));
            Logger.LogInfo($"已扫描 {recipes.Entries.Count} 条配方。");
        }
        catch (Exception ex) { Logger.LogError("配置加载失败：" + ex); }
        SyncTutorial();
    }

    private void SyncTutorial()
    {
        language = Locale.currentLang;
        try
        {
            if (language?.other == null || Item.GlobalItems == null) return;
            var count = ItemLessons.Sync(Item.GlobalItems, language.other, TutorialHandler.availableCourses, Logger.LogWarning);
            Logger.LogInfo($"物品教程：新增 {count}，可查 {ItemLessons.Ids.Length}。");
        }
        catch (Exception ex) { Logger.LogError("物品教程更新失败：" + ex); }
    }

    [HarmonyPatch(typeof(TutorialHandler), "Start"), HarmonyPrefix]
    private static void BeforeTutorial() => instance?.SyncTutorial();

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
            recipes.Load(Recipes.recipes.ToArray(), Logger.LogWarning);
            editor.Refreshed("", "已检查新增物品与配方。", false);
        }
        recipeCount = Recipes.recipes?.Count ?? 0;
        if (added.Length != 0 || moreRecipes) live.Track(items.Paths.Concat(recipes.Paths));
        if (added.Length != 0 || language != Locale.currentLang || known.Count != Item.GlobalItems.Count)
        {
            foreach (var key in known.Keys.Where(id => !Item.GlobalItems.ContainsKey(id)).ToArray()) known.Remove(key);
            SyncTutorial();
        }
    }

    private void RefreshCrafting()
    {
        try
        {
            var camera = PlayerCamera.main;
            if (!camera || !camera.craftingPanel || !camera.craftingPanel.activeInHierarchy) return;
            camera.RefreshRecipeList();
            if (camera.selectedRecipe >= 0 && camera.selectedRecipe < Recipes.recipes.Count)
                camera.RefreshCurrentlySelectedRecipe();
        }
        catch (Exception ex) { Logger.LogWarning("制作面板刷新失败：" + ex.Message); }
    }

    private void Update()
    {
        if (live == null || Time.realtimeSinceStartup < nextPoll) return;
        nextPoll = Time.realtimeSinceStartup + .04f;
        try
        {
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
                editor.Refreshed(path, "热重载成功：" + Path.GetFileName(path), false);
                RefreshCrafting();
                Logger.LogInfo("热重载成功：" + path);
            }
            return true;
        }
        catch (Exception ex)
        {
            Logger.LogWarning($"热重载失败，保留生效值：{path}：{ex.Message}");
            if (!manual) editor.Refreshed(path, "热重载失败：" + ex.Message, true);
            return false;
        }
    }

    private void ManualReload()
    {
        if (live == null) { Reload(); return; }
        int failed = items.Paths.Concat(recipes.Paths).Count(path => !RefreshFile(path, true));
        RefreshCrafting();
        editor.Refreshed(null, failed == 0 ? "已热重载全部属性与配方。" : $"{failed} 个文件加载失败，已保留生效值，详情见日志。", failed != 0);
    }

    [HarmonyPatch(typeof(Item), "Start"), HarmonyPostfix]
    [HarmonyAfter(CUCoreLibPlugin.GUID, OtherConfig), HarmonyPriority(Priority.Last)]
    private static void ApplyBag(Item __instance) => instance?.items.ApplyContainer(__instance);

    private bool Visible(PlayerCamera camera) => debug && camera && camera.body && camera.radialOpen &&
        camera.radialMenu && camera.radialMenu.gameObject.activeInHierarchy && !PauseHandler.paused &&
        !camera.dragItem && (!camera.tradeMenu || !camera.tradeMenu.activeSelf);

    [HarmonyPatch(typeof(PlayerCamera), nameof(PlayerCamera.HandleInput)), HarmonyPrefix]
    private static bool AllowInput(PlayerCamera __instance) => !ItemGuideCourse.Active && (!instance || !instance.Visible(__instance) || !instance.editor.IsOpen);

    [HarmonyPatch(typeof(PlayerCamera), "HandleDragging"), HarmonyPrefix]
    private static bool AllowDrag(PlayerCamera __instance) => !ItemGuideCourse.Active && (!instance || !instance.Visible(__instance) || !instance.editor.CapturesMouse);

    private void OnGUI()
    {
        if (!Visible(PlayerCamera.main)) { editor.Close(); return; }
        editor.Draw();
    }

    private void OnDestroy()
    {
        harmony.UnpatchSelf();
        editor.Dispose();
        instance = null;
    }
}
