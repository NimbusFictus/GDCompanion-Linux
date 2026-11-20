using Avalonia.Controls;
using Avalonia.Interactivity;
using GrimDawnCompanion.Core;

namespace GrimDawnCompanion.App;

// Collection checklist (goal 1.20): the lore notes of the game (from the item catalog) against the lore notes that a saved character has found (block 12 of player.gdc).
public partial class MainWindow
{
    private sealed record ChecklistRow(ItemRecord Item, bool Found, string Display);

    private List<(string Name, string Folder)> _checklistCharacters = new();
    private List<ChecklistRow> _checklistRows = new();
    private bool _checklistLoading;

    private async void ShowChecklist(object sender, RoutedEventArgs e)
    {
        ShowPage(ChecklistPage, "Checklist", "What a saved character has already collected.", ChecklistNav);
        if (ChecklistStateBox.ItemCount == 0) { ChecklistStateBox.ItemsSource = new[] { "All", "Found", "Missing" }; ChecklistStateBox.SelectedIndex = 0; }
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
            ReadChecklist();
        }
        catch (Exception ex) { ChecklistStatusText.Text = "The checklist could not be built: " + ex.Message; }
        finally { _checklistLoading = false; }
    }

    private void ChecklistSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_checklistLoading) return;
        if (sender == ChecklistCharacterBox) ReadChecklist(); else ApplyChecklistFilter();
    }

    private void ChecklistSearchChanged(object? sender, TextChangedEventArgs e) { if (_checklistRows.Count > 0) ApplyChecklistFilter(); }

    private void ReadChecklist()
    {
        _checklistRows = new();
        var index = ChecklistCharacterBox.SelectedIndex;
        if (index < 0 || index >= _checklistCharacters.Count) return;
        var file = Path.Combine(_checklistCharacters[index].Folder, "player.gdc");
        try
        {
            var found = PlayerSaveReader.Read(file).LoreNotes;
            var notes = _viewModel.Items.Where(i => i.RecordPath.Contains("/loreobjects/", StringComparison.OrdinalIgnoreCase)).ToList();
            if (notes.Count == 0) { ChecklistStatusText.Text = "The item catalog is not loaded yet (or has no lore notes). Open Item Catalog once and try again."; ChecklistList.ItemsSource = null; ChecklistSummaryText.Text = ""; return; }
            _checklistRows = notes.Select(n => new ChecklistRow(n, found.Contains(n.RecordPath.Replace('\\', '/').ToLowerInvariant()), "")).ToList();
            var unknown = found.Count(f => !notes.Any(n => string.Equals(n.RecordPath.Replace('\\', '/'), f, StringComparison.OrdinalIgnoreCase)));
            ChecklistStatusText.Text = $"Read {file}" + (unknown > 0 ? $"\n{unknown} lore note(s) of the character are not in the catalog (another game version or a mod)." : "");
        }
        catch (Exception ex)
        {
            ChecklistStatusText.Text = "The character file could not be read: " + ex.Message + " (a game update may have changed the format)";
            ChecklistList.ItemsSource = null; return;
        }
        ApplyChecklistFilter();
    }

    private void ApplyChecklistFilter()
    {
        var all = _checklistRows;
        var found = all.Count(r => r.Found);
        ChecklistSummaryText.Text = $"Lore notes: {found} of {all.Count} found ({(all.Count == 0 ? 0 : found * 100 / all.Count)} %). The game has {all.Count} lore note records; some may not be collectible in a normal playthrough.";
        var state = ChecklistStateBox.SelectedIndex;
        var term = (ChecklistSearchBox.Text ?? "").Trim();
        ChecklistList.ItemsSource = all.Where(r => (state != 1 || r.Found) && (state != 2 || !r.Found) && (term.Length == 0 || r.Item.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase)))
            .OrderBy(r => r.Item.Source).ThenBy(r => r.Item.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(r => r with { Display = $"{(r.Found ? "✔" : "○")}  {r.Item.Name}   ({r.Item.Source})" }).ToList();
    }
}
