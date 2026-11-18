namespace GrimDawnCompanion.Core;

/// <summary>Links items to their sets: the set name for every member and the list of pieces per set.</summary>
public sealed class SetIndex
{
    private readonly Dictionary<string, List<ItemRecord>> _pieces = new(StringComparer.Ordinal);
    public static SetIndex Empty { get; } = new();

    public IReadOnlyList<ItemRecord> PiecesOf(ItemRecord? item) =>
        item is not null && item.SetPath.Length > 0 && _pieces.TryGetValue(item.SetPath, out var list) ? list : [];

    /// <summary>Returns the items with SetName filled in and the index; members come from the set record's list and from the items' own itemSetName.</summary>
    public static (List<ItemRecord> Items, SetIndex Index) Build(IReadOnlyList<ItemRecord> items, IReadOnlyList<ItemSetRecord> sets)
    {
        var index = new SetIndex();
        var byPath = new Dictionary<string, ItemRecord>(StringComparer.Ordinal);
        foreach (var item in items) byPath.TryAdd(item.RecordPath, item);
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var set in sets) names[set.RecordPath] = set.Name;
        var members = new Dictionary<string, SortedDictionary<string, ItemRecord>>(StringComparer.Ordinal);
        void Add(string setPath, ItemRecord item)
        {
            if (!members.TryGetValue(setPath, out var d)) members[setPath] = d = new(StringComparer.Ordinal);
            d[item.RecordPath] = item;
        }
        foreach (var set in sets)
            foreach (var path in set.Members)
                if (byPath.TryGetValue(path, out var item)) Add(set.RecordPath, item);
        foreach (var item in items)
            if (item.SetPath.Length > 0) Add(item.SetPath, item);
        var result = new List<ItemRecord>(items.Count);
        foreach (var item in items)
        {
            var setPath = item.SetPath;
            if (setPath.Length == 0 && members.Any(m => m.Value.ContainsKey(item.RecordPath))) setPath = members.First(m => m.Value.ContainsKey(item.RecordPath)).Key;
            if (setPath.Length == 0 || !names.TryGetValue(setPath, out var name)) { result.Add(item); continue; }
            result.Add(item with { SetPath = setPath, SetName = name });
        }
        var resolved = new Dictionary<string, ItemRecord>(StringComparer.Ordinal);
        foreach (var r in result) resolved[r.RecordPath] = r;
        foreach (var (setPath, d) in members)
            index._pieces[setPath] = d.Keys.Select(k => resolved.TryGetValue(k, out var r) ? r : d[k]).OrderBy(r => r.Slot, StringComparer.Ordinal).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        return (result, index);
    }
}
