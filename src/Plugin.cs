using System;
using System.IO;
using BepInEx;
using CUCoreLib;
using CUCoreLib.Data;
using CUCoreLib.Registries;
using HarmonyLib;
using UnityEngine;

namespace ModifyItemAttributes;

/// <summary>在世界注册完成后加载物品与配方目录，并提供本地背包调试入口。</summary>
[BepInPlugin(Id, "Modify Item Attributes", "1.0.0")]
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

    private void Awake()
    {
        instance = this;
        folder = Path.Combine(Paths.ConfigPath, "ModifyItemAttributes");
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
        try
        {
            items.Load(Path.Combine(folder, "items.json"), Logger.LogWarning);
            Logger.LogInfo($"已扫描 {Item.GlobalItems.Count} 件物品。");
        }
        catch (Exception ex) { Logger.LogError("items.json 加载失败：" + ex); }
        try
        {
            var recipes = new RecipeCatalog(Path.Combine(folder, "recipes.json"));
            recipes.Load(Recipes.recipes, Logger.LogWarning);
            editor.Bind(recipes);
            Logger.LogInfo($"已扫描 {recipes.Entries.Count} 条配方。");
        }
        catch (Exception ex) { Logger.LogError("recipes.json 加载失败：" + ex); }
    }

    [HarmonyPatch(typeof(Item), "Start"), HarmonyPostfix]
    [HarmonyAfter(CUCoreLibPlugin.GUID, OtherConfig), HarmonyPriority(Priority.Last)]
    private static void ApplyBag(Item __instance) => instance?.items.ApplyContainer(__instance);

    private bool Visible(PlayerCamera camera) => debug && camera && camera.body && camera.radialOpen &&
        camera.radialMenu && camera.radialMenu.gameObject.activeInHierarchy && !PauseHandler.paused &&
        !camera.dragItem && (!camera.tradeMenu || !camera.tradeMenu.activeSelf);

    [HarmonyPatch(typeof(PlayerCamera), nameof(PlayerCamera.HandleInput)), HarmonyPrefix]
    private static bool AllowInput(PlayerCamera __instance) => !instance || !instance.Visible(__instance) || !instance.editor.IsOpen;

    [HarmonyPatch(typeof(PlayerCamera), "HandleDragging"), HarmonyPrefix]
    private static bool AllowDrag(PlayerCamera __instance) => !instance || !instance.Visible(__instance) || !instance.editor.CapturesMouse;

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
