using System;
using CUCoreLib.Data;

namespace ModifyItemAttributes;

internal static class ModSettings
{
    internal static ModOptionDefinition DebugOption(Action<bool> apply) =>
        ModOptionDefinition.Bool("modifyitemattributes.recipe_debug", "调试：背包物品工作台",
            "在背包显示「物品与配方」，分别编辑配方和物品属性。仅单机或房主可用。", "物品与配方", false, apply).LocalOnly();
}
