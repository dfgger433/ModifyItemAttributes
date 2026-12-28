using System;
using CUCoreLib.Data;

namespace ModifyItemAttributes;

internal static class ModSettings
{
    internal static ModOptionDefinition DebugOption(Action<bool> apply) =>
        ModOptionDefinition.Bool("modifyitemattributes.recipe_debug", "调试：背包配方编辑器",
            "打开背包时显示「配置配方」。保存后立即生效，并写入配方文件。", "物品与配方", false, apply).LocalOnly();
}
