using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GrimDawnCompanion.Core;

public sealed partial class CatalogService
{
    public const int CurrentSchema = 21;   // 21: affix labels fixed (casting speed field, elemental resistance), descriptions are stored when the catalog is built
    /// <summary>Oldest catalog file still loaded. Schema 17 lacks the pet list (18) and the skill names (19): the pages that need them ask for a catalog rebuild instead of forcing one at start.</summary>
    public const int MinimumSchema = 17;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly string _cacheDirectory;
    private readonly string? _workDirectory;

    public CatalogService(string? cacheDirectory = null, string? workDirectory = null)
    {
        _cacheDirectory = cacheDirectory ?? CompanionDataPaths.DirectoryPath;
        _workDirectory = workDirectory;
    }

    public string CachePath => Path.Combine(_cacheDirectory, "catalog.json");

    public async Task<CatalogDocument?> LoadAsync(string? bundledPath = null, CancellationToken cancellationToken = default)
    {
        foreach (var path in new[] { CachePath, bundledPath })
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) continue;
            try
            {
                await using var stream = File.OpenRead(path);
                var result = await JsonSerializer.DeserializeAsync<CatalogDocument>(stream, JsonOptions, cancellationToken);
                if (result is not null && result.SchemaVersion >= MinimumSchema && result.SchemaVersion <= CurrentSchema && result.Items.Count > 0)
                {
                    InternalGearLabels.ApplyTo(result);
                    return result;
                }
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested) { }
        }
        return null;
    }

    public static async Task<string> ComputeSourceFingerprintAsync(GameInstallation game, CancellationToken cancellationToken = default)
    {
        var sources = new List<CatalogSource>();
        foreach (var archive in GameLocator.GetInstalledArchives(game))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var databaseHash = await Task.Run(() => Hashing.Sha256File(archive.DatabasePath), cancellationToken);
            string? textHash = null;
            if (archive.TextPath is { } text && File.Exists(text) && new FileInfo(text).Length > 2048)
                textHash = await Task.Run(() => Hashing.Sha256File(text), cancellationToken);
            sources.Add(new(archive.Id, archive.DisplayName, databaseHash, textHash));
        }
        return SourceFingerprint(sources);
    }

    public async Task<CatalogDocument> RebuildAsync(
        GameInstallation game,
        string? outputPath = null,
        IProgress<CatalogProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(game.ArchiveToolPath)) throw new FileNotFoundException("Grim Dawn ArchiveTool.exe was not found.", game.ArchiveToolPath);
        var archives = GameLocator.GetInstalledArchives(game);
        if (archives.Count == 0) throw new InvalidOperationException("No installed Grim Dawn databases were found.");

        var sources = new List<CatalogSource>();
        var tags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        progress?.Report(new("Reading localized item names", 0, archives.Count, "Opening Text_EN archives"));
        for (var i = 0; i < archives.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var archive = archives[i];
            var databaseHash = await Task.Run(() => Hashing.Sha256File(archive.DatabasePath), cancellationToken);
            string? textHash = null;
            if (archive.TextPath is { } textPath && File.Exists(textPath) && new FileInfo(textPath).Length > 2048)
            {
                textHash = await Task.Run(() => Hashing.Sha256File(textPath), cancellationToken);
                var loaded = await Task.Run(() => ArcReader.ReadTags(textPath), cancellationToken);
                foreach (var pair in loaded) tags[pair.Key] = pair.Value;
            }
            sources.Add(new(archive.Id, archive.DisplayName, databaseHash, textHash));
            progress?.Report(new("Reading localized item names", i + 1, archives.Count, archive.DisplayName));
        }

        // one private folder per run (no period in the name): two rebuilds at once or a leftover of a crashed run never touch each other's files
        var workRoot = Path.Combine(GetArchiveToolSafeWorkDirectory(_workDirectory), "run" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(workRoot);
        var records = new Dictionary<string, ItemRecord>(StringComparer.OrdinalIgnoreCase);
        var affixRecords = new Dictionary<string, AffixCatalogRecord>(StringComparer.OrdinalIgnoreCase);
        var setRecords = new Dictionary<string, ItemSetRecord>(StringComparer.OrdinalIgnoreCase);
        var lootNodes = new Dictionary<string, LootNode>(StringComparer.OrdinalIgnoreCase);
        var proxyNodes = new Dictionary<string, LootNode>(StringComparer.OrdinalIgnoreCase);
        var skillNames = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var questAssociations = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var navigationRecords = new Dictionary<string, QuestNavigationRecord>(StringComparer.OrdinalIgnoreCase);
        var petSkillList = new Dictionary<string, PetSkillRecord>(StringComparer.Ordinal);
        var petCreatures = new Dictionary<string, PetCreatureInfo>(StringComparer.Ordinal);
        var masteryNames = new Dictionary<string, string>(StringComparer.Ordinal);
        var placeNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            for (var archiveIndex = 0; archiveIndex < archives.Count; archiveIndex++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var archive = archives[archiveIndex];
                var extractDirectory = Path.Combine(workRoot, "Source" + archiveIndex);
                SafeDeleteDirectory(extractDirectory, workRoot);
                Directory.CreateDirectory(extractDirectory);
                progress?.Report(new("Extracting game database", archiveIndex, archives.Count, archive.DisplayName));
                await ExtractDatabaseAsync(game, archive, extractDirectory, archiveIndex, archives.Count, progress, cancellationToken);

                var files = Directory.EnumerateFiles(extractDirectory, "*.dbr", SearchOption.AllDirectories).ToArray();
                if (files.Length == 0)
                    throw new InvalidOperationException($"ArchiveTool produced no DBR records for {archive.DisplayName}. Its output path may be incompatible.");

                var parsed = new ConcurrentBag<ItemRecord>();
                var parsedAffixes = new ConcurrentBag<AffixCatalogRecord>();
                var parsedSets = new ConcurrentBag<ItemSetRecord>();
                var parsedLoot = new ConcurrentBag<LootNode>();
                var parsedProxies = new ConcurrentBag<LootNode>();
                var parsedSkillNames = new ConcurrentBag<KeyValuePair<string,string>>();
                var parsedQuestAssociations = new ConcurrentBag<(string RecordPath, string QuestPath)>();
                var parsedNavigation = new ConcurrentBag<QuestNavigationRecord>();
                var parsedPetSkills = new ConcurrentBag<PetSkillRecord>();
                var parsedPetCreatures = new ConcurrentBag<PetCreatureInfo>();
                var parsedMasteries = new ConcurrentBag<KeyValuePair<string, string>>();
                var parsedPlaces = new ConcurrentBag<KeyValuePair<string, string>>();
                var done = 0;
                await Task.Run(() => Parallel.ForEach(files, new ParallelOptions { CancellationToken = cancellationToken }, file =>
                {
                    var item = TryParseItem(file, extractDirectory, archive.DisplayName, tags);
                    if (item is not null) parsed.Add(item);
                    // ReadLines opens its reader before enumeration; parsers that
                    // reject a record early can otherwise keep extraction files locked.
                    var lines=File.ReadAllLines(file);
                    if(AffixLabels.ReadSkillName(Path.GetRelativePath(extractDirectory,file),lines,tags) is { } skillName) parsedSkillNames.Add(skillName);
                    if (ReadSetRecord(Path.GetRelativePath(extractDirectory, file), lines, tags) is { } setRecord) parsedSets.Add(setRecord);
                    if (ReadLootNode(Path.GetRelativePath(extractDirectory, file), lines, tags) is { } lootNode) parsedLoot.Add(lootNode);
                    if (ReadProxyNode(Path.GetRelativePath(extractDirectory, file), lines) is { } proxyNode) parsedProxies.Add(proxyNode);
                    var affix=ItemAffixIndex.ReadRecord(Path.GetRelativePath(extractDirectory,file),lines,tags);
                    if(affix is not null) parsedAffixes.Add(affix);
                    foreach (var association in ReadQuestAssociations(file, extractDirectory))
                        parsedQuestAssociations.Add(association);
                    var navigation = QuestNavigationIndex.ReadRecord(Path.GetRelativePath(extractDirectory, file), lines, tags);
                    if (navigation is not null) parsedNavigation.Add(navigation);
                    var relative = Path.GetRelativePath(extractDirectory, file);
                    if (PetCatalogReader.ReadSkill(relative, lines, tags) is { } petSkill) parsedPetSkills.Add(petSkill);
                    if (PetCatalogReader.ReadCreature(relative, lines, tags) is { } petCreature) parsedPetCreatures.Add(petCreature);
                    if (PetCatalogReader.ReadMasteryName(relative, lines, tags) is { } mastery) parsedMasteries.Add(mastery);
                    if (PlaceNames.Read(relative, lines, tags) is { } place) parsedPlaces.Add(place);
                    var current = Interlocked.Increment(ref done);
                    if (current % 750 == 0)
                        progress?.Report(new("Indexing items", current, files.Length, archive.DisplayName));
                }), cancellationToken);
                foreach (var item in parsed) records[item.RecordPath] = item;
                foreach(var record in parsedAffixes) affixRecords[record.RecordPath]=record;
                foreach (var record in parsedSets) setRecords[record.RecordPath] = record;
                foreach (var node in parsedLoot) lootNodes[node.Path] = node;
                foreach (var node in parsedProxies) proxyNodes[node.Path] = node;
                foreach(var pair in parsedSkillNames) skillNames[pair.Key]=pair.Value;
                foreach (var record in parsedNavigation) navigationRecords[record.RecordPath] = record;
                foreach (var record in parsedPetSkills) petSkillList[record.RecordPath] = record;
                foreach (var record in parsedPetCreatures) petCreatures[record.RecordPath] = record;
                foreach (var pair in parsedMasteries) masteryNames[pair.Key] = pair.Value;
                foreach (var pair in parsedPlaces) placeNames[pair.Key] = pair.Value;
                foreach (var (recordPath, questPath) in parsedQuestAssociations)
                {
                    if (!questAssociations.TryGetValue(recordPath, out var paths))
                        questAssociations[recordPath] = paths = new(StringComparer.OrdinalIgnoreCase);
                    paths.Add(questPath);
                }
                progress?.Report(new("Indexing items", files.Length, files.Length, $"{archive.DisplayName}: {parsed.Count:N0} candidates"));
                SafeDeleteDirectory(extractDirectory, workRoot);
            }
        }
        finally
        {
            try { SafeDeleteDirectory(workRoot, Path.GetDirectoryName(workRoot)!); } catch { }
        }

        var ordered = records.Values
            .Select(r => r.Properties.Length == 0 ? r : r with { Properties = ResolveSkillMarkers(r.Properties, skillNames) })
            .OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(x => x.RecordPath, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (ordered.Count < 1_000) throw new InvalidOperationException($"Catalog validation failed: only {ordered.Count:N0} items were identified.");

        var document = new CatalogDocument
        {
            SourceFingerprint = SourceFingerprint(sources),
            GeneratedAt = DateTimeOffset.UtcNow,
            Sources = sources,
            Items = ordered,
            ProxyNodes = proxyNodes.Values.OrderBy(n => n.Path, StringComparer.Ordinal).ToList(),
            LootNodes = lootNodes.Values.OrderBy(n => n.Path, StringComparer.Ordinal).ToList(),
            Pets = PetCatalogReader.Build(petSkillList.Values, petCreatures, skillNames, masteryNames),
            PlaceNames = placeNames,
            // display names of the skills a character can have (masteries, devotion, item skills): used to name the skills of a character file
            SkillNames = skillNames.Where(p => p.Value.Length > 0 && !p.Value.EndsWith(".dbr", StringComparison.Ordinal)
                    && (p.Key.StartsWith("records/skills/playerclass", StringComparison.Ordinal) || p.Key.StartsWith("records/skills/devotion/", StringComparison.Ordinal) || p.Key.StartsWith("records/skills/itemskills", StringComparison.Ordinal)))
                .ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase),
            SetRecords = setRecords.Values.OrderBy(r => r.RecordPath, StringComparer.Ordinal).ToList(),
            AffixRecords = affixRecords.Values.Select(r=>AffixLabels.Resolve(r,skillNames)).OrderBy(r=>r.RecordPath,StringComparer.Ordinal).ToList(),
            QuestNavigationRecords = navigationRecords,
            QuestRecordAssociations = questAssociations.ToDictionary(
                pair => pair.Key,
                pair => pair.Value.OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray(),
                StringComparer.OrdinalIgnoreCase),
        };
        var destination = outputPath ?? CachePath;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destination))!);
        var temporary = destination + ".new";
        await using (var stream = File.Create(temporary))
            await JsonSerializer.SerializeAsync(stream, document, JsonOptions, cancellationToken);
        File.Move(temporary, destination, true);
        progress?.Report(new("Catalog ready", ordered.Count, ordered.Count, $"{ordered.Count:N0} searchable items"));
        return document;
    }

    private static async Task ExtractDatabaseAsync(
        GameInstallation game, GameArchive archive, string outputDirectory,
        int archiveIndex, int archiveCount, IProgress<CatalogProgress>? progress, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo
        {
            WorkingDirectory = game.RootDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        // On Linux, ArchiveTool.exe must run through Wine (Proton)
        if (!OperatingSystem.IsWindows())
        {
            // Everything is derived from where THIS game is installed (<library>/steamapps/common/Grim Dawn): its library holds the Proton
            // folders and the game's prefix. Which Proton the game really uses is recorded in compatdata/219990/config_info.
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var steamapps = new List<string>();
            for (var dir = game.RootDirectory; !string.IsNullOrEmpty(dir); dir = Path.GetDirectoryName(dir))
                if (Path.GetFileName(dir).Equals("steamapps", StringComparison.OrdinalIgnoreCase)) { steamapps.Add(dir); break; }
            foreach (var root in new[] { ".local/share/Steam", ".steam/steam" }) steamapps.Add(Path.Combine(home, root, "steamapps"));
            steamapps = steamapps.Where(Directory.Exists).Distinct().ToList();

            string? protonDir = null;
            foreach (var apps in steamapps)
            {
                var info = Path.Combine(apps, "compatdata", "219990", "config_info");
                if (!File.Exists(info)) continue;
                foreach (var line in File.ReadLines(info))
                {
                    // the last one: the library itself can lie below a folder named "files"
                    foreach (var part in new[] { "/files/", "/dist/" })
                        if (line.LastIndexOf(part, StringComparison.Ordinal) is > 0 and var marker && ProtonWine.Find(line[..marker]) is not null) { protonDir = line[..marker]; break; }
                    if (protonDir is not null) break;
                }
                if (protonDir is not null) break;
            }
            var recorded = protonDir is not null;
            // no record: the newest Proton by name (a fixed order instead of whatever the file system lists first)
            protonDir ??= ProtonWine.Newest(steamapps.Select(a => Path.Combine(a, "common")).Where(Directory.Exists)
                .SelectMany(c => Directory.GetDirectories(c, "Proton*"))).FirstOrDefault();

            var wineBin = (protonDir is null ? null : ProtonWine.Find(protonDir)) ?? "wine";

            start.FileName = wineBin;
            start.ArgumentList.Add(game.ArchiveToolPath);

            // Set WINEPREFIX to Grim Dawn's compatdata
            var winePrefix = steamapps.Select(a => Path.Combine(a, "compatdata", "219990", "pfx")).FirstOrDefault(Directory.Exists);
            // the system wine is another version than the one the game's prefix was made with: it would upgrade that prefix. ArchiveTool needs no game files from the prefix, so it gets a prefix of its own.
            // The same without a prefix of the game (installed, never started): Wine would otherwise create or upgrade the user's own ~/.wine.
            if (wineBin == "wine" || winePrefix is null || !recorded)
            {
                Directory.CreateDirectory(CompanionDataPaths.DirectoryPath);
                winePrefix = Path.Combine(CompanionDataPaths.DirectoryPath, "wine-archivetool");
                start.EnvironmentVariables["WINEDLLOVERRIDES"] = "mscoree,mshtml=";   // no Mono / Gecko install dialogs for a prefix that only runs a console tool
            }
            start.EnvironmentVariables["WINEPREFIX"] = winePrefix;
            start.EnvironmentVariables["WINEDEBUG"] = "-all";
        }
        else
        {
            start.FileName = game.ArchiveToolPath;
        }
        start.ArgumentList.Add(archive.DatabasePath);
        start.ArgumentList.Add("-database");
        // On Linux, ArchiveTool.exe runs under Wine and needs Windows-style paths (Z: = /)
        var wineOutputDir = OperatingSystem.IsWindows()
            ? outputDirectory
            : "Z:" + outputDirectory.Replace('/', '\\');
        start.ArgumentList.Add(wineOutputDir);
        using var process = new Process { StartInfo = start };
        try { process.Start(); }
        catch (System.ComponentModel.Win32Exception ex) when (start.FileName == "wine")
        { throw new InvalidOperationException("The item catalog needs Wine to run the game's ArchiveTool, but no Proton with a Wine binary was found next to the game and no system Wine is installed. Start Grim Dawn once through Steam (Proton), then press Force Refresh Data.", ex); }
        // a Wine that hangs (wineserver mismatch, a dialog nobody sees) must not keep the app busy for the whole session
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromMinutes(30));
        var ct = limit.Token;
        try
        {
            var stderrTask = process.StandardError.ReadToEndAsync(ct);
            var maximumObserved = 0;
            var lastReported = 0;
            while (await process.StandardOutput.ReadLineAsync(ct) is { } line)
            {
                var match = ArchiveProgressRegex().Match(line);
                if (match.Success && int.TryParse(match.Groups[1].Value, out var current) && int.TryParse(match.Groups[2].Value, out var total))
                {
                    maximumObserved = Math.Max(maximumObserved, current);
                    if (maximumObserved == total || maximumObserved - lastReported >= 100)
                    {
                        lastReported = maximumObserved;
                        progress?.Report(new($"Extracting {archive.DisplayName}", maximumObserved, total, $"Database {archiveIndex + 1} of {archiveCount}"));
                    }
                }
            }
            await process.WaitForExitAsync(ct);
            var stderr = await stderrTask;
            if (process.ExitCode != 0) throw new InvalidOperationException($"ArchiveTool failed for {archive.DisplayName} (exit {process.ExitCode}). {stderr}".Trim());
        }
        catch (OperationCanceledException) when (limit.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {   // only the 30 minute limit ran out, nobody cancelled
            try { if (!process.HasExited) process.Kill(true); } catch (Exception) { }
            throw new TimeoutException($"ArchiveTool did not finish within 30 minutes for {archive.DisplayName}. Check that Wine/Proton runs (start Grim Dawn once), then try again.");
        }
        catch
        {   // a cancelled or failed rebuild must not leave ArchiveTool writing into a folder that is about to be deleted
            try { if (!process.HasExited) process.Kill(true); } catch (Exception) { }
            throw;
        }
    }

    private static ItemRecord? TryParseItem(string file, string extractionRoot, string source, IReadOnlyDictionary<string, string> tags)
    {
        var relative = Path.GetRelativePath(extractionRoot, file).Replace('\\', '/').ToLowerInvariant();
        if (!IsItemRecordLocation(relative) || IsExcluded(relative)) return null;
        string className = "", nameTag = "", descriptionTag = "", classification = "", template = "", itemSkill = "";
        var itemLevel = 0;
        int levelRequirement = 0; string setPath = "", petBonus = "";
        var bp = new Dictionary<string, string>(StringComparer.Ordinal);
        var numbers = new Dictionary<string, double>(StringComparer.Ordinal);
        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        using var reader = new StreamReader(file, Encoding.UTF8, true, 4096);
        while (reader.ReadLine() is { } line)
        {
            var comma = line.IndexOf(',');
            if (comma <= 0) continue;
            var key = line[..comma];
            var end = line.LastIndexOf(',');
            var value = end > comma ? line[(comma + 1)..end] : line[(comma + 1)..];
            switch (key)
            {
                case "Class": className = value; break;
                case "itemNameTag": nameTag = value; break;
                case "description": descriptionTag = value; break;
                case "itemClassification": classification = value; break;
                case "itemLevel": int.TryParse(value.Split('.')[0], out itemLevel); break;
                case "templateName": template = value; break;
                case "petBonusName": petBonus = value.Replace('\\', '/').Trim().TrimStart('/').ToLowerInvariant(); break;
                case "itemSetName": setPath = value.Replace('\\', '/').Trim().TrimStart('/').ToLowerInvariant(); break;
                case "levelRequirement": int.TryParse(value.Split('.')[0], out levelRequirement); break;
                case "itemSkillName": itemSkill = value.Replace('\\', '/').Trim().TrimStart('/').ToLowerInvariant(); break;
                default:
                    if (key == "artifactName" || key == "artifactCreateQuantity" || key == "artifactCreationCost" ||
                        (key.StartsWith("reagent", StringComparison.Ordinal) && (key.EndsWith("BaseName", StringComparison.Ordinal) || key.EndsWith("Quantity", StringComparison.Ordinal))))
                    { bp[key] = value.Replace('\\', '/').Trim().TrimStart('/').ToLowerInvariant(); break; }
                    if (key == "armorClassification" || key == "skillName" || key.StartsWith("augmentSkillName", StringComparison.Ordinal) ||
                        key.StartsWith("augmentMasteryName", StringComparison.Ordinal)) { texts[key] = value.Replace('\\', '/').Trim().TrimStart('/').ToLowerInvariant(); break; }
                    if ((key.StartsWith("offensive", StringComparison.Ordinal) || key.StartsWith("defensive", StringComparison.Ordinal) ||
                         key.StartsWith("character", StringComparison.Ordinal) || key.StartsWith("retaliation", StringComparison.Ordinal) ||
                         key.StartsWith("augmentSkillLevel", StringComparison.Ordinal) || key.StartsWith("augmentMasteryLevel", StringComparison.Ordinal) ||
                         key == "skillCooldownReduction") &&
                        double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number) && number != 0)
                        numbers[key] = number;
                    break;
            }
        }
        if (!relative.StartsWith("records/items/", StringComparison.Ordinal) && !LooksSpawnable(className, template)) return null;
        var displayTag = !string.IsNullOrWhiteSpace(nameTag) ? nameTag : descriptionTag;
        var hasName = tags.TryGetValue(displayTag, out var localized) && !string.IsNullOrWhiteSpace(CleanMarkup(localized));
        var name = hasName ? CleanMarkup(localized!) : Humanize(Path.GetFileNameWithoutExtension(relative));
        if (string.IsNullOrWhiteSpace(name)) name = relative;
        return InternalGearLabels.Apply(new ItemRecord(name, relative, source, CategoryFor(relative, className), classification, itemLevel, displayTag, className) {NameUnavailable=!hasName, Properties=SummarizeProperties(numbers, texts, itemSkill, petBonus), PetBonus=petBonus,
            Slot=SlotFor(className), LevelRequirement=levelRequirement,
            DamageTags=DamageTagsFor(numbers) + (petBonus.Length > 0 ? ";Pets" : ""), ResistTags=ResistTagsFor(numbers), Blueprint=BlueprintFrom(bp), SetPath=setPath}.WithWeaponDps(className, numbers));
    }


    // What tells apart records that share a display name (e.g. several "Ritual Wand"): damage types, resistances, granted skill.
    // Skill is stored as a marker \u0001path\u0002 and replaced by the localized skill name once all skill records are known.
    private static readonly (string Key, string Label)[] DamageTypes =
    {
        ("Physical","Physical"),("Pierce","Pierce"),("Fire","Fire"),("Cold","Cold"),("Lightning","Lightning"),("Poison","Acid"),("Life","Vitality"),
        ("Aether","Aether"),("Chaos","Chaos"),("Elemental","Elemental"),("Bleeding","Bleeding"),("Stun","Stun"),
    };

    private static readonly (string Key, string Label)[] FlatStats =
    {
        ("characterStrength","Physique"),("characterDexterity","Cunning"),("characterIntelligence","Spirit"),("characterLife","Health"),("characterMana","Energy"),
        ("characterLifeRegen","Health Regen"),("characterManaRegen","Energy Regen"),("characterOffensiveAbility","Offensive Ability"),("characterDefensiveAbility","Defensive Ability"),
    };
    private static readonly (string Key, string Label)[] PercentStats =
    {
        ("characterStrengthModifier","Physique"),("characterDexterityModifier","Cunning"),("characterIntelligenceModifier","Spirit"),("characterLifeModifier","Health"),
        ("characterManaModifier","Energy"),("characterLifeRegenModifier","Health Regen"),("characterManaRegenModifier","Energy Regen"),
        ("characterOffensiveAbilityModifier","Offensive Ability"),("characterDefensiveAbilityModifier","Defensive Ability"),("characterAttackSpeedModifier","Attack Speed"),
        ("characterSpellCastSpeedModifier","Cast Speed"),("characterRunSpeedModifier","Movement Speed"),("characterIncreasedExperience","Experience"),
        ("offensiveTotalDamageModifier","All Damage"),("offensiveCritDamageModifier","Crit Damage"),("retaliationTotalDamageModifier","Retaliation Damage"),
        ("defensiveProtectionModifier","Armor"),("skillCooldownReduction","Cooldown Reduction"),
    };

    private static string SummarizeProperties(IReadOnlyDictionary<string, double> n, IReadOnlyDictionary<string, string> t, string skillPath, string petBonus = "")
    {
        static string Num(double v) => Math.Round(v).ToString(System.Globalization.CultureInfo.InvariantCulture);
        static string Sign(double v) => v > 0 ? "+" : "";
        string Range(string prefix, string key)
        {
            n.TryGetValue(prefix + key + "Min", out var min); n.TryGetValue(prefix + key + "Max", out var max);
            return min == 0 && max == 0 ? "" : Num(min) + (max > min ? "-" + Num(max) : "");
        }
        var parts = new List<string>();
        var damage = new List<string>();
        foreach (var (key, label) in DamageTypes)
        {
            // weapons keep their own damage in offensiveBase<Type>Min/Max, other items and monsters in offensive<Type>Min/Max
            var direct = Range("offensiveBase", key); if (direct.Length == 0) direct = Range("offensive", key);
            if (direct.Length > 0) damage.Add($"{label} {direct}");
            var overTime = Range("offensiveSlow", key);
            if (overTime.Length > 0) damage.Add($"{label} over time {overTime}");
            var retaliation = Range("retaliation", key);
            if (retaliation.Length > 0) damage.Add($"{label} retaliation {retaliation}");
        }
        if (damage.Count > 0) parts.Add("Damage: " + string.Join(", ", damage));

        var defense = new List<string>();
        if (n.TryGetValue("defensiveProtection", out var armor) && armor != 0)
            defense.Add("Armor " + Num(armor) + (t.TryGetValue("armorClassification", out var kind) && kind.Length > 0 ? $" ({char.ToUpperInvariant(kind[0])}{kind[1..]})" : ""));
        else if (t.TryGetValue("armorClassification", out var kindOnly) && kindOnly.Length > 0) defense.Add(char.ToUpperInvariant(kindOnly[0]) + kindOnly[1..] + " armor");
        foreach (var (key, label) in DamageTypes)
            if (n.TryGetValue("defensive" + key, out var value) && value != 0) defense.Add($"{label} resist {Num(value)}%");
        if (n.TryGetValue("defensiveElementalResistance", out var elemental) && elemental != 0) defense.Add($"Elemental resist {Num(elemental)}%");
        if (n.TryGetValue("defensiveFreeze", out var freeze) && freeze != 0) defense.Add($"Freeze resist {Num(freeze)}%");
        if (n.TryGetValue("defensiveAllMaxResist", out var maxResist) && maxResist != 0) defense.Add($"Max resist {Sign(maxResist)}{Num(maxResist)}%");
        if (n.TryGetValue("defensiveBlock", out var block) && block != 0)
            defense.Add($"Block {Num(block)}" + (n.TryGetValue("defensiveBlockChance", out var blockChance) && blockChance != 0 ? $" ({Num(blockChance)}% chance)" : ""));
        if (defense.Count > 0) parts.Add("Defense: " + string.Join(", ", defense));

        var stats = new List<string>();
        foreach (var (key, label) in FlatStats)
            if (n.TryGetValue(key, out var v) && v != 0) stats.Add($"{Sign(v)}{Num(v)} {label}");
        foreach (var (key, label) in PercentStats)
            if (n.TryGetValue(key, out var v) && v != 0) stats.Add($"{Sign(v)}{Num(v)}% {label}");
        foreach (var (key, label) in DamageTypes)
        {
            if (n.TryGetValue("offensive" + key + "Modifier", out var m) && m != 0) stats.Add($"{Sign(m)}{Num(m)}% {label} damage");
            if (n.TryGetValue("offensiveSlow" + key + "Modifier", out var d) && d != 0) stats.Add($"{Sign(d)}{Num(d)}% {label} damage over time");
        }
        if (stats.Count > 0) parts.Add("Bonus: " + string.Join(", ", stats));

        var granted = new List<string>();
        for (var i = 1; i <= 6; i++)
        {
            if (t.TryGetValue("augmentSkillName" + i, out var skill) && skill.Length > 0)
            {
                n.TryGetValue("augmentSkillLevel" + i, out var level);
                granted.Add((level != 0 ? "+" + Num(level) + " " : "") + "\u0001" + skill + "\u0002");
            }
            if (t.TryGetValue("augmentMasteryName" + i, out var mastery) && mastery.Length > 0)
            {
                n.TryGetValue("augmentMasteryLevel" + i, out var level);
                granted.Add((level != 0 ? "+" + Num(level) + " " : "") + "\u0001" + mastery + "\u0002");
            }
        }
        if (granted.Count > 0) parts.Add("Skills: " + string.Join(", ", granted));
        if (!string.IsNullOrEmpty(skillPath)) parts.Add("Item skill: \u0001" + skillPath + "\u0002");
        if (!string.IsNullOrEmpty(petBonus)) parts.Add("Pet bonus: \u0001" + petBonus + "\u0002");
        if (t.TryGetValue("skillName", out var useSkill) && useSkill.Length > 0) parts.Add("Use: \u0001" + useSkill + "\u0002");
        return string.Join(" | ", parts);
    }

    private static string ResolveSkillMarkers(string properties, IReadOnlyDictionary<string, string> skillNames)
    {
        if (properties.IndexOf('\u0001') < 0) return properties;
        return Regex.Replace(properties, "\u0001([^\u0002]*)\u0002", m =>
        {
            var path = m.Groups[1].Value;
            // some skills carry only a pointer to a buff record that holds the localized name
            for (var hops = 0; hops < 3 && skillNames.TryGetValue(path, out var found); hops++)
            {
                if (string.IsNullOrWhiteSpace(found)) break;
                if (!found.EndsWith(".dbr", StringComparison.OrdinalIgnoreCase)) return found;
                path = found;
            }
            return Humanize(Path.GetFileNameWithoutExtension(m.Groups[1].Value));
        });
    }

    private static IEnumerable<(string RecordPath, string QuestPath)> ReadQuestAssociations(string file, string extractionRoot)
    {
        var recordPath = Path.GetRelativePath(extractionRoot, file).Replace('\\', '/').ToLowerInvariant();
        foreach (var line in File.ReadLines(file))
        {
            var comma = line.IndexOf(',');
            if (comma <= 0 || !line[..comma].StartsWith("questFile", StringComparison.OrdinalIgnoreCase)) continue;
            var end = line.LastIndexOf(',');
            var value = (end > comma ? line[(comma + 1)..end] : line[(comma + 1)..])
                .Replace('\\', '/').Trim().TrimStart('/').ToLowerInvariant();
            if (value.EndsWith(".qst", StringComparison.OrdinalIgnoreCase))
                yield return (recordPath, value);
        }
    }

    private static bool LooksSpawnable(string className, string template)
    {
        if (className.StartsWith("Skill", StringComparison.OrdinalIgnoreCase) ||
            template.Contains("/skill_", StringComparison.OrdinalIgnoreCase)) return false;
        var value = (className + " " + template).ToLowerInvariant();
        return className.StartsWith("Item", StringComparison.OrdinalIgnoreCase) ||
               className.StartsWith("OneShot", StringComparison.OrdinalIgnoreCase) ||
               value.Contains("weapon") || value.Contains("armor") || value.Contains("accessory") ||
               value.Contains("consumable") || value.Contains("questitem") || value.Contains("component") ||
               value.Contains("relic") || value.Contains("blueprint") || value.Contains("artifact") ||
               value.Contains("oneshot") || value.Contains("formula") || value.Contains("enchant") ||
               value.Contains("transmute") || value.Contains("itemfaction") || value.Contains("item_misc") ||
               value.Contains("item/misc") || value.Contains("item_usable");
    }

    private static bool IsItemRecordLocation(string path) =>
        path.StartsWith("records/items/", StringComparison.Ordinal) ||
        path.Contains("/items/", StringComparison.Ordinal) ||
        path.Contains("/npcgear/", StringComparison.Ordinal) ||
        path.Contains("/defaultgear/", StringComparison.Ordinal) ||
        path.StartsWith("records/sandbox/", StringComparison.Ordinal) ||
        path.StartsWith("records/endlessdungeon/", StringComparison.Ordinal) ||
        path.StartsWith("records/storyelements", StringComparison.Ordinal);

    private static bool IsExcluded(string path) => new[]
    {
        "/lootaffixes/", "/loottables/", "/lootchests/", "/dropfx/", "/itemskills/", "/controllers/",
        "/merchants/", "/randomizers/", "/transmuters/", "/dynamictables/", "/ui/", "/lootsets/",
        "/skills/", "/itemskills/", "records/skills/", "records/fx/", "/proxies/", "/loottable", "/lorechest"
    }.Any(path.Contains);

    /// <summary>Item set records (records/items/lootsets): setName is a localization tag, setMembers the ';'-separated member records.</summary>
    private static ItemSetRecord? ReadSetRecord(string relativePath, string[] lines, IReadOnlyDictionary<string, string> tags)
    {
        var path = relativePath.Replace('\\', '/').ToLowerInvariant();
        if (!path.StartsWith("records/items/lootsets/", StringComparison.Ordinal)) return null;
        string nameTag = "", members = "";
        foreach (var line in lines)
        {
            var comma = line.IndexOf(',');
            if (comma <= 0) continue;
            var key = line[..comma]; var end = line.LastIndexOf(','); var value = end > comma ? line[(comma + 1)..end] : line[(comma + 1)..];
            if (key == "setName") nameTag = value; else if (key == "setMembers") members = value;
        }
        if (nameTag.Length == 0) return null;
        var name = tags.TryGetValue(nameTag, out var localized) && !string.IsNullOrWhiteSpace(CleanMarkup(localized)) ? CleanMarkup(localized) : Humanize(Path.GetFileNameWithoutExtension(path));
        var list = members.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(m => m.Replace('\\', '/').TrimStart('/').ToLowerInvariant()).Distinct().ToList();
        return new ItemSetRecord(path, name, list);
    }

    /// <summary>Loot tables, level tables, master tables and chests (records/items/...): what they list and, for level tables, the level breakpoints.</summary>
    private static LootNode? ReadLootNode(string relativePath, string[] lines, IReadOnlyDictionary<string, string> tags)
    {
        var path = relativePath.Replace('\\', '/').ToLowerInvariant();
        var isItem = path.StartsWith("records/items/", StringComparison.Ordinal);
        var isCreature = path.StartsWith("records/creatures/", StringComparison.Ordinal) && !path.StartsWith("records/creatures/pc/", StringComparison.Ordinal);
        if (!isItem && !isCreature) return null;
        string className = "", levelsText = "", recordsText = "", lootTable = "", description = "", classification = "";
        var names = new List<string>();
        foreach (var line in lines)
        {
            var comma = line.IndexOf(',');
            if (comma <= 0) continue;
            var key = line[..comma]; var end = line.LastIndexOf(','); var value = end > comma ? line[(comma + 1)..end] : line[(comma + 1)..];
            if (key == "Class") className = value;
            else if (key == "levels") levelsText = value;
            else if (key == "records") recordsText = value;
            else if (key == "lootTable") lootTable = value;
            else if (key == "description") description = value;
            else if (key == "monsterClassification") classification = value;
            else if (key.StartsWith("lootName", StringComparison.Ordinal)) names.Add(value);
            else if (isCreature && (key.StartsWith("loot", StringComparison.Ordinal) || key == "perPartyMemberDropItemName") && value.StartsWith("records/", StringComparison.OrdinalIgnoreCase)) names.Add(value);
        }
        static string Norm(string v) => v.Replace('\\', '/').Trim().TrimStart('/').ToLowerInvariant();
        var levels = levelsText.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(v => int.TryParse(v.Split('.')[0], out var n) ? n : 0).ToArray();
        if (isCreature)
        {
            if (classification.Length == 0 || names.Count == 0) return null;
            var monsterName = tags.TryGetValue(description, out var loc) && !string.IsNullOrWhiteSpace(CleanMarkup(loc)) ? CleanMarkup(loc) : Humanize(Path.GetFileNameWithoutExtension(path));
            return new LootNode(path, "Monster", names.Select(Norm).Where(n => n.Length > 0).Distinct().ToList(), levels, classification + "|" + monsterName);
        }
        if (className is not ("LootItemTable_DynWeight" or "LootItemTable_FixedWeight" or "LootItemTable" or "LevelTable" or "LootMasterTable" or "FixedItemContainer")) return null;
        var children = new List<string>();
        if (className == "LevelTable") children.AddRange(recordsText.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(Norm));
        else if (className == "FixedItemContainer") { if (lootTable.Length > 0) children.Add(Norm(lootTable)); }
        else children.AddRange(names.Select(Norm).Where(n => n.Length > 0));
        var label = className == "FixedItemContainer"
            ? (tags.TryGetValue(description, out var localized) && !string.IsNullOrWhiteSpace(CleanMarkup(localized)) ? CleanMarkup(localized) : Humanize(Path.GetFileNameWithoutExtension(path)))
            : "";
        return new LootNode(path, className, children, levels, label);
    }

    /// <summary>Spawn groups and their pools (records/proxies): every record path they list, except equations, is a child (a pool, another group or a monster).</summary>
    private static LootNode? ReadProxyNode(string relativePath, string[] lines)
    {
        var path = relativePath.Replace('\\', '/').ToLowerInvariant();
        if (!path.StartsWith("records/proxies/", StringComparison.Ordinal)) return null;
        var children = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in lines)
        {
            var comma = line.IndexOf(',');
            if (comma <= 0) continue;
            var key = line[..comma];
            if (key is "templateName" or "Class" or "FileDescription" || key.StartsWith("levelVariance", StringComparison.Ordinal) || key.StartsWith("proxyPoolEquation", StringComparison.Ordinal)) continue;
            var end = line.LastIndexOf(','); var value = end > comma ? line[(comma + 1)..end] : line[(comma + 1)..];
            foreach (var part in value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var norm = part.Replace('\\', '/').TrimStart('/').ToLowerInvariant();
                if (norm.StartsWith("records/creatures/", StringComparison.Ordinal) || norm.StartsWith("records/proxies/", StringComparison.Ordinal)) children.Add(norm);
            }
        }
        return children.Count == 0 ? null : new LootNode(path, "Proxy", children.ToList(), [], "");
    }

    private static BlueprintInfo? BlueprintFrom(IReadOnlyDictionary<string, string> bp)
    {
        if (!bp.TryGetValue("artifactName", out var result) || result.Length == 0) return null;
        static int Int(string? v) => int.TryParse((v ?? "").Split('.')[0], out var n) ? n : 0;
        var reagents = new List<BlueprintReagent>();
        if (bp.TryGetValue("reagentBaseBaseName", out var baseName) && baseName.Length > 0)
            reagents.Add(new BlueprintReagent(baseName, Math.Max(1, bp.TryGetValue("reagentBaseQuantity", out var bq) ? Int(bq) : 1)));
        for (var i = 1; i <= 6; i++)
            if (bp.TryGetValue($"reagent{i}BaseName", out var path) && path.Length > 0)
                reagents.Add(new BlueprintReagent(path, Math.Max(1, bp.TryGetValue($"reagent{i}Quantity", out var q) ? Int(q) : 1)));
        return new BlueprintInfo(result, Math.Max(1, bp.TryGetValue("artifactCreateQuantity", out var rq) ? Int(rq) : 1),
            long.TryParse((bp.GetValueOrDefault("artifactCreationCost") ?? "").Split('.')[0], out var cost) ? cost : 0, reagents);
    }

    private static string SlotFor(string className) => className switch
    {
        "ArmorProtective_Head" => "Head", "ArmorProtective_Chest" => "Chest", "ArmorProtective_Shoulders" => "Shoulders", "ArmorProtective_Waist" => "Belt",
        "ArmorProtective_Legs" => "Legs", "ArmorProtective_Hands" => "Hands", "ArmorProtective_Feet" => "Feet",
        "ArmorJewelry_Amulet" => "Amulet", "ArmorJewelry_Ring" => "Ring", "ArmorJewelry_Medal" => "Medal",
        "WeaponArmor_Shield" => "Shield", "WeaponArmor_Offhand" => "Off-hand",
        "WeaponMelee_Dagger" => "Dagger", "WeaponMelee_Sword" => "Sword (1H)", "WeaponMelee_Sword2h" => "Sword (2H)",
        "WeaponMelee_Axe" => "Axe (1H)", "WeaponMelee_Axe2h" => "Axe (2H)", "WeaponMelee_Mace" => "Mace (1H)", "WeaponMelee_Mace2h" => "Mace (2H)",
        "WeaponMelee_Scepter" => "Scepter", "WeaponMelee_Spear2h" => "Spear (2H)",
        "WeaponHunting_Ranged1h" => "Ranged (1H)", "WeaponHunting_Ranged2h" => "Ranged (2H)", "WeaponMagical_Staff" => "Staff",
        "ItemRelic" => "Relic", "ItemArtifact" => "Artifact", "ItemEnchantment" => "Enchantment", "ItemAugment" => "Augment",
        "ItemArtifactFormula" or "ItemSetFormula" or "ItemAscensionFormula" or "ItemRerollFormula" or "ItemRandomSetFormula" => "Blueprint",
        "ItemTransmuter" or "ItemTransmuterSet" => "Transmuter", "ItemNote" => "Note", "QuestItem" => "Quest item",
        "ItemFactionBooster" or "ItemFactionWarrant" => "Faction item", "ItemAttributeReset" or "ItemDevotionReset" or "ItemUsableSkill" => "Consumable",
        var c when c.StartsWith("OneShot_", StringComparison.Ordinal) => "Consumable",
        _ => "",
    };

    private static string DamageTagsFor(IReadOnlyDictionary<string, double> n)
    {
        var tags = new List<string>();
        foreach (var (key, label) in DamageTypes)
        {
            if (n.ContainsKey("offensiveBase" + key + "Min") || n.ContainsKey("offensiveBase" + key + "Max") || n.ContainsKey("offensive" + key + "Min") || n.ContainsKey("offensive" + key + "Max") ||
                n.ContainsKey("offensive" + key + "Modifier") || n.ContainsKey("offensiveSlow" + key + "Min") || n.ContainsKey("offensiveSlow" + key + "Modifier") ||
                n.ContainsKey("retaliation" + key + "Min") || n.ContainsKey("retaliation" + key + "Max")) tags.Add(label);
        }
        return string.Join(';', tags);
    }

    private static string ResistTagsFor(IReadOnlyDictionary<string, double> n)
    {
        var tags = new List<string>();
        foreach (var (key, label) in DamageTypes) if (n.TryGetValue("defensive" + key, out var v) && v > 0) tags.Add(label);
        if (n.TryGetValue("defensiveElementalResistance", out var e) && e > 0) tags.Add("Elemental");
        if (n.TryGetValue("defensiveFreeze", out var f) && f > 0) tags.Add("Freeze");
        return string.Join(';', tags.Distinct());
    }

    private static string CategoryFor(string path, string className)
    {
        var text = (path + " " + className).ToLowerInvariant();
        if (text.Contains("blueprint") || text.Contains("formula")) return "Blueprints";
        if (text.Contains("component")) return "Components";
        if (text.Contains("consumable") || text.Contains("potion") || text.Contains("booster")) return "Consumables";
        if (text.Contains("quest")) return "Quest Items";
        if (text.Contains("weapon") || text.Contains("sword") || text.Contains("axe") || text.Contains("mace") || text.Contains("gun") || text.Contains("shield") || text.Contains("offhand")) return "Weapons & Off-Hands";
        if (text.Contains("accessor") || text.Contains("ring") || text.Contains("amulet") || text.Contains("medal")) return "Accessories";
        if (text.Contains("armor") || text.Contains("gearhead") || text.Contains("geartorso") || text.Contains("gearfeet") || text.Contains("gearhands") || text.Contains("gearlegs") || text.Contains("shoulder") || text.Contains("waist")) return "Armor";
        return "Other Items";
    }

    private static string Humanize(string value)
    {
        value = Regex.Replace(value, "^[a-z]+[0-9]*_", "", RegexOptions.IgnoreCase);
        value = value.Replace('_', ' ').Replace('-', ' ').Trim();
        return CultureInfoInvariantTitle(value);
    }

    private static string CultureInfoInvariantTitle(string value) =>
        System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(value.ToLowerInvariant());

    private static string SourceFingerprint(IEnumerable<CatalogSource> sources) =>
        Hashing.CombineFingerprint(sources.SelectMany(x => new[] { x.Id, x.DatabaseSha256, x.TextSha256 ?? "" }));

    internal static string CleanMarkup(string value) => ColorMarkupRegex().Replace(MarkupRegex().Replace(value, ""), "").Trim();

    /// <summary>True when the folder exists (or can be created) as a real directory of ours, closed to others and writable. A symbolic link, a foreign folder or one that cannot be fixed gives false.</summary>
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    private static bool UsablePrivateFolder(string path)
    {
        try
        {
            if (!Directory.Exists(path)) Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);   // 0700
            var info = new DirectoryInfo(path);
            if (info.LinkTarget is not null || info.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
            if ((File.GetUnixFileMode(path) & (UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.OtherRead | UnixFileMode.OtherWrite)) != 0)
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);   // only possible when it is ours
            var probe = Path.Combine(path, ".probe-" + Guid.NewGuid().ToString("N")[..8]);
            File.WriteAllText(probe, "x"); File.Delete(probe);
            return true;
        }
        catch (Exception) { return false; }
    }

    private static string GetArchiveToolSafeWorkDirectory(string? preferred)
    {
        var path = preferred ?? Path.Combine(CompanionDataPaths.DirectoryPath, "CatalogWork");
        // On Linux, 8.3 short paths do not exist. The path is used as-is.
        // The period check is retained for Windows compatibility when running under Wine.
        // On Linux, if the path contains a period, fall back to /tmp/gdcompanion-work
        // since ArchiveTool.exe runs under Wine and may choke on paths with periods.
        if (path.Contains('.') && !OperatingSystem.IsWindows())
        {
            path = "/tmp/gdcompanion-work-" + Environment.UserName.Replace('.', '_');   // one folder per user: a fixed shared name was owned by whoever created it first (another user, or root once), which broke the rebuild for everyone else and let a stranger prepare its content
        }
        if (!OperatingSystem.IsWindows() && path.StartsWith("/tmp/gdcompanion-work-", StringComparison.Ordinal))
        {
            if (!UsablePrivateFolder(path))
            {   // the predictable name was taken by someone else, is a link or not writable: a fresh folder with a random name (0700, created by us) instead of failing or following a link
                path = "/tmp/gdcompanion-work-" + Environment.UserName.Replace('.', '_') + "-" + Guid.NewGuid().ToString("N")[..8];
                Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }
        else if (!Directory.Exists(path)) Directory.CreateDirectory(path);
        if (path.Contains('.'))
            throw new InvalidOperationException("ArchiveTool cannot extract to a path containing a period. Move the application cache to a path without periods.");
        return path;
    }

    private static void SafeDeleteDirectory(string target, string allowedParent)
    {
        if (!Directory.Exists(target)) return;
        var fullTarget = Path.GetFullPath(target).TrimEnd(Path.DirectorySeparatorChar);
        var fullParent = Path.GetFullPath(allowedParent).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!fullTarget.StartsWith(fullParent, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Refusing to delete a catalog path outside its work directory.");
        Directory.Delete(fullTarget, true);
    }

    [GeneratedRegex("^\\((\\d+)/(\\d+)\\)")]
    private static partial Regex ArchiveProgressRegex();
    [GeneratedRegex("\\{[^}]+\\}")]
    private static partial Regex MarkupRegex();
    [GeneratedRegex("\\^[A-Za-z0-9]")]
    private static partial Regex ColorMarkupRegex();
}
