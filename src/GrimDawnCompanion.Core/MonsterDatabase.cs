using System.Text;

namespace GrimDawnCompanion.Core;

/// <summary>One monster type of the game data (a record of records/creatures with a name, a classification and loot tables).</summary>
public sealed record MonsterEntry(string Name, string Classification, string RecordPath, IReadOnlyList<string> LootTables)
{
    /// <summary>Boss and quest monsters are one group in the lists, as in "Where It Drops".</summary>
    public string Group => Classification switch
    {
        "SuperBoss" or "Boss" or "Quest" => "Boss",
        "Hero" => "Hero",
        "Champion" => "Champion",
        _ => "Common",
    };

    public string KindLabel => Classification switch
    {
        "SuperBoss" => "Super boss",
        "Boss" => "Boss",
        "Quest" => "Quest monster",
        "Hero" => "Hero",
        "Champion" => "Champion",
        _ => "Common",
    };

    public override string ToString() => Name + " (" + KindLabel + ")";
}

/// <summary>
/// The reverse of <see cref="DropIndex"/>: from a monster to the items its loot tables can produce.
/// Built from the loot nodes of the catalog (monster nodes list their loot tables, tables list items or further tables).
/// </summary>
public sealed class MonsterDatabase
{
    public static readonly string[] Groups = ["All", "Boss", "Hero", "Champion", "Common"];
    public static MonsterDatabase Empty { get; } = new([], []);

    private const int WalkBudget = 60000;
    private readonly List<MonsterEntry> _all;
    private readonly Dictionary<string, LootNode> _nodes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ItemRecord> _items = new(StringComparer.Ordinal);

    public MonsterDatabase(IEnumerable<LootNode> nodes, IEnumerable<ItemRecord> items)
    {
        var monsters = new List<MonsterEntry>();
        foreach (var node in nodes)
        {
            if (node.Class == "Monster")
            {
                var parts = node.Label.Split('|', 2);
                var classification = parts.Length > 1 ? parts[0] : "Common";
                var name = parts.Length > 1 ? parts[1] : node.Label;
                if (name.Length == 0) continue;
                monsters.Add(new MonsterEntry(name, classification, node.Path, node.Children));
            }
            else _nodes[node.Path] = node;
        }
        foreach (var item in items) _items[Normalize(item.RecordPath)] = item;
        _all = monsters.OrderBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(m => m.RecordPath, StringComparer.Ordinal).ToList();
    }

    public bool IsEmpty => _all.Count == 0;
    public IReadOnlyList<MonsterEntry> All => _all;

    private static string Normalize(string path) => path.Replace('\\', '/').Trim().TrimStart('/').ToLowerInvariant();

    /// <summary>Monsters whose name or record path contains the text; <paramref name="group"/> is one of <see cref="Groups"/>.</summary>
    public IReadOnlyList<MonsterEntry> Search(string text, string group = "All", int limit = 400)
    {
        var term = (text ?? "").Trim();
        IEnumerable<MonsterEntry> query = _all;
        if (group is "Boss" or "Hero" or "Champion" or "Common") query = query.Where(m => m.Group == group);
        if (term.Length > 0)
            query = query.Where(m => m.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase) || m.RecordPath.Contains(term, StringComparison.OrdinalIgnoreCase));
        return query.Take(limit).ToList();
    }

    /// <summary>Every catalog item the monster's loot tables can reach, best classification first. Chests and pools are not part of a monster's loot.</summary>
    public IReadOnlyList<ItemRecord> Drops(MonsterEntry monster)
    {
        var found = new Dictionary<string, ItemRecord>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>();
        foreach (var table in monster.LootTables) queue.Enqueue(table);
        var budget = WalkBudget;
        while (queue.Count > 0 && budget-- > 0)
        {
            var path = queue.Dequeue();
            if (!seen.Add(path)) continue;
            if (_items.TryGetValue(path, out var item)) { found[path] = item; continue; }
            if (!_nodes.TryGetValue(path, out var node)) continue;
            foreach (var child in node.Children) queue.Enqueue(child);
        }
        return found.Values
            .Where(i => i.Slot.Length > 0 && i.Category != "Blueprints")
            .OrderBy(i => ClassificationRank(i.Classification))
            .ThenByDescending(i => i.ItemLevel)
            .ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>Lower number = shown first (legendary before epic, rare, magical and common items).</summary>
    public static int ClassificationRank(string classification) => classification switch
    {
        "Legendary" => 0,
        "Epic" => 1,
        "Rare" => 2,
        "Magical" => 3,
        "Common" => 4,
        "Quest" => 5,
        _ => 6,
    };

    /// <summary>Counts per classification of the drop list, e.g. "3 legendary, 12 rare" (for the page header).</summary>
    public static string Summarize(IReadOnlyList<ItemRecord> drops)
    {
        if (drops.Count == 0) return "No items found in its loot tables (it may drop only components, materials or nothing special).";
        var parts = drops.GroupBy(d => d.Classification.Length == 0 ? "Other" : d.Classification)
            .OrderBy(g => ClassificationRank(g.Key)).ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => g.Count() + " " + g.Key.ToLowerInvariant());
        var sb = new StringBuilder();
        sb.Append(drops.Count).Append(" items can drop: ").Append(string.Join(", ", parts)).Append('.');
        return sb.ToString();
    }
}
