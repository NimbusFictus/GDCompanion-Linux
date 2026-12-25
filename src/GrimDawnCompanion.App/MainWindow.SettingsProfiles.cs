using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using GrimDawnCompanion.Core;

namespace GrimDawnCompanion.App;

// Settings profiles: the state of the assist, minimap and outline-map controls can be saved under a name and set again with one click or, with a startup profile, automatically
// when a character is loaded. A profile only stores the values of controls (by their x:Name); loading puts the values into the controls and then runs the same code the controls run when
// you click them, one step after the other, so nothing here switches anything on in a different way than a click does.
public partial class MainWindow
{
    // what a profile remembers; add a control name here and it is part of every profile saved from then on (a profile without the key leaves that control alone)
    internal static readonly string[] ProfileCheckBoxes =
    {
        "AssistInvincibleBox", "AssistEnergyBox", "AssistCooldownBox", "AssistSpeedBox", "PetsInvincibleBox", "PerfectRollsBox", "OutlineBox", "OutlineContainersBox", "OutlineBreakablesBox",
        "MinimapKeyBox", "OutlineMapBox", "OutlineFullBox", "OutlineFogBox", "OutlineGlowBox", "ObsDecorationsBox", "ObsBreakablesBox", "ObsScriptedBox", "ObsLargeMonstersBox", "MapPinsBox", "MapPinsMiniBox",
        "PinArrowsBox", "PinShowSpawnBox", "PinShowRegularBox", "PinShowHeroBox", "PinShowChampionBox", "PinShowBossBox", "PinShowShrineBox", "PinShowEntranceBox", "PinShowLoreBox", "PinShowRiftBox", "PinShowRadarQuestBox", "PinShowRadarPoiBox", "EntrancePinsBox", "RadarOnMapsBox",
    };
    internal static readonly string[] ProfileSliders =
    {
        "AssistSpeedSlider", "BigMapAlphaSlider", "MapAlphaSlider", "MinimapZoomSlider", "MinimapSizeSlider", "OutlineAlphaSlider", "OutlineScaleSlider", "OutlineRadiusSlider", "OutlineWidthSlider", "PinSizeSlider",
    };
    internal static readonly string[] ProfileLists =
    {
        "OutlineColorBox", "ObsColorDecorationsBox", "ObsColorBreakablesBox", "ObsColorScriptedBox", "ObsColorSetPiecesBox", "MapPinNamesBox",
        "PinColorSpawnBox", "PinColorRegularBox", "PinColorHeroBox", "PinColorChampionBox", "PinColorBossBox", "PinColorShrineBox", "PinColorEntranceBox", "PinColorLoreBox", "PinColorRiftBox", "PinColorRadarQuestBox", "PinColorRadarPoiBox",
    };
    internal const string ProfileRadarKey = "RadarOn";

    private readonly SemaphoreSlim _profileGate = new(1, 1);
    private bool _profileApplying;
    private uint _profileAppliedPlayer;   // the player id the startup profile was last applied for (0 = not yet on this connection)
    private string? _profilePending;      // a profile asked for before a character was loaded: applied as soon as one is

    private Dictionary<string, double> CaptureProfile()
    {
        var values = new Dictionary<string, double>();
        foreach (var name in ProfileCheckBoxes) if (this.FindControl<CheckBox>(name) is { } box) values[name] = box.IsChecked == true ? 1 : 0;
        foreach (var name in ProfileSliders) if (this.FindControl<Slider>(name) is { } slider) values[name] = Math.Round(slider.Value, 2);
        foreach (var name in ProfileLists) if (this.FindControl<ComboBox>(name) is { } list) values[name] = Math.Max(0, list.SelectedIndex);
        values[ProfileRadarKey] = _viewModel.NavigationActive ? 1 : 0;
        return values;
    }

    private void PutProfileIntoControls(Dictionary<string, double> values)
    {
        _profileApplying = true; _assistRendering = true;
        try
        {
            foreach (var name in ProfileCheckBoxes) if (values.TryGetValue(name, out var v) && this.FindControl<CheckBox>(name) is { } box) box.IsChecked = v >= 0.5;
            foreach (var name in ProfileSliders) if (values.TryGetValue(name, out var v) && this.FindControl<Slider>(name) is { } slider) slider.Value = Math.Clamp(v, slider.Minimum, slider.Maximum);
            foreach (var name in ProfileLists) if (values.TryGetValue(name, out var v) && this.FindControl<ComboBox>(name) is { } list && list.ItemCount > 0) list.SelectedIndex = Math.Clamp((int)Math.Round(v), 0, list.ItemCount - 1);
        }
        finally { _profileApplying = false; _assistRendering = false; }
    }

