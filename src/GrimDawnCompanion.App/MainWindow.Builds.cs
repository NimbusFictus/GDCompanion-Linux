using Avalonia.Interactivity;
using GrimDawnCompanion.Core;

namespace GrimDawnCompanion.App;

public partial class MainWindow
{
    private GtResolved? _resolvedBuild;
    private CancellationTokenSource? _buildCancel;

    private void ShowBuilds(object sender, RoutedEventArgs e) =>
        ShowPage(BuildsPage, "Builds", "Enter the link of a Grim Tools build: the Companion loads it, lists the gear, skills and devotion and finds the items in your catalog.", BuildsNav);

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
            var fetched = await GrimToolsClient.FetchAsync(link, cache, "GDCompanion/" + AppVersion.Display, null, token);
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
