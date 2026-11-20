using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using GrimDawnCompanion.Core;

namespace GrimDawnCompanion.App;

public partial class MainWindow
{
    private void ShowProfiles(object sender, RoutedEventArgs e) =>
        ShowPage(ProfilesPage, "Spawn Profiles", "Named lists of items (with quantity, prefix and suffix) that you can deliver to the character in one go.", ProfilesNav);

    private void LoadSpawnProfiles()
    {
        _viewModel.Profiles.Clear();
        foreach (var profile in SpawnProfileStore.Load()) _viewModel.Profiles.Add(profile);
        _viewModel.SelectedProfile ??= _viewModel.Profiles.FirstOrDefault();
    }

    private async Task SaveProfilesAsync()
    {
        try { SpawnProfileStore.Save(_viewModel.Profiles); }
        catch (Exception ex) { await ShowDialogAsync("The profiles could not be saved: " + ex.Message, "Spawn profiles"); }
    }

    /// <summary>Refreshes the list of profiles in the UI (the items' text includes the entry count).</summary>
    private void RefreshProfilesUi(SpawnProfile? select)
    {
        var all = _viewModel.Profiles.ToList();
        _viewModel.Profiles.Clear();
        foreach (var p in all) _viewModel.Profiles.Add(p);
        _viewModel.SelectedProfile = select ?? _viewModel.Profiles.FirstOrDefault();
    }

    private async void NewProfile(object sender, RoutedEventArgs e)
    {
        var name = await PromptTextAsync("New spawn profile", "Name of the profile:", $"Profile {_viewModel.Profiles.Count + 1}");
        if (string.IsNullOrWhiteSpace(name)) return;
        var profile = new SpawnProfile { Name = name.Trim() };
        _viewModel.Profiles.Add(profile);
        RefreshProfilesUi(profile);
        await SaveProfilesAsync();
    }

