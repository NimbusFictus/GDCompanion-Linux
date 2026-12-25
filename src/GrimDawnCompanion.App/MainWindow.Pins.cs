using Avalonia.Controls;
using Avalonia.Interactivity;
using GrimDawnCompanion.Core;

namespace GrimDawnCompanion.App;

public partial class MainWindow
{
    private MonsterLocator? _monsterLocator;
    private int _catalogGeneration;   // counts the catalog rebuilds: a read that started before one must not put its (old) result back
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
        _collectiblePins = [];
        _pinKinds.Clear();
        if ((MapPinsBox?.IsChecked == true || MapPinsMiniBox?.IsChecked == true)) _ = SyncBigMapPinsAsync();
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
            var locator = _monsterLocator;
            if (locator is null)
            {
                DropPinStatusText.Text = "Reading the game maps once (about a minute)…";
                // on a thread of its own: the first read of the game maps takes about a minute and the window must keep answering (the assists need renewing every few seconds)
                var game = _game; var proxyNodes = _document.ProxyNodes; var token = _lifetime.Token; var generation = _catalogGeneration;
                locator = await Task.Run(async () =>
                {
                    var placements = await MonsterPlacementStore.LoadOrBuildAsync(game, text => Avalonia.Threading.Dispatcher.UIThread.Post(() => DropPinStatusText.Text = text), token);
                    return new MonsterLocator(placements, proxyNodes);
                });
                if (generation == _catalogGeneration) _monsterLocator = locator;   // the catalog was rebuilt meanwhile: use it once, do not keep it
            }
            var markers = new List<WorldMarkerRecord>(); var without = new List<string>(); var likely = 0; var possible = 0;
            foreach (var monster in monsters) _pinKinds[monster.RecordPath] = PinKindFor(monster.Class);
            foreach (var monster in monsters)
            {
                var spots = locator.Find(monster.RecordPath);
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
            string nearest = "";
            if (_viewModel.IsConnected && markers.Count > 0)
            {
                try
                {
                    var me = await _bridge.GetPlayerPositionAsync(_lifetime.Token);
                    var top = markers.Select(m => (m.DisplayName, D: Math.Sqrt(Math.Pow(m.WorldX - me.X, 2) + Math.Pow(m.WorldZ - me.Z, 2)))).GroupBy(x => x.DisplayName).Select(g => g.OrderBy(x => x.D).First()).OrderBy(x => x.D).Take(4).ToList();
                    nearest = " Nearest to you: " + string.Join("; ", top.Select(t => $"{t.DisplayName} {t.D:0} units")) + ".";
                }
                catch (Exception) { }
            }

            if ((MapPinsBox?.IsChecked == true || MapPinsMiniBox?.IsChecked == true)) { try { await SyncBigMapPinsAsync(); } catch (Exception) { } }
            DropPinStatusText.Text = $"Pinned {what}: {markers.Count} positions ({likely} where the monster is expected, {possible} possible spawn areas)." +
                (without.Count > 0 ? $" No map position known for: {string.Join(", ", without.Take(6))}{(without.Count > 6 ? $" and {without.Count - 6} more" : "")}." : "") +
                nearest + (_viewModel.NavigationActive ? " The radar shows the ones near you." : " Switch on the In-Game Radar in Navigation to see them.");
        }
        catch (Exception ex) { DropPinStatusText.Text = "Could not read the positions: " + ex.Message; }
        finally { _pinBusy = false; }
    }

    /// <summary>The name shown for a placed monster or spawn group: the monster's name, or for a group the monsters it can spawn (the file name when the catalog knows none of them).</summary>
    private string PinLabelFor(Placement p)
    {
        if (p.Kind == "Monster") return _viewModel.MonsterNameOf(p.Record) ?? Path.GetFileNameWithoutExtension(p.Record);
        var records = _monsterLocator?.GroupMonsters(p.Record, 4, out var more) ?? [];
        var names = records.Select(r => _viewModel.MonsterNameOf(r)).Where(n => !string.IsNullOrEmpty(n)).Distinct().ToList();
        if (names.Count == 0) return "Spawn group: " + Path.GetFileNameWithoutExtension(p.Record);
        var text = string.Join(" / ", names);
        return text.Length > 36 ? text[..33] + "..." : text;
    }

    /// <summary>Test helper: pins every monster and spawn group placement within 120 world units of the player, so the pins can be checked on the radar and the big map without choosing an item.</summary>
    private async void PinNearMe(object sender, RoutedEventArgs e)
    {
        if (_pinBusy) return;
        if (_game is null || _document is null) { DropPinStatusText.Text = "The game or the catalog is not loaded."; return; }
        if (!_viewModel.IsConnected) { DropPinStatusText.Text = "Connect to the game first."; return; }
        _pinBusy = true;
        try
        {
            var locator = _monsterLocator;
            if (locator is null)
            {
                DropPinStatusText.Text = "Reading the game maps once (about a minute)…";
                // on a thread of its own: the first read of the game maps takes about a minute and the window must keep answering (the assists need renewing every few seconds)
                var game = _game; var proxyNodes = _document.ProxyNodes; var token = _lifetime.Token; var generation = _catalogGeneration;
                locator = await Task.Run(async () =>
                {
                    var placements = await MonsterPlacementStore.LoadOrBuildAsync(game, text => Avalonia.Threading.Dispatcher.UIThread.Post(() => DropPinStatusText.Text = text), token);
                    return new MonsterLocator(placements, proxyNodes);
                });
                if (generation == _catalogGeneration) _monsterLocator = locator;   // the catalog was rebuilt meanwhile: use it once, do not keep it
            }
            var player = await _bridge.GetPlayerPositionAsync(_lifetime.Token);
            const double radius = 120;
            var near = locator.All.Where(p => Math.Abs(p.X - player.X) < radius && Math.Abs(p.Z - player.Z) < radius && Math.Sqrt(Math.Pow(p.X - player.X, 2) + Math.Pow(p.Z - player.Z, 2)) < radius)
                .DistinctBy(p => (MathF.Round(p.X), MathF.Round(p.Z))).Take(150).ToList();
            foreach (var p in near) _pinKinds[p.Record] = p.Kind == "Monster" && _viewModel.MonsterClassOf(p.Record) is { } cls ? PinKindFor(cls) : 0;   // the colour kind of what the pin stands for
            _monsterPins = near.Select(p => new WorldMarkerRecord($"near|{p.Record}|{p.X:0.#}|{p.Z:0.#}", "Pinned Monster", p.Record, p.Level, p.X, p.Y, p.Z, null,
                PinLabelFor(p), null, null, null, p.Kind != "Monster")).ToList();
            _nativeRadarSubmitted = false;
            if ((MapPinsBox?.IsChecked == true || MapPinsMiniBox?.IsChecked == true)) { try { await SyncBigMapPinsAsync(); } catch (Exception) { } }
            DropPinStatusText.Text = $"Pinned {_monsterPins.Count} monster and spawn-group positions within {radius:0} units of you (test). Look at the radar; for the big map tick the box in Database > Drop Catalog.";
        }
        catch (Exception ex) { DropPinStatusText.Text = "Could not do that: " + ex.Message; }
        finally { _pinBusy = false; }
    }
}
