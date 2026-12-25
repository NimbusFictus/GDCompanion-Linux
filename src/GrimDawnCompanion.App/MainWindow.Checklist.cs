using Avalonia.Controls;
using Avalonia.Interactivity;
using GrimDawnCompanion.Core;

namespace GrimDawnCompanion.App;

// Collection checklist (goal 1.20): what the game has (lore notes from the item catalog, devotion shrines from the index of the world maps) against what a saved character has (player.gdc).
public partial class MainWindow
{
    private enum CheckState { Missing, Found, Restored }
    private sealed record ChecklistRow(string Title, string Detail, CheckState State, string Display);

    private List<(string Name, string Folder)> _checklistCharacters = new();
    private List<ChecklistRow> _checklistRows = new();
    private IReadOnlyList<MapObject>? _shrines;
    private IReadOnlyList<MapObject>? _riftGates;
    private bool _checklistLoading;
    private IReadOnlyList<QuestTokenRecord>? _chestTokens;
    private static readonly string[] ChecklistTypes = { "Lore notes", "Devotion shrines", "One-shot chests", "Blueprints", "Rift gates" };
    private static readonly string[] ChecklistTabTypes = { "Lore Notes", "Devotion Shrines", "One-Shot Chests", "Blueprints", "Rift Gates" };   // tab headers in the order of ChecklistTypes
    private static readonly string[] ChecklistDifficulties = { "Normal", "Elite", "Ultimate" };

    private async Task ActivateChecklistAsync(string tab)
    {
        if (ChecklistTypeBox.ItemCount == 0)
        {
            ChecklistTypeBox.ItemsSource = ChecklistTypes;
            ChecklistDifficultyBox.ItemsSource = ChecklistDifficulties; ChecklistDifficultyBox.SelectedIndex = 2;
        }
        // the state filter fits the tab: restored and found-only exist for the devotion shrines only
        var states = tab == "Devotion Shrines" ? new[] { "All", "Restored", "Found only", "Missing" }
            : new[] { "All", tab switch { "Blueprints" => "Learned", "One-Shot Chests" => "Opened", "Rift Gates" => "Activated", _ => "Found" }, "Missing" };
        if (ChecklistStateBox.ItemsSource is not string[] current || !current.SequenceEqual(states)) { ChecklistStateBox.ItemsSource = states; ChecklistStateBox.SelectedIndex = 0; }
        var want = Array.FindIndex(ChecklistTabTypes, name => name == tab);
        if (want >= 0) ChecklistTypeBox.SelectedIndex = want;   // the tab is the type; changing it reads the checklist by itself
        await LoadChecklistAsync();
    }

    // Places by name instead of record ids: the zone of the rift gate's map entry, the journal name of the shrine with the zone in brackets when it differs (needs a catalog of schema 20)
    private string ZoneOf(MapObject o) => _viewModel.PlaceName(o.MapRecord) is { } zone ? PlaceNames.ZoneLabel(zone) : "";

    private string GateLabel(MapObject g) =>
        ZoneOf(g) is { Length: > 0 } zone ? zone : Tail(g.RecordPath).Replace("riftgate", "").Replace(".dbr", "").Replace('_', ' ').Trim().ToUpperInvariant();

