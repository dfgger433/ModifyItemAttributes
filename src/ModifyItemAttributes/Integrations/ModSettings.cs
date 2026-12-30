using System;
using CUCoreLib.Data;

namespace ModifyItemAttributes;

internal static class ModSettings
{
    internal static ModOptionDefinition DebugOption(Action<bool> apply) =>
        ModOptionDefinition.Bool(
            "modifyitemattributes.recipe_debug",
            MiaText.Get("settings.debug.label"),
            MiaText.Get("settings.debug.description"),
            MiaText.Get("settings.category"),
            false,
            apply).LocalOnly();
}
