using System;
using System.Collections.Generic;
using System.Linq;

namespace ModifyItemAttributes;

// One row per product (liquids and solid items have separate ID spaces). Search has
// its own fold state so clearing the search restores the user's original view.
internal sealed class RecipeBrowser
{
    internal sealed class Row
    {
        internal string Label, Mod;
        internal int Count;
        internal bool Open;
        internal RecipeEntry[] Choices;
    }

    internal readonly List<Row> Rows = new();
    internal int ItemCount { get; private set; }
    private readonly HashSet<string> expanded = new(StringComparer.Ordinal);
    private readonly HashSet<string> searchClosed = new(StringComparer.Ordinal);
    private string query = "";

    internal void Reset()
    {
        expanded.Clear();
        searchClosed.Clear();
        query = "";
    }

    internal void Toggle(string mod)
    {
        var state = query.Length == 0 ? expanded : searchClosed;
        if (!state.Add(mod)) state.Remove(mod);
    }

    internal static RecipeEntry[] Variants(RecipeCatalog catalog, RecipeEntry selected) =>
        (selected.Disabled ? catalog.Removed : catalog.Display)
            .Where(e => e.ResultId == selected.ResultId && e.Liquid == selected.Liquid).ToArray();

    internal void Build(RecipeCatalog catalog, string term, bool removed, bool attributes = false)
    {
        Rows.Clear();
        ItemCount = 0;
        if (catalog == null) return;
        term = term.Trim();
        if (term != query) searchClosed.Clear();
        query = term;
        bool Matches(string s) => s?.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0;
        var entries = removed ? catalog.Removed : catalog.Display;
        if (attributes) entries = entries.Where(e => !e.Liquid);
        foreach (var group in entries.GroupBy(catalog.Owner).OrderBy(g => g.Key == "原版" ? 0 : 1).ThenBy(g => g.Key))
        {
            bool whole = term.Length == 0 || Matches(group.Key);
            var products = group.GroupBy(e => (e.ResultId, e.Liquid))
                .Where(p => whole || p.Any(e => Matches(e.Search)))
                .OrderBy(p => p.First().Title).ThenBy(p => p.Key.ResultId, StringComparer.Ordinal).ToArray();
            if (products.Length == 0) continue;
            bool open = term.Length == 0 ? expanded.Contains(group.Key) : !searchClosed.Contains(group.Key);
            Rows.Add(new Row { Mod = group.Key, Label = group.Key, Count = products.Length, Open = open });
            ItemCount += products.Length;
            if (!open) continue;
            foreach (var product in products)
            {
                var choices = product.OrderByDescending(e => !whole && Matches(e.Search))
                    .ThenByDescending(e => !attributes && e.RecipeName != null).ToArray();
                var first = choices[0];
                string label = first.ResultId;
                if (!first.Liquid && Item.GlobalItems.TryGetValue(first.ResultId, out var info)) label = info?.fullName ?? first.ResultId;
                Rows.Add(new Row { Mod = group.Key, Choices = choices, Label = label,
                    Count = first.Product == null ? choices.Length : 0 });
            }
        }
    }
}