    private string ShrineLabel(MapObject s)
    {
        var name = _viewModel.PlaceName(s.RecordPath);
        var zone = ZoneOf(s);
        var id = Tail(s.RecordPath).Replace("devotionshrine", "").Replace(".dbr", "").ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(name) || name.Trim('?').Length == 0) return zone.Length > 0 ? $"Shrine {id} ({zone})" : "Shrine " + id;   // no name in the game text
        return zone.Length > 0 && !string.Equals(zone, name, StringComparison.OrdinalIgnoreCase) ? $"{name} ({zone})" : name;
    }

    private async void RefreshChecklistClick(object sender, RoutedEventArgs e) => await LoadChecklistAsync();

    private async Task LoadChecklistAsync()
    {
        if (_checklistLoading) return;
        _checklistLoading = true;
        try
        {
            var keep = ChecklistCharacterBox.SelectedItem as string;
            _checklistCharacters = await Task.Run(() => CharacterBackup.AllCharacters(_bridge.WinePrefix).ToList());
            ChecklistCharacterBox.SelectionChanged -= ChecklistSelectionChanged;
            ChecklistCharacterBox.ItemsSource = _checklistCharacters.Select(c => c.Name).ToList();
            ChecklistCharacterBox.SelectedIndex = Math.Max(0, _checklistCharacters.FindIndex(c => c.Name == keep));
            ChecklistCharacterBox.SelectionChanged += ChecklistSelectionChanged;
            if (_checklistCharacters.Count == 0) { ChecklistStatusText.Text = "No saved character found."; ChecklistList.ItemsSource = null; ChecklistSummaryText.Text = ""; return; }
            await ReadSelectedChecklistAsync();
        }
        catch (Exception ex) { ChecklistStatusText.Text = "The checklist could not be built: " + ex.Message; }
        finally { _checklistLoading = false; }
    }

    /// <summary>Reads until the selection stayed the same during the read: a tab change while the first data loads must not show the old list under the new title.</summary>
    private async Task ReadSelectedChecklistAsync()
    {
        while (true)
        {
            var before = (ChecklistTypeBox.SelectedIndex, ChecklistCharacterBox.SelectedIndex, ChecklistDifficultyBox.SelectedIndex);
            await ReadChecklistAsync();
            if (before == (ChecklistTypeBox.SelectedIndex, ChecklistCharacterBox.SelectedIndex, ChecklistDifficultyBox.SelectedIndex)) return;
        }
    }

    private async void ChecklistSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_checklistLoading) return;
        if (sender == ChecklistTypeBox || sender == ChecklistCharacterBox || sender == ChecklistDifficultyBox)
        {
            _checklistLoading = true;
            try { await ReadSelectedChecklistAsync(); } finally { _checklistLoading = false; }
        }
        else ApplyChecklistFilter();
    }

    private void ChecklistSearchChanged(object? sender, TextChangedEventArgs e) { if (_checklistRows.Count > 0) ApplyChecklistFilter(); }

    private static readonly string[] ChestWords = { "aurora", "springs", "bastion", "of", "chaos", "beronath", "bucket", "burning", "depths", "burrwitch", "rat", "den", "village", "cave", "foothills", "cultist", "summoner", "darius", "depraved", "sanctuary", "dermapteran", "desert", "dranghoul", "roguelike", "dread", "wastes", "factory", "final", "boss", "fleshshaper", "frozen", "gloomwald", "stash", "hallowed", "hill", "hidden", "wealth", "homestead", "conflagration", "hot", "jagged", "waste", "korvaak", "kraken", "lab", "spider", "lower", "crossing", "malmouth", "mine", "rover", "necropolis", "obsidian", "throne", "port", "valbury", "riggs", "ruins", "broken", "hills", "flooded", "passage", "sacrifice", "side", "area", "temple", "tomb", "heretic", "ugden", "bog", "verdant", "valley", "void", "edge", "volcanic", "warden", "wasp", "nest", "the", "gdx" };

    /// <summary>DUNGEONCHESTGDX2_TOMBOFHERETIC -> "Tomb of Heretic": the token has no spaces, so the name is cut into known words (greedy); what does not fit stays as it is.</summary>
    private static string ChestName(string token)
    {
        var tail = token.Contains('_') ? token[(token.IndexOf('_') + 1)..] : token;
        var word = tail.ToLowerInvariant();
        var parts = new List<string>();
        var i = 0;
        while (i < word.Length)
        {
            var best = ChestWords.Where(w => string.CompareOrdinal(word, i, w, 0, w.Length) == 0).OrderByDescending(w => w.Length).FirstOrDefault();
            if (best is null) { parts.Add(word[i].ToString()); i++; continue; }
            parts.Add(best); i += best.Length;
        }
        var merged = new List<string>();
        foreach (var p in parts)
            if (merged.Count > 0 && (p.Length == 1 && merged[^1].Length < 3 || p.All(char.IsDigit) && merged[^1].All(char.IsDigit))) merged[^1] += p; else merged.Add(p);
        var text = string.Join(" ", merged);
        return System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(text).Replace(" Of ", " of ");
    }

    private static string Tail(string path) => path.Replace('\\', '/').Split('/').Last();

    private async Task ReadChecklistAsync()
    {
        _checklistRows = new();
        ChecklistDifficultyBox.IsVisible = ChecklistTypeBox.SelectedIndex is 1 or 2;
        var index = ChecklistCharacterBox.SelectedIndex;
        if (index < 0 || index >= _checklistCharacters.Count) return;
        var file = Path.Combine(_checklistCharacters[index].Folder, "player.gdc");
        try
        {
            var save = await Task.Run(() => PlayerSaveReader.Read(file));
            if (ChecklistTypeBox.SelectedIndex == 0)
            {
                var notes = _viewModel.Items.Where(i => i.RecordPath.Contains("/loreobjects/", StringComparison.OrdinalIgnoreCase)).ToList();
                if (notes.Count == 0) { ChecklistStatusText.Text = "The item catalog is not loaded yet (or has no lore notes). Open Item Catalog once and try again."; ChecklistList.ItemsSource = null; ChecklistSummaryText.Text = ""; return; }
                _checklistRows = notes.Select(n => new ChecklistRow(n.Name, n.Source, save.LoreNotes.Contains(n.RecordPath.Replace('\\', '/').ToLowerInvariant()) ? CheckState.Found : CheckState.Missing, "")).ToList();
                var unknown = save.LoreNotes.Count(f => !notes.Any(n => string.Equals(n.RecordPath.Replace('\\', '/'), f, StringComparison.OrdinalIgnoreCase)));
                ChecklistStatusText.Text = $"Read {file}" + (unknown > 0 ? $"\n{unknown} lore note(s) of the character are not in the catalog (another game version or a mod)." : "");
            }
            else if (ChecklistTypeBox.SelectedIndex == 4)
            {
                var root = _game?.RootDirectory;
                if (string.IsNullOrEmpty(root)) { ChecklistStatusText.Text = "The game folder is not known yet. Select it in Settings."; return; }
                ChecklistStatusText.Text = "Reading the rift gates of the game maps …";
                _riftGates ??= await Task.Run(() => WorldMarkerCatalogService.ReadRiftGates(root));
                var activatedGates = save.ActivatedRiftGates;
                _checklistRows = _riftGates.Select(g => new ChecklistRow(
                    GateLabel(g),
                    g.LevelName.Length > 0 ? Tail(g.LevelName).Replace(".lvl", "") : g.Source,
                    activatedGates.Contains(g.IdHex) ? CheckState.Found : CheckState.Missing, "")).ToList();
                ChecklistStatusText.Text = $"Read {file}. A rift gate counts as activated when its id is in the third list of the rift gate block of the character file (the first two lists hold all gates)." +
                    (_viewModel.HasPlaceNames ? "" : "\nThe names of the places appear after the catalog has been rebuilt (it does that by itself at the next start, or press Force Refresh Data in Settings > General).");
            }
            else if (ChecklistTypeBox.SelectedIndex == 3)
            {
                var header = PlayerSaveReader.ReadHeader(file);
                var formulasFile = FormulasReader.Locate(_checklistCharacters[index].Folder, header.Hardcore);
                var blueprints = _viewModel.Items.Where(i => i.RecordPath.Contains("/crafting/blueprints/", StringComparison.OrdinalIgnoreCase)).ToList();
                if (blueprints.Count == 0) { ChecklistStatusText.Text = "The item catalog is not loaded yet (or has no blueprints). Open Item Catalog once and try again."; ChecklistList.ItemsSource = null; ChecklistSummaryText.Text = ""; return; }
                if (formulasFile is null) { ChecklistStatusText.Text = $"No formulas file (formulas.gst / formulas.gsh) next to the folders main and user of this character's save. The game writes it when a formula is learned and saved ({(header.Hardcore ? "hardcore: formulas.gsh" : "softcore: formulas.gst")})."; ChecklistList.ItemsSource = null; ChecklistSummaryText.Text = ""; return; }
                var known = await Task.Run(() => FormulasReader.Read(formulasFile));
                _checklistRows = blueprints.Select(b =>
                {
                    var parts = b.RecordPath.Replace('\\', '/').Split('/');
                    var group = parts.Length > 5 ? parts[4] : "other";
                    return new ChecklistRow(b.Name, $"{group}, {b.Source}", known.Contains(b.RecordPath.Replace('\\', '/').ToLowerInvariant()) ? CheckState.Found : CheckState.Missing, "");
                }).ToList();
                var unknown = known.Count(k => !blueprints.Any(b => string.Equals(b.RecordPath.Replace('\\', '/'), k, StringComparison.OrdinalIgnoreCase)));
                ChecklistStatusText.Text = $"Read {formulasFile} ({(header.Hardcore ? "hardcore" : "softcore")}; the formulas are shared by all characters of that kind)." +
                    $"\nThe game has {blueprints.Count} blueprint records here (including randomised and special ones), other sites count fewer." +
                    (unknown > 0 ? $"\n{unknown} learned formula(s) are not in the catalog (another game version or a mod)." : "");
            }
            else if (ChecklistTypeBox.SelectedIndex == 2)
            {
                // a one-shot chest sets a quest token DUNGEONCHEST... when it is opened; the tokens are in the quest file of the difficulty
                var root = _game?.RootDirectory;
                if (string.IsNullOrEmpty(root) || _game is null) { ChecklistStatusText.Text = "The game folder is not known yet. Select it in Settings."; return; }
                ChecklistStatusText.Text = "Reading the chest tokens from the game scripts …";
                _chestTokens ??= await new QuestTokenCatalogService().BuildAsync(_game);
                var difficulty = ChecklistDifficulties[Math.Max(0, ChecklistDifficultyBox.SelectedIndex)];
                var questFile = Path.Combine(_checklistCharacters[index].Folder, "levels_world001.map", difficulty, "quests.gdd");
                var opened = File.Exists(questFile) ? (await Task.Run(() => QuestSaveReader.Read(questFile))).Tokens.ToHashSet(StringComparer.OrdinalIgnoreCase) : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                _checklistRows = _chestTokens.Where(t => t.Name.StartsWith("DUNGEONCHEST", StringComparison.OrdinalIgnoreCase))
                    .Select(t => new ChecklistRow(ChestName(t.Name), t.Name + "  —  " + t.Source, opened.Contains(t.Name) ? CheckState.Restored : CheckState.Missing, "")).ToList();
                ChecklistStatusText.Text = File.Exists(questFile)
                    ? $"Read {questFile}. A chest counts as opened when its token DUNGEONCHEST… is set. The names are made from the token names (the game has no readable chest names); the list may include chests that are not on Grimtools' list."
                    : $"This character has no quest file for {difficulty} yet.";
            }
            else
            {
                var root = _game?.RootDirectory;
                if (string.IsNullOrEmpty(root)) { ChecklistStatusText.Text = "The game folder is not known yet. Select it in Settings."; return; }
                ChecklistStatusText.Text = "Reading the shrines of the game maps …";
                _shrines ??= await Task.Run(() => WorldMarkerCatalogService.ReadDevotionShrines(root));
                var difficulty = Math.Max(0, ChecklistDifficultyBox.SelectedIndex);
                var restored = save.ShrineLists[difficulty * 2].ToHashSet();
                var found = save.ShrineLists[difficulty * 2 + 1].ToHashSet();
                _checklistRows = _shrines.Select(s => new ChecklistRow(
                    ShrineLabel(s),
                    s.LevelName.Length > 0 ? Tail(s.LevelName).Replace(".lvl", "") : s.Source,
                    restored.Contains(s.IdHex) ? CheckState.Restored : found.Contains(s.IdHex) ? CheckState.Found : CheckState.Missing, "")).ToList();
                var unknown = restored.Concat(found).Distinct().Count(id => !_shrines.Any(s => s.IdHex == id));
                ChecklistStatusText.Text = $"Read {file}. Restored or cleansed = the first list of the save, found = the second (confirmed on one character)." +
                    (unknown > 0 ? $"\n{unknown} shrine(s) of the character are not in the game data (another game version or a mod)." : "") +
                    (_viewModel.HasPlaceNames ? "" : "\nThe names of the places appear after the catalog has been rebuilt (it does that by itself at the next start, or press Force Refresh Data in Settings > General).");
            }
        }
        catch (Exception ex)
        {
            ChecklistStatusText.Text = "The checklist could not be read: " + ex.Message + " (a game update may have changed the format)";
            ChecklistList.ItemsSource = null; return;
        }
        ApplyChecklistFilter();
    }

    private void ApplyChecklistFilter()
    {
        var all = _checklistRows;
        var shrines = ChecklistTypeBox.SelectedIndex == 1;
        var chests = ChecklistTypeBox.SelectedIndex == 2;
        var blueprints = ChecklistTypeBox.SelectedIndex == 3;
        var gates = ChecklistTypeBox.SelectedIndex == 4;
        var done = all.Count(r => r.State != CheckState.Missing);
        ChecklistSummaryText.Text = gates
            ? $"Rift gates: {done} of {all.Count} activated."
            : blueprints
            ? $"Blueprints: {done} of {all.Count} learned ({(all.Count == 0 ? 0 : done * 100 / all.Count)} %)."
            : chests
            ? $"One-shot chests ({ChecklistDifficulties[Math.Max(0, ChecklistDifficultyBox.SelectedIndex)]}): {done} of {all.Count} opened."
            : shrines
            ? $"Devotion shrines ({ChecklistDifficulties[Math.Max(0, ChecklistDifficultyBox.SelectedIndex)]}): {all.Count(r => r.State == CheckState.Restored)} restored or cleansed and {all.Count(r => r.State == CheckState.Found)} more found only, of {all.Count} in the game. (A ruined shrine is restored, a desecrated one is cleansed.)"
            : $"Lore notes: {done} of {all.Count} found ({(all.Count == 0 ? 0 : done * 100 / all.Count)} %). The game has {all.Count} lore note records; some may not be collectible in a normal playthrough.";
        var state = ChecklistStateBox.SelectedIndex;
        var term = (ChecklistSearchBox.Text ?? "").Trim();
        bool KeepState(CheckState s) => state switch { 1 => shrines ? s == CheckState.Restored : s != CheckState.Missing, 2 => shrines ? s == CheckState.Found : s == CheckState.Missing, 3 => s == CheckState.Missing, _ => true };
        ChecklistList.ItemsSource = all.Where(r => KeepState(r.State) &&
                (term.Length == 0 || r.Title.Contains(term, StringComparison.CurrentCultureIgnoreCase) || r.Detail.Contains(term, StringComparison.CurrentCultureIgnoreCase)))
            .OrderBy(r => r.Detail, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.Title, StringComparer.CurrentCultureIgnoreCase)
            .Select(r => r with { Display = $"{(r.State == CheckState.Restored ? "✔" : r.State == CheckState.Found ? "◐" : "○")}  {r.Title}   ({r.Detail})" }).ToList();
    }
}