    private bool CharacterLoaded => _assistStatus is { PlayerId: not 0 };

    /// <summary>Applies a saved profile. Needs a connection and a loaded character; without one the profile waits (the Profiles tab says so) and is applied when a character is loaded.</summary>
    private async Task ApplyProfileAsync(string name, bool automatic)
    {
        if (!_settings.SettingsProfiles.TryGetValue(name, out var values)) { SettingsProfileStatusText.Text = $"Profile \"{name}\" does not exist."; return; }
        if (!_viewModel.IsConnected) { SettingsProfileStatusText.Text = "Connect to Grim Dawn first."; return; }
        if (!CharacterLoaded) { _profilePending = name; SettingsProfileStatusText.Text = $"Profile \"{name}\" is waiting: it is applied as soon as a character is loaded."; return; }
        if (!await _profileGate.WaitAsync(0))
        {   // one is being applied: an automatic apply (a new character) must not be lost, it runs when the gate is free again
            if (automatic) _profilePending = name;
            SettingsProfileStatusText.Text = "A profile is being applied already."; return;
        }
        _profilePending = null;
        var playerAtStart = _assistStatus?.PlayerId;   // the character this apply is for
        var steps = new List<string>();
        try
        {
            SettingsProfileStatusText.Text = $"Applying \"{name}\" …";
            var entrancesBefore = EntrancePinsBox.IsChecked == true; var radarMapsBefore = RadarOnMapsBox.IsChecked == true; var outlineMaskBefore = OutlineCategories(); var petsBefore = PetsInvincibleBox.IsChecked == true; var rollsBefore = PerfectRollsBox.IsChecked == true; var outlineBefore = OutlineBox.IsChecked == true; var pinsBefore = MapPinsBox.IsChecked == true; var pinsMiniBefore = MapPinsMiniBox.IsChecked == true;
            PutProfileIntoControls(values);
            // the map: opacity of the game's maps, obstacle kinds, then the minimap modes with everything of the outline map (it sends look, colours, fog and full screen too)
            if (_connectedAndLive())
            {
                if (values.ContainsKey("MapAlphaSlider") && (Math.Abs(MapAlphaSlider.Value - 65) > 0.5 || _mapAlphaChanged)) await SetMapAlphaUiAsync(MapAlphaSlider.Value, false);
                if (values.ContainsKey("BigMapAlphaSlider") && (BigMapAlphaSlider.Value < 99.5 || _bigMapAlphaChanged)) await SetMapAlphaUiAsync(BigMapAlphaSlider.Value, true);
                if (values.ContainsKey("MinimapKeyBox") || values.ContainsKey("OutlineMapBox"))
                {
                    await ObstacleKindsChangedAsync();
                    await ApplyMinimapModesAsync();
                    steps.Add("map");
                }
                if ((values.ContainsKey("MapPinsBox") || values.ContainsKey("MapPinsMiniBox")) && ((MapPinsBox.IsChecked == true) != pinsBefore || (MapPinsMiniBox.IsChecked == true) != pinsMiniBefore)) { await MapDrawChangedAsync(); steps.Add("pins on the big map"); }
                else if (values.ContainsKey("MapPinNamesBox") && (MapPinsBox.IsChecked == true || MapPinsMiniBox.IsChecked == true)) { try { await GameBridgeClient.SetMapPinNamesAsync(Math.Max(0, MapPinNamesBox.SelectedIndex), _lifetime.Token); steps.Add("pin names"); } catch (Exception) { } }
                if (values.ContainsKey("PinSizeSlider") && PinsOnAnyMap) { try { await SendPinLookAsync(); steps.Add("pin look"); } catch (Exception) { } }
                if (PetsInvincibleBox.IsChecked == true != petsBefore && values.ContainsKey("PetsInvincibleBox")) { await TogglePetsInvincibleAsync(); steps.Add("pets"); }
                if (PerfectRollsBox.IsChecked == true != rollsBefore && values.ContainsKey("PerfectRollsBox")) { await TogglePerfectRollsAsync(); steps.Add("perfect rolls"); }
                if (OutlineBox.IsChecked == true != outlineBefore && values.ContainsKey("OutlineBox")) { await ToggleOutlineAsync(); steps.Add("object outline"); }
                else if (OutlineBox.IsChecked == true && values.ContainsKey("OutlineBox") && OutlineCategories() != outlineMaskBefore && OutlineCategories() != 0)
                {   // the outline stays on but the categories differ: the game only learns of them through this call
                    await _bridge.SetOutlineAsync(AppContext.BaseDirectory, true, OutlineCategories(), _lifetime.Token); steps.Add("outline categories");
                }
                if (values.ContainsKey("EntrancePinsBox") && (EntrancePinsBox.IsChecked == true) != entrancesBefore) { EntrancePinsChanged(this, new RoutedEventArgs()); steps.Add("entrances"); }
                if (values.ContainsKey("RadarOnMapsBox") && (RadarOnMapsBox.IsChecked == true) != radarMapsBefore) { RadarOnMapsChanged(this, new RoutedEventArgs()); steps.Add("radar on the maps"); }
                // the assists of the game engine: the selection of the four boxes in one change
                if (values.ContainsKey("AssistInvincibleBox") && _assistStatus is { PlayerId: not 0 } status)
                {
                    var mask = (AssistInvincibleBox.IsChecked == true ? 1u : 0) | (AssistEnergyBox.IsChecked == true ? 2u : 0) | (AssistCooldownBox.IsChecked == true ? 4u : 0) | (AssistSpeedBox.IsChecked == true ? 8u : 0);
                    var speed = (mask & 8) != 0 ? (uint)Math.Clamp((int)Math.Round(AssistSpeedSlider.Value), 100, 200) : 100u;
                    if (mask != status.Mask || speed != status.SpeedPercent) { await ChangeGameplayAssistsAsync(status, new GameplayAssistSelection(mask, speed)); steps.Add("assists"); }
                }
                if (values.TryGetValue(ProfileRadarKey, out var radarOff) && radarOff < 0.5 && _viewModel.NavigationActive && !_navigationBusy)
                {
                    ToggleNavigationMarkers(this, new RoutedEventArgs()); steps.Add("radar off");
                }
                if (values.TryGetValue(ProfileRadarKey, out var radar) && radar >= 0.5 && !_viewModel.NavigationActive && _bridge.SupportsNavigationOverlay && _navigationCatalog is not null && !_navigationBusy)
                {
                    ToggleNavigationMarkers(this, new RoutedEventArgs()); steps.Add("radar");
                }
            }
            SettingsProfileStatusText.Text = $"Profile \"{name}\" applied" + (automatic ? " automatically" : "") + (steps.Count > 0 ? ": " + string.Join(", ", steps) + "." : ": nothing had to change.");
        }
        catch (Exception ex) { SettingsProfileStatusText.Text = $"Profile \"{name}\" was not fully applied: {ex.Message}"; }
        finally { _profileGate.Release(); }
        if (_profilePending == name && _assistStatus?.PlayerId == playerAtStart) _profilePending = null;   // it was waiting for this very apply: done (a queue for ANOTHER character stays)
        if (_profilePending is { } waiting) { var again = waiting; Dispatcher.UIThread.Post(() => { _ = ApplyProfileAsync(again, true); }, DispatcherPriority.Background); }

        bool _connectedAndLive() => _viewModel.IsConnected && !_shutdownStarted;
    }

