using System.Text.Json.Serialization;

namespace GrimDawnCompanion.Core;

public enum GameArchitecture { X86, X64 }

public sealed record GameInstallation(string RootDirectory, GameArchitecture Architecture)
{
    public GameInstallation(string rootDirectory) : this(rootDirectory,
        Environment.Is64BitProcess ? GameArchitecture.X64 : GameArchitecture.X86) { }

    public string ArchitectureName => Architecture == GameArchitecture.X64 ? "x64" : "x86";
    private string BinaryDirectory => Architecture == GameArchitecture.X64 ? Path.Combine(RootDirectory, "x64") : RootDirectory;
    public string ExecutablePath => Path.Combine(BinaryDirectory, "Grim Dawn.exe");
    public string EnginePath => Path.Combine(BinaryDirectory, "Engine.dll");
    public string GameDllPath => Path.Combine(BinaryDirectory, "Game.dll");
    public string ArchiveToolPath => Path.Combine(RootDirectory, "ArchiveTool.exe");
}

public sealed record GameArchive(string Id, string DisplayName, string DatabasePath, string? TextPath);

public sealed record ItemRecord(
    string Name,
    string RecordPath,
    string Source,
    string Category,
    string Classification,
    int ItemLevel,
    string NameTag,
    string InternalClass)
{
    public bool NameUnavailable { get; init; }
    /// <summary>One-line summary of what distinguishes items that share a name: damage types, resistances, granted skill.</summary>
    public string Properties { get; init; } = "";
    /// <summary>Equipment slot or item type (Head, Ring, Sword 1H, ...), from the item class.</summary>
    public string Slot { get; init; } = "";
    /// <summary>Character level needed to equip (levelRequirement of the record; 0 = none). Attribute requirements are not stored in the records, the game computes them.</summary>
    public int LevelRequirement { get; init; }
    /// <summary>Damage types the item deals or boosts and resistances it grants, as ';'-separated labels for filtering.</summary>
    public string DamageTags { get; init; } = "";
    public string ResistTags { get; init; } = "";
    /// <summary>Weapons: average damage per hit (all damage types, with the weapon's own % modifiers), attack-speed factor and the product as a relative DPS index.</summary>
    public double DamagePerHit { get; init; }
    public double AttackSpeedFactor { get; init; }
    public double Dps { get; init; }
    public string DpsBreakdown { get; init; } = "";
    [JsonIgnore] public string DpsText => Dps > 0 ? Dps.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) : "";
    [JsonIgnore] public string DamagePerHitText => DamagePerHit > 0 ? DamagePerHit.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) : "";
    public BlueprintInfo? Blueprint { get; init; }
    /// <summary>Record path of the pet bonus skill the item grants ("Bonus to all pets"), "" when none.</summary>
    public string PetBonus { get; init; } = "";
    /// <summary>For blueprints: the group of the recipe (folder under crafting/blueprints) and the type of the item it creates.</summary>
    [JsonIgnore] public string BlueprintKind { get { var i = RecordPath.IndexOf("/blueprints/", StringComparison.Ordinal); if (i < 0) return ""; var rest = RecordPath[(i + 12)..]; var j = rest.IndexOf('/'); return j > 0 ? char.ToUpperInvariant(rest[0]) + rest[1..j] : ""; } }
    [JsonIgnore] public string BlueprintType { get; init; } = "";
    /// <summary>Record path of the item set this item belongs to (itemSetName), "" when none.</summary>
    public string SetPath { get; init; } = "";
    [JsonIgnore] public string SetName { get; init; } = "";
    /// <summary>Readable blueprint texts (item names resolved after the catalog is loaded); not stored in the catalog file.</summary>
    [JsonIgnore] public string BlueprintCreates { get; init; } = "";
    [JsonIgnore] public string BlueprintIngredients { get; init; } = "";
    [JsonIgnore] public string BlueprintCost { get; init; } = "";
}

/// <summary>One ingredient of a blueprint: record path(s) (several alternatives are separated by ';') and how many.</summary>
public sealed record BlueprintReagent(string Path, int Quantity);

/// <summary>What a blueprint (artifact formula) crafts, from its record: result, amount, cost in iron bits and ingredients.</summary>
public sealed record BlueprintInfo(string ResultPath, int ResultQuantity, long Cost, IReadOnlyList<BlueprintReagent> Reagents);

/// <summary>An item set (records/items/lootsets): its display name and the record paths listed as members.</summary>
public sealed record ItemSetRecord(string RecordPath, string Name, IReadOnlyList<string> Members);

/// <summary>One record of the loot system: tables list their entries as children, level tables map level ranges to tables, chests point to a table.</summary>
public sealed record LootNode(string Path, string Class, IReadOnlyList<string> Children, IReadOnlyList<int> Levels, string Label);

public sealed record QuestTokenRecord(string Name, string Source, int References);

public sealed record CharacterResources(uint Money, uint SkillPoints, uint AttributePoints, uint DevotionPoints);

public sealed record WorldPosition(float X, float Y, float Z);

