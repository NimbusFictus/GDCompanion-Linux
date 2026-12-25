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

    /// <summary>A file from an older build or edited by hand can hold nulls where the code expects values (a profile without entries, an entry without a prefix, a prefix without a record path). Everything is brought into a usable shape; entries without a record path are dropped.</summary>
    private static AffixChoice FixChoice(AffixChoice? choice) =>
        choice is null || choice.RecordPath is null ? AffixChoice.None : choice with { Proof = choice.Proof ?? "", Name = choice.Name ?? "", Classification = choice.Classification ?? "", Description = choice.Description ?? "" };

    private static List<SpawnProfile> Normalise(List<SpawnProfile>? profiles)
    {
        var result = new List<SpawnProfile>();
        foreach (var profile in profiles ?? [])
        {
            if (profile is null) continue;
            profile.Name ??= "";
            profile.Entries = (profile.Entries ?? []).Where(e => e is not null && e.RecordPath is not null)
                .Select(e => e with { Name = e.Name ?? "", Prefix = FixChoice(e.Prefix), Suffix = FixChoice(e.Suffix) }).ToList();
            result.Add(profile);
        }
        return result;
    }

    /// <summary>Set when the file exists but could not be read (rights, I/O): saving would replace the good file with an empty list.</summary>
    public static bool SaveBlocked { get; private set; }

    public static List<SpawnProfile> Load()
    {
        SaveBlocked = false;
        try
        {
            if (File.Exists(PathName)) return Normalise(JsonSerializer.Deserialize<List<SpawnProfile>>(File.ReadAllText(PathName), Options));
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            if (ex is not JsonException) { SaveBlocked = true; return []; }
            // keep the unreadable file for inspection instead of overwriting it silently
            try { File.Copy(PathName, PathName + ".unreadable-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"), true); } catch (Exception ex2) when (ex2 is IOException or UnauthorizedAccessException) { }
        }
        return [];
    }

    private sealed class ExportFile
    {
        public string Format { get; set; } = "GDCompanion spawn profiles";
        public int Version { get; set; } = 1;
        public List<SpawnProfile> Profiles { get; set; } = [];
    }

    /// <summary>Writes profiles to a file that can be given to someone else (or kept as a backup) and read back with <see cref="Import"/>.</summary>
    public static void Export(IEnumerable<SpawnProfile> profiles, string path)
    {
        var file = new ExportFile { Profiles = profiles.ToList() };
        var temporary = path + ".new";
        File.WriteAllText(temporary, JsonSerializer.Serialize(file, Options));
        File.Move(temporary, path, true);
    }

    /// <summary>Reads profiles from a file written by Export, or from a plain list as in spawn-profiles.json. The content is checked: size, number of entries, record paths, names, quantities. Throws InvalidDataException with a plain message when the file cannot be used.</summary>
    public static List<SpawnProfile> Import(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists) throw new InvalidDataException("The file does not exist.");
        if (info.Length > 4_000_000) throw new InvalidDataException("The file is larger than 4 MB: it is not a spawn profile file.");
        List<SpawnProfile>? profiles;
        try
        {
            var text = File.ReadAllText(path);
            using var document = JsonDocument.Parse(text);
            profiles = document.RootElement.ValueKind == JsonValueKind.Array
                ? JsonSerializer.Deserialize<List<SpawnProfile>>(text, Options)
                : JsonSerializer.Deserialize<ExportFile>(text, Options)?.Profiles;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { throw new InvalidDataException("This is not a readable spawn profile file (" + ex.Message + ")."); }
        if (profiles is null || profiles.Count == 0) throw new InvalidDataException("The file contains no profiles.");
        if (profiles.Count > 200) throw new InvalidDataException("The file contains more than 200 profiles.");
        if (profiles.Any(p => p is null)) throw new InvalidDataException("The file contains an empty profile entry.");
        foreach (var profile in profiles)
        {
            profile.Name = Clean(profile.Name, 80);
            if (profile.Name.Length == 0) profile.Name = "Imported profile";
            if (profile.Entries is null) profile.Entries = [];
            if (profile.Entries.Count > 500) throw new InvalidDataException($"The profile '{profile.Name}' has more than 500 entries.");
            for (var i = 0; i < profile.Entries.Count; i++)
            {
                var entry = profile.Entries[i];
                if (entry is null || entry.RecordPath is null || !entry.RecordPath.StartsWith("records/", StringComparison.OrdinalIgnoreCase) || entry.RecordPath.Length > 300 || entry.RecordPath.Any(char.IsControl))
                    throw new InvalidDataException($"The profile '{profile.Name}' has an entry without a valid record path (entry {i + 1}).");
                var prefix = FixChoice(entry.Prefix); var suffix = FixChoice(entry.Suffix);   // a prefix like {} has a null record path: it counts as none
                var affixed = prefix.RecordPath.Length > 0 || suffix.RecordPath.Length > 0;
                if (entry.Quantity < 1 || entry.Quantity > (affixed ? 100 : 1000)) throw new InvalidDataException($"The profile '{profile.Name}': quantity of entry {i + 1} is outside the allowed range.");
                profile.Entries[i] = entry with { Name = Clean(entry.Name ?? "", 120), Prefix = prefix, Suffix = suffix };
            }
        }
        return profiles;
    }

    private static string Clean(string value, int max)
    {
        var text = new string((value ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
        return text.Length > max ? text[..max] : text;
    }

    public static void Save(IEnumerable<SpawnProfile> profiles)
    {
        if (SaveBlocked) throw new IOException($"{PathName} could not be read when the app started, so it is not overwritten. Check the rights of the file and restart the app.");
        Directory.CreateDirectory(Path.GetDirectoryName(PathName)!);
        var temporary = PathName + ".new";
        File.WriteAllText(temporary, JsonSerializer.Serialize(profiles.ToList(), Options));
        File.Move(temporary, PathName, true);
    }
}
