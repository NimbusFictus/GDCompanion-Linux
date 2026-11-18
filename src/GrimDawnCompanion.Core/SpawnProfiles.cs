using System.Text.Json;
using System.Text.Json.Serialization;

namespace GrimDawnCompanion.Core;

/// <summary>One step of a spawn profile: an item (optionally with prefix and suffix), how many, and the component-completed flag.</summary>
public sealed record SpawnEntry(string RecordPath, string Name, AffixChoice Prefix, AffixChoice Suffix, int Quantity, bool CompleteComponent)
{
    [JsonIgnore] public bool HasAffixes => Prefix.RecordPath.Length > 0 || Suffix.RecordPath.Length > 0;
    [JsonIgnore] public string Display =>
        $"{Quantity}× {Name}" + (HasAffixes ? $"  [{(Prefix.RecordPath.Length > 0 ? Prefix.Name : "–")} / {(Suffix.RecordPath.Length > 0 ? Suffix.Name : "–")}]" : "") + (CompleteComponent ? "  (component completed)" : "");
    public override string ToString() => Display;
}

/// <summary>A named list of spawn entries that can be delivered to the character in one go.</summary>
public sealed class SpawnProfile
{
    public string Name { get; set; } = "";
    public List<SpawnEntry> Entries { get; set; } = [];
    public override string ToString() => Name + (Entries.Count > 0 ? $"  ({Entries.Count})" : "");
}

public static class SpawnProfileStore
{
    private static string PathName => Path.Combine(CompanionDataPaths.DirectoryPath, "spawn-profiles.json");
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static List<SpawnProfile> Load()
    {
        try
        {
            if (File.Exists(PathName)) return JsonSerializer.Deserialize<List<SpawnProfile>>(File.ReadAllText(PathName), Options) ?? [];
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            // keep the unreadable file for inspection instead of overwriting it silently
            try { File.Copy(PathName, PathName + ".unreadable-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"), true); } catch (IOException) { }
        }
        return [];
    }

    public static void Save(IEnumerable<SpawnProfile> profiles)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(PathName)!);
        var temporary = PathName + ".new";
        File.WriteAllText(temporary, JsonSerializer.Serialize(profiles.ToList(), Options));
        File.Move(temporary, PathName, true);
    }
}
