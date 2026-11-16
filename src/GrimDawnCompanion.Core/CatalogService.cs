using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GrimDawnCompanion.Core;

public sealed partial class CatalogService
{
    public const int CurrentSchema = 8;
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
                if (result?.SchemaVersion == CurrentSchema && result.Items.Count > 0)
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

        var workRoot = GetArchiveToolSafeWorkDirectory(_workDirectory);
        Directory.CreateDirectory(workRoot);
        var records = new Dictionary<string, ItemRecord>(StringComparer.OrdinalIgnoreCase);
        var affixRecords = new Dictionary<string, AffixCatalogRecord>(StringComparer.OrdinalIgnoreCase);
        var skillNames = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var questAssociations = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var navigationRecords = new Dictionary<string, QuestNavigationRecord>(StringComparer.OrdinalIgnoreCase);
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
                var parsedSkillNames = new ConcurrentBag<KeyValuePair<string,string>>();
                var parsedQuestAssociations = new ConcurrentBag<(string RecordPath, string QuestPath)>();
                var parsedNavigation = new ConcurrentBag<QuestNavigationRecord>();
                var done = 0;
                await Task.Run(() => Parallel.ForEach(files, new ParallelOptions { CancellationToken = cancellationToken }, file =>
                {
                    var item = TryParseItem(file, extractDirectory, archive.DisplayName, tags);
                    if (item is not null) parsed.Add(item);
                    // ReadLines opens its reader before enumeration; parsers that
                    // reject a record early can otherwise keep extraction files locked.
                    var lines=File.ReadAllLines(file);
                    if(AffixLabels.ReadSkillName(Path.GetRelativePath(extractDirectory,file),lines,tags) is { } skillName) parsedSkillNames.Add(skillName);
                    var affix=ItemAffixIndex.ReadRecord(Path.GetRelativePath(extractDirectory,file),lines,tags);
                    if(affix is not null) parsedAffixes.Add(affix);
                    foreach (var association in ReadQuestAssociations(file, extractDirectory))
                        parsedQuestAssociations.Add(association);
                    var navigation = QuestNavigationIndex.ReadRecord(Path.GetRelativePath(extractDirectory, file), lines, tags);
                    if (navigation is not null) parsedNavigation.Add(navigation);
                    var current = Interlocked.Increment(ref done);
                    if (current % 750 == 0)
                        progress?.Report(new("Indexing items", current, files.Length, archive.DisplayName));
                }), cancellationToken);
                foreach (var item in parsed) records[item.RecordPath] = item;
                foreach(var record in parsedAffixes) affixRecords[record.RecordPath]=record;
                foreach(var pair in parsedSkillNames) skillNames[pair.Key]=pair.Value;
                foreach (var record in parsedNavigation) navigationRecords[record.RecordPath] = record;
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
            // Find Proton wine64 binary
            var steamDirs = new[] {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local/share/Steam/steamapps/common"),
                "/mnt/data/SteamLibrary/steamapps/common",
            }.Where(Directory.Exists).ToArray();

            string? protonDir = null;
            foreach (var steamDir in steamDirs)
            {
                var found = Directory.GetDirectories(steamDir, "Proton*").FirstOrDefault();
                if (found is not null) { protonDir = found; break; }
            }

            var wineBin = protonDir is not null
                ? Path.Combine(protonDir, "files", "lib", "wine", "x86_64-unix", "wine64")
                : "wine";
            if (!File.Exists(wineBin)) wineBin = "wine";

            start.FileName = wineBin;
            start.ArgumentList.Add(game.ArchiveToolPath);

