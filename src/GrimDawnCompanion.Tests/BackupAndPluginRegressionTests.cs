using GrimDawnCompanion.Core;

/// <summary>Backup/restore safety and /proc/maps parsing (audit rounds 11 and 13). Runs on a throw-away fake Wine prefix; only backups of a unique test character are written and removed again.</summary>
internal static class BackupAndPluginRegressionTests
{
    public static void Run(Action<bool, string> require)
    {
        // --- /proc/pid/maps ---
        require(GameBridgeClient.MapsPath("7f00-7f10 r-xp 00000000 08:01 123 /home/u/Steam/Grim Dawn/x64/uniquetab.asi") == "/home/u/Steam/Grim Dawn/x64/uniquetab.asi", "maps: path with spaces is read whole");
        require(GameBridgeClient.MapsPath("7f00-7f10 r-xp 00000000 08:01 123 /g/x64/a.asi (deleted)") == "/g/x64/a.asi", "maps: (deleted) suffix is cut");
        require(GameBridgeClient.MapsPath("7f00-7f10 r-xp 00000000 08:01 123 /g/x64/a.asi.bak") is null, "maps: a.asi.bak is not a plugin");
        require(GameBridgeClient.MapsPath("7f00-7f10 r-xp 00000000 00:00 0 ") is null, "maps: anonymous mapping is ignored");

        // --- which Wine runs the game's ArchiveTool ---
        var tools = Path.Combine(Path.GetTempPath(), "gdc-proton-test-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            string Proton(string name, string? wine) { var dir = Path.Combine(tools, name); Directory.CreateDirectory(dir); if (wine is not null) { var file = Path.Combine(dir, wine); Directory.CreateDirectory(Path.GetDirectoryName(file)!); File.WriteAllText(file, ""); } return dir; }
            var nine = Proton("Proton 9.0 (Beta)", "files/bin/wine64"); var ten = Proton("Proton 10.0", "files/lib/wine/x86_64-unix/wine64"); var eac = Proton("Proton EasyAntiCheat Runtime", null);
            require(ProtonWine.Find(nine) == Path.Combine(nine, "files/bin/wine64") && ProtonWine.Find(ten) is not null && ProtonWine.Find(eac) is null, "proton: both folder layouts are found, a runtime without Wine is not");
            require(ProtonWine.Newest([nine, eac, ten]).SequenceEqual([ten, nine]), "proton: 10.0 is newer than 9.0 (by number, not by text)");

            var home = Path.Combine(tools, "home"); var steam = Path.Combine(home, ".local", "share", "Steam");
            Directory.CreateDirectory(Path.Combine(steam, "userdata", "1", "219990", "remote", "save")); Directory.CreateDirectory(Path.Combine(home, ".steam"));
            Directory.CreateSymbolicLink(Path.Combine(home, ".steam", "steam"), steam); Directory.CreateSymbolicLink(Path.Combine(home, ".steam", "root"), steam);
            require(CharacterBackup.SaveRoots(null, home).Count() == 1, "saves: links to the same Steam folder do not list a character several times");
        }
        finally { try { Directory.Delete(tools, true); } catch (IOException) { } }

        // --- backup / restore on a fake prefix ---
        var tag = "ZZTest" + Guid.NewGuid().ToString("N")[..6];
        var prefix = Path.Combine(Path.GetTempPath(), "gdc-backup-test-" + Guid.NewGuid().ToString("N")[..8]);
        var save = Path.Combine(prefix, "drive_c", "users", "u", "Documents", "My Games", "Grim Dawn", "save", "main", "_" + tag);
        Directory.CreateDirectory(Path.Combine(save, "sub"));
        File.WriteAllText(Path.Combine(save, "player.gdc"), "version-one");
        File.WriteAllText(Path.Combine(save, "sub", "x.dat"), "abc");
        try
        {
            var first = CharacterBackup.Create(prefix, tag, "t");
            var second = CharacterBackup.Create(prefix, tag, "t");   // same second possible: must not mix
            require(first.Path != second.Path && Directory.Exists(first.Path) && Directory.Exists(second.Path), "backup: two backups in one second get separate folders");
            require(!Directory.EnumerateDirectories(Path.GetDirectoryName(first.Path)!).Any(d => Path.GetFileName(d).StartsWith(".staging")), "backup: no staging folder left behind");
            require(CharacterBackup.List(tag).Count >= 2, "backup: both are listed");

            File.WriteAllText(Path.Combine(save, "player.gdc"), "version-two");
            var moved = CharacterBackup.Restore(first);
            require(File.ReadAllText(Path.Combine(save, "player.gdc")) == "version-one", "restore: old state is back");
            require(moved.Contains("before-restore") && File.ReadAllText(Path.Combine(moved, "player.gdc")) == "version-two", "restore: previous state kept aside");
            require(Path.GetFileName(moved).StartsWith("._", StringComparison.Ordinal) && CharacterBackup.NewestCharacter(prefix) == tag, "restore: the moved-aside folder is hidden (starts with a dot) and is never taken for a character");
            require(!Directory.Exists(save + ".restoring-x") && !Directory.EnumerateDirectories(Path.GetDirectoryName(save)!).Any(d => d.Contains(".restoring-")), "restore: staging copy removed");

            // origin.txt pointing elsewhere is refused and nothing is touched
            var victim = Path.Combine(prefix, "victim"); Directory.CreateDirectory(victim); File.WriteAllText(Path.Combine(victim, "keep.txt"), "k");
            File.WriteAllText(Path.Combine(second.Path, "origin.txt"), victim + "\n");
            var refused = false;
            try { CharacterBackup.Restore(second); } catch (InvalidOperationException) { refused = true; }
            require(refused && File.Exists(Path.Combine(victim, "keep.txt")), "restore: a forged origin.txt is refused");

            // delete: only a listed backup goes, nothing else
            var outside = Path.Combine(prefix, "outside"); Directory.CreateDirectory(outside); File.WriteAllText(Path.Combine(outside, "keep.txt"), "k");
            var wrong = 0;
            foreach (var bad in new[] { new CharacterBackupEntry(tag, "x", DateTime.UtcNow, outside, 1), new CharacterBackupEntry(tag, "x", DateTime.UtcNow, Path.GetDirectoryName(second.Path)!, 1), new CharacterBackupEntry(tag, "x", DateTime.UtcNow, CharacterBackup.BackupRoot, 1) })
                try { CharacterBackup.Delete(bad); } catch (InvalidOperationException) { wrong++; }
            require(wrong == 3 && File.Exists(Path.Combine(outside, "keep.txt")) && Directory.Exists(second.Path), "backup delete: a path that is not a listed backup (outside, the character folder, the root) is refused and nothing is deleted");
            var before = CharacterBackup.List(tag).Count;
            CharacterBackup.Delete(second);
            require(!Directory.Exists(second.Path) && CharacterBackup.List(tag).Count == before - 1 && File.Exists(Path.Combine(save, "player.gdc")), "backup delete: the selected backup is gone, the other one and the character stay");

            // the restored character counts as the one played last, also when another copy of it is newer than the backup
            require(DateTime.UtcNow - File.GetLastWriteTimeUtc(Path.Combine(save, "player.gdc")) < TimeSpan.FromMinutes(10), "restore: the restored player.gdc carries the time of the restore");

            // the limit of automatic backups never removes one the user made by hand
            var manual = CharacterBackup.Create(prefix, tag, "manual");
            for (var i = 0; i < CharacterBackup.KeepPerCharacter + 3; i++) CharacterBackup.Create(prefix, tag, "level");
            var kept = CharacterBackup.List(tag);
            require(Directory.Exists(manual.Path) && kept.Count(x => !x.Reason.StartsWith("manual")) == CharacterBackup.KeepPerCharacter, "backup: old automatic backups are removed at the limit, the manual one stays");

            // a linked player.gdc is not copied: that must be an error, not a "successful" empty backup
            var real = Path.Combine(prefix, "player-elsewhere.gdc"); File.Move(Path.Combine(save, "player.gdc"), real); File.CreateSymbolicLink(Path.Combine(save, "player.gdc"), real);
            var count = CharacterBackup.List(tag).Count; var linkRefused = false;
            try { CharacterBackup.Create(prefix, tag, "level"); } catch (DirectoryNotFoundException) { } catch (IOException) { linkRefused = true; }
            require(linkRefused && CharacterBackup.List(tag).Count == count, "backup: a character whose player.gdc is a link is refused, no empty backup is listed");
        }
        finally
        {
            try { Directory.Delete(prefix, true); } catch (IOException) { }
            try { Directory.Delete(Path.Combine(CharacterBackup.BackupRoot, tag), true); } catch (IOException) { }
        }
    }
}
