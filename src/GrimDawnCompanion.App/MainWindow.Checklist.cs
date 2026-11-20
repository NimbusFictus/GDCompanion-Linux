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
    private IReadOnlyList<DevotionShrine>? _shrines;
    private bool _checklistLoading;
    private static readonly string[] ChecklistTypes = { "Lore notes", "Devotion shrines" };
    private static readonly string[] ChecklistDifficulties = { "Normal", "Elite", "Ultimate" };

    private async void ShowChecklist(object sender, RoutedEventArgs e)
    {
        ShowPage(ChecklistPage, "Checklist", "What a saved character has already collected.", ChecklistNav);
        if (ChecklistTypeBox.ItemCount == 0)
        {
            ChecklistTypeBox.ItemsSource = ChecklistTypes; ChecklistTypeBox.SelectedIndex = 0;
            ChecklistDifficultyBox.ItemsSource = ChecklistDifficulties; ChecklistDifficultyBox.SelectedIndex = 2;
            ChecklistStateBox.ItemsSource = new[] { "All", "Found or restored", "Missing" }; ChecklistStateBox.SelectedIndex = 0;
        }
        await LoadChecklistAsync();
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
            await ReadChecklistAsync();
        }
        catch (Exception ex) { ChecklistStatusText.Text = "The checklist could not be built: " + ex.Message; }
        finally { _checklistLoading = false; }
    }

    private async void ChecklistSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_checklistLoading) return;
        if (sender == ChecklistTypeBox || sender == ChecklistCharacterBox || sender == ChecklistDifficultyBox)
        {
            _checklistLoading = true;
            try { await ReadChecklistAsync(); } finally { _checklistLoading = false; }
        }
        else ApplyChecklistFilter();
    }

    private void ChecklistSearchChanged(object? sender, TextChangedEventArgs e) { if (_checklistRows.Count > 0) ApplyChecklistFilter(); }

    private static string Tail(string path) => path.Replace('\\', '/').Split('/').Last();

    private async Task ReadChecklistAsync()
    {
        _checklistRows = new();
        ChecklistDifficultyBox.IsVisible = ChecklistTypeBox.SelectedIndex == 1;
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
                    "Shrine " + Tail(s.RecordPath).Replace("devotionshrine", "").Replace(".dbr", "").ToUpperInvariant(),
                    s.LevelName.Length > 0 ? Tail(s.LevelName).Replace(".lvl", "") : s.Source,
                    restored.Contains(s.IdHex) ? CheckState.Restored : found.Contains(s.IdHex) ? CheckState.Found : CheckState.Missing, "")).ToList();
                var unknown = restored.Concat(found).Distinct().Count(id => !_shrines.Any(s => s.IdHex == id));
                ChecklistStatusText.Text = $"Read {file}. Restored or cleansed = the first list of the save, found = the second (confirmed on one character)." +
                    (unknown > 0 ? $"\n{unknown} shrine(s) of the character are not in the game data (another game version or a mod)." : "");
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
        var done = all.Count(r => r.State != CheckState.Missing);
        ChecklistSummaryText.Text = shrines
            ? $"Devotion shrines ({ChecklistDifficulties[Math.Max(0, ChecklistDifficultyBox.SelectedIndex)]}): {all.Count(r => r.State == CheckState.Restored)} restored or cleansed and {all.Count(r => r.State == CheckState.Found)} more found only, of {all.Count} in the game. (A ruined shrine is restored, a desecrated one is cleansed.)"
            : $"Lore notes: {done} of {all.Count} found ({(all.Count == 0 ? 0 : done * 100 / all.Count)} %). The game has {all.Count} lore note records; some may not be collectible in a normal playthrough.";
        var state = ChecklistStateBox.SelectedIndex;
        var term = (ChecklistSearchBox.Text ?? "").Trim();
        ChecklistList.ItemsSource = all.Where(r => (state != 1 || r.State != CheckState.Missing) && (state != 2 || r.State == CheckState.Missing) &&
                (term.Length == 0 || r.Title.Contains(term, StringComparison.CurrentCultureIgnoreCase) || r.Detail.Contains(term, StringComparison.CurrentCultureIgnoreCase)))
            .OrderBy(r => r.Detail, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.Title, StringComparer.CurrentCultureIgnoreCase)
            .Select(r => r with { Display = $"{(r.State == CheckState.Restored ? "✔" : r.State == CheckState.Found ? "◐" : "○")}  {r.Title}   ({r.Detail})" }).ToList();
    }
}
