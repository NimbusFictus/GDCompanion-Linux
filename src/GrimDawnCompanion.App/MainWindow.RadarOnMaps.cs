using Avalonia.Interactivity;
using GrimDawnCompanion.Core;

namespace GrimDawnCompanion.App;

// The In-Game Radar on the outline map (goal 1.34): the radar draws its markers inside the game's minimap, which the outline map replaces. So the markers the radar would show (quest objectives and points of interest, chosen by the same
// quest and point-of-interest filters) are also sent to the module as world positions and drawn on the outline map. In N mode 1 and 2 the radar draws itself, as before.
public partial class MainWindow
{
    private bool _navigationCatalogFailed;
    private bool _extStopping;   // set while the module is being unloaded (disconnect, close), cleared by the next connect
    private bool _radarPinsSent; private string _radarPinsKey = "";   // the list last sent: an unchanged list is not sent again (the radar updates about ten times a second)

    private async Task SendRadarPinsAsync(WorldPosition player, IEnumerable<WorldMarkerRecord> liveMarkers)
    {
        try
        {
            if (_navigationCatalog is null) return;
            var selected = NavigationOverlayProjection.Build(player, _navigationCatalog.Markers.Concat(liveMarkers), _activeQuestPaths,
                NavigationQuestBox.IsChecked == true, NavigationPoiBox.IsChecked == true, NavigationCatalogRange,
                _currentLevelPath, null, _questNavigationState, _settings.EnabledPoiTypes);
            var pins = selected.Select(p => p.Marker).Select(m => (X: m.WorldX, Z: m.WorldZ, Kind: RadarPinKind(m.Category),
                Name: (string?)(m.Category == "Quest Objective" ? "Quest: " + (m.DisplayName ?? "objective") : (m.DisplayName is { Length: > 0 } n ? $"{m.Category}: {n}" : m.Category)))).ToList();
            if (!_viewModel.NavigationActive || RadarOnMapsBox.IsChecked != true || _extStopping) return;   // switched off while the list was being built, or the module is being unloaded
            var key = string.Join("|", pins.Select(p => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{p.X:0.#}/{p.Z:0.#}/{p.Kind}/{p.Name}")));
            if (_radarPinsSent && key == _radarPinsKey) return;
            await _bridge.SetMapRadarPinsAsync(AppContext.BaseDirectory, pins, _lifetime.Token);
            _radarPinsSent = true;   // the module has the list now: from here on a clear really has to be sent
            if (!_viewModel.NavigationActive || RadarOnMapsBox.IsChecked != true || _extStopping) { await ClearRadarPinsAsync(); return; }   // switched off while it was being sent
            _radarPinsKey = key;   // only after success: a failed update is sent again with the next radar update
        }
        catch (Exception) { /* the outline map is a convenience: a failed update is tried again with the next radar update */ }
    }

    // quest objectives get kind 12, shrines, lore notes and rift gates the kinds of the pins for those, every other point of interest kind 13
    private static int RadarPinKind(string category) => category switch
    {
        "Quest Objective" => 12, "Devotion Shrine" => 8, "Lore Note" => 10, "Riftgate" or "Travel Utility" => 11, _ => 13,
    };

    private async Task ClearRadarPinsAsync()
    {
        if (!_radarPinsSent) return;
        _radarPinsSent = false; _radarPinsKey = "";
        // a busy module does not answer the first PING: try again a few times (the clear must not be lost when the box is unticked or the module stays loaded after a failed SHUTDOWN); it only pings, it never loads the module
        for (var attempt = 0; attempt < 4; attempt++)
        {
            try { if (!_bridge.IsConnected || !_bridge.IsGameProcessRunning || await _bridge.SetMapRadarPinsAsync(AppContext.BaseDirectory, [], CancellationToken.None, loadIfNeeded: false)) return; } catch (Exception) { return; }
            await Task.Delay(400);
        }
    }

    private async void RadarOnMapsChanged(object sender, RoutedEventArgs e)
    {
        if (RadarOnMapsBox.IsChecked != true) await ClearRadarPinsAsync();
        else _radarPinsSent = false;   // the next radar update sends the markers
    }
}
