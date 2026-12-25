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

    /// <summary>
    /// Save roots (…/save) that exist: Steam Cloud's local copy (userdata/&lt;id&gt;/219990/remote/save, what Steam's Grim Dawn uses on Linux)
    /// and the Documents folder inside the Wine prefix.
    /// </summary>
    public static IEnumerable<string> SaveRoots(string? winePrefix, string? homeDirectory = null)
    {
        var home = homeDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var steamRoots = new List<string>
        {
            Path.Combine(home, ".local", "share", "Steam"), Path.Combine(home, ".steam", "steam"), Path.Combine(home, ".steam", "root"),
            Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", ".local", "share", "Steam"),
            Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", "data", "Steam"),
        };
        if (!string.IsNullOrWhiteSpace(winePrefix))
        {   // <library>/steamapps/compatdata/219990/pfx -> the Steam root is not necessarily the library, keep both
            var library = winePrefix;
            for (var i = 0; i < 4 && library is not null && !Path.GetFileName(library).Equals("steamapps", StringComparison.OrdinalIgnoreCase); i++) library = Path.GetDirectoryName(library);
            if (library is not null) steamRoots.Add(Path.GetDirectoryName(library)!);
        }
        var seen = new HashSet<string>();
        // ~/.steam/steam and ~/.steam/root are normally links to ~/.local/share/Steam: without resolving them every character was listed three times
        foreach (var steam in steamRoots.Select(ResolveLink).Distinct())
        {
            var userdata = Path.Combine(steam, "userdata");
            if (!Directory.Exists(userdata)) continue;
            foreach (var user in Directory.EnumerateDirectories(userdata))
            {
                var root = Path.Combine(user, "219990", "remote", "save");
                if (Directory.Exists(root) && seen.Add(Path.GetFullPath(root))) yield return root;
            }
        }
        if (string.IsNullOrWhiteSpace(winePrefix)) yield break;
        var users = Path.Combine(winePrefix, "drive_c", "users");
        if (!Directory.Exists(users)) yield break;
        foreach (var user in Directory.EnumerateDirectories(users))
            foreach (var docs in new[] { "Documents", "My Documents" })
            {
                var root = Path.Combine(user, docs, "My Games", "Grim Dawn", "save");
                if (Directory.Exists(root) && seen.Add(Path.GetFullPath(root))) yield return root;
            }
    }

    private static string ResolveLink(string directory)
    {
        try { return new DirectoryInfo(directory).ResolveLinkTarget(true)?.FullName ?? directory; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return directory; }
    }

    /// <summary>A backup without the character file is none: player.gdc can be a symbolic link, and links are not copied.</summary>
    private static void RequirePlayerFile(string data)
    {
        var player = new FileInfo(Path.Combine(data, "player.gdc"));
        if (!player.Exists || player.Length == 0)
            throw new IOException("The copy contains no player.gdc (is the character file a symbolic link?). Nothing was changed.");
    }

    /// <summary>All characters with a player.gdc, newest first: (name, folder).</summary>
    public static IReadOnlyList<(string Name, string Folder)> AllCharacters(string? winePrefix, string? homeDirectory = null)
    {
        var list = new List<(string Name, string Folder, DateTime Written)>();
        foreach (var root in SaveRoots(winePrefix, homeDirectory))
            foreach (var mode in new[] { "main", "user" })
            {
                var modeDir = Path.Combine(root, mode);
                if (!Directory.Exists(modeDir)) continue;
                foreach (var dir in Directory.EnumerateDirectories(modeDir, "_*"))
                {
                    var file = Path.Combine(dir, "player.gdc");
                    if (File.Exists(file)) list.Add((Path.GetFileName(dir)[1..], dir, File.GetLastWriteTimeUtc(file)));
                }
            }
        return list.OrderByDescending(x => x.Written).Select(x => (x.Name, x.Folder)).ToList();
    }

    /// <summary>Name of the character whose player.gdc was written last (= the one played most recently).</summary>
    public static string? NewestCharacter(string? winePrefix, string? homeDirectory = null)
    {
        string? best = null; var bestTime = DateTime.MinValue;
        foreach (var root in SaveRoots(winePrefix, homeDirectory))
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
    public static string? FindCharacterFolder(string? winePrefix, string characterName, string? homeDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(characterName)) return null;
        var folderName = "_" + characterName.Trim();
        string? best = null; var bestTime = DateTime.MinValue;
        foreach (var root in SaveRoots(winePrefix, homeDirectory))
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

    /// <summary>
    /// Copies the folder; returns the backup path. Throws when the character folder cannot be found.
    /// The copy is made into a staging folder, compared with the source (file names and sizes, source unchanged during the copy; one retry)
    /// and only then renamed to its final name, so a half-copied folder never counts as a backup and never pushes a good one out.
    /// </summary>
    public static CharacterBackupEntry Create(string? winePrefix, string characterName, string reason, string? homeDirectory = null)
    {
        var source = FindCharacterFolder(winePrefix, characterName, homeDirectory)
            ?? throw new DirectoryNotFoundException($"No save folder found for '{characterName}'. Looked in: {string.Join("; ", SaveRoots(winePrefix, homeDirectory).DefaultIfEmpty("(no save folder found at all)"))}");
        var safeName = Sanitize(characterName);
        var stamp = DateTime.UtcNow;
        var label = $"{stamp:yyyyMMdd-HHmmss}-{Sanitize(reason)}";
        var parent = Path.Combine(BackupRoot, safeName);
        Directory.CreateDirectory(parent);
        var target = Path.Combine(parent, label);
        for (var n = 2; Directory.Exists(target); n++) target = Path.Combine(parent, label + "-" + n);   // two backups in the same second stay apart
        var staging = Path.Combine(parent, ".staging-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            RequireFreeSpace(parent, DirectorySize(source));
            var ok = false;
            for (var attempt = 0; attempt < 2 && !ok; attempt++)
            {
                if (Directory.Exists(staging)) Directory.Delete(staging, true);
                var before = Snapshot(source, withTime: true);
                CopyDirectory(source, Path.Combine(staging, "data"));
                ok = before == Snapshot(source, withTime: true) && Snapshot(source) == Snapshot(Path.Combine(staging, "data"));   // the game may write while we copy: then try once more
                if (!ok) Thread.Sleep(1500);
            }
            if (!ok) throw new IOException("The save folder kept changing while it was copied (the game is saving). Try again in a moment.");
            RequirePlayerFile(Path.Combine(staging, "data"));
            File.WriteAllText(Path.Combine(staging, "origin.txt"), source + "\n");
            Directory.Move(staging, target);
        }
        finally { try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
        Prune(safeName, target);
        return new CharacterBackupEntry(characterName, reason, stamp, target, DirectorySize(target));
    }

    /// <summary>Sorted "relative path:size" list of all files below a folder; equal text = same content layout.</summary>
    private static string Snapshot(string dir, bool withTime = false) => string.Join("|", RealFiles(dir)
        .Select(f => Path.GetRelativePath(dir, f).Replace('\\', '/') + ":" + new FileInfo(f).Length + (withTime ? ":" + File.GetLastWriteTimeUtc(f).Ticks : "")).OrderBy(x => x, StringComparer.Ordinal));

    /// <summary>All regular files below a folder; symbolic links (files or folders) are skipped, as in CopyDirectory.</summary>
    private static IEnumerable<string> RealFiles(string dir)
    {
        foreach (var file in Directory.EnumerateFiles(dir)) if (new FileInfo(file).LinkTarget is null) yield return file;
        foreach (var sub in Directory.EnumerateDirectories(dir))
            if (new DirectoryInfo(sub).LinkTarget is null) foreach (var f in RealFiles(sub)) yield return f;
    }

    private static void RequireFreeSpace(string path, long needed)
    {
        try
        {
            // the volume that really holds the folder (longest mount point that is a prefix), not always "/"
            var full = Path.GetFullPath(path);
            var drive = DriveInfo.GetDrives().Where(d => full == d.Name.TrimEnd('/') || full.StartsWith(d.Name.EndsWith('/') ? d.Name : d.Name + "/", StringComparison.Ordinal))
                .OrderByDescending(d => d.Name.Length).FirstOrDefault();
            if (drive is null) return;
            var free = drive.AvailableFreeSpace;
            if (free < needed * 2 + 16 * 1024 * 1024) throw new IOException($"Not enough free disk space ({free / 1048576} MB free, about {needed * 2 / 1048576 + 16} MB needed).");
        }
        catch (ArgumentException) { /* drive not resolvable: skip the check */ }
    }

    public static IReadOnlyList<CharacterBackupEntry> List(string? characterName = null)
    {
        var result = new List<CharacterBackupEntry>();
        if (!Directory.Exists(BackupRoot)) return result;
        foreach (var characterDir in Directory.EnumerateDirectories(BackupRoot))
        {
            var name = Path.GetFileName(characterDir);
            if (characterName is not null && !FolderMatches(name, characterName)) continue;
            foreach (var dir in Directory.EnumerateDirectories(characterDir))
            {
                var label = Path.GetFileName(dir);
                if (label.Length < 16 || !DateTime.TryParseExact(label[..15], "yyyyMMdd-HHmmss", null,
                        System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var created)) continue;
                result.Add(new CharacterBackupEntry(name, label.Length > 16 ? label[16..] : "", created, dir, DirectorySize(dir)));
            }
        }
        return result.OrderByDescending(x => x.CreatedUtc).ThenByDescending(x => x.Path, StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// Puts a backup back. The backup is copied next to the save first (and checked); only then is the current folder moved aside
    /// (name + ".before-restore-yyyyMMdd-HHmmss", never deleted) and the copy renamed into place. If a step fails the previous state is put back.
    /// The game must not run: it would overwrite the restored files when it saves.
    /// </summary>
    public static string Restore(CharacterBackupEntry entry)
    {
        var origin = File.ReadAllText(Path.Combine(entry.Path, "origin.txt")).Trim();
        var data = Path.Combine(entry.Path, "data");
        if (!Directory.Exists(data)) throw new DirectoryNotFoundException("The backup has no data folder: " + entry.Path);
        // origin.txt is plain text: it must name a character folder of a Grim Dawn save (…/save/main|user/_Name) of this character, nothing else
        var parentName = Path.GetFileName(Path.GetDirectoryName(origin) ?? "");
        var grand = Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(origin) ?? "") ?? "");
        if (!Path.IsPathRooted(origin) || !Path.GetFileName(origin).StartsWith("_", StringComparison.Ordinal)
            || (parentName != "main" && parentName != "user") || !grand.Equals("save", StringComparison.OrdinalIgnoreCase)
            || !FolderMatches(Path.GetFileName(Path.GetDirectoryName(entry.Path) ?? ""), Path.GetFileName(origin)[1..]))
            throw new InvalidOperationException("The backup's origin.txt does not point to a character save folder of this character: " + origin);
        if (Directory.Exists(origin) && new DirectoryInfo(origin).LinkTarget is not null)
            throw new InvalidOperationException("The character folder is a symbolic link; restoring into it is refused: " + origin);
        RequirePlayerFile(data);
        RequireFreeSpace(Path.GetDirectoryName(origin)!, DirectorySize(data));
        var stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");
        var incoming = Path.Combine(Path.GetDirectoryName(origin)!, "." + Path.GetFileName(origin) + ".restoring-" + stamp + "-" + Guid.NewGuid().ToString("N")[..4]);   // starts with "." so the game does not list it as a character
        string? moved = null;
        try
        {
            CopyDirectory(data, incoming);
            if (Snapshot(incoming) != Snapshot(data)) throw new IOException("The copy of the backup does not match the backup (disk problem?). Nothing was changed.");
            File.SetLastWriteTimeUtc(Path.Combine(incoming, "player.gdc"), DateTime.UtcNow);   // the restored character is the current one: an old time would make the next automatic backup take another copy of it
            if (Directory.Exists(origin))
            {
                moved = Path.Combine(Path.GetDirectoryName(origin)!, "." + Path.GetFileName(origin) + ".before-restore-" + stamp + "-" + Guid.NewGuid().ToString("N")[..4]);   // starts with "." so the game and NewestCharacter never take it for a character
                Directory.Move(origin, moved);
            }
            try { Directory.Move(incoming, origin); }
            catch (Exception ex)
            {
                if (moved is not null && !Directory.Exists(origin))
                {
                    try { Directory.Move(moved, origin); }   // roll back
                    catch (Exception rollback)
                    {   // never let the second error hide the first, and say where the character is
                        throw new IOException($"Restoring failed ({ex.Message}) and the previous character could not be put back ({rollback.Message}). It is safe in this folder: {moved}", ex);
                    }
                }
                throw;
            }
        }
        finally { try { if (Directory.Exists(incoming)) Directory.Delete(incoming, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
        return moved ?? "(there was no current folder)";
    }

    /// <summary>
    /// Deletes one backup folder for good (the character's save is not touched). Only a folder that List() reports under the backup root is deleted:
    /// anything else (another path, the character folder itself, a symbolic link) is refused.
    /// </summary>
    public static void Delete(CharacterBackupEntry entry)
    {
        var full = Path.GetFullPath(entry.Path);
        var listed = List().FirstOrDefault(x => string.Equals(Path.GetFullPath(x.Path), full, StringComparison.Ordinal));
        if (listed is null) throw new InvalidOperationException("This is not a backup of the Companion; nothing was deleted: " + entry.Path);
        if (new DirectoryInfo(full).LinkTarget is not null || new DirectoryInfo(Path.GetDirectoryName(full)!).LinkTarget is not null)
            throw new InvalidOperationException("The backup folder is a symbolic link; deleting it is refused: " + full);
        Directory.Delete(full, true);   // a link inside the backup is removed as a link, its target is not followed
    }

    /// <summary>Removes the oldest automatic backups above the limit, never the one just made (a system clock that was set back sorts it behind the others).</summary>
    private static void Prune(string safeName, string justMade)
    {
        foreach (var old in List(safeName).Where(x => x.Character == safeName && !IsManual(x) && x.Path != justMade).Skip(KeepPerCharacter - (justMade.Length > 0 && !Path.GetFileName(justMade)[16..].StartsWith("manual", StringComparison.Ordinal) ? 1 : 0)))
            try { Directory.Delete(old.Path, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }   // the new backup is complete: an old one that cannot be removed is no failure
    }

    /// <summary>Backups the user made by hand are never removed automatically (the label gets "-2" for a second one in the same second).</summary>
    private static bool IsManual(CharacterBackupEntry entry) => entry.Reason == "manual" || entry.Reason.StartsWith("manual-", StringComparison.Ordinal);

    /// <summary>The folder name used before names with special characters got a hash: old backups stay found, listed and restorable.</summary>
    private static string LegacySanitize(string value)
    {
        var chars = value.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray();
        return chars.Length == 0 ? "x" : new string(chars);
    }

    private static bool FolderMatches(string folder, string characterName) =>
        string.Equals(folder, Sanitize(characterName), StringComparison.Ordinal) || string.Equals(folder, LegacySanitize(characterName), StringComparison.Ordinal);

    private static string Sanitize(string value)
    {
        var clean = LegacySanitize(value);
        // names that only differ in special characters must not share one folder (and one keep-limit)
        if (clean != value) clean += "-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value)))[..6].ToLowerInvariant();
        return clean;
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source))
            if (new FileInfo(file).LinkTarget is null) File.Copy(file, Path.Combine(target, Path.GetFileName(file)), true);   // symbolic links are not followed
        foreach (var dir in Directory.EnumerateDirectories(source))
            if (new DirectoryInfo(dir).LinkTarget is null) CopyDirectory(dir, Path.Combine(target, Path.GetFileName(dir)));
    }

    private static long DirectorySize(string dir) => RealFiles(dir).Sum(f => new FileInfo(f).Length);
}
