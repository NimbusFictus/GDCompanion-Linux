using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GrimDawnCompanion.Core;

/// <summary>One equipped slot of a Grim Tools build: the Grim Tools ids of the item, its ascended affix, component and augment.</summary>
public sealed record GtGear(string Slot, string ItemId, string AscendedAffixId, string ComponentId, string AugmentId);

/// <summary>One skill of a Grim Tools build (Grim Tools skill id, points and the skill it triggers by auto-cast).</summary>
public sealed record GtSkill(string Id, int Level, string AutoCastId);

/// <summary>What the build link contains: character values, gear and skills, still as Grim Tools ids.</summary>
public sealed class GtBuild
{
    public string Code { get; init; } = "";
    public string Title { get; init; } = "";
    public string GameVersion { get; init; } = "";
    public int Level { get; init; }
    public int Physique { get; init; }
    public int Cunning { get; init; }
    public int Spirit { get; init; }
    public int AttributePoints { get; init; }
    public int SkillPoints { get; init; }
    public int DevotionPoints { get; init; }
    /// <summary>Two-digit mastery codes ("06" = Shaman), in the order of the build.</summary>
    public List<string> Masteries { get; init; } = [];
    public List<GtGear> Gear { get; init; } = [];
    public List<GtSkill> Skills { get; init; } = [];
    public string Notes { get; init; } = "";
}

/// <summary>Thrown with a message that can be shown to the user as it is.</summary>
public sealed class GrimToolsException(string message, Exception? inner = null) : Exception(message, inner);

public static partial class GtLink
{
    /// <summary>The build code of a Grim Tools link ("https://www.grimtools.com/calc/V9n5epaZ") or the bare code; null when the text is neither.</summary>
    public static string? ExtractCode(string? text)
    {
        var t = (text ?? "").Trim();
        if (t.Length == 0) return null;
        var m = LinkRegex().Match(t);
        if (m.Success) return m.Groups[1].Value;
        return BareRegex().IsMatch(t) ? t : null;
    }

    public static string PageUrl(string code) => "https://www.grimtools.com/calc/" + code;

