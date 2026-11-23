using Avalonia.Interactivity;
using GrimDawnCompanion.Core;

namespace GrimDawnCompanion.App;

// Pins for what the loaded character has not found yet (goal 1.32): devotion shrines, rift gates and lore notes. Where they are comes from the game's world maps (the same data as the checklist);
// what the character has comes from its save file. One-shot chests are not included: the character file only says that a chest token is set, not which chest it belongs to.
public partial class MainWindow
{
    private List<(float X, float Z, int Kind, string Name)> _collectiblePins = [];

    private async void PinCollectibles(object sender, RoutedEventArgs e) => await PinCollectiblesAsync();

    private async Task PinCollectiblesAsync()
    {
        if (_pinBusy) return;
        if (_game is null) { CollectStatusText.Text = "The game is not set up yet."; return; }
        if (!_viewModel.IsConnected) { CollectStatusText.Text = "Connect to the game and load a character first."; return; }
        if (!_bridge.SupportsPersistentBookmarks) { CollectStatusText.Text = "Reconnect with this build: reading which character is loaded needs the current bridge."; return; }
        _pinBusy = true;
        try
        {
            CollectStatusText.Text = "Reading the loaded character …";
            var capture = await _bridge.ReadBookmarkLocationAsync(_lifetime.Token);
            var name = capture.Location.CharacterName; var difficulty = (int)Math.Min(2u, capture.Location.Difficulty);
            var folders = await Task.Run(() => CharacterBackup.AllCharacters(_bridge.WinePrefix).Where(c => string.Equals(c.Name, name, StringComparison.Ordinal)).ToList());
            var folder = folders.Select(c => c.Folder).OrderByDescending(f => File.Exists(Path.Combine(f, "player.gdc")) ? File.GetLastWriteTimeUtc(Path.Combine(f, "player.gdc")) : DateTime.MinValue).FirstOrDefault();
            if (folder is null) { CollectStatusText.Text = $"No saved character named {name} was found."; return; }
            var save = await Task.Run(() => PlayerSaveReader.Read(Path.Combine(folder, "player.gdc")));
            var root = _game.RootDirectory;
            var pins = new List<(float X, float Z, int Kind, string Name)>();
            var shrineCount = 0; var riftCount = 0; var loreCount = 0; var elsewhere = 0;
            var family = LevelFamily(capture.Location.Region);   // the area the character is in (empty = unknown: nothing is left out)
            bool Here(string? level) { if (family.Length == 0 || LevelFamily(level) == family) return true; elsewhere++; return false; }
            if (CollectShrinesBox.IsChecked == true)
            {
                CollectStatusText.Text = "Reading the shrines of the game maps …";
                _shrines ??= await Task.Run(() => WorldMarkerCatalogService.ReadDevotionShrines(root));
                var seen = save.ShrineLists[difficulty * 2].Concat(save.ShrineLists[difficulty * 2 + 1]).ToHashSet();
                foreach (var s in _shrines.Where(s => !seen.Contains(s.IdHex)).DistinctBy(s => s.IdHex).Where(s => Here(s.LevelName))) { pins.Add((s.X, s.Z, 8, ShrineLabel(s))); shrineCount++; }
            }
            if (CollectRiftsBox.IsChecked == true)
            {
                CollectStatusText.Text = "Reading the rift gates of the game maps …";
                _riftGates ??= await Task.Run(() => WorldMarkerCatalogService.ReadRiftGates(root));
                var active = save.ActivatedRiftGates;
                foreach (var g in _riftGates.Where(g => !active.Contains(g.IdHex)).DistinctBy(g => g.IdHex).Where(g => Here(g.LevelName))) { pins.Add((g.X, g.Z, 11, "Rift gate: " + GateLabel(g))); riftCount++; }
            }
            if (CollectLoreBox.IsChecked == true)
            {
                var placements = await LoadLorePlacementsAsync();
                var loreItems = _viewModel.Items.Where(i => i.RecordPath.Contains("/loreobjects/", StringComparison.OrdinalIgnoreCase)).Select(i => (i.RecordPath, i.Name)).ToList();   // a copy: the list belongs to the window
                var names = await Task.Run(() => loreItems.GroupBy(i => i.RecordPath.Replace('\\', '/').ToLowerInvariant()).ToDictionary(g => g.Key, g => g.First().Name));
                foreach (var l in placements.Where(l => !save.LoreNotes.Contains(l.Record) && Here(l.Level)))
                {
                    pins.Add((l.X, l.Z, 10, "Note: " + (names.GetValueOrDefault(l.Record) ?? Path.GetFileNameWithoutExtension(l.Record)))); loreCount++;
                }
            }
            _collectiblePins = pins;
            if (!PinsOnAnyMap) { MapPinsBox.IsChecked = true; if (!await MapDrawChangedAsync()) return; }   // the status already says why
            else await SyncBigMapPinsAsync();
            var diffName = new[] { "Normal", "Elite", "Ultimate" }[difficulty];
            CollectStatusText.Text = $"{name} ({diffName}): pinned {shrineCount} devotion shrines, {riftCount} rift gates and {loreCount} lore notes that this character has not found yet." +
                (elsewhere > 0 ? $" {elsewhere} more lie in other map areas than the one you are in and are left out (the base game and the expansions use the same coordinates, so a pin only fits the area it belongs to). Tip: go to another area and press the button again to pin what lies there." : "") + (pins.Count == 0 ? " Nothing to pin here (or no kind ticked)." : "") + " The pins show on the maps where the pin switches above are on; the colours and the filter are in Navigation > Transparent Map.";
        }
        catch (Exception ex) { CollectStatusText.Text = "Could not pin the collectibles: " + ex.Message; }
        finally { _pinBusy = false; }
    }

