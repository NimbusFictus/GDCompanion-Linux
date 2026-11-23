using System.Globalization;
using System.IO.Compression;

namespace GrimDawnCompanion.Core;

public sealed record Placement(string Level, string Kind, string Record, float X, float Y, float Z);

/// <summary>A place where a monster can stand: the map position, and whether the spot belongs to a group with so few possible monsters that the monster is really expected there.</summary>
public sealed record MonsterSpot(Placement Placement, int PossibleMonsters)
{
    public bool IsLikely => PossibleMonsters <= 3;
}

/// <summary>The placements of monsters and spawn groups read from the game maps (Levels.arc), cached next to the settings.</summary>
public static class MonsterPlacementStore
{
    public static string CachePath => Path.Combine(CompanionDataPaths.DirectoryPath, "monster-placements.tsv.gz");
    private static string StampPath => CachePath + ".stamp";

    /// <summary>Which game files the caches belong to (size and date of every Levels.arc): a game update changes it and the caches are read again.</summary>
    public static string Stamp(GameInstallation game) => string.Join(';', new[] { "resources", "gdx1/resources", "gdx2/resources", "gdx3/resources" }
        .Select(r => Path.Combine(game.RootDirectory, r.Replace('/', Path.DirectorySeparatorChar), "Levels.arc")).Where(File.Exists)
        .Select(f => $"{f}:{new FileInfo(f).Length}:{new FileInfo(f).LastWriteTimeUtc.Ticks}"));

    public static async Task<List<Placement>> LoadOrBuildAsync(GameInstallation game, Action<string>? log = null, CancellationToken cancellationToken = default)
    {
        var stamp = Stamp(game);
        if (!(File.Exists(CachePath) && File.Exists(StampPath) && File.ReadAllText(StampPath) == stamp))
        {
            log?.Invoke("Reading the game maps (once, about a minute)…");
            Directory.CreateDirectory(Path.GetDirectoryName(CachePath)!);
            await WorldMarkerCatalogService.DumpCreaturePlacementsAsync(game, CachePath, null, cancellationToken);
            File.WriteAllText(StampPath, stamp);
        }
        return await Task.Run(Read, cancellationToken);
    }

    private static List<Placement> Read()
    {
        var result = new List<Placement>();
        using var file = File.OpenRead(CachePath);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip);
        reader.ReadLine();   // header
        while (reader.ReadLine() is { } line)
        {
            var f = line.Split('\t');
            if (f.Length < 7) continue;
            if (!float.TryParse(f[4], NumberStyles.Float, CultureInfo.InvariantCulture, out var x) || !float.TryParse(f[5], NumberStyles.Float, CultureInfo.InvariantCulture, out var y) ||
                !float.TryParse(f[6], NumberStyles.Float, CultureInfo.InvariantCulture, out var z)) continue;
            result.Add(new Placement(f[1], f[2], f[3].ToLowerInvariant(), x, y, z));
        }
        return result;
    }
}

/// <summary>Finds where a monster record can be met: placed directly, or through the spawn groups and pools that name it.</summary>
public sealed class MonsterLocator
{
    private readonly Dictionary<string, List<Placement>> _byRecord = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> _parents = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> _children = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _possible = new(StringComparer.Ordinal);

    public MonsterLocator(IEnumerable<Placement> placements, IEnumerable<LootNode> proxyNodes)
    {
        foreach (var p in placements)
        {
            _all.Add(p);
            if (!_byRecord.TryGetValue(p.Record, out var list)) _byRecord[p.Record] = list = [];
            list.Add(p);
        }
        foreach (var node in proxyNodes)
        {
            _children[node.Path] = node.Children.ToList();
            foreach (var child in node.Children)
            {
                if (!_parents.TryGetValue(child, out var list)) _parents[child] = list = [];
                list.Add(node.Path);
            }
        }
    }

    public bool IsEmpty => _byRecord.Count == 0;
    private readonly List<Placement> _all = [];
    public IReadOnlyList<Placement> All => _all;

    /// <summary>How many different monster records a group can end up spawning (cached, capped).</summary>
    private int PossibleMonsters(string proxy)
    {
        if (_possible.TryGetValue(proxy, out var known)) return known;
        var monsters = new HashSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal) { proxy };
        var queue = new Queue<string>(); queue.Enqueue(proxy);
        while (queue.Count > 0 && monsters.Count <= 8 && seen.Count < 400)
        {
            var node = queue.Dequeue();
            if (!_children.TryGetValue(node, out var kids)) continue;
            foreach (var kid in kids)
            {
                if (kid.StartsWith("records/creatures/", StringComparison.Ordinal)) monsters.Add(kid);
                else if (seen.Add(kid)) queue.Enqueue(kid);
            }
        }
        return _possible[proxy] = monsters.Count;
    }

    /// <summary>The monster records a spawn group can end up spawning (breadth first through the group's children), at most <paramref name="max"/>; <paramref name="more"/> says that there are others.</summary>
    public List<string> GroupMonsters(string proxy, int max, out bool more)
    {
        var monsters = new List<string>(); more = false;
        var seen = new HashSet<string>(StringComparer.Ordinal) { proxy };
        var queue = new Queue<string>(); queue.Enqueue(proxy);
        while (queue.Count > 0 && seen.Count < 400)
        {
            if (!_children.TryGetValue(queue.Dequeue(), out var kids)) continue;
            foreach (var kid in kids)
            {
                if (kid.StartsWith("records/creatures/", StringComparison.Ordinal)) { if (monsters.Contains(kid)) continue; if (monsters.Count >= max) { more = true; return monsters; } monsters.Add(kid); }
                else if (seen.Add(kid)) queue.Enqueue(kid);
            }
        }
        return monsters;
    }

    public List<MonsterSpot> Find(string monsterRecord)
    {
        var result = new List<MonsterSpot>();
        if (_byRecord.TryGetValue(monsterRecord, out var direct)) result.AddRange(direct.Select(p => new MonsterSpot(p, 1)));
        var seen = new HashSet<string>(StringComparer.Ordinal) { monsterRecord };
        var queue = new Queue<string>(); queue.Enqueue(monsterRecord);
        while (queue.Count > 0 && seen.Count < 3000)
        {
            var node = queue.Dequeue();
            if (!_parents.TryGetValue(node, out var parents)) continue;
            foreach (var parent in parents)
            {
                if (!seen.Add(parent)) continue;
                queue.Enqueue(parent);
                if (_byRecord.TryGetValue(parent, out var placed)) { var n = PossibleMonsters(parent); result.AddRange(placed.Select(p => new MonsterSpot(p, n))); }
            }
        }
        return result;
    }
}