            // Set WINEPREFIX to Grim Dawn's compatdata
            var prefixCandidates = new[] {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local/share/Steam/steamapps/compatdata/219990/pfx"),
                "/mnt/data/SteamLibrary/steamapps/compatdata/219990/pfx",
            };
            var winePrefix = prefixCandidates.FirstOrDefault(Directory.Exists);
            if (winePrefix is not null)
            {
                start.EnvironmentVariables["WINEPREFIX"] = winePrefix;
                start.EnvironmentVariables["WINEDEBUG"] = "-all";
            }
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
        process.Start();
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        var maximumObserved = 0;
        var lastReported = 0;
        while (await process.StandardOutput.ReadLineAsync(cancellationToken) is { } line)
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
        await process.WaitForExitAsync(cancellationToken);
        var stderr = await stderrTask;
        if (process.ExitCode != 0) throw new InvalidOperationException($"ArchiveTool failed for {archive.DisplayName} (exit {process.ExitCode}). {stderr}".Trim());
    }

    private static ItemRecord? TryParseItem(string file, string extractionRoot, string source, IReadOnlyDictionary<string, string> tags)
    {
        var relative = Path.GetRelativePath(extractionRoot, file).Replace('\\', '/').ToLowerInvariant();
        if (!IsItemRecordLocation(relative) || IsExcluded(relative)) return null;
        string className = "", nameTag = "", descriptionTag = "", classification = "", template = "", itemSkill = "";
        var itemLevel = 0;
        var numbers = new Dictionary<string, double>(StringComparer.Ordinal);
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
                case "itemSkillName": itemSkill = value.Replace('\\', '/').Trim().TrimStart('/').ToLowerInvariant(); break;
                default:
                    if ((key.StartsWith("offensive", StringComparison.Ordinal) || key.StartsWith("defensive", StringComparison.Ordinal)) &&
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
        return InternalGearLabels.Apply(new(name, relative, source, CategoryFor(relative, className), classification, itemLevel, displayTag, className) {NameUnavailable=!hasName, Properties=SummarizeProperties(numbers, itemSkill)});
    }


    // What tells apart records that share a display name (e.g. several "Ritual Wand"): damage types, resistances, granted skill.
    // Skill is stored as a marker \u0001path\u0002 and replaced by the localized skill name once all skill records are known.
    private static readonly (string Key, string Label)[] DamageTypes =
    {
        ("Physical","Physical"),("Pierce","Pierce"),("Fire","Fire"),("Cold","Cold"),("Lightning","Lightning"),("Poison","Acid"),("Life","Vitality"),
        ("Aether","Aether"),("Chaos","Chaos"),("Elemental","Elemental"),("Bleeding","Bleeding"),("Stun","Stun"),
    };

    private static string SummarizeProperties(IReadOnlyDictionary<string, double> n, string skillPath)
    {
        static string Num(double v) => Math.Round(v).ToString(System.Globalization.CultureInfo.InvariantCulture);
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
        }
        if (damage.Count > 0) parts.Add("Damage: " + string.Join(", ", damage));
        var modifiers = new List<string>();
        foreach (var (key, label) in DamageTypes)
        {
            if (n.TryGetValue("offensive" + key + "Modifier", out var m) && m != 0) modifiers.Add($"{(m > 0 ? "+" : "")}{Num(m)}% {label}");
            if (n.TryGetValue("offensiveSlow" + key + "Modifier", out var d) && d != 0) modifiers.Add($"{(d > 0 ? "+" : "")}{Num(d)}% {label} over time");
        }
        if (modifiers.Count > 0) parts.Add("Bonus: " + string.Join(", ", modifiers));
        var resist = new List<string>();
        foreach (var (key, label) in DamageTypes)
            if (n.TryGetValue("defensive" + key, out var value) && value != 0) resist.Add($"{label} {Num(value)}%");
        if (resist.Count > 0) parts.Add("Resist: " + string.Join(", ", resist));
        if (!string.IsNullOrEmpty(skillPath)) parts.Add("Skill: \u0001" + skillPath + "\u0002");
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

    private static string CleanMarkup(string value) => ColorMarkupRegex().Replace(MarkupRegex().Replace(value, ""), "").Trim();

    private static string GetArchiveToolSafeWorkDirectory(string? preferred)
    {
        var path = preferred ?? Path.Combine(CompanionDataPaths.DirectoryPath, "CatalogWork");
        // On Linux, 8.3 short paths do not exist. The path is used as-is.
        // The period check is retained for Windows compatibility when running under Wine.
        // On Linux, if the path contains a period, fall back to /tmp/gdcompanion-work
        // since ArchiveTool.exe runs under Wine and may choke on paths with periods.
        if (path.Contains('.') && !OperatingSystem.IsWindows())
        {
            path = "/tmp/gdcompanion-work";
        }
        Directory.CreateDirectory(path);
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
