using Avalonia.Interactivity;
using GrimDawnCompanion.Core;

namespace GrimDawnCompanion.App;

public partial class MainWindow
{
    private GtResolved? _resolvedBuild;
    private CancellationTokenSource? _buildCancel;

    private List<(string Name, string Folder)> _buildCharacters = [];

    private async void ShowBuilds(object sender, RoutedEventArgs e)
    {
        ShowPage(BuildsPage, "Builds", "Enter the link of a Grim Tools build: the Companion loads it, lists the gear, skills and devotion, finds the items in your catalog and compares the build with a saved character.", BuildsNav);
        try
        {
            var keep = _viewModel.SelectedBuildCharacter;
            _buildCharacters = (await Task.Run(() => CharacterBackup.AllCharacters(_bridge.WinePrefix))).ToList();
            _viewModel.BuildCharacters.Clear();
            foreach (var c in _buildCharacters) _viewModel.BuildCharacters.Add(c.Name);
            _viewModel.SelectedBuildCharacter = keep is not null && _viewModel.BuildCharacters.Contains(keep) ? keep : _viewModel.BuildCharacters.FirstOrDefault();
        }
        catch (Exception) { /* no saved characters found: the compare button stays off */ }
    }

    private async void CompareBuildWithCharacter(object sender, RoutedEventArgs e)
    {
        if (_resolvedBuild is not { } build || _viewModel.SelectedBuildCharacter is not { } name) return;
        var folder = _buildCharacters.FirstOrDefault(c => c.Name == name).Folder;
        if (string.IsNullOrEmpty(folder)) { _viewModel.BuildCompareText = "The character's save folder was not found."; return; }
        _viewModel.BuildCompareText = "Reading " + name + " ...";
        try
        {
            var file = Path.Combine(folder, "player.gdc");
            var save = await Task.Run(() => CharacterSaveReader.Read(file));
            var comparison = GtComparer.Compare(build, name, save, _document?.SkillNames ?? new Dictionary<string, string>(), _viewModel.Items);
            _viewModel.BuildCompareText = GtComparer.Describe(comparison);
        }
        catch (InvalidDataException ex) { _viewModel.BuildCompareText = "The character file could not be read: " + ex.Message; }
        catch (IOException ex) { _viewModel.BuildCompareText = "The character file could not be opened: " + ex.Message; }
    }

    private async void LoadBuild(object sender, RoutedEventArgs e)
    {
        var link = _viewModel.BuildLink;
        if (GtLink.ExtractCode(link) is null)
        {
            _viewModel.SetBuild(null, "That is not a Grim Tools build link. It looks like https://www.grimtools.com/calc/V9n5epaZ");
            _resolvedBuild = null;
            return;
        }
        if (_viewModel.Items.Count == 0) { _viewModel.SetBuild(null, "The item catalog is not loaded yet. Wait until the catalog is ready, then try again."); return; }
        _buildCancel?.Cancel();
        _buildCancel = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        var token = _buildCancel.Token;
        _viewModel.IsBuildBusy = true;
        _viewModel.SetBuild(null, "Loading the build from grimtools.com (the first time it also loads the item database, about 10 MB) ...");
        try
        {
            var cache = Path.Combine(CompanionDataPaths.DirectoryPath, "grimtools");
            var fetched = await GrimToolsClient.FetchAsync(link, cache, AppVersion.UserAgent(AppVersion.Display), null, token);
            var resolved = GtResolver.Resolve(fetched.Build, fetched.Database, _viewModel.Items);
            _resolvedBuild = resolved;
            _viewModel.SetBuild(resolved, GtResolver.Describe(resolved));
        }
        catch (GrimToolsException ex) { _resolvedBuild = null; _viewModel.SetBuild(null, ex.Message); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _resolvedBuild = null; _viewModel.SetBuild(null, "The build could not be loaded: " + ex.Message); }
        finally { _viewModel.IsBuildBusy = false; }
    }

    private async void CreateBuildProfile(object sender, RoutedEventArgs e)
    {
        if (_resolvedBuild is not { } resolved) return;
        var profile = GtResolver.ToSpawnProfile(resolved);
        if (profile.Entries.Count == 0) { await ShowDialogAsync("None of the build's items was found in your item catalog, so there is nothing to put into a profile.", "Builds"); return; }
        var baseName = profile.Name; var n = 2;
        while (_viewModel.Profiles.Any(p => string.Equals(p.Name, profile.Name, StringComparison.OrdinalIgnoreCase))) profile.Name = $"{baseName} ({n++})";
        _viewModel.Profiles.Add(profile);
        RefreshProfilesUi(profile);
        await SaveProfilesAsync();
        var missing = resolved.Gear.Count - resolved.FoundCount;
        SetStatus("Spawn profile created", $"{profile.Name}: {profile.Entries.Count} entries" + (missing > 0 ? $", {missing} gear item(s) were not in your catalog" : ""), 100);
        ShowProfiles(sender, e);
    }
}