    private sealed record LorePlacement(string Record, float X, float Z, string Level);

    /// <summary>The map area a level belongs to: the file name without its number (Levels/Region0A004.lvl -> region0a). The game maps of the base game and the expansions reuse the same coordinates, so a pin only counts where it lies in the same area as the loaded character.</summary>
    private static string LevelFamily(string? levelPath)
    {
        var name = Path.GetFileNameWithoutExtension((levelPath ?? "").Replace('\\', '/')).ToLowerInvariant();
        return name.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9');
    }

    /// <summary>Where the lore notes lie in the world: read once from the game maps into a small file in the app's data folder, then from that file.</summary>
    private async Task<List<LorePlacement>> LoadLorePlacementsAsync()
    {
        var path = Path.Combine(CompanionDataPaths.DirectoryPath, "collectible-placements.tsv");
        var stampPath = path + ".stamp"; var stamp = MonsterPlacementStore.Stamp(_game!);
        if (File.Exists(path) && !(File.Exists(stampPath) && File.ReadAllText(stampPath) == stamp)) File.Delete(path);   // a game update moved things: read the maps again
        if (!File.Exists(path))
        {
            CollectStatusText.Text = "Reading the game maps once (about a minute) …";
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            // on a thread of its own: reading the game maps takes about a minute and the window must keep answering, or the assists (which have to be renewed every few seconds) run out (test133 did it on the window's thread)
            var game = _game!;
            await Task.Run(() => WorldMarkerCatalogService.DumpCollectiblesAsync(game, temp, text => Avalonia.Threading.Dispatcher.UIThread.Post(() => CollectStatusText.Text = text)));
            File.Move(temp, path, overwrite: true);
            File.WriteAllText(stampPath, stamp);
        }
        var result = new List<LorePlacement>(); var seen = new HashSet<(string, int, int)>();
        foreach (var line in await File.ReadAllLinesAsync(path, _lifetime.Token))
        {
            var f = line.Split('\t');   // archive, level, category, record, entity_id, x, y, z
            if (f.Length < 8 || f[2] != "Lore Note") continue;
            if (!float.TryParse(f[5], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var x) ||
                !float.TryParse(f[7], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var z)) continue;
            var record = f[3].Replace('\\', '/').ToLowerInvariant();
            if (seen.Add((record, (int)MathF.Round(x), (int)MathF.Round(z)))) result.Add(new LorePlacement(record, x, z, f[1]));
        }
        return result;
    }
}
