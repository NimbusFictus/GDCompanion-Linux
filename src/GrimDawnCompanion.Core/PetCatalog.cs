using System.Globalization;
using System.Text.RegularExpressions;

namespace GrimDawnCompanion.Core;

/// <summary>One skill of the player that summons pets (class masteries, devotion, item skills), with what the game data says about the pet.</summary>
public sealed record PetSkillRecord(string RecordPath, string Name, string Group, string Source)
{
    /// <summary>Record class of the skill (Skill_SpawnPet, Skill_TargetedSpawnPet, ...).</summary>
    public string SkillClass { get; init; } = "";
    public int MaxLevel { get; init; }
    public double Cooldown { get; init; }
    /// <summary>Pets that can be out at the same time, one value per skill level.</summary>
    public List<int> PetLimit { get; init; } = [];
    /// <summary>Seconds a pet stays, per skill level; empty = it stays until it dies.</summary>
    public List<double> TimeToLive { get; init; } = [];
    /// <summary>Display names of the pets this skill summons (one or several, e.g. one per skill level).</summary>
    public List<string> PetNames { get; init; } = [];
    /// <summary>Resistances of the strongest pet (highest skill level), e.g. "Physical 90, Fire 200".</summary>
    public string Resistances { get; init; } = "";
    /// <summary>Names of the skills the strongest pet uses.</summary>
    public List<string> PetSkills { get; init; } = [];
    /// <summary>Records of the pets, one per skill level.</summary>
    public List<string> PetRecords { get; init; } = [];
}

/// <summary>What is needed from a pet record (Class PetPlayerScaling or Pet) to describe it.</summary>
public sealed record PetCreatureInfo(string RecordPath, string Name, string Resistances, IReadOnlyList<string> SkillPaths);

/// <summary>Reads pet-summoning skills and pet records from the game's DBR lines (same line format as the other readers: key,value,).</summary>
public static partial class PetCatalogReader
{
    private static readonly HashSet<string> SpawnClasses = new(StringComparer.Ordinal)
    {
        "Skill_SpawnPet", "Skill_TargetedSpawnPet", "Skill_SpawnMiniPet", "Skill_SpawnPetMonster", "Skill_SpawnPetTransmuter",
        "SkillSecondary_PetSpawn", "SkillSecondary_TargetedSpawnPet", "Skill_AttackProjectileSpawnPet", "Skill_AttackSpellChaosSpawnPet", "Skill_AttackRadiusLightningSpawnPet",
    };

    private static readonly (string Key, string Label)[] ResistKeys =
    [
        ("defensivePhysical", "Physical"), ("defensivePierce", "Pierce"), ("defensiveFire", "Fire"), ("defensiveCold", "Cold"),
        ("defensiveLightning", "Lightning"), ("defensivePoison", "Acid"), ("defensiveLife", "Vitality"), ("defensiveChaos", "Chaos"), ("defensiveAether", "Aether"),
    ];

    private sealed record Line(string Key, string Value);

    private static IEnumerable<Line> Parse(IEnumerable<string> lines)
    {
        foreach (var raw in lines)
        {
            var comma = raw.IndexOf(',');
            if (comma <= 0) continue;
            var end = raw.LastIndexOf(',');
            yield return new Line(raw[..comma], end > comma ? raw[(comma + 1)..end] : raw[(comma + 1)..]);
        }
    }

    private static string Norm(string path) => path.Replace('\\', '/').Trim().TrimStart('/').ToLowerInvariant();

    private static string Clean(string value) => CatalogService.CleanMarkup(value);

