using Avalonia.Interactivity;
using GrimDawnCompanion.Core;

namespace GrimDawnCompanion.App;

// Entrances on the minimap and the outline map: every door, cave mouth, trapdoor, ladder and boat that loads another level (the objects of the class DungeonEntrance), from the placements in the game's world maps.
// Read once from the game files into a small file in the app's data folder, then from that file.
public partial class MainWindow
{
    private List<(float X, float Z, string Name)> _entrancePins = [];
    private bool _entrancesLoaded, _entrancesBusy;

    private async void EntrancePinsChanged(object sender, RoutedEventArgs e)
    {
        if (_entrancesBusy) { EntrancePinsBox.IsChecked = !(EntrancePinsBox.IsChecked == true); return; }
        _entrancesBusy = true;
        try
        {
            if (EntrancePinsBox.IsChecked == true)
            {
                if (_game is null) throw new InvalidOperationException("The game is not set up yet.");
                if (!_entrancesLoaded) { CollectStatusText.Text = "Reading the entrances of the game maps …"; var generation = _catalogGeneration; _entrancePins = await LoadEntrancePlacementsAsync(); _entrancesLoaded = generation == _catalogGeneration; }   // a rebuild meanwhile: used now, read again next time
                if (MapPinsMiniBox.IsChecked != true) MapPinsMiniBox.IsChecked = true;   // the entrances show where the pins show on the minimap and the outline map
                if (!await MapDrawChangedAsync()) { EntrancePinsBox.IsChecked = false; return; }   // the status already says why
                CollectStatusText.Text = $"{_entrancePins.Count} entrances, exits and boats are marked on the minimap and the outline map (white-blue squares; the name shows next to the mouse pointer). Colour and size: Navigation > Transparent Map > Pins on the maps.";
            }
            else if (PinsOnAnyMap) { await SyncBigMapPinsAsync(); CollectStatusText.Text = "Entrances are not marked any more."; }
        }
        catch (Exception ex) { EntrancePinsBox.IsChecked = false; CollectStatusText.Text = "Could not mark the entrances: " + ex.Message; }
        finally { _entrancesBusy = false; }
    }

    private async Task<List<(float X, float Z, string Name)>> LoadEntrancePlacementsAsync()
    {
        var path = Path.Combine(CompanionDataPaths.DirectoryPath, "entrance-placements.tsv");
        var stampPath = path + ".stamp"; var stamp = MonsterPlacementStore.Stamp(_game!);
        if (File.Exists(path) && !(File.Exists(stampPath) && File.ReadAllText(stampPath) == stamp)) File.Delete(path);   // a game update moved things: read the maps again
        if (!File.Exists(path))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp"; var game = _game!;
            // on a thread of its own: reading the maps takes about a minute and the window must keep answering (the assists run out otherwise)
            await Task.Run(() => WorldMarkerCatalogService.DumpEntrancePlacementsAsync(game, temp, EntranceRecords.Paths, text => Avalonia.Threading.Dispatcher.UIThread.Post(() => CollectStatusText.Text = text)));
            File.Move(temp, path, overwrite: true);
            File.WriteAllText(stampPath, stamp);
        }
        var result = new List<(float X, float Z, string Name)>(); var seen = new HashSet<(int, int)>();
        foreach (var line in await File.ReadAllLinesAsync(path, _lifetime.Token))
        {
            var f = line.Split('\t');   // archive, level, category, record, x, y, z
            if (f.Length < 7 || f[2] != "Dungeon Entrance") continue;
            if (!float.TryParse(f[4], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var x) ||
                !float.TryParse(f[6], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var z)) continue;
            if (seen.Add(((int)MathF.Round(x / 2f), (int)MathF.Round(z / 2f)))) result.Add((x, z, EntranceRecords.Label(f[3])));   // a door often has a frame and a glow at the same spot: one pin
        }
        return result;
    }
}
