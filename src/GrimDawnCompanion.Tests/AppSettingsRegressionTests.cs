using GrimDawnCompanion.App;
using GrimDawnCompanion.Core;

/// <summary>
/// AppSettings load/save (settings.json in CompanionDataPaths.DirectoryPath). Program.cs points XDG_DATA_HOME to a temp folder before anything
/// touches CompanionDataPaths; if that isolation did not take effect, these checks fail without reading or writing the real settings.
/// </summary>
internal static class AppSettingsRegressionTests
{
    public static async Task Run(string isolatedDataHome, Action<bool, string> require)
    {
        var dataDir = CompanionDataPaths.DirectoryPath;
        var isolated = Path.GetFullPath(dataDir).StartsWith(Path.GetFullPath(isolatedDataHome) + Path.DirectorySeparatorChar, StringComparison.Ordinal);
        require(isolated, "settings: data directory is isolated in the test folder (" + dataDir + ")");
        if (!isolated) return;   // never touch a real settings.json
        var file = Path.Combine(dataDir, "settings.json");
        Directory.CreateDirectory(dataDir);

        File.Delete(file);
        var defaults = await AppSettings.LoadAsync();
        require(defaults.GameDirectory is null && defaults.AutoUnbridgeOnExit && defaults.AutoLoadPlugins.Count == 0 && defaults.AutoLoadPending is null,
            "settings: missing file gives defaults");

        await File.WriteAllTextAsync(file, "{\"AutoLoadPlugins\": null, \"TableLayouts\": null, \"GameDirectory\": \"/g\"}");
        var repaired = await AppSettings.LoadAsync();
        require(repaired.AutoLoadPlugins is not null && repaired.TableLayouts is not null && repaired.GameDirectory == "/g",
            "settings: null lists in the file are repaired to empty lists, other values kept");

        await File.WriteAllTextAsync(file, "{\"AutoLoadPlugins\": [\"x64/a.asi\", null], \"TableLayouts\": {\"Items\": null, \"Quests\": [null]}}");
        var cleaned = await AppSettings.LoadAsync();
        require(cleaned.AutoLoadPlugins.SequenceEqual(new[] { "x64/a.asi" }) && !cleaned.TableLayouts.ContainsKey("Items") && cleaned.TableLayouts["Quests"].Count == 0,
            "settings: null entries inside lists and null layout lists are removed (they used to crash the start)");

        const string damaged = "{ this is not json";
        await File.WriteAllTextAsync(file, damaged);
        var fallback = await AppSettings.LoadAsync();
        var badCopies = Directory.GetFiles(dataDir, "settings.json.bad-*");
        require(fallback.GameDirectory is null && fallback.AutoUnbridgeOnExit && fallback.AutoLoadPlugins.Count == 0,
            "settings: damaged file returns defaults");
        require(badCopies.Length == 1 && File.ReadAllText(badCopies[0]) == damaged && File.ReadAllText(file) == damaged,
            "settings: damaged file is kept as a .bad copy and not overwritten by loading");
        foreach (var bad in badCopies) File.Delete(bad);

        var saved = new AppSettings
        {
            GameDirectory = "/games/Grim Dawn", AutoUnbridgeOnExit = false, AutoConnect = true, StartWithGame = true,
            ShowActiveQuestMarkers = false, EnabledPoiTypes = PoiFilter.Travel | PoiFilter.Lore,
            AutoLoadPlugins = ["x64/uniquetab.asi", "x64/other.asi"], AutoLoadPending = "x64/uniquetab.asi",
            TableLayouts = new() { ["Items"] = [new ColumnLayout("Name", 0, 220.5), new ColumnLayout("Level", 1, 60)] },
        };
        await saved.SaveAsync();
        var loaded = await AppSettings.LoadAsync();
        require(loaded.GameDirectory == saved.GameDirectory && !loaded.AutoUnbridgeOnExit && loaded.AutoConnect && loaded.StartWithGame &&
                !loaded.ShowActiveQuestMarkers && loaded.EnabledPoiTypes == (PoiFilter.Travel | PoiFilter.Lore) &&
                loaded.AutoLoadPlugins.SequenceEqual(saved.AutoLoadPlugins) && loaded.AutoLoadPending == "x64/uniquetab.asi" &&
                loaded.TableLayouts["Items"].SequenceEqual(saved.TableLayouts["Items"]),
            "settings: save/load round trip keeps every value including AutoLoadPending and column layouts");
        loaded.AutoLoadPending = null;
        await loaded.SaveAsync();
        require((await AppSettings.LoadAsync()).AutoLoadPending is null, "settings: cleared AutoLoadPending is saved as cleared");
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => loaded.SaveAsync()));
        require(Directory.GetFiles(dataDir, "*.tmp").Length == 0 && (await AppSettings.LoadAsync()).GameDirectory == saved.GameDirectory,
            "settings: no .tmp file is left behind, also after parallel saves");
    }
}