    private static string Humanize(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path).Replace('_', ' ').Trim();
        return name.Length == 0 ? path : CultureInfo.InvariantCulture.TextInfo.ToTitleCase(name);
    }

    private static List<double> Numbers(string value) =>
        value.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(v => double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : 0).ToList();

    /// <summary>A pet-summoning skill of the player (class mastery, devotion or item skill). Monster summons and templates are not part of the pet list.</summary>
    public static PetSkillRecord? ReadSkill(string relativePath, IEnumerable<string> lines, IReadOnlyDictionary<string, string> tags)
    {
        var path = Norm(relativePath);
        string group, source;
        var mastery = MasteryRegex().Match(path);
        if (mastery.Success) { group = "Mastery"; source = "Mastery " + mastery.Groups[1].Value; }   // the mastery name comes later (Build), its training record may be read after the skill
        else if (path.StartsWith("records/skills/devotion/", StringComparison.Ordinal)) { group = "Devotion"; source = "Devotion"; }
        else if (path.StartsWith("records/skills/itemskills", StringComparison.Ordinal)) { group = "Item"; source = "Item skill"; }
        else return null;

        string className = "", display = "", spawn = "", limit = "", ttl = "", cooldown = "", maxLevel = "";
        foreach (var l in Parse(lines))
            switch (l.Key)
            {
                case "Class": className = l.Value; break;
                case "skillDisplayName": display = l.Value; break;
                case "spawnObjects": spawn = l.Value; break;
                case "petLimit": limit = l.Value; break;
                case "spawnObjectsTimeToLive": ttl = l.Value; break;
                case "skillCooldownTime": cooldown = l.Value; break;
                case "skillMaxLevel": maxLevel = l.Value; break;
            }
        if (!SpawnClasses.Contains(className) || spawn.Length == 0) return null;
        var pets = spawn.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(Norm).Where(p => p.EndsWith(".dbr", StringComparison.Ordinal)).ToList();
        if (pets.Count == 0) return null;
        var name = tags.TryGetValue(display, out var localized) && !string.IsNullOrWhiteSpace(Clean(localized)) ? Clean(localized) : Humanize(path);
        return new PetSkillRecord(path, name, group, source)
        {
            SkillClass = className,
            MaxLevel = int.TryParse(maxLevel.Split('.')[0], out var ml) ? ml : 0,
            Cooldown = double.TryParse(cooldown, NumberStyles.Float, CultureInfo.InvariantCulture, out var cd) ? cd : 0,
            PetLimit = Numbers(limit).Select(n => (int)n).ToList(),
            TimeToLive = Numbers(ttl),
            PetRecords = pets,
        };
    }

    /// <summary>A pet record: its name, resistances and skills. Only PetPlayerScaling and Pet records count.</summary>
    public static PetCreatureInfo? ReadCreature(string relativePath, IEnumerable<string> lines, IReadOnlyDictionary<string, string> tags)
    {
        string className = "", description = "";
        var resist = new Dictionary<string, double>(StringComparer.Ordinal);
        var skills = new SortedDictionary<int, string>();
        foreach (var l in Parse(lines))
        {
            if (l.Key == "Class") className = l.Value;
            else if (l.Key == "description") description = l.Value;
            else if (l.Key.StartsWith("skillName", StringComparison.Ordinal) && int.TryParse(l.Key[9..], out var index) && l.Value.EndsWith(".dbr", StringComparison.OrdinalIgnoreCase)) skills[index] = Norm(l.Value);
            else if (l.Key.StartsWith("defensive", StringComparison.Ordinal) && double.TryParse(l.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) resist[l.Key] = v;
        }
        if (className is not ("PetPlayerScaling" or "Pet")) return null;
        var path = Norm(relativePath);
        var name = tags.TryGetValue(description, out var localized) && !string.IsNullOrWhiteSpace(Clean(localized)) ? Clean(localized) : Humanize(path);
        var resists = string.Join(", ", ResistKeys.Where(k => resist.TryGetValue(k.Key, out var value) && value != 0)
            .Select(k => k.Label + " " + resist[k.Key].ToString("0.#", CultureInfo.InvariantCulture)));
        return new PetCreatureInfo(path, name, resists, skills.Values.ToList());
    }

    /// <summary>Mastery number ("04") and display name from records/skills/playerclassNN/_classtraining_classNN.dbr.</summary>
    public static KeyValuePair<string, string>? ReadMasteryName(string relativePath, IEnumerable<string> lines, IReadOnlyDictionary<string, string> tags)
    {
        var path = Norm(relativePath);
        var m = TrainingRegex().Match(path);
        if (!m.Success) return null;
        string display = "", description = "";
        foreach (var l in Parse(lines))
        {
            if (l.Key == "skillDisplayName") display = l.Value;
            else if (l.Key == "FileDescription") description = l.Value;
        }
        var name = tags.TryGetValue(display, out var localized) && !string.IsNullOrWhiteSpace(Clean(localized)) ? Clean(localized) : description;
        return name.Length == 0 ? null : new KeyValuePair<string, string>(m.Groups[1].Value, name);
    }

    /// <summary>Joins the skills with their pet records and the skill names: pet names, the resistances and skills of the strongest pet.</summary>
    public static List<PetSkillRecord> Build(IEnumerable<PetSkillRecord> skills, IReadOnlyDictionary<string, PetCreatureInfo> creatures, IReadOnlyDictionary<string, string> skillNames, IReadOnlyDictionary<string, string> masteryNames)
    {
        var result = new List<PetSkillRecord>();
        foreach (var skill in skills)
        {
            var infos = skill.PetRecords.Select(p => creatures.TryGetValue(p, out var c) ? c : null).ToList();
            var names = infos.Where(i => i is not null).Select(i => i!.Name).Distinct(StringComparer.CurrentCultureIgnoreCase).ToList();
            var strongest = infos.LastOrDefault(i => i is not null);
            var petSkills = strongest is null ? [] : strongest.SkillPaths
                .Select(p => skillNames.TryGetValue(p, out var n) ? n : "").Where(n => n.Length > 0 && !n.EndsWith(".dbr", StringComparison.Ordinal))
                .Distinct(StringComparer.CurrentCultureIgnoreCase).ToList();
            var source = skill.Group == "Mastery" && skill.Source.StartsWith("Mastery ", StringComparison.Ordinal) && masteryNames.TryGetValue(skill.Source[8..], out var mastery) && mastery.Length > 0 ? mastery : skill.Source;
            result.Add(skill with { Source = source, PetNames = names, Resistances = strongest?.Resistances ?? "", PetSkills = petSkills });
        }
        return result.OrderBy(r => r.Group, StringComparer.Ordinal).ThenBy(r => r.Source, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.RecordPath, StringComparer.Ordinal).ToList();
    }

    /// <summary>"1-14: 2 pets, 15-22: 3 pets, 23-26: 4 pets" from a per-level limit list.</summary>
    public static string DescribeLimits(IReadOnlyList<int> limits)
    {
        if (limits.Count == 0) return "";
        var parts = new List<string>();
        for (var i = 0; i < limits.Count;)
        {
            var j = i;
            while (j + 1 < limits.Count && limits[j + 1] == limits[i]) j++;
            parts.Add((i == j ? (i + 1).ToString(CultureInfo.InvariantCulture) : $"{i + 1}-{j + 1}") + ": " + limits[i] + (limits[i] == 1 ? " pet" : " pets"));
            i = j + 1;
        }
        return string.Join(", ", parts);
    }

    /// <summary>"10 s at level 1 up to 20 s at level 10", "" when the pet does not expire.</summary>
    public static string DescribeLifetime(IReadOnlyList<double> seconds)
    {
        if (seconds.Count == 0 || seconds.All(s => s <= 0)) return "";
        string Format(double s) => s.ToString("0.#", CultureInfo.InvariantCulture) + " s";
        return seconds.Count == 1 || seconds[0] == seconds[^1] ? Format(seconds[0]) : $"{Format(seconds[0])} at level 1 up to {Format(seconds[^1])} at level {seconds.Count}";
    }

    [GeneratedRegex(@"^records/skills/playerclass(\d\d)/", RegexOptions.CultureInvariant)]
    private static partial Regex MasteryRegex();

    [GeneratedRegex(@"^records/skills/playerclass(\d\d)/_classtraining_class\d\d\.dbr$", RegexOptions.CultureInvariant)]
    private static partial Regex TrainingRegex();
}
