using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;

namespace GrimDawnCompanion.Core;

/// <summary>
/// Builds a read-only placement index from the installed Levels.arc. The
/// source hash lets the desktop app rebuild automatically after a game patch.
/// </summary>
public sealed class WorldMarkerCatalogService
{
    public Task<WorldMarkerCatalog> BuildAsync(GameInstallation game, CancellationToken cancellationToken = default) =>
        BuildAsync(game, null, cancellationToken);

    public async Task<WorldMarkerCatalog> BuildAsync(GameInstallation game,
        IReadOnlyDictionary<string, string[]>? databaseQuestRecords, CancellationToken cancellationToken = default,
        IReadOnlyDictionary<string, QuestNavigationRecord>? navigationRecords = null)
    {
        var archivePaths = new[] { "resources", "gdx1/resources", "gdx2/resources", "gdx3/resources" }
            .Select(relative => Path.Combine(game.RootDirectory, relative.Replace('/', Path.DirectorySeparatorChar), "Levels.arc"))
            .Where(File.Exists)
            .ToArray();
        if (archivePaths.Length == 0) throw new FileNotFoundException("No installed Grim Dawn Levels.arc files were found.");
        var questArchives = new[] { "resources", "gdx1/resources", "gdx2/resources", "gdx3/resources" }
            .Select(relative => Path.Combine(game.RootDirectory, relative.Replace('/', Path.DirectorySeparatorChar), "Quests.arc"))
            .Where(File.Exists)
            .ToArray();
        var questRecords = await Task.Run(() => ReadQuestRecordAssociations(game, questArchives, databaseQuestRecords), cancellationToken);
        var scriptArchives = new[] { "resources", "gdx1/resources", "gdx2/resources", "gdx3/resources" }
            .Select(relative => Path.Combine(game.RootDirectory, relative.Replace('/', Path.DirectorySeparatorChar), "Scripts.arc"))
            .Where(File.Exists).ToArray();
        Dictionary<string, QuestNavigationIndex.Target[]>? targets = null;
        if (navigationRecords is not null)
        {
            targets = await Task.Run(() => QuestNavigationIndex.Resolve(navigationRecords,
                scriptArchives.SelectMany(path => ArcReader.ReadTextEntries(path, name => name.EndsWith(".lua", StringComparison.OrdinalIgnoreCase)).Values)), cancellationToken);
            // A whole-quest binary string reference is not proof of a current
            // objective. Use only task-qualified database associations here.
            questRecords = targets.ToDictionary(pair => pair.Key,
                pair => pair.Value.SelectMany(target => target.Bindings.Select(binding => binding.QuestPath)).Distinct().ToArray(),
                StringComparer.OrdinalIgnoreCase);
        }
        // This fingerprint also guards saved bookmarks. Preserve its existing
        // installed-map identity; enriching navigation metadata must not make
        // previously saved positions appear incompatible with unchanged maps.
        var hashes = await Task.Run(() => archivePaths.Concat(questArchives).Select(path =>
            $"{Path.GetRelativePath(game.RootDirectory, path).Replace('\\', '/')}:{Hashing.Sha256File(path)}").ToArray(), cancellationToken);
        var fingerprint = Hashing.CombineFingerprint(hashes);
        var allMarkers = new Dictionary<string, WorldMarkerRecord>(StringComparer.OrdinalIgnoreCase);
        foreach (var archivePath in archivePaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var temporaryPath = Path.Combine(Path.GetTempPath(), $"gdc-world-{Guid.NewGuid():N}.map");
            try
            {
                await Task.Run(() =>
                {
                    using var temporary = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.ReadWrite,
                        FileShare.Read, 1024 * 1024, FileOptions.SequentialScan);
                    ArcReader.CopyFirstEntryToStream(archivePath,
                        name => name.EndsWith("world001.map", StringComparison.OrdinalIgnoreCase), temporary);
                    temporary.Position = 0;
                    foreach (var marker in ParsePrimaryPlacements(temporary, cancellationToken, questRecords)) allMarkers[marker.Id] = marker;
                }, cancellationToken);
            }
            finally { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); }
        }
        var markers = (targets is null ? allMarkers.Values : ExpandTargets(allMarkers.Values, targets))
            .OrderBy(marker => marker.Id, StringComparer.Ordinal).ToList();
        return new WorldMarkerCatalog
        {
            SourceFingerprint = fingerprint,
            GeneratedAt = DateTimeOffset.UtcNow,
            Markers = markers
        };
    }

    /// <summary>
    /// Writes every placement of monsters (records/creatures/enemies) and spawn groups (records/proxies) of the installed maps to a gzip-compressed TSV:
    /// map level, kind, record path, world X, Y, Z. Used once to see which bosses and heroes have fixed positions; changes nothing.
    /// </summary>
    public static async Task<int> DumpCreaturePlacementsAsync(GameInstallation game, string outputPath, Action<string>? log = null, CancellationToken cancellationToken = default)
    {
        var archives = new[] { "resources", "gdx1/resources", "gdx2/resources", "gdx3/resources" }
            .Select(relative => Path.Combine(game.RootDirectory, relative.Replace('/', Path.DirectorySeparatorChar), "Levels.arc")).Where(File.Exists).ToArray();
        if (archives.Length == 0) throw new FileNotFoundException("No installed Grim Dawn Levels.arc files were found.");
        ClassifyOverride.Value = path =>
        {
            var record = path.ToLowerInvariant();
            if (record.StartsWith("records/creatures/enemies/", StringComparison.Ordinal)) return "Monster";
            if (record.StartsWith("records/proxies/", StringComparison.Ordinal)) return "SpawnGroup";
            return null;
        };
        var count = 0;
        try
        {
            await using var file = File.Create(outputPath);
            await using var gzip = new System.IO.Compression.GZipStream(file, System.IO.Compression.CompressionLevel.Optimal);
            await using var writer = new StreamWriter(gzip, new UTF8Encoding(false));
            await writer.WriteLineAsync("archive\tlevel\tkind\trecord\tx\ty\tz");
            foreach (var archive in archives)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var label = Path.GetRelativePath(game.RootDirectory, archive).Replace('\\', '/');
                log?.Invoke($"reading {label} ...");
                var temporaryPath = Path.Combine(Path.GetTempPath(), $"gdc-dump-{Guid.NewGuid():N}.map");
                try
                {
                    List<WorldMarkerRecord> markers;
                    await using (var temporary = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read, 1024 * 1024, FileOptions.SequentialScan))
                    {
                        ArcReader.CopyFirstEntryToStream(archive, name => name.EndsWith("world001.map", StringComparison.OrdinalIgnoreCase), temporary);
                        temporary.Position = 0;
                        markers = ParsePrimaryPlacements(temporary, cancellationToken, null);
                    }
                    foreach (var m in markers)
                    {
                        await writer.WriteLineAsync(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{label}\t{m.LevelPath}\t{m.Category}\t{m.RecordPath}\t{m.WorldX:0.##}\t{m.WorldY:0.##}\t{m.WorldZ:0.##}"));
                        count++;
                    }
                    log?.Invoke($"  {markers.Count:N0} placements");
                }
                finally { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); }
            }
        }
        finally { ClassifyOverride.Value = null; }
        return count;
    }

    private static IEnumerable<WorldMarkerRecord> ExpandTargets(IEnumerable<WorldMarkerRecord> placements,
        IReadOnlyDictionary<string, QuestNavigationIndex.Target[]> targets)
    {
        foreach (var placement in placements)
        {
            if (placement.Category != "Quest Objective") yield return placement;
            if (!targets.TryGetValue(placement.RecordPath, out var resolved)) continue;
            for (var i = 0; i < resolved.Length; i++)
            {
                var target = resolved[i];
                yield return placement with
                {
                    Id = placement.Id + "|objective|" + i,
                    Category = "Quest Objective",
                    RecordPath = target.RecordPath,
                    DisplayName = target.Name ?? DisplayName(target.RecordPath, "Quest Objective"),
                    QuestPaths = target.Bindings.Select(binding => binding.QuestPath).Distinct().ToArray(),
                    QuestTargets = target.Bindings,
                    RequiredTokens = target.RequiredTokens,
                    ExcludedTokens = target.ExcludedTokens,
                    IsSpawnArea = placement.RecordPath.Contains("/proxies/", StringComparison.OrdinalIgnoreCase)
                };
            }
        }
    }

    /// <summary>Writes where the objects of the given records are placed in the game's world maps (archive, level, category, record, x, y, z), for the entrances on the outline map.</summary>
    public static async Task<int> DumpEntrancePlacementsAsync(GameInstallation game, string outputPath, IReadOnlySet<string> records, Action<string>? log = null)
    {
        var archives = new[] { "resources", "gdx1/resources", "gdx2/resources", "gdx3/resources" }
            .Select(relative => Path.Combine(game.RootDirectory, relative.Replace('/', Path.DirectorySeparatorChar), "Levels.arc")).Where(File.Exists).ToArray();
        if (archives.Length == 0) throw new FileNotFoundException("No installed Grim Dawn Levels.arc files were found.");
        ClassifyOverride.Value = path => records.Contains(path.Replace('\\', '/').ToLowerInvariant()) ? "Dungeon Entrance" : null;
        var count = 0;
        try
        {
            await using var file = File.Create(outputPath);
            await using var writer = new StreamWriter(file, new UTF8Encoding(false));
            await writer.WriteLineAsync("archive\tlevel\tcategory\trecord\tx\ty\tz");
            foreach (var archive in archives)
            {
                var label = Path.GetRelativePath(game.RootDirectory, archive).Replace('\\', '/');
                log?.Invoke($"reading {label} ...");
                var temporaryPath = Path.Combine(Path.GetTempPath(), $"gdc-ent-{Guid.NewGuid():N}.map");
                try
                {
                    List<WorldMarkerRecord> markers;
                    await using (var temporary = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read, 1024 * 1024, FileOptions.SequentialScan))
                    {
                        ArcReader.CopyFirstEntryToStream(archive, name => name.EndsWith("world001.map", StringComparison.OrdinalIgnoreCase), temporary);
                        temporary.Position = 0;
                        markers = ParsePrimaryPlacements(temporary, default, null);
                    }
                    foreach (var m in markers.Where(m => m.Category == "Dungeon Entrance"))
                    {
                        await writer.WriteLineAsync(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{label}\t{m.LevelPath}\t{m.Category}\t{m.RecordPath}\t{m.WorldX:0.##}\t{m.WorldY:0.##}\t{m.WorldZ:0.##}"));
                        count++;
                    }
                    log?.Invoke($"  {count:N0} so far");
                }
                finally { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); }
            }
        }
        finally { ClassifyOverride.Value = null; }
        return count;
    }

    /// <summary>Writes the placements of devotion shrines, one-shot chests and lore notes with their entity id (when the level file has one) and the level id. For the checklist (goal 1.20).</summary>
    public static async Task<int> DumpCollectiblesAsync(GameInstallation game, string outputPath, Action<string>? log = null)
    {
        var archives = new[] { "resources", "gdx1/resources", "gdx2/resources", "gdx3/resources" }
            .Select(relative => Path.Combine(game.RootDirectory, relative.Replace('/', Path.DirectorySeparatorChar), "Levels.arc")).Where(File.Exists).ToArray();
        if (archives.Length == 0) throw new FileNotFoundException("No installed Grim Dawn Levels.arc files were found.");   // (a header-only cache file would have been kept for good)
        var count = 0;
        await using var file = File.Create(outputPath);
        await using var writer = new StreamWriter(file, new UTF8Encoding(false));
        await writer.WriteLineAsync("archive\tlevel\tcategory\trecord\tentity_id\tx\ty\tz");
        foreach (var archive in archives)
        {
            var label = Path.GetRelativePath(game.RootDirectory, archive).Replace('\\', '/');
            log?.Invoke($"reading {label} ...");
            var temporaryPath = Path.Combine(Path.GetTempPath(), $"gdc-coll-{Guid.NewGuid():N}.map");
            try
            {
                List<WorldMarkerRecord> markers;
                await using (var temporary = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read, 1024 * 1024, FileOptions.SequentialScan))
                {
                    ArcReader.CopyFirstEntryToStream(archive, name => name.EndsWith("world001.map", StringComparison.OrdinalIgnoreCase), temporary);
                    temporary.Position = 0;
                    markers = ParsePrimaryPlacements(temporary, default, null);
                }
                foreach (var m in markers.Where(m => m.Category is "Devotion Shrine" or "One-Shot Chest" or "Lore Note"))
                {
                    await writer.WriteLineAsync(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{label}\t{m.LevelPath}\t{m.Category}\t{m.RecordPath}\t{m.EntityId}\t{m.WorldX:0.##}\t{m.WorldY:0.##}\t{m.WorldZ:0.##}"));
                    count++;
                }
                log?.Invoke($"  {count:N0} so far");
            }
            finally { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); }
        }
        return count;
    }

    /// <summary>Searches the compiled world maps for 16-byte ids (hex) and writes where they occur (level, offset, bytes around). To find out how the ids of a save file are formed (goal 1.20). The maps of the expansions are larger than 2 GB, so they are read in blocks.</summary>
    public static async Task<int> FindIdsAsync(GameInstallation game, IReadOnlyList<string> hexIds, string outputPath, Action<string>? log = null)
    {
        var patterns = new List<(string Label, byte[] Bytes)>();
        foreach (var hex in hexIds)
        {
            var bytes = Convert.FromHexString(hex);
            if (bytes.Length != 16) throw new ArgumentException("An id must be 16 bytes (32 hex digits): " + hex);
            patterns.Add((hex + " as is", bytes));
            var swapped = (byte[])bytes.Clone();
            for (var g = 0; g < 16; g += 4) Array.Reverse(swapped, g, 4);
            patterns.Add((hex + " per 4 bytes reversed", swapped));
            var reversed = (byte[])bytes.Clone(); Array.Reverse(reversed);
            patterns.Add((hex + " fully reversed", reversed));
        }
        var archives = new[] { "resources", "gdx1/resources", "gdx2/resources", "gdx3/resources" }
            .Select(relative => Path.Combine(game.RootDirectory, relative.Replace('/', Path.DirectorySeparatorChar), "Levels.arc")).Where(File.Exists).ToArray();
        var hits = 0;
        await using var output = File.Create(outputPath);
        await using var writer = new StreamWriter(output, new UTF8Encoding(false));
        foreach (var archive in archives)
        {
            var label = Path.GetRelativePath(game.RootDirectory, archive).Replace('\\', '/');
            log?.Invoke($"searching {label} ...");
            var temporaryPath = Path.Combine(Path.GetTempPath(), $"gdc-find-{Guid.NewGuid():N}.map");
            try
            {
                await using (var temporary = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read, 1024 * 1024, FileOptions.SequentialScan))
                    ArcReader.CopyFirstEntryToStream(archive, name => name.EndsWith("world001.map", StringComparison.OrdinalIgnoreCase), temporary);
                await using var map = new FileStream(temporaryPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan);
                var levels = ReadLevelTable(map);
                const int Block = 8 << 20;
                var buffer = new byte[Block + 15];
                long baseOffset = 0; var carry = 0;
                map.Position = 0;
                while (true)
                {
                    var read = await map.ReadAsync(buffer.AsMemory(carry, Block));
                    if (read == 0) break;
                    var total = carry + read;
                    foreach (var line in SearchBlock(buffer, total, carry, baseOffset, patterns, levels, label)) { await writer.WriteLineAsync(line); hits++; }
                    var keep = Math.Min(15, total);
                    Buffer.BlockCopy(buffer, total - keep, buffer, 0, keep);
                    baseOffset += total - keep; carry = keep;
                }
                log?.Invoke($"  hits so far: {hits}");
            }
            finally { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); }
        }
        await writer.WriteLineAsync($"# {hits} hits");
        return hits;
    }

    /// <summary>Stops a copy after the index part of a compiled world map has arrived (the rest of the map, up to several GB, is not needed for the tables).</summary>
    private sealed class IndexSink : Stream
    {
        private readonly MemoryStream _data = new();
        private int _needed = -1;
        public sealed class Enough : Exception { }
        public byte[] Index => _data.ToArray();
        public override void Write(byte[] buffer, int offset, int count)
        {
            _data.Write(buffer, offset, count);
            if (_needed < 0 && _data.Length >= 8)
            {
                var head = _data.GetBuffer();
                if (head[0] != (byte)'M' || head[1] != (byte)'A' || head[2] != (byte)'P') throw new InvalidDataException("Unsupported compiled world map header.");
                _needed = checked(8 + (int)BitConverter.ToUInt32(head, 4));
            }
            if (_needed >= 0 && _data.Length >= _needed) throw new Enough();
        }
        public override void Write(ReadOnlySpan<byte> buffer) => Write(buffer.ToArray(), 0, buffer.Length);
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => _data.Length;
        public override long Position { get => _data.Length; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public int Needed => _needed;
    }

    /// <summary>Reads the devotion shrines of the game from the index of the compiled world maps (Levels.arc of the base game and the expansions). Every archive repeats the shrines of the ones before it; the result is merged by entity id.</summary>
    public static IReadOnlyList<MapObject> ReadDevotionShrines(string gameRoot) => ReadMapObjects(gameRoot, "Devotion Shrines");

    /// <summary>The rift gates of the game (group "Riftgates" of the same table).</summary>
    public static IReadOnlyList<MapObject> ReadRiftGates(string gameRoot) => ReadMapObjects(gameRoot, "Riftgates");

    private static IReadOnlyList<MapObject> ReadMapObjects(string gameRoot, string groupName)
    {
        var merged = new Dictionary<string, MapObject>();
        foreach (var relative in new[] { "resources", "gdx1/resources", "gdx2/resources", "gdx3/resources" })
        {
            var archive = Path.Combine(gameRoot, relative.Replace('/', Path.DirectorySeparatorChar), "Levels.arc");
            if (!File.Exists(archive)) continue;
            var sink = new IndexSink();
            try { ArcReader.CopyFirstEntryToStream(archive, name => name.EndsWith("world001.map", StringComparison.OrdinalIgnoreCase), sink); }
            catch (IndexSink.Enough) { }
            var index = sink.Index;
            if (sink.Needed < 0 || index.Length < sink.Needed) continue;
            var source = relative == "resources" ? "Base Game" : relative.Split('/')[0];
            foreach (var shrine in ParseObjectGroup(index.AsSpan(0, sink.Needed).ToArray(), source, groupName)) merged[shrine.IdHex] = shrine;
        }
        return merged.Values.OrderBy(s => s.LevelName, StringComparer.Ordinal).ThenBy(s => s.RecordPath, StringComparer.Ordinal).ToList();
    }

    internal static List<MapObject> ParseObjectGroup(byte[] index, string source, string groupName)
    {
        var result = new List<MapObject>();
        var levelEntries = FindLevels(index).Where(l => l.LevelId.Length == 32).GroupBy(l => l.LevelId).ToDictionary(g => g.Key, g => g.First());
        var levels = levelEntries.ToDictionary(p => p.Key, p => p.Value.Name);
        // chunk 17 holds the tables of map objects; the group "Devotion Shrines": u32 16, the name, u32 count, then per shrine: 16-byte id, record path, 16-byte level id, three floats
        var cursor = 8;
        while (cursor <= index.Length - 8)
        {
            var type = ReadU32(index, cursor); var size = (int)ReadU32(index, cursor + 4);
            var start = cursor + 8;
            if (size < 0 || start + size > index.Length) break;
            if (type == 17)
            {
                var data = new ReadOnlySpan<byte>(index, start, size);
                var needle = Encoding.UTF8.GetBytes(groupName);
                var from = 0;
                while (from < data.Length - 40)
                {
                    var at = data[from..].IndexOf(needle);
                    if (at < 0) break;
                    var p = from + at;
                    from = p + 1;
                    if (p < 4 || ReadU32(data, p - 4) != (uint)needle.Length) continue;
                    var o = p + needle.Length;
                    var count = ReadU32(data, o); o += 4;
                    if (count is 0 or > 2000) continue;
                    var group = new List<MapObject>();
                    var ok = true;
                    for (var i = 0; i < count && ok; i++)
                    {
                        if (o + 16 + 4 > data.Length) { ok = false; break; }
                        var id = Convert.ToHexString(data.Slice(o, 16)).ToLowerInvariant(); o += 16;
                        var length = ReadU32(data, o); o += 4;
                        if (length > 400 || o + length + 28 > data.Length) { ok = false; break; }
                        var record = Encoding.UTF8.GetString(data.Slice(o, (int)length)).Replace('\\', '/'); o += (int)length;
                        if (!record.StartsWith("records/", StringComparison.OrdinalIgnoreCase)) { ok = false; break; }
                        var levelId = Convert.ToHexString(data.Slice(o, 16)).ToLowerInvariant();
                        var x = ReadF32(data, o + 16); var y = ReadF32(data, o + 20); var z = ReadF32(data, o + 24); o += 28;
                        group.Add(new MapObject(id, record, levelId, levels.GetValueOrDefault(levelId, ""), x, y, z, source, levelEntries.TryGetValue(levelId, out var entry) ? entry.MapRecord : ""));
                    }
                    if (ok) result.AddRange(group);
                }
            }
            cursor = start + size;
        }
        return result;
    }

    /// <summary>Writes the raw index part of the compiled world map of every Levels.arc (index-resources.bin, index-gdx1.bin ...): the tables of shrines, chests and other map objects with their ids are in there. For the checklist (goal 1.20).</summary>
    public static async Task<int> DumpMapIndexAsync(GameInstallation game, string outputDirectory, Action<string>? log = null)
    {
        Directory.CreateDirectory(outputDirectory);
        var count = 0;
        foreach (var relative in new[] { "resources", "gdx1/resources", "gdx2/resources", "gdx3/resources" })
        {
            var archive = Path.Combine(game.RootDirectory, relative.Replace('/', Path.DirectorySeparatorChar), "Levels.arc");
            if (!File.Exists(archive)) continue;
            var name = relative == "resources" ? "resources" : relative.Split('/')[0];
            log?.Invoke($"reading {relative} ...");
            var temporaryPath = Path.Combine(Path.GetTempPath(), $"gdc-index-{Guid.NewGuid():N}.map");
            try
            {
                await using (var temporary = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read, 1024 * 1024, FileOptions.SequentialScan))
                    ArcReader.CopyFirstEntryToStream(archive, entry => entry.EndsWith("world001.map", StringComparison.OrdinalIgnoreCase), temporary);
                await using var map = new FileStream(temporaryPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan);
                var head = new byte[8];
                if (map.Read(head, 0, 8) != 8 || head[0] != (byte)'M') { log?.Invoke("  not a compiled world map, skipped"); continue; }
                var indexEnd = checked(8 + (int)ReadU32(head, 4));
                var index = new byte[indexEnd];
                map.Position = 0;
                map.ReadExactly(index, 0, indexEnd);
                var target = Path.Combine(outputDirectory, $"index-{name}.bin");
                await File.WriteAllBytesAsync(target, index);
                log?.Invoke($"  {indexEnd:N0} bytes -> {target}");
                count++;
            }
            finally { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); }
        }
        return count;
    }

    private static List<LevelEntry> ReadLevelTable(FileStream map)
    {
        var head = new byte[8];
        map.Position = 0;
        if (map.Read(head, 0, 8) != 8 || head[0] != (byte)'M' || head[1] != (byte)'A' || head[2] != (byte)'P' || head[3] != (byte)'\t') return new List<LevelEntry>();
        var indexEnd = checked(8 + (int)ReadU32(head, 4));
        var index = new byte[indexEnd];
        map.Position = 0;
        map.ReadExactly(index, 0, indexEnd);
        return FindLevels(index);
    }

    private static List<string> SearchBlock(byte[] buffer, int total, int carry, long baseOffset, List<(string Label, byte[] Bytes)> patterns, List<LevelEntry> levels, string label)
    {
        var lines = new List<string>();
        var span = buffer.AsSpan(0, total);
        foreach (var (name, bytes) in patterns)
        {
            var from = 0;
            while (from <= total - 16)
            {
                var at = span[from..].IndexOf(bytes);
                if (at < 0) break;
                var index = from + at;
                if (index + 16 > carry)   // a hit completely inside the carried-over bytes was reported by the previous block
                {
                    var position = baseOffset + index;
                    var level = levels.FirstOrDefault(l => position >= l.DataOffset && position < l.DataOffset + l.DataLength);
                    var start = Math.Max(0, index - 24); var length = Math.Min(total - start, 64);
                    lines.Add($"{label}\t{name}\t{(level is null ? "(not inside a level: index or other)" : level.Name + " +" + (position - level.DataOffset))}\tcontext {Convert.ToHexString(span.Slice(start, length)).ToLowerInvariant()} (id starts at byte {index - start})");
                }
                from = index + 1;
            }
        }
        return lines;
    }

    /// <summary>Writes the level table of every Levels.arc (level path, 16-byte level id, map location record, shrine map record, optional record): the save file refers to levels by this id. For the checklist (goal 1.20).</summary>
    public static async Task<int> DumpLevelIndexAsync(GameInstallation game, string outputPath, Action<string>? log = null)
    {
        var archives = new[] { "resources", "gdx1/resources", "gdx2/resources", "gdx3/resources" }
            .Select(relative => Path.Combine(game.RootDirectory, relative.Replace('/', Path.DirectorySeparatorChar), "Levels.arc")).Where(File.Exists).ToArray();
        var count = 0;
        await using var file = File.Create(outputPath);
        await using var writer = new StreamWriter(file, new UTF8Encoding(false));
        await writer.WriteLineAsync("archive\tlevel\tlevel_id\tmap_record\tshrine_record\toptional_record\tx\ty\tz");
        foreach (var archive in archives)
        {
            var label = Path.GetRelativePath(game.RootDirectory, archive).Replace('\\', '/');
            log?.Invoke($"reading {label} ...");
            var temporaryPath = Path.Combine(Path.GetTempPath(), $"gdc-levels-{Guid.NewGuid():N}.map");
            try
            {
                await using (var temporary = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read, 1024 * 1024, FileOptions.SequentialScan))
                    ArcReader.CopyFirstEntryToStream(archive, name => name.EndsWith("world001.map", StringComparison.OrdinalIgnoreCase), temporary);
                using var world = new FileStream(temporaryPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                var header = ReadBytes(world, 0, 8);
                if (!header.AsSpan(0, 4).SequenceEqual("MAP\t"u8)) { log?.Invoke("  not a compiled world map, skipped"); continue; }
                var indexEnd = checked(8 + (int)ReadU32(header, 4));
                var index = ReadBytes(world, 0, indexEnd);
                foreach (var level in FindLevels(index))
                {
                    await writer.WriteLineAsync(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{label}\t{level.Name}\t{level.LevelId}\t{level.MapRecord}\t{level.ShrineRecord}\t{level.OptionalRecord}\t{level.OriginX:0.#}\t{level.OriginY:0.#}\t{level.OriginZ:0.#}"));
                    count++;
                }
                log?.Invoke($"  levels so far: {count:N0}");
            }
            finally { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); }
        }
        return count;
    }

    internal static List<WorldMarkerRecord> ParsePrimaryPlacements(byte[] world, CancellationToken cancellationToken = default,
        IReadOnlyDictionary<string, string[]>? questRecords = null)
    {
        using var stream = new MemoryStream(world, writable: false);
        return ParsePrimaryPlacements(stream, cancellationToken, questRecords);
    }

    internal static List<WorldMarkerRecord> ParsePrimaryPlacements(Stream world, CancellationToken cancellationToken = default,
        IReadOnlyDictionary<string, string[]>? questRecords = null)
    {
        if (!world.CanSeek || world.Length < 8) throw new InvalidDataException("Compiled world map stream is invalid.");
        var header = ReadBytes(world, 0, 8);
        if (!header.AsSpan(0, 4).SequenceEqual("MAP\t"u8))
            throw new InvalidDataException("Unsupported compiled world map header.");
        // MAP stores the byte length of the index body, excluding this
        // eight-byte header. Treating it as an absolute end truncates the
        // final index chunk by eight bytes in every shipped archive.
        var indexEnd = checked(8 + (int)ReadU32(header, 4));
        if (indexEnd is < 8 || indexEnd > world.Length) throw new InvalidDataException("Compiled world map index is invalid.");
        var index = ReadBytes(world, 0, indexEnd);

        var levels = FindLevels(index);
        var markers = new List<WorldMarkerRecord>();
        foreach (var level in levels)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try { ParseLevel(world, level, markers, questRecords); }
            catch (Exception exception) when (exception is InvalidDataException or OverflowException or DecoderFallbackException)
            {
                // A malformed embedded level must not prevent the remaining
                // valid indexed levels from supplying their placements.
            }
        }
        markers.Sort((left, right) => string.Compare(left.Id, right.Id, StringComparison.Ordinal));
        return markers;
    }

    private static List<LevelEntry> FindLevels(ReadOnlySpan<byte> index)
    {
        var result = new List<LevelEntry>();
        var seenOffsets = new HashSet<long>();
        var chunkCursor = 8;
        while (chunkCursor <= index.Length - 8)
        {
            var chunkType = ReadU32(index, chunkCursor);
            var chunkSize = ReadU32(index, chunkCursor + 4);
            var dataStart = chunkCursor + 8;
            if (chunkSize > index.Length - dataStart)
                throw new InvalidDataException("Compiled world map index chunk is truncated.");
            var data = index.Slice(dataStart, (int)chunkSize);
            if (chunkType == 1)
            {
                var count = ReadU32(data, 0);
                // Six bounds, origin, entity ID, four string lengths, offset,
                // and size require at least 76 bytes per level entry.
                if (count > (data.Length - 4) / 76)
                    throw new InvalidDataException("Compiled world map level count is invalid.");
                var cursor = 4;
                for (var entry = 0; entry < count; entry++)
                {
                    if (cursor > data.Length - 52)
                        throw new InvalidDataException("Compiled world map level metadata is truncated.");
                    // The origin belongs to the metadata BEFORE this level's
                    // four strings. Only offset and size follow the .lvl path;
                    // the next bytes describe the NEXT level. Reading an
                    // origin after the path shifts every catalog marker into
                    // its neighboring level when the live marker unloads.
                    var originX = unchecked((int)ReadU32(data, cursor + 24));
                    var originY = unchecked((int)ReadU32(data, cursor + 28));
                    var originZ = unchecked((int)ReadU32(data, cursor + 32));
                    var levelId = Convert.ToHexString(data.Slice(cursor + 36, 16)).ToLowerInvariant();   // the 16-byte level ID, the last 16 bytes of the 52-byte block
                    cursor += 52; // bounds, origin, 16-byte level ID
                    var mapRecord = ReadIndexString(data, ref cursor); // map location record
                    var shrineRecord = ReadIndexString(data, ref cursor); // shrine map record
                    var optionalRecord = ReadIndexString(data, ref cursor); // optional record
                    var name = ReadIndexString(data, ref cursor).Replace('\\', '/');
                    var dataOffset = (long)ReadU32(data, cursor);
                    var dataLength = (long)ReadU32(data, cursor + 4);
                    cursor += 8;
                    if (!name.EndsWith(".lvl", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Compiled world map level path is invalid.");
                    if (seenOffsets.Add(dataOffset))
                        result.Add(new LevelEntry(name, dataOffset, dataLength, originX, originY, originZ, levelId, mapRecord, shrineRecord, optionalRecord));
                }
                if (cursor != data.Length)
                    throw new InvalidDataException("Compiled world map level table has unexpected trailing data.");
            }
            chunkCursor = dataStart + (int)chunkSize;
        }
        if (chunkCursor != index.Length)
            throw new InvalidDataException("Compiled world map index is truncated.");
        return result;
    }

    private static string ReadIndexString(ReadOnlySpan<byte> data, ref int cursor)
    {
        var length = ReadU32(data, cursor);
        cursor += 4;
        if (length > data.Length - cursor)
            throw new InvalidDataException("Compiled world map index string is truncated.");
        var value = Encoding.UTF8.GetString(data.Slice(cursor, (int)length));
        cursor += (int)length;
        return value;
    }

    private static void ParseLevel(Stream world, LevelEntry level, List<WorldMarkerRecord> output,
        IReadOnlyDictionary<string, string[]>? questRecords)
    {
        var offset = level.DataOffset;
        // The index scan may encounter incidental `.lvl` bytes. Reject those
        // with subtraction-based bounds checks so a hostile or corrupt offset
        // cannot overflow before validation.
        if (offset < 0 || level.DataLength < 28 || offset > world.Length - level.DataLength) return;
        var levelHeader = ReadBytes(world, offset, 28);
        if (!levelHeader.AsSpan(0, 3).SequenceEqual("LVL"u8) || levelHeader[3] != 15) return;
        var levelEnd = offset + level.DataLength;
        var chunkCursor = offset + 28;
        while (chunkCursor <= levelEnd - 8)
        {
            var chunkHeader = ReadBytes(world, chunkCursor, 8);
            var chunkType = ReadU32(chunkHeader, 0);
            var chunkSize = ReadU32(chunkHeader, 4);
            var dataStart = chunkCursor + 8;
            if (chunkSize > int.MaxValue || dataStart > levelEnd - chunkSize) return;
            if (chunkType == 5)
                ParsePlacementChunk(world, dataStart, (int)chunkSize, level, output, questRecords);
            chunkCursor = dataStart + chunkSize;
        }
    }

    private static void ParsePlacementChunk(Stream world, long dataStart, int dataLength, LevelEntry level,
        List<WorldMarkerRecord> output, IReadOnlyDictionary<string, string[]>? questRecords)
    {
        var dataEnd = dataStart + dataLength;
        var stringCountRaw = ReadU32(ReadBytes(world, dataStart, 4), 0);
        if (stringCountRaw > 100_000) return;
        var stringCount = (int)stringCountRaw;
        long cursor = dataStart + 4;
        var strings = new string[stringCount];
        for (var index = 0; index < stringCount; index++)
        {
            var lengthRaw = ReadU32(ReadBytes(world, cursor, 4), 0);
            cursor += 4;
            if (lengthRaw > int.MaxValue) return;
            var length = (int)lengthRaw;
            if (length > dataEnd - cursor) return;   // a damaged length must not allocate gigabytes
            strings[index] = Encoding.UTF8.GetString(ReadBytes(world, cursor, length));
            cursor += length;
        }

        var placementCountRaw = ReadU32(ReadBytes(world, cursor, 4), 0);
        cursor += 4;
        if (placementCountRaw > 1_000_000 || cursor > dataEnd - (long)placementCountRaw * 56) return;
        var placementCount = (int)placementCountRaw;
        for (var index = 0; index < placementCount; index++)
        {
            // Instance-group members carry their 16-byte entity ID directly
            // before the ordinary placement record. The first four ID bytes
            // cannot be a record-table index; consume the prefix so later
            // placements stay aligned. Quest NPCs such as Barnabas and
            // Kasparov use this compiled-level layout.
            var candidate = ReadU32(ReadBytes(world, cursor, 4), 0);
            string? entityId = null;
            if (candidate >= (uint)strings.Length)
            {
                if (cursor > dataEnd - 72) return;
                entityId = Convert.ToHexString(ReadBytes(world, cursor, 16)).ToLowerInvariant();
                cursor += 16;
            }
            else if (cursor > dataEnd - 56) return;

            var placement = ReadBytes(world, cursor, 56);
            var recordIndexRaw = ReadU32(placement, 0);
            AddPlacement(strings, recordIndexRaw, placement, 40, level, output, questRecords, entityId);
            cursor += 56;
        }
    }

    private static void AddPlacement(string[] strings, uint recordIndexRaw, ReadOnlySpan<byte> placement,
        int coordinateOffset, LevelEntry level, List<WorldMarkerRecord> output,
        IReadOnlyDictionary<string, string[]>? questRecords, string? entityId = null)
    {
        if (recordIndexRaw >= (uint)strings.Length) return;
        var recordPath = strings[(int)recordIndexRaw].Replace('\\', '/');
        var category = ClassifyOverride.Value?.Invoke(recordPath) ?? Classify(recordPath);
        string[]? questPaths = null;
        if (questRecords?.TryGetValue(recordPath, out questPaths) == true && category is null)
            category = "Quest Objective";
        if (category is null) return;
        var x = ReadF32(placement, coordinateOffset) + level.OriginX;
        var y = ReadF32(placement, coordinateOffset + 4) + level.OriginY;
        var z = ReadF32(placement, coordinateOffset + 8) + level.OriginZ;
        if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z)) return;
        var id = $"{level.Name}|{recordPath}|{BitConverter.SingleToUInt32Bits(x):x8}|{BitConverter.SingleToUInt32Bits(z):x8}";
        output.Add(new WorldMarkerRecord(id, category, recordPath, level.Name, x, y, z, questPaths,
            DisplayName(recordPath, category)) { EntityId = entityId });
    }

    private static Dictionary<string, string[]> ReadQuestRecordAssociations(GameInstallation game, IEnumerable<string> archives,
        IReadOnlyDictionary<string, string[]>? databaseQuestRecords)
    {
        var associations = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        if (databaseQuestRecords is not null)
        {
            foreach (var (record, questPaths) in databaseQuestRecords)
            {
                var normalizedRecord = record.Replace('\\', '/').TrimStart('/');
                if (!associations.TryGetValue(normalizedRecord, out var paths))
                    associations[normalizedRecord] = paths = new(StringComparer.OrdinalIgnoreCase);
                paths.UnionWith(questPaths.Select(path => path.Replace('\\', '/').TrimStart('/')));
            }
        }
        foreach (var archive in archives)
        {
            var relativeArchive = Path.GetRelativePath(game.RootDirectory, archive).Replace('\\', '/');
            var expansion = relativeArchive.Contains('/') ? relativeArchive[..relativeArchive.IndexOf('/')] : "";
            foreach (var (entryName, bytes) in ArcReader.ReadEntries(archive,
                         name => name.EndsWith(".qst", StringComparison.OrdinalIgnoreCase)))
            {
                var normalizedEntry = entryName.Replace('\\', '/').TrimStart('/');
                var questPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {
                    normalizedEntry,
                    "quests/" + normalizedEntry
                };
                if (expansion.Length > 0) questPaths.Add(expansion + "/quests/" + normalizedEntry);
                var binaryText = Encoding.Latin1.GetString(bytes);
                foreach (Match match in Regex.Matches(binaryText, @"[A-Za-z0-9_./\\-]*quests[/\\][A-Za-z0-9_./\\-]+\.qst",
                             RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                    questPaths.Add(match.Value.Replace('\\', '/').TrimStart('/'));

                foreach (Match match in Regex.Matches(binaryText, @"records[/\\][A-Za-z0-9_&@+./\\-]+\.dbr",
                             RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                {
                    var record = match.Value.Replace('\\', '/');
                    if (!associations.TryGetValue(record, out var paths)) associations[record] = paths = new(StringComparer.OrdinalIgnoreCase);
                    paths.UnionWith(questPaths);
                }
            }
        }
        return associations.ToDictionary(pair => pair.Key,
            pair => pair.Value.OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray(),
            StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Set only by the placement dump: lets creature placements through that the normal marker catalog ignores.</summary>
    // per async flow, not shared: the monster dump, the entrance dump and the navigation catalog run at the same time and each must only see its own classifier (a shared static field let one dump reset or replace another's)
    internal static readonly AsyncLocal<Func<string, string?>?> ClassifyOverride = new();

    private static string? Classify(string path)
    {
        var record = path.ToLowerInvariant();
        if (record.Contains("devotionshrine")) return "Devotion Shrine";
        if (record.StartsWith("records/interactive/") && record.Contains("riftgate")) return "Riftgate";
        if (record.StartsWith("records/items/lootchests/oneshotchests/")) return "One-Shot Chest";
        if (record.StartsWith("records/items/loreobjects/")) return "Lore Note";
        if (record.StartsWith("records/creatures/npcs/blacksmith")) return "Blacksmith";
        if (record.StartsWith("records/creatures/npcs/spiritguide")) return "Spirit Guide";
        if (record.StartsWith("records/creatures/npcs/merchants/")) return "Vendor";
        if ((record.Contains("/doorobjects/") || record.Contains("/interactive/")) &&
            (record.Contains("boat") || record.Contains("ferry"))) return "Travel Utility";
        if (record.StartsWith("records/interactive/") && record.Contains("ascension") && record.Contains("altar"))
            return "Ascension Altar";
        return null;
    }

    private static string? DisplayName(string recordPath, string category)
    {
        if (category == "Travel Utility" && recordPath.Contains("boat", StringComparison.OrdinalIgnoreCase))
            return "Row Boat";
        if (category != "Quest Objective") return null;
        var name = Path.GetFileNameWithoutExtension(recordPath);
        name = Regex.Replace(name, "^npc_", "", RegexOptions.IgnoreCase);
        name = Regex.Replace(name, "_[0-9]+$", "");
        name = name.Replace('_', ' ').Replace('-', ' ').Trim();
        return name.Length == 0 ? "Quest objective" :
            System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(name.ToLowerInvariant());
    }

    private static uint ReadU32(ReadOnlySpan<byte> data, int offset)
    {
        if (offset < 0 || offset + 4 > data.Length) throw new InvalidDataException("Compiled map data is truncated.");
        return BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4));
    }

    private static float ReadF32(ReadOnlySpan<byte> data, int offset) => BitConverter.UInt32BitsToSingle(ReadU32(data, offset));

    private static byte[] ReadBytes(Stream stream, long offset, int length)
    {
        if (offset < 0 || length < 0 || offset > stream.Length - length)
            throw new InvalidDataException("Compiled map data is truncated.");
        var result = new byte[length];
        stream.Position = offset;
        stream.ReadExactly(result);
        return result;
    }

    private sealed record LevelEntry(string Name, long DataOffset, long DataLength, float OriginX, float OriginY, float OriginZ, string LevelId = "", string MapRecord = "", string ShrineRecord = "", string OptionalRecord = "");
}