    private string? _currentCharacter;   // the loaded character's name (read from the game when a character shows up)

    /// <summary>Called when a new character shows up in the assist status: finds out which character it is, and applies the profile of that character, or the startup profile (once per character), or a profile that was waiting.</summary>
    private void ProfileCharacterLoaded(uint playerId)
    {
        if (playerId == 0 || playerId == _profileAppliedPlayer) return;
        _profileAppliedPlayer = playerId;
        Dispatcher.UIThread.Post(() => { _ = ResolveCharacterAndApplyAsync(); }, DispatcherPriority.Background);
    }

    private async Task ResolveCharacterAndApplyAsync()
    {
        _currentCharacter = null;
        try { if (_bridge.SupportsPersistentBookmarks) _currentCharacter = (await _bridge.ReadBookmarkLocationAsync(_lifetime.Token)).Location.CharacterName; }
        catch (Exception) { }
        SettingsProfileCharacterUi();
        string? name = _profilePending; var automatic = name is null;
        if (name is null && _currentCharacter is not null && _settings.CharacterProfiles.TryGetValue(_currentCharacter, out var forCharacter) && _settings.SettingsProfiles.ContainsKey(forCharacter)) name = forCharacter;
        if (name is null && _settings.ApplyStartupProfile) name = _settings.StartupProfile;
        if (string.IsNullOrEmpty(name)) return;
        await ApplyProfileAsync(name, automatic);
    }

