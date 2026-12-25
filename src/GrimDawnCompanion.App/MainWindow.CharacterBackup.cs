using Avalonia.Controls;
using Avalonia.Interactivity;
using GrimDawnCompanion.Core;

namespace GrimDawnCompanion.App;

public partial class MainWindow
{
    /// <summary>Copies the character's save folder before a change. False = backup failed and the user chose not to go on.</summary>
    private async Task<bool> BackupBeforeChangeAsync(string characterName, string reason)
    {
        try
        {
            var prefix = _bridge.WinePrefix;
            var entry = await Task.Run(() => CharacterBackup.Create(prefix, characterName, reason));   // on a thread of its own: it copies twice and may sleep 1.5 s, the window must keep renewing the assists
            SetStatus("Character backed up", $"{characterName} → {entry.Path}", 100);
            RefreshBackupList();
            return true;
        }
        catch (Exception ex)
        {
            // no "continue without backup" for a problem that the user can only solve by waiting or freeing space: offer it only for a missing save folder
            if (ex is DirectoryNotFoundException)
                return await ShowConfirmDialogAsync($"The automatic backup of '{characterName}' failed:\n{ex.Message}\n\nContinue WITHOUT a backup?", "Backup failed");
            await ShowDialogAsync($"The automatic backup of '{characterName}' failed:\n{ex.Message}\n\nNothing was changed.", "Backup failed");
            return false;
        }
    }

    private void RefreshBackupList()
    {
        if (BackupList is null) return;
        var entries = CharacterBackup.List();
        BackupList.ItemsSource = entries.Select(x => new BackupRow(x)).ToList();
        BackupStatusText.Text = entries.Count == 0 ? "No backups yet. One is made automatically before respec, level-up, resource and quest token changes."
            : $"{entries.Count} backups in {CharacterBackup.BackupRoot}";
    }

    private async void RestoreSelectedBackup(object sender, RoutedEventArgs e)
    {
        if (BackupList?.SelectedItem is not BackupRow row) { await ShowDialogAsync("Select a backup first."); return; }
        if (GameBridgeClient.IsAnyGameRunning())
        { await ShowDialogAsync("Close Grim Dawn first. A running game overwrites restored files when it saves (the main menu is not enough: it can still write the character).", "Game is running"); return; }
        if (!await ShowConfirmDialogAsync($"Restore '{row.Entry.Character}' from {row.Entry.CreatedUtc.ToLocalTime():g} ({row.Entry.Reason})?\n\n" +
            "The current character folder is not deleted: it is renamed to '…before-restore-…' next to the save.\n\nIf Steam reports a cloud conflict at the next start, choose the local files; the cloud version would undo the restore.", "Restore backup")) return;
        if (GameBridgeClient.IsAnyGameRunning()) { await ShowDialogAsync("Grim Dawn was started while the question was open. Close it first.", "Game is running"); return; }   // checked again: the game may have started in between
        try
        {
            var moved = CharacterBackup.Restore(row.Entry);
            BackupStatusText.Text = "Restored. Previous state kept as: " + moved;
        }
        catch (Exception ex) { await ShowDialogAsync(ex.Message, "Restore failed"); }
    }

    private async void DeleteSelectedBackup(object sender, RoutedEventArgs e)
    {
        if (BackupList?.SelectedItem is not BackupRow row) { await ShowDialogAsync("Select a backup first."); return; }
        if (!await ShowConfirmDialogAsync($"Delete the backup of '{row.Entry.Character}' from {row.Entry.CreatedUtc.ToLocalTime():g} ({row.Entry.Reason}, {row.Entry.Bytes / 1024.0:N0} KB) for good?\n\n" +
            "This cannot be undone. The character itself is not touched.", "Delete backup")) return;
        try
        {
            CharacterBackup.Delete(row.Entry);
            RefreshBackupList();
            BackupStatusText.Text = "Deleted the backup of " + row.Entry.CreatedUtc.ToLocalTime().ToString("g") + ". " + BackupStatusText.Text;
        }
        catch (Exception ex) { await ShowDialogAsync(ex.Message, "Delete failed"); }
    }

    private async void BackupNow(object sender, RoutedEventArgs e)
    {
        string? name;
        try { name = CharacterBackup.NewestCharacter(_bridge.WinePrefix); }
        catch (Exception ex) { await ShowDialogAsync("The save folder could not be read: " + ex.Message, "Backup"); return; }
        if (name is null) { await ShowDialogAsync("No character save folder found (looked in Steam Cloud userdata and the Wine prefix Documents).", "Backup"); return; }
        if (await BackupBeforeChangeAsync(name, "manual")) BackupStatusText.Text = $"Backed up '{name}' (the most recently played character).";
    }

    private void RefreshBackupListClick(object sender, RoutedEventArgs e) => RefreshBackupList();

    private sealed class BackupRow
    {
        public CharacterBackupEntry Entry { get; }
        public BackupRow(CharacterBackupEntry entry) => Entry = entry;
        public override string ToString() => $"{Entry.CreatedUtc.ToLocalTime():yyyy-MM-dd HH:mm}   {Entry.Character}   {Entry.Reason}   {Entry.Bytes / 1024.0:N0} KB";
    }
}
