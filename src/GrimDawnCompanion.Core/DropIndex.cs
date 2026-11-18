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

    public string Describe(string itemPath)
    {
        if (!_parents.ContainsKey(itemPath)) return "";
        var hits = new List<Hit>();
        var budget = 60000;
        Walk(itemPath, 0, int.MaxValue, [], hits, ref budget, 0);
        if (hits.Count == 0) return "";
        var sb = new StringBuilder();
        var chests = hits.Where(h => h.Kind == "chest").GroupBy(h => h.Label).Select(g => g.Key).Order().ToList();
        if (chests.Count > 0) sb.AppendLine("Chests: " + Cap(chests, 8));
        var random = hits.Where(h => h.Kind == "random").GroupBy(h => h.Label)
            .Select(g => (Label: g.Key, Min: g.Min(h => h.MinLevel), Max: g.Max(h => h.MaxLevel)))
            .OrderBy(x => IsGeneric(x.Label) ? 1 : 0).ThenBy(x => x.Min).ThenBy(x => x.Label).ToList();
        var monsters = hits.Where(h => h.Kind == "monster").Select(h => { var i = h.Label.IndexOf('|'); return (Class: h.Label[..i], Name: h.Label[(i + 1)..]); }).Distinct().ToList();
        static string Plural(int n, string word) => $"{n} {word}";
        var bosses = monsters.Where(m => m.Class is "SuperBoss" or "Boss" or "Quest").Select(m => m.Name).Distinct().Order().ToList();
        var heroes = monsters.Where(m => m.Class == "Hero").Select(m => m.Name).Distinct().Order().ToList();
        var champions = monsters.Where(m => m.Class == "Champion").Select(m => m.Name).Distinct().ToList();
        var commons = monsters.Where(m => m.Class == "Common").Select(m => m.Name).Distinct().ToList();
        var total = monsters.Select(m => m.Name).Distinct().Count();
        if (total > 0 && total <= 40)
        {
            if (bosses.Count > 0) sb.AppendLine("Bosses and quest monsters: " + Cap(bosses, 10));
            if (heroes.Count > 0) sb.AppendLine("Heroes: " + Cap(heroes, 8));
            if (champions.Count + commons.Count > 0)
                sb.AppendLine("Also dropped by: " + Cap(champions.Concat(commons).Distinct().Order().ToList(), 10) + ".");
        }
        else if (total > 40)
        {
            var parts = new[] { bosses.Count > 0 ? Plural(bosses.Count, "bosses/quest monsters") : "", heroes.Count > 0 ? Plural(heroes.Count, "heroes") : "", champions.Count > 0 ? Plural(champions.Count, "champions") : "", commons.Count > 0 ? Plural(commons.Count, "regular types") : "" }.Where(x => x.Length > 0);
            sb.AppendLine($"Common drop: {total} monster types can drop it ({string.Join(", ", parts)}).");
            if (bosses.Count > 0) sb.AppendLine("Examples: " + Cap(bosses, 4) + ".");
        }
        if (random.Count > 0) sb.AppendLine("Random loot pools: " + Cap(random.Select(x => $"{x.Label} (level {Range(x.Min, x.Max)})").ToList(), 8));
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
            if (parent.Class == "Monster") { hits.Add(new Hit("monster", parent.Label, lo, hi)); continue; }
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
