using Avalonia.Controls;
using Avalonia.Interactivity;
using GrimDawnCompanion.Core;

namespace GrimDawnCompanion.App;

// Quest progress page (goal 1.21): quest definitions come from the game's Quests.arc, the state of every task from the quest file (quests.gdd) of a saved character.
public partial class MainWindow
{
    private sealed record QuestRow(QuestDefinition? Definition, QuestSaveEntry Entry, string Display);

    private IReadOnlyList<QuestDefinition>? _questDefinitions;
    private QuestSave? _questSave;
    private List<(string Name, string Folder)> _questCharacters = new();
    private List<(string Label, string File)> _questFiles = new();
    private List<QuestRow> _questRows = new();
    private bool _questLoading;

    private async void ShowQuests(object sender, RoutedEventArgs e)
    {
        ShowPage(QuestsPage, "Quests (progress)", "What is done, in progress or not started, read from a saved character.", QuestsNav);
        if (QuestKindBox.ItemCount == 0)
        {
            QuestKindBox.ItemsSource = new[] { "All kinds", "Main quests", "Side quests", "Bounties" }; QuestKindBox.SelectedIndex = 0;
            QuestStateBox.ItemsSource = new[] { "All states", "In progress", "Completed", "Not started" }; QuestStateBox.SelectedIndex = 1;
        }
        await LoadQuestPageAsync();
    }

    private async void RefreshQuestsClick(object sender, RoutedEventArgs e) => await LoadQuestPageAsync();

