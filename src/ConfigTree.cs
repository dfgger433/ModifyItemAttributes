using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace ModifyItemAttributes;

// Folder and file labels are for humans. Identity stays in the JSON even after a translation changes.
internal sealed class ConfigTree
{
    internal const string Attributes = "Attributes", Formulas = "Recipes";
    private readonly string root;
    private readonly Dictionary<string, string> paths = new(StringComparer.Ordinal);
    private readonly HashSet<string> used = new(StringComparer.OrdinalIgnoreCase);
    internal readonly Dictionary<string, ItemRow> Products = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Regex Markup = new("<[^>]*>|[\\x00-\\x1f\\\\/:*?\"<>|]", RegexOptions.Compiled);
    private static readonly Regex Fingerprint = new(":[0-9a-fA-F]{24}(:[0-9]+)?$");

    internal static string BesidePlugin(string location)
    {
        if (string.IsNullOrWhiteSpace(location) || !Path.IsPathRooted(location))
            throw new InvalidDataException("无法确认插件 DLL 的绝对位置。");
        return Path.GetDirectoryName(Path.GetFullPath(location));
    }

    internal ConfigTree(string root, Action<string> warn)
    {
        this.root = root;
        foreach (string kind in new[] { Attributes, Formulas })
        {
            string dir = Path.Combine(root, kind);
            string legacy = Path.Combine(root, kind == Attributes ? "属性" : "配方");
            if (Directory.Exists(legacy))
            {
                if (!Directory.Exists(dir)) Directory.Move(legacy, dir);
                else warn($"{legacy} 和 {dir} 同时存在，仅使用英文目录；请核对旧文件后手动合并。");
            }
            Directory.CreateDirectory(dir);
            foreach (var path in Directory.EnumerateFiles(dir, "*.json", SearchOption.AllDirectories))
            {
                if (!path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;
                used.Add(path);
                try
                {
                    if (kind == Attributes)
                    {
                        var data = new JsonCatalog<ItemRow>(path, "item").GetOrAdd("item", null);
                        if (!string.IsNullOrEmpty(data.Id)) RegisterItem(data, path);
                    }
                    else
                    {
                        var file = new JsonCatalog<RecipeRow>(path);
                        foreach (var key in file.Keys)
                            if (!RecipeEntry.IsCustomKey(key)) paths[Identity(kind, OriginalId(key), (string)file.Raw(key)["modId"])] = path;
                    }
                }
                catch (Exception ex) { warn($"{path}：{ex.Message}"); }
            }
        }
    }

    // Upgrade 1.2 at launch. A fresh install waits for the game registries.
    internal static void UpgradeExisting(string root, Action<string> warn)
    {
        if (!Directory.Exists(Path.Combine(root, "属性")) && !Directory.Exists(Path.Combine(root, "配方"))) return;
        var tree = new ConfigTree(root, warn);
        foreach (var product in tree.Products)
        {
            try
            {
                var file = new JsonCatalog<RecipeRow>(product.Key);
                RecipeMarker.Ensure(file, product.Value);
                file.SaveIfChanged();
            }
            catch (Exception ex) { warn($"升级占位文件失败：{product.Key}：{ex.Message}"); }
        }
    }

    private static string OriginalId(string key) => Fingerprint.Replace(key, "");
    private static string Identity(string kind, string id, string guid) => kind + "\n" + guid + "\n" + id;
    private static string Label(string value, string fallback)
    {
        string clean = Markup.Replace(value ?? "", "").Trim().TrimEnd('.', ' ');
        if (clean.Length == 0) clean = Markup.Replace(fallback ?? "", "_").Trim().TrimEnd('.', ' ');
        if (clean.Length == 0) clean = "未命名";
        if (clean.Length > 52) clean = clean.Substring(0, char.IsHighSurrogate(clean[51]) ? 51 : 52).TrimEnd('.', ' ');
        return Regex.IsMatch(clean, @"^(CON|AUX|PRN|NUL|COM[1-9]|LPT[1-9])(\.|$)", RegexOptions.IgnoreCase) ? "_" + clean : clean;
    }

    private string Resolve(string kind, string id, string name, string guid, string mod)
    {
        string identity = Identity(kind, id, kind == Attributes ? null : guid);
        if (paths.TryGetValue(identity, out var known)) return known;
        string owner = string.IsNullOrWhiteSpace(guid) ? "原版" : Label(mod, guid);
        string dir = Path.Combine(root, kind, owner);
        string stem = Label(name, id);
        string path = Path.Combine(dir, stem + ".json");
        if (used.Contains(path))
        {
            // A damaged file must remain visible and must not be silently replaced by defaults.
            if (!paths.Values.Contains(path, StringComparer.OrdinalIgnoreCase)) return path;
            string unique = stem + " [" + Label(id, "id") + "]";
            path = Path.Combine(dir, unique + ".json");
            for (int n = 2; used.Contains(path); n++) path = Path.Combine(dir, unique + "-" + n + ".json");
        }
        used.Add(path);
        return paths[identity] = path;
    }

    private string RegisterItem(ItemRow row, string attributePath)
    {
        paths[Identity(Attributes, row.Id, null)] = attributePath;
        string suffix = attributePath.Substring(Path.Combine(root, Attributes).Length + 1);
        string recipePath = Path.Combine(root, Formulas, suffix);
        Products[recipePath] = row;
        string key = Identity(Formulas, row.Id, row.ModId);
        if (!paths.ContainsKey(key)) paths[key] = recipePath;
        used.Add(recipePath);
        return attributePath;
    }

    internal string ItemPath(ItemRow row) => RegisterItem(row, Resolve(Attributes, row.Id, row.Name, row.ModId, row.Mod));
    internal string RecipePath(string key, string name, RecipeRow row) => Resolve(Formulas, OriginalId(key), name, row.ModId, row.Mod);

    // Import v1 only into missing files/keys. Never modify source files or overwrite an edited split file.
    internal void ImportLegacy(Action<string> warn)
    {
        var names = new Dictionary<string, string>();
        try
        {
            var items = new JsonCatalog<ItemRow>(Path.Combine(root, "items.json"));
            foreach (var id in items.Keys)
            {
                try
                {
                    var row = items.GetOrAdd(id, null);
                    Check.Require(row.Id == id, "物品 ID 不一致");
                    names[id] = row.Name;
                    string path = ItemPath(row);
                    if (File.Exists(path)) continue;
                    var target = new JsonCatalog<ItemRow>(path, id);
                    target.Seed(id, items.Raw(id));
                    target.SaveIfChanged();
                }
                catch (Exception ex) { warn($"迁移物品 {id}：{ex.Message}"); }
            }
        }
        catch (Exception ex) { warn("旧物品表：" + ex.Message); }
        try
        {
            var recipes = new JsonCatalog<RecipeRow>(Path.Combine(root, "recipes.json"));
            var groups = new Dictionary<string, JsonCatalog<RecipeRow>>(StringComparer.OrdinalIgnoreCase);
            foreach (var key in recipes.Keys)
            {
                try
                {
                    var row = recipes.GetOrAdd(key, null);
                    names.TryGetValue(OriginalId(key), out var name);
                    string path = RecipePath(key, name, row);
                    if (!groups.TryGetValue(path, out var target)) groups[path] = target = new JsonCatalog<RecipeRow>(path);
                    target.Seed(key, recipes.Raw(key));
                }
                catch (Exception ex) { warn($"迁移配方 {key}：{ex.Message}"); }
            }
            foreach (var file in groups.Values) file.SaveIfChanged();
        }
        catch (Exception ex) { warn("旧配方表：" + ex.Message); }
    }
}