    private void SettingsProfileCharacterUi()
    {
        if (SettingsProfileCharText is null || SettingsProfileCharBox is null) return;
        var selected = SettingsProfileListBox?.SelectedItem as string;
        SettingsProfileCharText.Text = _currentCharacter is null ? "Loaded character: unknown (connect to the game and load a character)." : $"Loaded character: {_currentCharacter}" +
            (_settings.CharacterProfiles.TryGetValue(_currentCharacter, out var own) ? $" (profile \"{own}\" is applied when it is loaded)" : "");
        SettingsProfileCharBox.IsEnabled = _currentCharacter is not null && selected is not null;
        _profileApplying = true;
        try { SettingsProfileCharBox.IsChecked = _currentCharacter is not null && selected is not null && _settings.CharacterProfiles.TryGetValue(_currentCharacter, out var p) && string.Equals(p, selected, StringComparison.Ordinal); }
        finally { _profileApplying = false; }
    }

    private async void SettingsProfileCharChanged(object sender, RoutedEventArgs e)
    {
        if (_profileApplying || _currentCharacter is null || SettingsProfileListBox.SelectedItem is not string name) return;
        if (SettingsProfileCharBox.IsChecked == true) _settings.CharacterProfiles[_currentCharacter] = name; else if (_settings.CharacterProfiles.TryGetValue(_currentCharacter, out var own) && own == name) _settings.CharacterProfiles.Remove(_currentCharacter);
        try { await _settings.SaveAsync(); SettingsProfileStatusText.Text = SettingsProfileCharBox.IsChecked == true ? $"\"{name}\" is applied whenever {_currentCharacter} is loaded." : $"No profile is applied automatically for {_currentCharacter} any more."; }
        catch (Exception ex) { SettingsProfileStatusText.Text = "Not saved: " + ex.Message; }
        SettingsProfileCharacterUi();
    }

    // ---- export and import of one profile as a file (1.29) ----

    private static HashSet<string> ProfileKnownKeys() => ProfileCheckBoxes.Concat(ProfileSliders).Concat(ProfileLists).Append(ProfileRadarKey).ToHashSet(StringComparer.Ordinal);