    private async Task LoadQuestPageAsync()
    {
        if (_questLoading) return;
        _questLoading = true;
        try
        {
            var root = _game?.RootDirectory;
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) { QuestStatusText.Text = "The game folder is not known yet. Select it in Settings."; return; }
            QuestStatusText.Text = "Reading the quest definitions of the game …";
            _questDefinitions ??= await Task.Run(() => QuestDefinitionReader.Build(root));
            var keepCharacter = (QuestCharacterBox.SelectedItem as string);
            _questCharacters = CharacterBackup.AllCharacters(_bridge.WinePrefix).ToList();
            QuestCharacterBox.SelectionChanged -= QuestSelectionChanged;
            QuestCharacterBox.ItemsSource = _questCharacters.Select(c => c.Name).ToList();
            QuestCharacterBox.SelectedIndex = Math.Max(0, _questCharacters.FindIndex(c => c.Name == keepCharacter));
            QuestCharacterBox.SelectionChanged += QuestSelectionChanged;
            if (_questCharacters.Count == 0) { QuestStatusText.Text = "No saved character found. Start Grim Dawn once and save a character."; QuestList.ItemsSource = null; return; }
            LoadQuestFiles();
        }
        catch (Exception ex) { QuestStatusText.Text = "The quest data could not be read: " + ex.Message; }
        finally { _questLoading = false; }
    }

    private void LoadQuestFiles()
    {
        var index = QuestCharacterBox.SelectedIndex;
        if (index < 0 || index >= _questCharacters.Count) return;
        var folder = _questCharacters[index].Folder;
        var keep = QuestDifficultyBox.SelectedItem as string;
        _questFiles = Directory.Exists(folder)
            ? Directory.EnumerateDirectories(folder, "*.map").SelectMany(map => Directory.EnumerateDirectories(map).Select(d => (Map: Path.GetFileName(map), Difficulty: Path.GetFileName(d), File: Path.Combine(d, "quests.gdd"))))
                .Where(x => File.Exists(x.File))
                .OrderBy(x => x.Map == "levels_world001.map" ? 0 : 1).ThenBy(x => x.Difficulty == "Normal" ? 0 : x.Difficulty == "Elite" ? 1 : x.Difficulty == "Ultimate" ? 2 : 3)
                .Select(x => (x.Map == "levels_world001.map" ? x.Difficulty : x.Map.Replace("levels_", "").Replace(".map", "") + " " + x.Difficulty, x.File)).ToList()
            : new();
        QuestDifficultyBox.SelectionChanged -= QuestSelectionChanged;
        QuestDifficultyBox.ItemsSource = _questFiles.Select(f => f.Label).ToList();
        var chosen = _questFiles.FindIndex(f => f.Label == keep);
        if (chosen < 0) chosen = _questFiles.FindLastIndex(f => f.Label == "Ultimate");
        QuestDifficultyBox.SelectedIndex = Math.Max(0, chosen);
        QuestDifficultyBox.SelectionChanged += QuestSelectionChanged;
        ReadSelectedQuestFile();
    }

    private void QuestSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_questLoading) return;
        if (sender == QuestCharacterBox) LoadQuestFiles(); else ReadSelectedQuestFile();
    }

    private void ReadSelectedQuestFile()
    {
        _questSave = null; _questRows = new();
        var index = QuestDifficultyBox.SelectedIndex;
        if (index < 0 || index >= _questFiles.Count) { QuestSummaryText.Text = "This character has no quest file yet."; QuestList.ItemsSource = null; return; }
        try
        {
            _questSave = QuestSaveReader.Read(_questFiles[index].File);
            var defs = (_questDefinitions ?? Array.Empty<QuestDefinition>()).ToDictionary(d => d.Id, d => d);
            _questRows = _questSave.Quests.Values.Select(entry =>
            {
                defs.TryGetValue(entry.QuestId, out var def);
                return new QuestRow(def, entry, "");
            }).ToList();
            QuestStatusText.Text = $"Read {_questFiles[index].File}";
        }
        catch (Exception ex)
        {
            QuestStatusText.Text = "The quest file could not be read: " + ex.Message + " (a game update may have changed the format)";
            QuestList.ItemsSource = null; return;
        }
        ApplyQuestFilter();
    }

    private void QuestFilterChanged(object? sender, SelectionChangedEventArgs e) { if (_questSave is not null) ApplyQuestFilter(); }
    private void QuestSearchChanged(object? sender, TextChangedEventArgs e) { if (_questSave is not null) ApplyQuestFilter(); }

    private static string StateText(QuestTaskState s) => s switch { QuestTaskState.Completed => "done", QuestTaskState.InProgress => "in progress", QuestTaskState.NotStarted => "not started", _ => "unknown" };
    private static string StateMark(QuestTaskState s) => s switch { QuestTaskState.Completed => "✔", QuestTaskState.InProgress => "▶", _ => "○" };

    private void ApplyQuestFilter()
    {
        var all = _questRows;
        var counts = all.GroupBy(r => r.Entry.Overall).ToDictionary(g => g.Key, g => g.Count());
        int C(QuestTaskState s) => counts.GetValueOrDefault(s);
        QuestSummaryText.Text = $"{all.Count} quests in this file: {C(QuestTaskState.Completed)} done, {C(QuestTaskState.InProgress)} in progress, {C(QuestTaskState.NotStarted)} not started. Quests of expansions you do not own show as not started.";
        var kind = QuestKindBox.SelectedIndex;
        var state = QuestStateBox.SelectedIndex;
        var term = (QuestSearchBox.Text ?? "").Trim();
        var rows = all.Where(r =>
        {
            if (kind == 1 && r.Definition?.Kind != QuestKind.Main) return false;
            if (kind == 2 && r.Definition?.Kind != QuestKind.Side) return false;
            if (kind == 3 && r.Definition?.Kind != QuestKind.Bounty) return false;
            var overall = r.Entry.Overall;
            if (state == 1 && overall != QuestTaskState.InProgress) return false;
            if (state == 2 && overall != QuestTaskState.Completed) return false;
            if (state == 3 && overall != QuestTaskState.NotStarted) return false;
            if (term.Length > 0)
            {
                var names = r.Definition?.SplitTasks(r.Entry.Tasks.Count).Select(t => t.Name) ?? Enumerable.Empty<string>();
                var hay = (r.Definition?.Title ?? "") + " " + (r.Definition?.Region ?? "") + " " + string.Join(" ", names);
                if (!hay.Contains(term, StringComparison.CurrentCultureIgnoreCase)) return false;
            }
            return true;
        })
        .OrderBy(r => r.Definition?.Kind == QuestKind.Main ? 0 : r.Definition?.Kind == QuestKind.Side ? 1 : 2).ThenBy(r => r.Definition?.Region ?? "~").ThenBy(r => r.Definition?.Title ?? "~")
        .Select(r =>
        {
            var done = r.Entry.Tasks.Count(t => t.State == QuestTaskState.Completed);
            var title = r.Definition is null ? $"(unknown quest {r.Entry.QuestId:X8})" : $"{r.Definition.Title}  —  {r.Definition.Region}";
            return r with { Display = $"{StateMark(r.Entry.Overall)}  {title}   [{done}/{r.Entry.Tasks.Count}]" };
        }).ToList();
        QuestList.ItemsSource = rows;
        QuestDetailText.Text = rows.Count == 0 ? "No quest matches the filter." : "Select a quest to see its tasks.";
    }

    private void QuestRowSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (QuestList.SelectedItem is not QuestRow row) return;
        var lines = new List<string> { row.Definition is null ? $"Unknown quest {row.Entry.QuestId:X8}" : $"{row.Definition.Title}  ({row.Definition.Region}, {row.Definition.Source}, {row.Definition.Kind})", "" };
        var texts = row.Definition?.SplitTasks(row.Entry.Tasks.Count);
        for (var i = 0; i < row.Entry.Tasks.Count; i++)
        {
            var t = row.Entry.Tasks[i];
            lines.Add($"{StateMark(t.State)}  {(texts is not null && i < texts.Count ? texts[i].Name : "Task " + (i + 1))}   — {StateText(t.State)}");
            if (texts is not null && i < texts.Count && texts[i].Description.Length > 0 && t.State == QuestTaskState.InProgress) lines.Add("     " + texts[i].Description);
        }
        QuestDetailText.Text = string.Join("\n", lines);
    }
}
