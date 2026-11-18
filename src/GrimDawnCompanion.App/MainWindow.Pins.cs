using Avalonia.Controls;
using Avalonia.Interactivity;
using GrimDawnCompanion.Core;

namespace GrimDawnCompanion.App;

public partial class MainWindow
{
    private MonsterLocator? _monsterLocator;
    private List<WorldMarkerRecord> _monsterPins = [];
    private bool _pinBusy;

    private IEnumerable<DropIndex.DropMonster> SelectedDropMonsters() =>
        new[] { DropBossList, DropHeroList, DropChampionList, DropRegularList }.Where(l => l is not null)
            .SelectMany(l => l.SelectedItems?.OfType<DropIndex.DropMonster>() ?? []);

    private async void PinSelectedMonsters(object sender, RoutedEventArgs e) => await PinMonstersAsync(SelectedDropMonsters().ToList(), "selected monsters");
    private async void PinAllBossesAndHeroes(object sender, RoutedEventArgs e) =>
        await PinMonstersAsync(_viewModel.DropBosses.Concat(_viewModel.DropHeroes).ToList(), "all bosses and heroes of this item");

    private void ClearMonsterPins(object sender, RoutedEventArgs e)
    {
        _monsterPins = [];
        if (MapPinsBox?.IsChecked == true) _ = SyncBigMapPinsAsync();
        DropPinStatusText.Text = "Pins cleared. The radar loses them within a few seconds.";
        _nativeRadarSubmitted = false;   // forces the next radar update to send the frame without the pins
    }

    private async Task PinMonstersAsync(List<DropIndex.DropMonster> monsters, string what)
    {
        if (_pinBusy) return;
        if (monsters.Count == 0) { DropPinStatusText.Text = "Nothing selected."; return; }
        if (_game is null || _document is null) { DropPinStatusText.Text = "The game or the catalog is not loaded."; return; }
        _pinBusy = true;
        try
        {
            if (_monsterLocator is null)
            {
                DropPinStatusText.Text = "Reading the game maps once (about a minute)…";
                var placements = await MonsterPlacementStore.LoadOrBuildAsync(_game, text => Avalonia.Threading.Dispatcher.UIThread.Post(() => DropPinStatusText.Text = text), _lifetime.Token);
                _monsterLocator = new MonsterLocator(placements, _document.ProxyNodes);
            }
            var markers = new List<WorldMarkerRecord>(); var without = new List<string>(); var likely = 0; var possible = 0;
            foreach (var monster in monsters)
            {
                var spots = _monsterLocator.Find(monster.RecordPath);
                if (spots.Count == 0) { without.Add(monster.Name); continue; }
                foreach (var spot in spots.DistinctBy(s => (s.Placement.Level, MathF.Round(s.Placement.X), MathF.Round(s.Placement.Z))))
                {
                    markers.Add(new WorldMarkerRecord($"pin|{monster.RecordPath}|{spot.Placement.Level}|{spot.Placement.X:0.#}|{spot.Placement.Z:0.#}", "Pinned Monster", monster.RecordPath,
                        spot.Placement.Level, spot.Placement.X, spot.Placement.Y, spot.Placement.Z, null, monster.Name, null, null, null, !spot.IsLikely));
                    if (spot.IsLikely) likely++; else possible++;
                }
            }
            _monsterPins = markers;
            _nativeRadarSubmitted = false;
            if (MapPinsBox?.IsChecked == true) { try { await SyncBigMapPinsAsync(); } catch (Exception) { } }
            DropPinStatusText.Text = $"Pinned {what}: {markers.Count} positions ({likely} where the monster is expected, {possible} possible spawn areas)." +
                (without.Count > 0 ? $" No map position known for: {string.Join(", ", without.Take(6))}{(without.Count > 6 ? $" and {without.Count - 6} more" : "")}." : "") +
                (_viewModel.NavigationActive ? " The radar shows the ones near you." : " Switch on the In-Game Radar in Navigation to see them.");
        }
        catch (Exception ex) { DropPinStatusText.Text = "Could not read the positions: " + ex.Message; }
        finally { _pinBusy = false; }
    }
}
