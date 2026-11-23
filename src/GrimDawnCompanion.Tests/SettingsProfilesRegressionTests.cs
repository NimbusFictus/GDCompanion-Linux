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
        // loading must set the controls and then run the same code as a click, one step after the other (and only for a connected game with a loaded character)
        require(code.Contains("await ApplyMinimapModesAsync()") && code.Contains("await TogglePerfectRollsAsync()") && code.Contains("await ChangeGameplayAssistsAsync(") && code.Contains("CharacterLoaded"),
            "settings profiles: applying runs the normal switches in order and waits for a loaded character");
    }
}