public sealed record LiveMapMarkerRecord(uint Type, WorldPosition Position, string? Label = null);

public sealed record PositionBookmark(Guid Id, string Name, DateTimeOffset CreatedAt, BookmarkLocation Location, string MapFingerprint)
{
    public string? LocationName { get; init; }
    public BookmarkHotkey? Hotkey { get; init; }
    [JsonIgnore] public string LocationDisplay => LocationName ?? "Location not yet identified";
    [JsonIgnore] public string HotkeyDisplay => Hotkey?.ToString() ?? "—";
    [JsonIgnore] public string Character => Location.CharacterName;
    [JsonIgnore] public string Area => Path.GetFileNameWithoutExtension(Location.Region.Replace('\\', '/'));
    [JsonIgnore] public string Difficulty => Location.Difficulty switch { 0 => "Normal", 1 => "Elite", 2 => "Ultimate", _ => "Unknown" };
}

public sealed record WorldMarkerRecord(
    string Id,
    string Category,
    string RecordPath,
    string LevelPath,
    float WorldX,
    float WorldY,
    float WorldZ,
    string[]? QuestPaths = null,
    string? DisplayName = null,
    QuestTargetBinding[]? QuestTargets = null,
    string[]? RequiredTokens = null,
    string[]? ExcludedTokens = null,
    bool IsSpawnArea = false)
{
    /// <summary>The 16-byte entity id (hex) of the placed object when the level file stores one (instance-group members, shrines, chests ...).</summary>
    public string? EntityId { get; init; }
}

/// <summary>A map object listed in the index of the world maps (a devotion shrine, a rift gate): the 16-byte entity id (hex) that saves refer to, its record, the level it stands in and its place.</summary>
public sealed record MapObject(string IdHex, string RecordPath, string LevelId, string LevelName, float X, float Y, float Z, string Source, string MapRecord = "");

public sealed record QuestTargetBinding(string QuestPath, uint TaskUid);
public sealed record QuestSpawnLink(string RecordPath, string[] RequiredTokens, string[] ExcludedTokens);
public sealed record QuestNavigationRecord(string RecordPath, string? DisplayName,
    QuestTargetBinding[] Targets, string[] Children, string? OnAddToWorld);

public sealed class WorldMarkerCatalog
{
    public int SchemaVersion { get; init; } = 1;
    public string SourceFingerprint { get; init; } = "";
    public DateTimeOffset GeneratedAt { get; init; }
    public List<WorldMarkerRecord> Markers { get; init; } = [];
}

public sealed class CatalogDocument
{
    public int SchemaVersion { get; init; } = CatalogService.CurrentSchema;
    public string SourceFingerprint { get; init; } = "";
    public DateTimeOffset GeneratedAt { get; init; }
    public List<CatalogSource> Sources { get; init; } = [];
    public List<ItemRecord> Items { get; init; } = [];
    public List<AffixCatalogRecord> AffixRecords { get; init; } = [];
    public List<ItemSetRecord> SetRecords { get; init; } = [];
    public List<LootNode> LootNodes { get; init; } = [];
    /// <summary>Pet-summoning skills of the player with their pets (schema 18; empty in older catalogs).</summary>
    public List<PetSkillRecord> Pets { get; init; } = [];
    /// <summary>Record path to display name of the skills of masteries, devotion and items (schema 19; empty in older catalogs).</summary>
    public Dictionary<string, string> SkillNames { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Record path to display name of rift-gate map zones and devotion shrines (schema 20; empty in older catalogs).</summary>
    public Dictionary<string, string> PlaceNames { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Spawn-group records (records/proxies): which pools, groups and monsters each one refers to.</summary>
    public List<LootNode> ProxyNodes { get; init; } = [];
    public Dictionary<string, string[]> QuestRecordAssociations { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, QuestNavigationRecord> QuestNavigationRecords { get; init; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed record CatalogSource(string Id, string DisplayName, string DatabaseSha256, string? TextSha256);

public enum VerificationLevel { Passed, Warning, Failed }

public sealed record SymbolVerification(
    string Module,
    string DecoratedName,
    string FriendlyName,
    bool Required,
    bool Found,
    uint Rva,
    string Section,
    string Fingerprint,
    string Message);

public sealed class CompatibilityReport
{
    public DateTimeOffset VerifiedAt { get; init; }
    public string GameDirectory { get; init; } = "";
    public string EngineSha256 { get; init; } = "";
    public string GameDllSha256 { get; init; } = "";
    public VerificationLevel Level { get; init; }
    public bool ProfileUpdated { get; init; }
    public List<SymbolVerification> Symbols { get; init; } = [];
    [JsonIgnore] public bool CanConnect => Level != VerificationLevel.Failed && Symbols.Where(x => x.Required).All(x => x.Found);
}

public sealed record CatalogProgress(string Stage, int Current, int Total, string Detail)
{
    public double Percent => Total <= 0 ? 0 : Math.Clamp(Current * 100d / Total, 0, 100);
}
