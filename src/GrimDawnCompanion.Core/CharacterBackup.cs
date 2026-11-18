namespace GrimDawnCompanion.Core;

/// <summary>One saved copy of a character folder.</summary>
public sealed record CharacterBackupEntry(string Character, string Reason, DateTime CreatedUtc, string Path, long Bytes);

/// <summary>
/// Copies a character's save folder (save/main/_Name or save/user/_Name) into the companion's own data directory
/// before the app changes the character (respec, level-up, resource set), and puts a copy back on request.
/// Linux/Proton: the save root lives inside the Wine prefix, so it is derived from the prefix of the running game.
/// </summary>
public static class CharacterBackup
{
    public const int KeepPerCharacter = 20;
    public static string BackupRoot { get; } = Path.Combine(CompanionDataPaths.DirectoryPath, "character-backups");

    /// <summary>Save roots (…/Grim Dawn/save) that exist for the given Wine prefix.</summary>
    public static IEnumerable<string> SaveRoots(string? winePrefix)
    {
        if (string.IsNullOrWhiteSpace(winePrefix)) yield break;
        var users = Path.Combine(winePrefix, "drive_c", "users");
        if (!Directory.Exists(users)) yield break;
        foreach (var user in Directory.EnumerateDirectories(users))
        {
            var root = Path.Combine(user, "Documents", "My Games", "Grim Dawn", "save");
            if (Directory.Exists(root)) yield return root;
        }
    }

    /// <summary>Name of the character whose player.gdc was written last (= the one played most recently).</summary>
    public static string? NewestCharacter(string? winePrefix)
    {
        string? best = null; var bestTime = DateTime.MinValue;
        foreach (var root in SaveRoots(winePrefix))
            foreach (var mode in new[] { "main", "user" })
            {
                var modeDir = Path.Combine(root, mode);
                if (!Directory.Exists(modeDir)) continue;
                foreach (var dir in Directory.EnumerateDirectories(modeDir, "_*"))
                {
                    var file = Path.Combine(dir, "player.gdc");
                    if (!File.Exists(file)) continue;
                    var written = File.GetLastWriteTimeUtc(file);
                    if (written > bestTime) { best = Path.GetFileName(dir)[1..]; bestTime = written; }
                }
            }
        return best;
    }

    /// <summary>The character folder for a name, trying main and user (custom/mod) campaigns; newest player.gdc wins.</summary>
    public static string? FindCharacterFolder(string? winePrefix, string characterName)
    {
        if (string.IsNullOrWhiteSpace(characterName)) return null;
        var folderName = "_" + characterName.Trim();
        string? best = null; var bestTime = DateTime.MinValue;
        foreach (var root in SaveRoots(winePrefix))
            foreach (var mode in new[] { "main", "user" })
            {
                var dir = Path.Combine(root, mode, folderName);
                var file = Path.Combine(dir, "player.gdc");
                if (!File.Exists(file)) continue;
                var written = File.GetLastWriteTimeUtc(file);
                if (written >= bestTime) { best = dir; bestTime = written; }
            }
        return best;
    }

    /// <summary>Copies the folder; returns the backup path. Throws when the character folder cannot be found.</summary>
    public static CharacterBackupEntry Create(string? winePrefix, string characterName, string reason)
    {
        var source = FindCharacterFolder(winePrefix, characterName)
            ?? throw new DirectoryNotFoundException($"No save folder found for '{characterName}' in the game's Wine prefix.");
        var safeName = Sanitize(characterName);
        var stamp = DateTime.UtcNow;
        var target = Path.Combine(BackupRoot, safeName, $"{stamp:yyyyMMdd-HHmmss}-{Sanitize(reason)}");
        CopyDirectory(source, Path.Combine(target, "data"));
        File.WriteAllText(Path.Combine(target, "origin.txt"), source + "\n");
        Prune(safeName);
        return new CharacterBackupEntry(characterName, reason, stamp, target, DirectorySize(target));
    }

    public static IReadOnlyList<CharacterBackupEntry> List(string? characterName = null)
    {
        var result = new List<CharacterBackupEntry>();
        if (!Directory.Exists(BackupRoot)) return result;
        foreach (var characterDir in Directory.EnumerateDirectories(BackupRoot))
        {
            var name = Path.GetFileName(characterDir);
            if (characterName is not null && !string.Equals(name, Sanitize(characterName), StringComparison.Ordinal)) continue;
            foreach (var dir in Directory.EnumerateDirectories(characterDir))
            {
                var label = Path.GetFileName(dir);
                if (label.Length < 16 || !DateTime.TryParseExact(label[..15], "yyyyMMdd-HHmmss", null,
                        System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var created)) continue;
                result.Add(new CharacterBackupEntry(name, label.Length > 16 ? label[16..] : "", created, dir, DirectorySize(dir)));
            }
        }
        return result.OrderByDescending(x => x.CreatedUtc).ToList();
    }

    /// <summary>
    /// Puts a backup back. The current folder is first moved aside next to the save (name + ".before-restore-yyyyMMdd-HHmmss"),
    /// never deleted. The game must not have the character loaded: it would overwrite the restored files when it saves.
    /// </summary>
    public static string Restore(CharacterBackupEntry entry)
    {
        var origin = File.ReadAllText(Path.Combine(entry.Path, "origin.txt")).Trim();
        var data = Path.Combine(entry.Path, "data");
        if (!Directory.Exists(data)) throw new DirectoryNotFoundException("The backup has no data folder: " + entry.Path);
        string? moved = null;
        if (Directory.Exists(origin))
        {
            moved = origin + ".before-restore-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");
            Directory.Move(origin, moved);
        }
        CopyDirectory(data, origin);
        return moved ?? "(there was no current folder)";
    }

    private static void Prune(string safeName)
    {
        foreach (var old in List(safeName).Skip(KeepPerCharacter))
            try { Directory.Delete(old.Path, true); } catch (IOException) { }
    }

    private static string Sanitize(string value)
    {
        var chars = value.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray();
        return chars.Length == 0 ? "x" : new string(chars);
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source)) File.Copy(file, Path.Combine(target, Path.GetFileName(file)), true);
        foreach (var dir in Directory.EnumerateDirectories(source)) CopyDirectory(dir, Path.Combine(target, Path.GetFileName(dir)));
    }

    private static long DirectorySize(string dir) => Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
}