    private async void ExportProfile(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedProfile is not { } profile) { await ShowDialogAsync("Select a profile first."); return; }
        var safe = new string(profile.Name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());
        var file = await StorageProvider.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions
        {
            Title = "Export spawn profile",
            SuggestedFileName = safe + ".gdc-profile.json",
            DefaultExtension = "json",
            FileTypeChoices = new[] { new Avalonia.Platform.Storage.FilePickerFileType("Spawn profile") { Patterns = new[] { "*.json" } } },
        });
        if (file is null) return;
        var path = file.Path.LocalPath;
        try { SpawnProfileStore.Export(new[] { profile }, path); SetStatus("Profile exported", $"{profile.Name} → {path}", 100); }
        catch (Exception ex) { await ShowDialogAsync("The profile could not be written: " + ex.Message, "Export profile"); }
    }

    private async void ImportProfiles(object sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
        {
            Title = "Import spawn profiles",
            AllowMultiple = false,
            FileTypeFilter = new[] { new Avalonia.Platform.Storage.FilePickerFileType("Spawn profile") { Patterns = new[] { "*.json" } } },
        });
        if (files.Count == 0) return;
        var path = files[0].Path.LocalPath;
        List<SpawnProfile> imported;
        try { imported = SpawnProfileStore.Import(path); }
        catch (InvalidDataException ex) { await ShowDialogAsync(ex.Message, "Import profiles"); return; }
        var known = _viewModel.Items.Select(i => i.RecordPath.Replace('\\', '/').ToLowerInvariant()).ToHashSet();
        var unknown = known.Count == 0 ? 0 : imported.SelectMany(p => p.Entries).Count(x => !known.Contains(x.RecordPath.Replace('\\', '/').ToLowerInvariant()));
        if (!await ShowConfirmDialogAsync($"Import {imported.Count} profile(s) with {imported.Sum(p => p.Entries.Count)} entries from\n{path}?" +
            (unknown > 0 ? $"\n\n{unknown} entries are not in your item catalog (another game version or a mod); spawning them will fail." : "") +
            "\n\nExisting profiles are kept; a profile with the same name gets a number.", "Import profiles")) return;
        foreach (var profile in imported)
        {
            var baseName = profile.Name; var n = 2;
            while (_viewModel.Profiles.Any(p => string.Equals(p.Name, profile.Name, StringComparison.OrdinalIgnoreCase))) profile.Name = $"{baseName} ({n++})";
            _viewModel.Profiles.Add(profile);
        }
        RefreshProfilesUi(imported[0]);
        await SaveProfilesAsync();
        SetStatus("Profiles imported", $"{imported.Count} profile(s) from {Path.GetFileName(path)}", 100);
    }

    private async void RenameProfile(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedProfile is not { } profile) return;
        var name = await PromptTextAsync("Rename profile", "New name:", profile.Name);
        if (string.IsNullOrWhiteSpace(name)) return;
        profile.Name = name.Trim();
        RefreshProfilesUi(profile);
        await SaveProfilesAsync();
    }

    private async void DeleteProfile(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedProfile is not { } profile) return;
        if (!await ShowConfirmDialogAsync($"Delete the profile '{profile.Name}' with {profile.Entries.Count} entries?", "Delete profile")) return;
        _viewModel.Profiles.Remove(profile);
        RefreshProfilesUi(null);
        await SaveProfilesAsync();
    }

    private async void AddToProfile(object sender, RoutedEventArgs e)
    {
        var item = _viewModel.SelectedItem;
        if (item is null) { await ShowDialogAsync("Select an item first."); return; }
        if (!int.TryParse(QuantityBox.Text, out var quantity) || quantity is < 1 or > 1000) { await ShowDialogAsync("Quantity must be a whole number from 1 to 1000."); return; }
        var affixed = _viewModel.SelectedPrefix.RecordPath.Length > 0 || _viewModel.SelectedSuffix.RecordPath.Length > 0;
        if (affixed && quantity > 100) { await ShowDialogAsync("Affixed items are limited to 100 per entry."); return; }
        var profile = _viewModel.SelectedProfile;
        if (profile is null)
        {
            profile = new SpawnProfile { Name = "Profile 1" };
            _viewModel.Profiles.Add(profile);
        }
        profile.Entries.Add(new SpawnEntry(item.RecordPath, item.Name, _viewModel.SelectedPrefix, _viewModel.SelectedSuffix, quantity, CompleteComponentBox.IsChecked == true));
        RefreshProfilesUi(profile);
        SetStatus("Added to profile", $"{quantity} × {item.Name} → {profile.Name} ({profile.Entries.Count} entries)", 100);
        await SaveProfilesAsync();
    }

    private SpawnEntry? SelectedEntry => ProfileEntriesList.SelectedItem as SpawnEntry;

    private async void RemoveProfileEntry(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedProfile is not { } profile || ProfileEntriesList.SelectedIndex < 0) return;
        profile.Entries.RemoveAt(ProfileEntriesList.SelectedIndex);
        RefreshProfilesUi(profile);
        await SaveProfilesAsync();
    }

    private async void MoveProfileEntryUp(object sender, RoutedEventArgs e) => await MoveProfileEntryAsync(-1);
    private async void MoveProfileEntryDown(object sender, RoutedEventArgs e) => await MoveProfileEntryAsync(1);

    private async Task MoveProfileEntryAsync(int delta)
    {
        if (_viewModel.SelectedProfile is not { } profile) return;
        var i = ProfileEntriesList.SelectedIndex; var j = i + delta;
        if (i < 0 || j < 0 || j >= profile.Entries.Count) return;
        (profile.Entries[i], profile.Entries[j]) = (profile.Entries[j], profile.Entries[i]);
        RefreshProfilesUi(profile);
        ProfileEntriesList.SelectedIndex = j;
        await SaveProfilesAsync();
    }

    private async void ChangeProfileQuantity(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedProfile is not { } profile || ProfileEntriesList.SelectedIndex < 0) return;
        var i = ProfileEntriesList.SelectedIndex; var entry = profile.Entries[i];
        var text = await PromptTextAsync("Change quantity", $"Quantity of {entry.Name}:", entry.Quantity.ToString());
        if (!int.TryParse(text, out var quantity) || quantity < 1 || quantity > (entry.HasAffixes ? 100 : 1000)) { if (text is not null) await ShowDialogAsync("Quantity must be a whole number (up to 100 with affixes, otherwise 1000)."); return; }
        profile.Entries[i] = entry with { Quantity = quantity };
        RefreshProfilesUi(profile);
        ProfileEntriesList.SelectedIndex = i;
        await SaveProfilesAsync();
    }

    private async void SpawnProfileNow(object sender, RoutedEventArgs e)
    {
        if (_itemSpawnBusy) return;
        if (_viewModel.SelectedProfile is not { } profile || profile.Entries.Count == 0) { await ShowDialogAsync("Select a profile with at least one item."); return; }
        if (!await ShowConfirmDialogAsync($"Spawn the profile '{profile.Name}' ({profile.Entries.Count} entries)?\n\n" + string.Join("\n", profile.Entries.Select(x => "• " + x.Display)) +
            "\n\nEverything is delivered to the loaded character (inventory or nearby ground).", "Spawn profile")) return;
        _itemSpawnBusy = true;
        var done = 0; string? failure = null;
        try
        {
            foreach (var entry in profile.Entries)
            {
                var item = _viewModel.Items.FirstOrDefault(x => x.RecordPath == entry.RecordPath);
                if (item is null) { failure = $"{entry.Name}: this item is not in the current catalog (game files changed?)"; break; }
                if (entry.HasAffixes)
                    await _bridge.SpawnAffixedItemAsync(item, entry.Prefix, entry.Suffix, entry.Quantity, _viewModel.AffixIndex, _lifetime.Token);
                else
                {
                    var result = await _bridge.SpawnItemAsync(item, entry.Quantity, entry.CompleteComponent, _lifetime.Token);
                    if (!result.StartsWith("OK LUA", StringComparison.Ordinal)) { failure = $"{entry.Name}: {result}"; break; }
                }
                done++;
                ProfileStatusText.Text = $"Created {done} of {profile.Entries.Count}…";
            }
        }
        catch (Exception ex) { failure = ex.Message; }
        finally { _itemSpawnBusy = false; }
        if (failure is null)
        {
            ProfileStatusText.Text = $"Profile '{profile.Name}' delivered: {done} entries. Check inventory or nearby ground if full.";
            SetStatus("Profile delivered", $"{profile.Name}: {done} entries.", 100);
        }
        else
        {
            ProfileStatusText.Text = $"Stopped after {done} of {profile.Entries.Count} entries: {failure}";
            await ShowDialogAsync($"Created {done} of {profile.Entries.Count} entries.\nStopped at: {failure}", "Spawn profile not completed");
        }
    }

    /// <summary>Small input dialog; null = cancelled.</summary>
    private async Task<string?> PromptTextAsync(string title, string prompt, string initial)
    {
        string? result = null;
        var box = new TextBox { Text = initial, Margin = new Thickness(0, 0, 0, 16) };
        var ok = new Button { Content = "OK", Classes = { "primary" }, MinWidth = 84 };
        var cancel = new Button { Content = "Cancel", Classes = { "secondary" }, MinWidth = 84 };
        var dialog = new Window
        {
            Title = title, Width = 420, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = (IBrush)Application.Current!.FindResource("AppBackground")!,
            SystemDecorations = SystemDecorations.None, CanResize = false,
            Content = new Border
            {
                Background = (IBrush)Application.Current!.FindResource("PanelBackground")!,
                BorderBrush = (IBrush)Application.Current!.FindResource("BorderBrush")!,
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(20),
                Child = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeight.SemiBold, Foreground = (IBrush)Application.Current!.FindResource("Accent")!, Margin = new Thickness(0, 0, 0, 12) },
                        new TextBlock { Text = prompt, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) },
                        box,
                        new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Children = { cancel, ok } },
                    },
                },
            },
        };
        ok.Click += (_, _) => { result = box.Text; dialog.Close(); };
        cancel.Click += (_, _) => dialog.Close();
        box.KeyDown += (_, a) => { if (a.Key == Avalonia.Input.Key.Enter) { result = box.Text; dialog.Close(); } else if (a.Key == Avalonia.Input.Key.Escape) dialog.Close(); };
        dialog.Opened += (_, _) => { box.Focus(); box.SelectAll(); };
        await dialog.ShowDialog(this);
        return result;
    }
}
