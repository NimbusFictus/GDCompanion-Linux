using System.Globalization;
using System.Text.RegularExpressions;

namespace GrimDawnCompanion.Core;

/// <summary>Turns the raw blueprint data of the catalog (record paths) into readable text: what it creates, ingredients, cost.</summary>
public static class BlueprintResolver
{
    public static List<ItemRecord> Apply(IReadOnlyList<ItemRecord> items)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        var slots = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in items) if (item.Slot.Length > 0) slots.TryAdd(item.RecordPath, item.Slot);
        foreach (var item in items)
            if (!item.NameUnavailable || !names.ContainsKey(item.RecordPath)) names[item.RecordPath] = item.Name;
        var result = new List<ItemRecord>(items.Count);
        foreach (var item in items)
        {
            if (item.Blueprint is not { } bp) { result.Add(item); continue; }
            var creates = NameOf(bp.ResultPath, names) + (bp.ResultQuantity > 1 ? $" ×{bp.ResultQuantity}" : "");
            var ingredients = string.Join(", ", bp.Reagents.Select(r => $"{r.Quantity}× {NameOf(r.Path, names)}"));
            var cost = bp.Cost > 0 ? bp.Cost.ToString("N0", CultureInfo.InvariantCulture) + " iron bits" : "";
            var parts = new List<string>();
            if (item.Properties.Length > 0) parts.Add(item.Properties);
            parts.Add("Creates: " + creates);
            if (ingredients.Length > 0) parts.Add("Ingredients: " + ingredients);
            if (cost.Length > 0) parts.Add("Cost: " + cost);
            var resultType = bp.ResultPath.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(r => slots.GetValueOrDefault(r.Trim(), "")).FirstOrDefault(x => x.Length > 0) ?? "";
            result.Add(item with { Properties = string.Join(" | ", parts), BlueprintType = resultType, BlueprintCreates = creates, BlueprintIngredients = ingredients, BlueprintCost = cost });
        }
        return result;
    }

    private static string NameOf(string pathList, IReadOnlyDictionary<string, string> names)
    {
        var parts = pathList.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(p => One(p, names)).Distinct().ToList();
        if (parts.Count == 0) return "?";
        return parts.Count <= 3 ? string.Join(" or ", parts) : string.Join(" or ", parts.Take(3)) + $" or {parts.Count - 3} more";
    }

    private static string One(string path, IReadOnlyDictionary<string, string> names)
    {
        if (names.TryGetValue(path, out var name) && name.Length > 0) return name;
        var file = Path.GetFileNameWithoutExtension(path);
        var readable = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(Regex.Replace(Regex.Replace(file, "^[a-z]+[0-9]*[a-z]?_", "", RegexOptions.IgnoreCase), "[_-]+", " ").Trim().ToLowerInvariant());
        if (path.Contains("/loottables/", StringComparison.Ordinal)) return $"random item ({readable})";
        return readable.Length > 0 ? readable : file;
    }
}