    [GeneratedRegex(@"^(?:https?://)?(?:www\.)?grimtools\.com/calc/([A-Za-z0-9]{4,12})(?:[/?#].*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LinkRegex();

    [GeneratedRegex(@"^[A-Za-z0-9]{6,12}$", RegexOptions.CultureInvariant)]
    private static partial Regex BareRegex();
}

public static class GtBuildParser
{
    /// <summary>Reads the JSON of load_calc_data.php. Missing parts stay empty; a text that is not a build JSON throws a readable error.</summary>
    public static GtBuild Parse(string json, string code = "", string title = "")
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch (JsonException ex) { throw new GrimToolsException("The build data from Grim Tools could not be read (not valid JSON).", ex); }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
                throw new GrimToolsException("Grim Tools did not return a build for this link (it may be wrong, deleted or expired).");

            int Int(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : 0;
            string Str(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

            var bio = data.TryGetProperty("bio", out var b) ? b : default;
            var gear = new List<GtGear>();
            if (data.TryGetProperty("equipment", out var eq) && eq.ValueKind == JsonValueKind.Object)
                foreach (var slot in eq.EnumerateObject())
                {
                    var item = Str(slot.Value, "item");
                    if (item.Length == 0) continue;   // empty slot or alternate weapon set without items
                    gear.Add(new GtGear(slot.Name, item, Str(slot.Value, "ascendedAffix"), Str(slot.Value, "component"), Str(slot.Value, "augment")));
                }
            var skills = new List<GtSkill>();
            if (data.TryGetProperty("skills", out var sk) && sk.ValueKind == JsonValueKind.Array)
                foreach (var s in sk.EnumerateArray())
                {
                    var id = Str(s, "name");
                    if (id.Length > 0) skills.Add(new GtSkill(id, Int(s, "level"), Str(s, "autoCastSkill")));
                }
            var masteries = new List<string>();
            if (root.TryGetProperty("masteries", out var ms) && ms.ValueKind == JsonValueKind.Object)
                foreach (var m in ms.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                    if (m.Value.ValueKind == JsonValueKind.String && m.Value.GetString() is { Length: > 0 } code2) masteries.Add(code2);
            return new GtBuild
            {
                Code = code, Title = title,
                GameVersion = Str(root, "created_for_build"),
                Level = Int(bio, "level"), Physique = Int(bio, "physique"), Cunning = Int(bio, "cunning"), Spirit = Int(bio, "spirit"),
                AttributePoints = Int(bio, "attributePoints"), SkillPoints = Int(bio, "skillPoints"), DevotionPoints = Int(bio, "devotionPoints"),
                Masteries = masteries, Gear = gear, Skills = skills, Notes = Str(root, "notes"),
            };
        }
    }
}

/// <summary>What the Grim Tools item database says about one id.</summary>
public sealed record GtItemInfo(string Id, string NameTag, string Classification, int ItemLevel);

/// <summary>
/// Lookups in the two Grim Tools data files (itemdb.js and l10n/en.js). Only the ids a build uses are searched, the files are never parsed as a whole.
/// </summary>
public sealed class GtDatabase(string itemDbText, string textsText, string calcText = "")
{
    private readonly string _db = itemDbText;
    private readonly string _texts = textsText;
    private readonly string _calc = calcText;   // calc.js: skills (class skills, devotion stars and celestial powers) are defined there

    /// <summary>The object text of "id:{...}" (braces included), or "" when the id is unknown.</summary>
    public string Object(string id)
    {
        if (id.Length == 0) return "";
        var found = Find(_db, id);
        return found.Length > 0 ? found : Find(_calc, id);
    }

    private static string Find(string text, string id)
    {
        if (text.Length == 0) return "";
        var needle = id + ":{";
        var from = 0;
        while (true)
        {
            var i = text.IndexOf(needle, from, StringComparison.Ordinal);
            if (i < 0) return "";
            if (i == 0 || !char.IsLetterOrDigit(text[i - 1])) return Balanced(text, i + id.Length + 1);
            from = i + 1;
        }
    }

    private static string Balanced(string text, int open)
    {
        var depth = 0; var inString = false;
        for (var i = open; i < text.Length; i++)
        {
            var c = text[i];
            if (inString) { if (c == '\\') i++; else if (c == '"') inString = false; continue; }
            if (c == '"') inString = true;
            else if (c == '{' || c == '[') depth++;
            else if (c == '}' || c == ']') { depth--; if (depth == 0) return text[open..(i + 1)]; }
        }
        return "";
    }

    private static string Field(string obj, string key)
    {
        var m = Regex.Match(obj, @"(?<![A-Za-z0-9_])" + Regex.Escape(key) + @":""((?:[^""\\]|\\.)*)""");
        return m.Success ? m.Groups[1].Value : "";
    }

    public GtItemInfo? Item(string id)
    {
        var obj = Object(id);
        if (obj.Length == 0) return null;
        var tag = Field(obj, "a");
        if (tag.Length == 0) tag = Field(obj, "d");   // components, augments and other loot carry their name tag in "d"
        var level = Regex.Match(obj, @"(?<![A-Za-z0-9_])itemLevel:(\d+)");
        return new GtItemInfo(id, tag, Field(obj, "f"), level.Success ? int.Parse(level.Groups[1].Value, CultureInfo.InvariantCulture) : 0);
    }

    /// <summary>Name tag of a skill id (class skills are in dbMasteryData as "sk1235:{name:tag}").</summary>
    public string SkillTag(string id)
    {
        var obj = Object(id);
        var tag = Field(obj, "skillDisplayName");
        if (tag.Length == 0) tag = Field(obj, "name");
        if (tag.Length == 0) tag = Field(obj, "skillBaseDescription");   // celestial powers of devotion stars are named by their description tag
        return tag;
    }

    /// <summary>True for the stars and celestial powers of the devotion constellations.</summary>
    public bool IsDevotion(string id)
    {
        var obj = Object(id);
        return obj.Contains("devotionstar", StringComparison.OrdinalIgnoreCase) || Field(obj, "skillDisplayName").Contains("Devotion", StringComparison.OrdinalIgnoreCase)
            || Field(obj, "skillBaseDescription").Contains("Devotion", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>For an ascended affix: the skill it modifies (name tag) and the modifier skill id.</summary>
    public (string ModifiedTag, string ModifierId) Ascended(string id)
    {
        var obj = Object(id);
        return obj.Length == 0 ? ("", "") : (Field(obj, "modifiedSkillName1"), Field(obj, "modifierSkillName1"));
    }

    /// <summary>The English text of a tag, "" when unknown. Color codes of the game are removed.</summary>
    public string Text(string tag)
    {
        if (tag.Length == 0) return "";
        var m = Regex.Match(_texts, @"""" + Regex.Escape(tag) + @""":""((?:[^""\\]|\\.)*)""");
        if (!m.Success) return "";
        var raw = m.Groups[1].Value.Replace("\\\"", "\"").Replace("\\/", "/").Replace("\\n", " ");
        return Regex.Replace(raw, @"\{[^}]*\}|\^[A-Za-z0-9]", "").Trim();
    }
}

/// <summary>One gear line of the build, matched against the item catalog of the Companion.</summary>
public sealed record GtGearLine(string Slot, string SlotLabel, string Name, string Classification, int ItemLevel, string NameTag,
    ItemRecord? Item, bool Ambiguous, string Component, string Augment, string Ascended, ItemRecord? ComponentItem, ItemRecord? AugmentItem)
{
    public bool Found => Item is not null;
}

public sealed record GtSkillLine(string Name, int Level, string AutoCast, bool IsDevotion = false);

public sealed record GtResolved(GtBuild Build, string ClassName, IReadOnlyList<GtGearLine> Gear, IReadOnlyList<GtSkillLine> Skills)
{
    public int FoundCount => Gear.Count(g => g.Found);
}

public static class GtResolver
{
    public static readonly string[] MasteryNames = ["Soldier", "Demolitionist", "Occultist", "Nightblade", "Arcanist", "Shaman", "Inquisitor", "Necromancer", "Oathkeeper", "Berserker"];

    public static string SlotLabel(string slot) => slot switch
    {
        "weapon1" => "Main hand", "weapon2" => "Off hand", "weapon1Alt" => "Main hand (swap)", "weapon2Alt" => "Off hand (swap)",
        "medal" => "Medal", "head" => "Head", "amulet" => "Amulet", "chest" => "Chest", "legs" => "Legs", "feet" => "Feet", "hands" => "Hands",
        "ring1" => "Ring 1", "ring2" => "Ring 2", "waist" => "Belt", "shoulders" => "Shoulders", "relic" => "Relic",
        _ => slot,
    };

    private static readonly string[] SlotOrder = ["weapon1", "weapon2", "head", "shoulders", "chest", "hands", "legs", "feet", "waist", "amulet", "medal", "ring1", "ring2", "relic", "weapon1Alt", "weapon2Alt"];

    /// <summary>Mastery codes to names: "06" + "08" = "Shaman + Necromancer".</summary>
    public static string ClassName(IReadOnlyList<string> codes)
    {
        var names = codes.Select(c => int.TryParse(c, out var n) && n >= 1 && n <= MasteryNames.Length ? MasteryNames[n - 1] : c).ToList();
        return string.Join(" + ", names);
    }

    private static ItemRecord? Pick(IReadOnlyList<ItemRecord> candidates, GtItemInfo info, out bool ambiguous)
    {
        ambiguous = false;
        if (candidates.Count == 0) return null;
        var list = candidates.ToList();
        var byClass = list.Where(i => string.Equals(i.Classification, info.Classification, StringComparison.OrdinalIgnoreCase)).ToList();
        if (byClass.Count > 0) list = byClass;
        var byLevel = list.Where(i => i.ItemLevel == info.ItemLevel).ToList();
        if (byLevel.Count > 0) list = byLevel;
        ambiguous = list.Select(i => i.RecordPath).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1;
        return list.OrderBy(i => i.RecordPath, StringComparer.Ordinal).First();
    }

    public static GtResolved Resolve(GtBuild build, GtDatabase db, IEnumerable<ItemRecord> catalog)
    {
        var byTag = catalog.Where(i => i.NameTag.Length > 0).GroupBy(i => i.NameTag, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => (IReadOnlyList<ItemRecord>)g.ToList(), StringComparer.OrdinalIgnoreCase);
        (string Name, ItemRecord? Item) Extra(string id)
        {
            if (id.Length == 0) return ("", null);
            var info = db.Item(id);
            if (info is null) return (id, null);
            var name = db.Text(info.NameTag);
            var found = byTag.TryGetValue(info.NameTag, out var c) ? Pick(c, info, out _) : null;
            return (name.Length > 0 ? name : info.NameTag.Length > 0 ? info.NameTag : id, found);
        }
        var lines = new List<GtGearLine>();
        foreach (var gear in build.Gear.OrderBy(g => { var k = Array.IndexOf(SlotOrder, g.Slot); return k < 0 ? 99 : k; }))
        {
            var info = db.Item(gear.ItemId);
            var tag = info?.NameTag ?? "";
            var name = tag.Length > 0 ? db.Text(tag) : "";
            if (name.Length == 0) name = tag.Length > 0 ? tag : gear.ItemId + " (unknown to the Grim Tools database)";
            ItemRecord? item = null; var ambiguous = false;
            if (info is not null && tag.Length > 0 && byTag.TryGetValue(tag, out var cands)) item = Pick(cands, info, out ambiguous);
            var comp = Extra(gear.ComponentId); var aug = Extra(gear.AugmentId);
            var asc = "";
            if (gear.AscendedAffixId.Length > 0)
            {
                var (modified, modifier) = db.Ascended(gear.AscendedAffixId);
                var skillName = db.Text(modified);
                asc = skillName.Length > 0 ? "modifies " + skillName : modified.Length > 0 ? modified : gear.AscendedAffixId;
                var modName = db.Text(db.SkillTag(modifier));
                if (modName.Length > 0) asc += " (" + modName + ")";
            }
            lines.Add(new GtGearLine(gear.Slot, SlotLabel(gear.Slot), name, info?.Classification ?? "", info?.ItemLevel ?? 0, tag, item, ambiguous, comp.Name, aug.Name, asc, comp.Item, aug.Item));
        }
        var skills = build.Skills.Select(s =>
        {
            var tag = db.SkillTag(s.Id);
            var name = db.Text(tag);
            var auto = s.AutoCastId.Length > 0 ? db.Text(db.SkillTag(s.AutoCastId)) : "";
            return new GtSkillLine(name.Length > 0 ? name : tag.Length > 0 ? tag : s.Id, s.Level, auto, db.IsDevotion(s.Id));
        }).OrderBy(s => s.IsDevotion).ThenByDescending(s => s.Level).ThenBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        return new GtResolved(build, ClassName(build.Masteries), lines, skills);
    }

    /// <summary>A spawn profile with every gear item found in the catalog, then components and augments that are in the catalog too.</summary>
    public static SpawnProfile ToSpawnProfile(GtResolved resolved, bool includeComponentsAndAugments = true)
    {
        var title = resolved.Build.Title.Length > 0 ? resolved.Build.Title : "Grim Tools build " + resolved.Build.Code;
        var profile = new SpawnProfile { Name = "Build: " + title };
        void Add(ItemRecord? item) { if (item is not null) profile.Entries.Add(new SpawnEntry(item.RecordPath, item.Name, AffixChoice.None, AffixChoice.None, 1, false)); }
        foreach (var line in resolved.Gear) Add(line.Item);
        if (includeComponentsAndAugments)
            foreach (var line in resolved.Gear) { Add(line.ComponentItem); Add(line.AugmentItem); }
        // the same item, component or augment is often used several times (two identical rings): one spawn entry with the number of uses
        profile.Entries = profile.Entries.GroupBy(e => e.RecordPath, StringComparer.OrdinalIgnoreCase).Select(g => g.First() with { Quantity = g.Sum(e => e.Quantity) }).ToList();
        return profile;
    }

    /// <summary>Plain text list for the page and for copying.</summary>
    public static string Describe(GtResolved r)
    {
        var sb = new StringBuilder();
        var b = r.Build;
        sb.AppendLine($"{(b.Title.Length > 0 ? b.Title : "Grim Tools build " + b.Code)}");
        sb.AppendLine($"Class: {(r.ClassName.Length > 0 ? r.ClassName : "none")}   Level {b.Level}   Physique {b.Physique}, Cunning {b.Cunning}, Spirit {b.Spirit}");
        if (b.GameVersion.Length > 0) sb.AppendLine("Made for game version " + b.GameVersion);
        sb.AppendLine();
        sb.AppendLine($"Gear ({r.FoundCount} of {r.Gear.Count} found in your item catalog):");
        foreach (var g in r.Gear)
        {
            sb.Append("  ").Append(g.SlotLabel.PadRight(12)).Append(g.Name);
            if (g.Classification.Length > 0) sb.Append("  [").Append(g.Classification).Append(']');
            if (!g.Found) sb.Append("  (not in your catalog)"); else if (g.Ambiguous) sb.Append("  (several matches, first one used)");
            sb.AppendLine();
            if (g.Component.Length > 0) sb.AppendLine("               component: " + g.Component);
            if (g.Augment.Length > 0) sb.AppendLine("               augment:   " + g.Augment);
            if (g.Ascended.Length > 0) sb.AppendLine("               ascended:  " + g.Ascended);
        }
        sb.AppendLine();
        var classSkills = r.Skills.Where(s => !s.IsDevotion).ToList();
        var devotion = r.Skills.Where(s => s.IsDevotion).ToList();
        sb.AppendLine($"Skills ({classSkills.Count}):");
        foreach (var s in classSkills) sb.AppendLine($"  {s.Name}  {s.Level}" + (s.AutoCast.Length > 0 ? "  (auto-casts " + s.AutoCast + ")" : ""));
        if (devotion.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine($"Devotion ({devotion.Count} stars and powers):");
            foreach (var s in devotion) sb.AppendLine("  " + s.Name + (s.Level > 1 ? "  " + s.Level : ""));
        }
        return sb.ToString().TrimEnd();
    }
}