    private async void SettingsProfileExport(object sender, RoutedEventArgs e)
    {
        if (SettingsProfileListBox.SelectedItem is not string name || !_settings.SettingsProfiles.TryGetValue(name, out var values)) { SettingsProfileStatusText.Text = "Choose a profile first."; return; }
        var safe = new string(name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());
        var file = await StorageProvider.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions
        {
            Title = "Export settings profile", SuggestedFileName = safe + ".gdc-settings.json", DefaultExtension = "json",
            FileTypeChoices = new[] { new Avalonia.Platform.Storage.FilePickerFileType("Settings profile") { Patterns = new[] { "*.json" } } },
        });
        if (file is null) return;
        try { await File.WriteAllTextAsync(file.Path.LocalPath, SettingsProfileFile.Serialize(name, values)); SettingsProfileStatusText.Text = $"Exported \"{name}\" to {file.Path.LocalPath}."; }
        catch (Exception ex) { SettingsProfileStatusText.Text = "The profile could not be written: " + ex.Message; }
    }

    private async void SettingsProfileImport(object sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
        {
            Title = "Import settings profile", AllowMultiple = false,
            FileTypeFilter = new[] { new Avalonia.Platform.Storage.FilePickerFileType("Settings profile") { Patterns = new[] { "*.json" } } },
        });
        if (files.Count == 0) return;
        try
        {
            var path = files[0].Path.LocalPath;
            if (new FileInfo(path).Length > SettingsProfileFile.MaxBytes) { SettingsProfileStatusText.Text = "The file is too large for a settings profile."; return; }
            var json = await File.ReadAllTextAsync(path);
            if (!SettingsProfileFile.TryParse(json, ProfileKnownKeys(), out var name, out var values, out var dropped, out var error)) { SettingsProfileStatusText.Text = "Not imported: " + error; return; }
            var baseName = name; var n = 2;
            while (_settings.SettingsProfiles.Keys.Any(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase))) name = $"{baseName} ({n++})";
            _settings.SettingsProfiles[name] = values;
            await _settings.SaveAsync();
            SettingsRefreshProfileList(name);
            SettingsProfileStatusText.Text = $"Imported \"{name}\" with {values.Count} settings" + (dropped > 0 ? $" ({dropped} entries of the file are not known to this version and were left out)." : ".") + " Nothing is switched on until you load it.";
        }
        catch (Exception ex) { SettingsProfileStatusText.Text = "Not imported: " + ex.Message; }
    }

    // ---- the Profiles tab ----

    private void SettingsRefreshProfileList(string? select = null)
    {
        if (SettingsProfileListBox is null) return;
        var names = _settings.SettingsProfiles.Keys.OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();
        _profileApplying = true;
        try { SettingsProfileListBox.ItemsSource = names; SettingsProfileListBox.SelectedItem = select is not null && names.Contains(select) ? select : names.FirstOrDefault(); }
        finally { _profileApplying = false; }
        SettingsProfileSelectionChanged(null, null!);
    }

    private void SettingsProfileSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (SettingsProfileListBox is null || SettingsProfileStartupBox is null) return;
        var name = SettingsProfileListBox.SelectedItem as string;
        _profileApplying = true;
        try { SettingsProfileStartupBox.IsChecked = name is not null && string.Equals(name, _settings.StartupProfile, StringComparison.Ordinal); SettingsProfileAutoBox.IsChecked = _settings.ApplyStartupProfile; }
        finally { _profileApplying = false; }
        SettingsProfileStartupBox.IsEnabled = name is not null;
        if (name is not null && SettingsProfileNameBox is not null) SettingsProfileNameBox.Text = name;   // always the selected one: a stale name here made Save overwrite another profile
        SettingsProfileCharacterUi();
    }

    private async void SettingsSaveProfile(object sender, RoutedEventArgs e)
    {
        var name = (SettingsProfileNameBox.Text ?? "").Trim();
        if (name.Length == 0) name = SettingsProfileListBox.SelectedItem as string ?? "";
        if (name.Length == 0) { SettingsProfileStatusText.Text = "Type a name for the profile first."; return; }
        if (name.Length > 60) { SettingsProfileStatusText.Text = "The name is too long (60 characters at most)."; return; }
        if (_settings.SettingsProfiles.ContainsKey(name) && !string.Equals(name, SettingsProfileListBox.SelectedItem as string, StringComparison.Ordinal)
            && !await ShowConfirmDialogAsync($"A profile named \"{name}\" exists already. Replace it with the current settings?", "Replace profile")) return;
        _settings.SettingsProfiles[name] = CaptureProfile();
        try { await _settings.SaveAsync(); SettingsProfileStatusText.Text = $"Saved \"{name}\": the assists, minimap and outline map settings as they are now."; }
        catch (Exception ex) { SettingsProfileStatusText.Text = "Not saved: " + ex.Message; }
        SettingsRefreshProfileList(name);
    }

    private async void SettingsLoadProfile(object sender, RoutedEventArgs e)
    {
        if (SettingsProfileListBox.SelectedItem is not string name) { SettingsProfileStatusText.Text = "Choose a profile first."; return; }
        await ApplyProfileAsync(name, automatic: false);
    }

    private async void SettingsDeleteProfile(object sender, RoutedEventArgs e)
    {
        if (SettingsProfileListBox.SelectedItem is not string name) { SettingsProfileStatusText.Text = "Choose a profile first."; return; }
        if (!await ShowConfirmDialogAsync($"Delete the settings profile \"{name}\"? Characters bound to it lose the binding. This cannot be undone.", "Delete profile")) return;
        _settings.SettingsProfiles.Remove(name);
        if (string.Equals(_settings.StartupProfile, name, StringComparison.Ordinal)) _settings.StartupProfile = null;
        foreach (var key in _settings.CharacterProfiles.Where(kv => string.Equals(kv.Value, name, StringComparison.Ordinal)).Select(kv => kv.Key).ToList()) _settings.CharacterProfiles.Remove(key);   // a deleted profile must not stay bound to a character
        try { await _settings.SaveAsync(); SettingsProfileStatusText.Text = $"Deleted \"{name}\"."; } catch (Exception ex) { SettingsProfileStatusText.Text = "Not saved: " + ex.Message; }
        SettingsRefreshProfileList();
    }

    private async void SettingsProfileStartupChanged(object sender, RoutedEventArgs e)
    {
        if (_profileApplying) return;
        if (SettingsProfileListBox.SelectedItem is string name) _settings.StartupProfile = SettingsProfileStartupBox.IsChecked == true ? name : (string.Equals(_settings.StartupProfile, name, StringComparison.Ordinal) ? null : _settings.StartupProfile);
        _settings.ApplyStartupProfile = SettingsProfileAutoBox.IsChecked == true;
        if (_settings.ApplyStartupProfile && string.IsNullOrEmpty(_settings.StartupProfile)) SettingsProfileStatusText.Text = "Tick \"Use the selected profile as startup profile\" for the profile that should be applied.";
        else SettingsProfileStatusText.Text = _settings.ApplyStartupProfile ? $"\"{_settings.StartupProfile}\" is applied automatically when a character is loaded." : "Nothing is applied automatically.";
        try { await _settings.SaveAsync(); } catch (Exception ex) { SettingsProfileStatusText.Text = "Not saved: " + ex.Message; }
    }
}
