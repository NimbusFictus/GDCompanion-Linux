using GrimDawnCompanion.Core;

/// <summary>
/// CharacterBackup: backups made under the old folder name (special characters replaced by '_', no hash) are still listed and restorable,
/// and a symbolic link inside a save folder does not make Create fail. Uses a throw-away fake Wine prefix and home folder.
/// </summary>
internal static class BackupLegacyNameRegressionTests
{
    public static void Run(Action<bool, string> require)
    {
        var id = Guid.NewGuid().ToString("N")[..6];
        var name = "ZZ Legacy " + id;                  // space: the new name gets a hash, the old one did not
        var legacyFolder = "ZZ_Legacy_" + id;          // what the old LegacySanitize made of it (built by hand, the method is private)
        var work = Path.Combine(Path.GetTempPath(), "gdc-backup-legacy-" + id);
        var home = Path.Combine(work, "home");         // empty home: no real Steam folders are scanned
        var prefix = Path.Combine(work, "pfx");
        var saveRoot = Path.Combine(prefix, "drive_c", "users", "u", "Documents", "My Games", "Grim Dawn", "save", "main");
        var save = Path.Combine(saveRoot, "_" + name);
        Directory.CreateDirectory(home);
        Directory.CreateDirectory(save);
        File.WriteAllText(Path.Combine(save, "player.gdc"), "current");
        var legacyParent = Path.Combine(CharacterBackup.BackupRoot, legacyFolder);
        var linkName = "ZZLink" + id;
        try
        {
            var stamp = DateTime.UtcNow.AddMinutes(-5).ToString("yyyyMMdd-HHmmss");
            var legacyBackup = Path.Combine(legacyParent, stamp + "-t");
            Directory.CreateDirectory(Path.Combine(legacyBackup, "data"));
            File.WriteAllText(Path.Combine(legacyBackup, "data", "player.gdc"), "from-legacy-backup");
            File.WriteAllText(Path.Combine(legacyBackup, "origin.txt"), save + "\n");

            var found = CharacterBackup.List(name).Where(e => e.Path == legacyBackup).ToList();
            require(found.Count == 1 && found[0].Reason == "t", "backup: List finds a backup stored under the legacy folder name");
            if (found.Count == 1)
            {
                string? moved = null; Exception? error = null;
                try { moved = CharacterBackup.Restore(found[0]); } catch (Exception ex) { error = ex; }
                require(error is null && File.ReadAllText(Path.Combine(save, "player.gdc")) == "from-legacy-backup" &&
                        moved is not null && File.ReadAllText(Path.Combine(moved, "player.gdc")) == "current",
                    "backup: Restore accepts a legacy-name backup" + (error is null ? "" : " (" + error.GetType().Name + ": " + error.Message + ")"));
            }

            // symbolic links in the save folder: a file link, a folder link and a dangling link
            var linkSave = Path.Combine(saveRoot, "_" + linkName);
            var outside = Path.Combine(work, "outside");
            Directory.CreateDirectory(Path.Combine(outside, "dir"));
            File.WriteAllText(Path.Combine(outside, "secret.txt"), "outside");
            Directory.CreateDirectory(linkSave);
            File.WriteAllText(Path.Combine(linkSave, "player.gdc"), "linked-character");
            File.CreateSymbolicLink(Path.Combine(linkSave, "file-link.txt"), Path.Combine(outside, "secret.txt"));
            Directory.CreateSymbolicLink(Path.Combine(linkSave, "dir-link"), Path.Combine(outside, "dir"));
            File.CreateSymbolicLink(Path.Combine(linkSave, "dangling-link"), Path.Combine(outside, "missing"));
            CharacterBackupEntry? entry = null; Exception? createError = null;
            try { entry = CharacterBackup.Create(prefix, linkName, "t", home); } catch (Exception ex) { createError = ex; }
            require(createError is null && entry is not null && File.ReadAllText(Path.Combine(entry.Path, "data", "player.gdc")) == "linked-character",
                "backup: a symbolic link inside the save folder does not make Create fail" + (createError is null ? "" : " (" + createError.GetType().Name + ": " + createError.Message + ")"));
            if (entry is not null)
                require(!File.Exists(Path.Combine(entry.Path, "data", "file-link.txt")) && !Directory.Exists(Path.Combine(entry.Path, "data", "dir-link")) &&
                        !File.Exists(Path.Combine(entry.Path, "data", "dangling-link")),
                    "backup: symbolic links are not followed into the backup");
        }
        finally
        {
            try { Directory.Delete(work, true); } catch (IOException) { }
            try { Directory.Delete(legacyParent, true); } catch (IOException) { }
            foreach (var dir in Directory.Exists(CharacterBackup.BackupRoot) ? Directory.GetDirectories(CharacterBackup.BackupRoot, linkName + "*") : [])
                try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}
