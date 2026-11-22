namespace GrimDawnCompanion.Core;

/// <summary>Display names of places, read from the game records and the text archive while the catalog is built (schema 20):
/// the zone of a rift-gate map entry (records/ui/riftgatemap/locations: ZoneNameTag) and the journal name of a devotion shrine (records/interactive/devotionshrine*: journalTag).
/// The checklist shows these instead of record and level ids.</summary>
public static class PlaceNames
{
    public static KeyValuePair<string, string>? Read(string relativePath, IEnumerable<string> lines, IReadOnlyDictionary<string, string> tags)
    {
        var path = AffixLabels.Normalize(relativePath);
        string field;
        if (path.StartsWith("records/ui/riftgatemap/locations/", StringComparison.Ordinal)) field = "ZoneNameTag,";
        else if (path.StartsWith("records/interactive/devotionshrine", StringComparison.Ordinal)) field = "journalTag,";
        else return null;
        foreach (var line in lines)
        {
            if (!line.StartsWith(field, StringComparison.Ordinal)) continue;
            var tag = line[field.Length..].TrimEnd(',').Trim();
            if (tag.Length > 0 && tags.TryGetValue(tag, out var text) && AffixLabels.Clean(text) is { Length: > 0 } clean) return new(path, clean);
        }
        return null;
    }

    /// <summary>The zone name of a rift gate map entry without the trailing " Rift" ("Devil's Crossing Rift" becomes "Devil's Crossing").</summary>
    public static string ZoneLabel(string text) => text.EndsWith(" Rift", StringComparison.Ordinal) ? text[..^5] : text;
}
