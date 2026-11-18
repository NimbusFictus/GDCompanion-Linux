using System.Text;

namespace GrimDawnCompanion.Core;

/// <summary>
/// "Where does it drop": follows the loot system upwards from an item (loot tables, level tables, master tables, chests) and tells chests that can hold it
/// and the random-drop categories with the monster level range they apply to. Which monsters use a master table is not part of the item data.
/// </summary>
public sealed class DropIndex
{
    private readonly Dictionary<string, List<(LootNode Parent, int Index)>> _parents = new(StringComparer.Ordinal);
    public static DropIndex Empty { get; } = new([]);
    public bool IsEmpty => _parents.Count == 0;
    public bool IsKnown(string itemPath) => _parents.ContainsKey(itemPath);

    public DropIndex(IEnumerable<LootNode> nodes)
    {
        foreach (var node in nodes)
            for (var i = 0; i < node.Children.Count; i++)
            {
                var child = node.Children[i];
                if (!_parents.TryGetValue(child, out var list)) _parents[child] = list = [];
                list.Add((node, i));
            }
    }

    private readonly record struct Hit(string Kind, string Label, int MinLevel, int MaxLevel);

    /// <summary>The full result for one item: every monster by class, chests, and loot pools with their level range.</summary>
    public sealed record DropMonster(string Name, string Class, string RecordPath)
    {
        public override string ToString() => Name;
    }

    public sealed record DropInfo(IReadOnlyList<DropMonster> Bosses, IReadOnlyList<DropMonster> Heroes, IReadOnlyList<DropMonster> Champions, IReadOnlyList<DropMonster> Regular,
        IReadOnlyList<string> Chests, IReadOnlyList<string> Pools)
    {
        public int MonsterCount => Bosses.Count + Heroes.Count + Champions.Count + Regular.Count;
        public static DropInfo None { get; } = new([], [], [], [], [], []);
    }

    public DropInfo Analyse(string itemPath)
    {
        if (!_parents.ContainsKey(itemPath)) return DropInfo.None;
        var hits = new List<Hit>();
        var budget = 60000;
        Walk(itemPath, 0, int.MaxValue, [], hits, ref budget, 0);
        var monsters = hits.Where(h => h.Kind == "monster").Select(h =>
        {
            var parts = h.Label.Split('|', 3);
            return new DropMonster(parts.Length > 1 ? parts[1] : h.Label, parts[0], parts.Length > 2 ? parts[2] : "");
        }).DistinctBy(m => m.RecordPath).ToList();
        List<DropMonster> Names(Func<string, bool> classes) => monsters.Where(m => classes(m.Class)).OrderBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var pools = hits.Where(h => h.Kind == "random").GroupBy(h => h.Label)
            .Select(g => (Label: g.Key, Min: g.Min(h => h.MinLevel), Max: g.Max(h => h.MaxLevel))).OrderBy(x => x.Min).ThenBy(x => x.Label)
            .Select(x => $"{x.Label} (level {Range(x.Min, x.Max)})").ToList();
        return new DropInfo(Names(c => c is "SuperBoss" or "Boss" or "Quest"), Names(c => c == "Hero"), Names(c => c == "Champion"), Names(c => c == "Common"),
            hits.Where(h => h.Kind == "chest").Select(h => h.Label).Distinct().Order().ToList(), pools);
    }

