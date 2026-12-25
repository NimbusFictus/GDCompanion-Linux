using Avalonia.Interactivity;
using GrimDawnCompanion.Core;

namespace GrimDawnCompanion.App;

public partial class MainWindow
{
    // Address of the map widget's function table inside Grim Dawn.exe for the game build of 2026-11-13 (the same table the radar checks).
    private const uint MapTableRva = 0x316A90;
    private static string ProbeFile => Path.Combine(CompanionDataPaths.DirectoryPath, "map-probe.txt");

    private async void ProbeMapNow(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.IsConnected) { ProbeStatusText.Text = "Connect to the game first (and load a character)."; return; }
        if (sender is Avalonia.Controls.Button b) b.IsEnabled = false;
        ProbeStatusText.Text = "Looking through the game's memory (a few seconds)…";
        try
        {
            var text = await _bridge.ProbeMapAsync(AppContext.BaseDirectory, MapTableRva, _lifetime.Token);
            var label = string.IsNullOrWhiteSpace(ProbeLabelBox.Text) ? "(no label)" : ProbeLabelBox.Text.Trim();
            Directory.CreateDirectory(Path.GetDirectoryName(ProbeFile)!);
            File.AppendAllText(ProbeFile, $"===== {DateTime.Now:yyyy-MM-dd HH:mm:ss} | {label}{Environment.NewLine}{text}{Environment.NewLine}");
            var objects = text.Split('\n').Where(l => l.StartsWith("OBJ ", StringComparison.Ordinal)).ToList();
            ProbeStatusText.Text = $"Found {objects.Count} map object(s) for '{label}'.\n" + string.Join("\n", objects.Take(6)) + $"\nSaved in {ProbeFile} (all results of this session are appended; attach this file to a bug report).";
        }
        catch (Exception ex) { ProbeStatusText.Text = "Probe failed: " + ex.Message; }
        finally { if (sender is Avalonia.Controls.Button b2) b2.IsEnabled = true; }
    }

    private async void MapWatchStart(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.IsConnected) { MapWatchStatusText.Text = "Connect to the game first."; return; }
        try { await _bridge.WatchMapAsync(AppContext.BaseDirectory, true, _lifetime.Token); MapWatchStatusText.Text = "Watching. Open the big map (M), then 'Show Stats'."; }
        catch (Exception ex) { MapWatchStatusText.Text = "Not possible: " + ex.Message; }
    }

    private async void MapWatchStop(object sender, RoutedEventArgs e)
    {
        MapCrossBox.IsChecked = false; MapPinsBox.IsChecked = false;
        try { await _bridge.WatchMapAsync(AppContext.BaseDirectory, false, _lifetime.Token); MapWatchStatusText.Text = "Stopped; the game's table is back to normal."; }
        catch (Exception ex) { MapWatchStatusText.Text = "Could not stop: " + ex.Message; }
    }

    private async void MapWatchStats(object sender, RoutedEventArgs e)
    {
        try
        {
            var text = await GameBridgeClient.MapStatsAsync(_lifetime.Token);
            Directory.CreateDirectory(Path.GetDirectoryName(ProbeFile)!);
            File.AppendAllText(ProbeFile, $"===== {DateTime.Now:yyyy-MM-dd HH:mm:ss} | MAPSTATS | {ProbeLabelBox.Text}{Environment.NewLine}{text}{Environment.NewLine}");
            MapWatchStatusText.Text = text.Replace("END", "").Trim() + "\n(also appended to the probe file)";
        }
        catch (Exception ex) { MapWatchStatusText.Text = "No answer (start watching first): " + ex.Message; }
    }

    private async void MapDrawChanged(object sender, RoutedEventArgs e) => await MapDrawChangedAsync();

    /// <summary>Applies the pin switches (big map, minimap and outline map, test cross). Returns false and unticks them when the module could not do it.</summary>
    private async Task<bool> MapDrawChangedAsync()
    {
        var pins = MapPinsBox.IsChecked == true; var cross = MapCrossBox.IsChecked == true; var mini = MapPinsMiniBox.IsChecked == true;
        try
        {
            if (!_viewModel.IsConnected) throw new InvalidOperationException("Connect to the game first.");
            if (!(pins || mini || cross))
            {   // everything off: tell the module first (the watch may stay on for the minimap key or the map opacity; the drawing used to stay on then)
                try { await GameBridgeClient.SetMapDrawAsync(false, false, _lifetime.Token); await GameBridgeClient.SetMapPinsMiniAsync(false, _lifetime.Token); } catch (Exception) { /* the module is not loaded or the watch is not on: nothing is drawn */ }
            }
            await _bridge.WatchMapAsync(AppContext.BaseDirectory, pins || mini || cross || _bigMapAlphaChanged || MinimapKeyBox.IsChecked == true, _lifetime.Token);   // starts the watch when needed, puts the game's table back when nothing needs it
            if (pins || mini) { await SyncBigMapPinsAsync(); await GameBridgeClient.SetMapPinNamesAsync(Math.Max(0, MapPinNamesBox.SelectedIndex), _lifetime.Token); await SendPinLookAsync(); }
            if (pins || mini || cross) { await GameBridgeClient.SetMapDrawAsync(pins, cross, _lifetime.Token); await GameBridgeClient.SetMapPinsMiniAsync(mini, _lifetime.Token); }
            var text = "Pins: big map " + (pins ? "on" : "off") + ", minimap and outline map " + (mini ? "on" : "off") + ", test cross " + (cross ? "on" : "off") + (pins ? ". Open the big map (M)." : ".");
            MapWatchStatusText.Text = text; if (pins || mini) DropPinStatusText.Text = text;
            return true;
        }
        catch (Exception ex)
        {
            MapPinsBox.IsChecked = false; MapCrossBox.IsChecked = false; MapPinsMiniBox.IsChecked = false;
            MapWatchStatusText.Text = "Not possible: " + ex.Message; DropPinStatusText.Text = "Big map not possible: " + ex.Message;
            return false;
        }
    }

    private readonly Dictionary<string, int> _pinKinds = new(StringComparer.Ordinal);
    private static int PinKindFor(string monsterClass) => monsterClass switch { "SuperBoss" or "Boss" or "Quest" => 7, "Hero" => 2, "Champion" => 4, "Common" => 1, _ => 0 };

    /// <summary>Sends the current monster pins to the module (called when the pins change while drawing is on).</summary>
    private readonly SemaphoreSlim _pinSyncGate = new(1, 1);

    private async Task SyncBigMapPinsAsync()
    {
        await _pinSyncGate.WaitAsync(_lifetime.Token);   // two syncs at once could deliver the older list last (cleared pins coming back)
        try { await SyncBigMapPinsCoreAsync(); }
        finally { _pinSyncGate.Release(); }
    }

    private async Task SyncBigMapPinsCoreAsync()
    {
        var all = _monsterPins.Select(m => (X: m.WorldX, Z: m.WorldZ, Kind: _pinKinds.GetValueOrDefault(m.RecordPath, 0), Name: m.DisplayName))
            .Concat(_collectiblePins.Select(c => (X: c.X, Z: c.Z, Kind: c.Kind, Name: (string?)c.Name)))
            .Concat(EntrancePinsBox.IsChecked == true ? _entrancePins.Select(c => (X: c.X, Z: c.Z, Kind: 9, Name: (string?)c.Name)) : []).ToList();
        var shown = _pinFilter.Length == 0 ? all : all.Where(p => p.Name?.Contains(_pinFilter, StringComparison.CurrentCultureIgnoreCase) == true).ToList();
        await GameBridgeClient.SetMapPinsAsync(shown, _lifetime.Token);
        if (PinFilterStatusText is not null) PinFilterStatusText.Text = _pinFilter.Length == 0 ? "" : $"{shown.Count} of {all.Count} pins match \"{_pinFilter}\".";
    }

    // the list of pin names changed: send it when the pins are on the big map (otherwise it is sent when they are switched on)
    private async void MapPinNamesChanged(object? sender, Avalonia.Controls.SelectionChangedEventArgs e)
    {
        // SelectionChanged fires while the window is being built, when the named controls are not assigned yet
        if (MapPinNamesBox is null || MapPinsBox is null || MapPinsMiniBox is null || !MapPinNamesBox.IsLoaded || _profileApplying || !_viewModel.IsConnected || (MapPinsBox.IsChecked != true && MapPinsMiniBox.IsChecked != true)) return;
        try { await GameBridgeClient.SetMapPinNamesAsync(Math.Max(0, MapPinNamesBox.SelectedIndex), _lifetime.Token); DropPinStatusText.Text = "Pin names: " + new[] { "off", "next to the mouse pointer", "always" }[Math.Clamp(MapPinNamesBox.SelectedIndex, 0, 2)] + ". Open the big map (M)."; }
        catch (Exception ex) { DropPinStatusText.Text = "Pin names not changed: " + ex.Message; }
    }
}
