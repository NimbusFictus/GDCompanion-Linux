using GrimDawnCompanion.App;
using GrimDawnCompanion.Core;
using System.Text.RegularExpressions;
using System.Xml.Linq;

/// <summary>Settings profiles (goal 1.26): they survive save and load, damaged entries do not crash the start, and every control a profile remembers really exists in the window with the type the code expects.</summary>
internal static class SettingsProfilesRegressionTests
{
    public static async Task Run(string root, string isolatedDataHome, Action<bool, string> require)
    {
        var dataDir = CompanionDataPaths.DirectoryPath;
        if (!Path.GetFullPath(dataDir).StartsWith(Path.GetFullPath(isolatedDataHome) + Path.DirectorySeparatorChar, StringComparison.Ordinal)) { require(false, "settings profiles: data directory is isolated"); return; }
        var file = Path.Combine(dataDir, "settings.json");
        Directory.CreateDirectory(dataDir);
        File.Delete(file);

        var settings = await AppSettings.LoadAsync();
        require(settings.SettingsProfiles.Count == 0 && settings.StartupProfile is null && !settings.ApplyStartupProfile, "settings profiles: none by default, no automatic apply");
        settings.SettingsProfiles["Test"] = new() { ["AssistInvincibleBox"] = 1, ["MinimapZoomSlider"] = 2.5, ["OutlineColorBox"] = 3 };
        settings.StartupProfile = "Test"; settings.ApplyStartupProfile = true;
        await settings.SaveAsync();
        var back = await AppSettings.LoadAsync();
        require(back.SettingsProfiles.TryGetValue("Test", out var test) && test["AssistInvincibleBox"] == 1 && test["MinimapZoomSlider"] == 2.5 && test["OutlineColorBox"] == 3 && back.StartupProfile == "Test" && back.ApplyStartupProfile,
            "settings profiles: a saved profile, the startup profile and the automatic flag come back after a restart");

        await File.WriteAllTextAsync(file, "{\"SettingsProfiles\": null, \"StartupProfile\": \"x\"}");
        var nullProfiles = await AppSettings.LoadAsync();
        require(nullProfiles.SettingsProfiles is not null && nullProfiles.SettingsProfiles.Count == 0, "settings profiles: a null profile list is repaired to an empty list");
        await File.WriteAllTextAsync(file, "{\"SettingsProfiles\": {\"Broken\": null, \"Good\": {\"A\": 1}}}");
        var cleaned = await AppSettings.LoadAsync();
        require(!cleaned.SettingsProfiles.ContainsKey("Broken") && cleaned.SettingsProfiles["Good"]["A"] == 1, "settings profiles: a null profile is dropped, the others are kept");
        // per-character profiles survive a restart, damaged entries are dropped
        var withChars = await AppSettings.LoadAsync();
        withChars.SettingsProfiles["Test"] = new() { ["AssistInvincibleBox"] = 1 }; withChars.CharacterProfiles["Hero One"] = "Test";
        await withChars.SaveAsync();
        var charsBack = await AppSettings.LoadAsync();
        require(charsBack.CharacterProfiles.TryGetValue("Hero One", out var forHero) && forHero == "Test", "settings profiles: the profile of a character comes back after a restart");
        await File.WriteAllTextAsync(file, "{\"CharacterProfiles\": null}");
        require((await AppSettings.LoadAsync()).CharacterProfiles is { Count: 0 }, "settings profiles: a null character profile list is repaired");
        await File.WriteAllTextAsync(file, "{\"CharacterProfiles\": {\"A\": null, \"B\": \"x\"}}");
        var cp = await AppSettings.LoadAsync();
        require(!cp.CharacterProfiles.ContainsKey("A") && cp.CharacterProfiles["B"] == "x", "settings profiles: a null character profile entry is dropped");

        // export and import files: the format, unknown and hostile content
        var known = new HashSet<string> { "AssistInvincibleBox", "MinimapZoomSlider" };
        var text = SettingsProfileFile.Serialize("My profile", new Dictionary<string, double> { ["AssistInvincibleBox"] = 1, ["MinimapZoomSlider"] = 2.5 });
        require(SettingsProfileFile.TryParse(text, known, out var pn, out var pv, out var dropped, out _) && pn == "My profile" && pv["MinimapZoomSlider"] == 2.5 && dropped == 0, "profile file: an exported profile imports again");
        require(SettingsProfileFile.TryParse(text.Replace("MinimapZoomSlider", "SomethingNew"), known, out _, out var pv2, out var dropped2, out _) && pv2.Count == 1 && dropped2 == 1, "profile file: unknown settings are dropped, the rest loads");
        require(!SettingsProfileFile.TryParse("{\"format\":\"other\",\"version\":1,\"name\":\"x\",\"values\":{}}", known, out _, out _, out _, out _), "profile file: a different format is refused");
        require(!SettingsProfileFile.TryParse("{\"format\":\"gdcompanion-settings-profile\",\"version\":2,\"name\":\"x\",\"values\":{\"AssistInvincibleBox\":1}}", known, out _, out _, out _, out _), "profile file: an unknown version is refused");
        require(!SettingsProfileFile.TryParse("not json", known, out _, out _, out _, out _) && !SettingsProfileFile.TryParse(new string(' ', 70000), known, out _, out _, out _, out _), "profile file: damaged and oversized files are refused");
        require(!SettingsProfileFile.TryParse("{\"format\":\"gdcompanion-settings-profile\",\"version\":1,\"name\":\"x\",\"values\":{\"AssistInvincibleBox\":1e300}}", known, out _, out _, out _, out _), "profile file: out-of-range numbers are not accepted");
        require(SettingsProfileFile.CleanName("..\\..//evil\u0001name") == "....evilname" && SettingsProfileFile.CleanName(new string('a', 100)).Length == 60 && SettingsProfileFile.CleanName("   ") == "", "profile file: a name has no path separators or control characters and at most 60 characters");
        File.Delete(file);

        // every remembered control exists in the window, with the type the capture and apply code expect
        var app = Path.Combine(root, "src", "GrimDawnCompanion.App");
        var code = File.ReadAllText(Path.Combine(app, "MainWindow.SettingsProfiles.cs"));
        var xaml = XDocument.Load(Path.Combine(app, "MainWindow.axaml"));
        XNamespace presentation = "https://github.com/avaloniaui", x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var byName = xaml.Descendants().Where(e => e.Attribute(x + "Name") is not null).ToDictionary(e => (string)e.Attribute(x + "Name")!, e => e.Name.LocalName);
        foreach (var (array, type) in new[] { ("ProfileCheckBoxes", "CheckBox"), ("ProfileSliders", "Slider"), ("ProfileLists", "ComboBox") })
        {
            var block = Regex.Match(code, array + @"\s*=\s*\{(?<b>.*?)\};", RegexOptions.Singleline).Groups["b"].Value;
            var names = Regex.Matches(block, "\"([A-Za-z0-9]+)\"").Select(m => m.Groups[1].Value).ToList();
            require(names.Count > 0, $"settings profiles: {array} is not empty");
            var missing = names.Where(n => !byName.TryGetValue(n, out var t) || t != type).ToList();
            require(missing.Count == 0, $"settings profiles: every name in {array} is a {type} in the window" + (missing.Count > 0 ? " (wrong or missing: " + string.Join(", ", missing) + ")" : ""));
        }
        foreach (var name in new[] { "SettingsProfileListBox", "SettingsProfileNameBox", "SettingsProfileStartupBox", "SettingsProfileAutoBox", "SettingsProfileStatusText" })
            require(byName.ContainsKey(name), $"settings profiles: the Profiles tab has {name}");
        var pinLook = File.ReadAllText(Path.Combine(app, "MainWindow.PinLook.cs"));
        require(pinLook.Split("private async void PinLookSelectionChanged", 2)[1].Split("private void PinSizeChanged", 2)[0].Contains("PinSizeSlider is null") && pinLook.Split("private void PinSizeChanged", 2)[1].Split("private DispatcherTimer", 2)[0].Contains("PinSizeValueText is null") && pinLook.Split("private void PinFilterChanged", 2)[1].Split("private async void PinFilterCommit", 2)[0].Contains("PinFilterBox is null"),
            "pin look: the lists, the slider and the filter ignore events while the window is still being built");
        var collect = File.ReadAllText(Path.Combine(app, "MainWindow.Collectibles.cs"));
        require(collect.Contains("await Task.Run(() => WorldMarkerCatalogService.DumpCollectiblesAsync(") && !collect.Contains("await WorldMarkerCatalogService.DumpCollectiblesAsync("),
            "collectible pins: reading the game maps runs on a thread of its own (on the window's thread the assists ran out, test133)");
        // entrances: the record list is there and the labels read well
        require(EntranceRecords.Paths.Count > 300 && EntranceRecords.Paths.Contains("records/level art/undergrounds/doorobjects/ugdoor_caveenta01.dbr") && EntranceRecords.Paths.All(x => x == x.ToLowerInvariant() && !x.Contains('\\')),
            "entrances: the list of dungeon entrance records is complete and normalised");
        require(EntranceRecords.Label("records/level art/undergrounds/doorobjects/ugdoor_caveenta01.dbr") == "Entrance: caveenta01" && EntranceRecords.Label("records/level art/undergrounds/doorobjects/ugdoor_caveexitonewaya01_glowshaft.dbr").StartsWith("Exit:") && EntranceRecords.Label("x/ugdoor_boat01.dbr").StartsWith("Boat:") && EntranceRecords.Label("x/" + new string('a', 80) + ".dbr").Length <= 36,
            "entrances: pin labels say Entrance, Exit or Boat and are short");
        // audit fixes (2026-11-23)
        require(EntranceRecords.Label("x/ugdoor_basement01.dbr").StartsWith("Door:") && EntranceRecords.Label("x/ugdoor_catacombent01a_doorglow.dbr").StartsWith("Entrance:") && EntranceRecords.Label("x/ugdoor_waspent01.dbr").StartsWith("Entrance:"),
            "entrances: only real entrance names say Entrance (basement is a Door)");
        require(GameBridgeClient.MapsFile("7f00-7f10 r-xp 00000000 08:01 123 /tmp/GDCompanionExt_42.dll") == "/tmp/GDCompanionExt_42.dll" && GameBridgeClient.MapsPath("7f00-7f10 r-xp 00000000 08:01 123 /tmp/GDCompanionExt_42.dll") is null,
            "module: the guard against loading it twice sees a mapped .dll (it only saw .asi files before)");
        require(GameBridgeClient.EndsWithEndLine("OBJ 1\nEND\n") && !GameBridgeClient.EndsWithEndLine("SECOND\n") && !GameBridgeClient.EndsWithEndLine("ENDING"), "module answers: END counts only as a whole last line");
        var tmpProfiles = Path.Combine(Path.GetTempPath(), "gdc-test-null-" + Guid.NewGuid().ToString("N") + ".json");
        try { File.WriteAllText(tmpProfiles, "[null]"); var refused = false; try { SpawnProfileStore.Import(tmpProfiles); } catch (InvalidDataException) { refused = true; } require(refused, "spawn profiles: an import file with an empty entry is refused instead of crashing"); }
        finally { File.Delete(tmpProfiles); }
        // audit round 5: a prefix like {} has a null record path; it must read as "no prefix", not crash the import
        var tmpHollow = Path.Combine(Path.GetTempPath(), "gdc-test-hollow-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(tmpHollow, "[{\"Name\":\"a\",\"Entries\":[{\"RecordPath\":\"records/x.dbr\",\"Name\":\"x\",\"Prefix\":{},\"Suffix\":null,\"Quantity\":1}]},{\"Name\":\"b\",\"Entries\":null}]");
            var hollow = SpawnProfileStore.Import(tmpHollow);
            require(hollow.Count == 2 && hollow[0].Entries.Count == 1 && !hollow[0].Entries[0].HasAffixes && hollow[0].Entries[0].Display.Contains("x") && hollow[1].Entries.Count == 0,
                "spawn profiles: a hollow prefix, a null suffix and null entries import as plain entries instead of crashing");
        }
        finally { File.Delete(tmpHollow); }
        // audit round 6: the single-instance guard tells a lock conflict (flock: errno 11, measured) from other IO errors by the code; a second open with ReadWrite sharing fails while the other copy runs, which made every start look like a harmless IO error
        var program = File.ReadAllText(Path.Combine(app, "Program.cs"));
        require(program.Contains("IsLockConflict(IOException ex) => (ex.HResult & 0xFFFF) is 11 or 32 or 33") && program.Contains("catch (IOException ex) when (!IsLockConflict(ex))") && !program.Contains("LockFileOpenable"),
            "single instance: only a real lock conflict says 'already running'");
        var module = File.ReadAllText(Path.Combine(root, "src", "GDCompanionExt", "GDCompanionExt.cpp"));
        require(module.Contains("snprintf(b, MAX_PATH + 96, \"Z:\\\\tmp\\\\%s\", file)") && module.Contains("const bool isMiniWidget = camera == 1 && m[0x161] == 1") && module.Contains("static std::atomic<int> g_pinCount{0}") && module.Contains("!(size >= 0.5f && size <= 4.f)"),
            "module source: the Wine temp path, the minimap recognised by flag, atomic pin counts and finite checks stay in");
        var rolls = File.ReadAllText(Path.Combine(app, "MainWindow.Rolls.cs"));
        require(rolls.Split("private void ScheduleMinimapApply", 2)[1].Split("private async void MinimapApplyTick", 2)[0].Contains("MinimapKeyBox is null || OutlineMapBox is null") && rolls.Contains("private void OutlineLookSelectionChanged"),
            "minimap and outline sliders apply by themselves and ignore events while the window is being built");
        // audit round 3 fixes (2026-11-24)
        var core = Path.Combine(root, "src", "GrimDawnCompanion.Core");
        var gameplay = File.ReadAllText(Path.Combine(app, "MainWindow.GameplayAssists.cs"));
        require(File.ReadAllText(Path.Combine(core, "GameBridgeClient.cs")).Contains("throw new BridgeBusyException(lockWaitSeconds)") && gameplay.Contains("catch (BridgeBusyException)"),
            "assists: a renewal that only waited too long for the connection is skipped, it does not switch the assists off for the session");
        var pets = File.ReadAllText(Path.Combine(app, "MainWindow.Pets.cs"));
        require(pets.Split("private async Task StopPetsExtensionAsync", 2)[1].Split("_extStopping = true;", 2)[1].Contains("await ClearRadarPinsAsync()") && File.ReadAllText(Path.Combine(app, "MainWindow.RadarOnMaps.cs")).Contains("|| _extStopping) return;"),
            "disconnect: radar pins are cleared BEFORE the module is shut down and nothing loads it again while it is being stopped");
        require(File.ReadAllText(Path.Combine(core, "GameBridgeClient.Ext.cs")).Contains("IsPluginMappedOrUnknown(target.Pid") && File.ReadAllText(Path.Combine(root, "linux-scripts", "gdcompanion-update.py")).Contains("\"GrimDawnWineHelper.exe\""),
            "module and helper: an unreadable maps file counts as loaded, and the updater carries the helper");
        // loading must set the controls and then run the same code as a click, one step after the other (and only for a connected game with a loaded character)
        require(code.Contains("await ApplyMinimapModesAsync()") && code.Contains("await TogglePerfectRollsAsync()") && code.Contains("await ChangeGameplayAssistsAsync(") && code.Contains("CharacterLoaded"),
            "settings profiles: applying runs the normal switches in order and waits for a loaded character");
    }
}