    /// <summary>Short text for the catalog details: monsters only (chests and loot pools are in the detail page).</summary>
    public string Describe(string itemPath)
    {
        if (!_parents.ContainsKey(itemPath)) return "";
        var d = Analyse(itemPath);
        var total = d.MonsterCount;
        if (total == 0) return d.Chests.Count + d.Pools.Count > 0 ? "No monster in the game data drops it directly (chests and loot pools only: see 'Where It Drops')." : "";
        var sb = new StringBuilder();
        if (total <= 40)
        {
            if (d.Bosses.Count > 0) sb.AppendLine("Bosses and quest monsters: " + Cap(d.Bosses.Select(m => m.Name).ToList(), 8));
            if (d.Heroes.Count > 0) sb.AppendLine("Heroes: " + Cap(d.Heroes.Select(m => m.Name).ToList(), 6));
            var others = d.Champions.Concat(d.Regular).Select(m => m.Name).Distinct().Order().ToList();
            if (others.Count > 0) sb.AppendLine("Also dropped by: " + Cap(others, 8) + ".");
        }
        else
        {
            var parts = new[] { d.Bosses.Count > 0 ? $"{d.Bosses.Count} bosses/quest monsters" : "", d.Heroes.Count > 0 ? $"{d.Heroes.Count} heroes" : "", d.Champions.Count > 0 ? $"{d.Champions.Count} champions" : "", d.Regular.Count > 0 ? $"{d.Regular.Count} regular types" : "" }.Where(x => x.Length > 0);
            sb.AppendLine($"Common drop: {total} monster types can drop it ({string.Join(", ", parts)}).");
            if (d.Bosses.Count > 0) sb.AppendLine("Examples: " + string.Join("; ", d.Bosses.Take(4).Select(m => m.Name)) + (d.Bosses.Count > 4 ? "; …" : "") + ".");
        }
        return sb.ToString().TrimEnd();
    }

    private static string Range(int min, int max) => max >= 1000 ? (min <= 1 ? "any" : $"{min}+") : min == max ? $"{min}" : $"{(min <= 0 ? 1 : min)}–{max}";
    private static string Cap(List<string> list, int n) => list.Count <= n ? string.Join("; ", list) : string.Join("; ", list.Take(n)) + $"; … and {list.Count - n} more";

    private void Walk(string path, int minLevel, int maxLevel, HashSet<string> seen, List<Hit> hits, ref int budget, int depth)
    {
        if (budget-- <= 0 || depth > 12 || !seen.Add(path)) return;
        if (!_parents.TryGetValue(path, out var parents))
        {
            // reached the top of the data we have
            seen.Remove(path);
            return;
        }
        foreach (var (parent, index) in parents)
        {
            var lo = minLevel; var hi = maxLevel;
            if (parent.Class == "LevelTable" && index < parent.Levels.Count)
            {
                var from = parent.Levels[index]; var to = index + 1 < parent.Levels.Count ? parent.Levels[index + 1] - 1 : 9999;
                lo = Math.Max(lo, from); hi = Math.Min(hi, to);
            }
            if (parent.Class == "FixedItemContainer") { hits.Add(new Hit("chest", parent.Label, 0, 9999)); continue; }
            if (parent.Class == "Monster") { hits.Add(new Hit("monster", parent.Label + "|" + parent.Path, lo, hi)); continue; }
            if (!_parents.ContainsKey(parent.Path))
            {
                // nothing above this record in the item data: it is the entry point used by monsters or other containers
                if (parent.Class is "LootMasterTable" or "LevelTable" or "LootItemTable_DynWeight")
                    hits.Add(new Hit("random", Label(parent.Path), lo == 0 ? 0 : lo, hi));
                continue;
            }
            Walk(parent.Path, lo, hi, seen, hits, ref budget, depth + 1);
        }
        seen.Remove(path);
    }

    // table names of the general monster/gear pools; anything else in a table name (a boss or area) is more specific and listed first
    private static readonly string[] GenericPrefixes = ["Beast", "Hu ", "Gear", "Accessories", "Comp", "Craft", "Tdyn", "Caster", "Axe", "Sword", "Mace", "Dagger", "Ranged", "Shield", "Offhand", "Spear", "Scepter", "Staff"];
    private static bool IsGeneric(string label) => GenericPrefixes.Any(p => label.StartsWith(p, StringComparison.Ordinal)) && label.Split(' ').Length <= 3;

    private static string Label(string path)
    {
        var file = Path.GetFileNameWithoutExtension(path);
        var parts = file.Split('_', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (parts.Count > 0 && (parts[0] is "mt" or "lt" or "tdyn" or "tfix")) parts.RemoveAt(0);
        var text = string.Join(' ', parts);
        return System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(text.ToLowerInvariant());
    }
}
