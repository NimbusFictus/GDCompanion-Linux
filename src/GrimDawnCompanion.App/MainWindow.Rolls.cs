using Avalonia.Interactivity;
using GrimDawnCompanion.Core;

namespace GrimDawnCompanion.App;

public partial class MainWindow
{
    private async void TogglePerfectRolls(object sender, RoutedEventArgs e) => await TogglePerfectRollsAsync();

    private async Task TogglePerfectRollsAsync()
    {
        var on = PerfectRollsBox.IsChecked == true;
        PerfectRollsBox.IsEnabled = false;
        try
        {
            await _bridge.SetPerfectRollsAsync(AppContext.BaseDirectory, on, _lifetime.Token);
            PerfectRollsStatusText.Text = on
                ? "On. Items that are created or loaded from now on have maximum rolls. Items you already hold keep their values until you go to the main menu and load the character again."
                : "Off: random rolls again (loaded items change back when the character is loaded again).";
        }
        catch (Exception ex)
        {
            PerfectRollsBox.IsChecked = !on;
            PerfectRollsStatusText.Text = "Not available: " + ex.Message;
        }
        finally { PerfectRollsBox.IsEnabled = _viewModel.IsConnected; }
    }

    private bool _mapAlphaChanged, _bigMapAlphaChanged;

    private sealed class SetPieceRow
    {
        public int Size { get; init; }
        public string Label { get; init; } = "";
        public bool Selected { get; set; }
    }

    // The set pieces of the game around the character grouped by SIZE (the longer side of the box, whole units). One kind of set piece has one size, so ticking sizes works everywhere on the map; object pointers do not.
    private async void RefreshSetPieces(object sender, RoutedEventArgs e)
    {
        try
        {
            var position = await _bridge.GetPlayerPositionAsync(_lifetime.Token);
            var items = await _bridge.ListSetPiecesAsync(AppContext.BaseDirectory, position.X, position.Z, _lifetime.Token);
            var previous = (SetPieceList.ItemsSource as IEnumerable<SetPieceRow>)?.Where(r => r.Selected).Select(r => r.Size).ToHashSet() ?? new HashSet<int> { 10, 6 };
            SetPieceList.ItemsSource = items.GroupBy(i => (int)Math.Round(Math.Max(i.SizeX, i.SizeZ))).OrderByDescending(g => g.Key)
                .Select(g => new SetPieceRow { Size = g.Key, Selected = previous.Contains(g.Key), Label = $"{g.Key} x {g.Key}   ({g.Count()} within 150 units, nearest {g.Min(i => i.Distance):0} units away)" }).ToList();
            MinimapModesStatusText.Text = items.Count == 0 ? "No set piece within 150 units." : "Sizes listed. Tick the sizes you want to see (tick the set piece box above).";
            await ApplySetPieceSizesAsync();
        }
        catch (Exception ex) { MinimapModesStatusText.Text = "Not available: " + ex.Message; }
    }

    private async void SetPieceSizeClicked(object sender, RoutedEventArgs e) => await ApplySetPieceSizesAsync();

    private async Task ApplySetPieceSizesAsync()
    {
        try
        {
            var chosen = (SetPieceList.ItemsSource as IEnumerable<SetPieceRow>)?.Where(r => r.Selected).Select(r => r.Size).ToList();
            await _bridge.SetSetPieceSizesAsync(AppContext.BaseDirectory, chosen is { Count: > 0 } ? chosen : new List<int> { -1 }, _lifetime.Token);   // nothing ticked = draw none (size -1 never occurs)
        }
        catch (Exception ex) { MinimapModesStatusText.Text = "Not available: " + ex.Message; }
    }

    private int OutlineCategories() => (OutlineContainersBox.IsChecked == true ? 1 : 0) | (OutlineBreakablesBox.IsChecked == true ? 2 : 0);

    // a category box was clicked while the outline is on: send the new set (with nothing ticked the outline would show nothing: keep one)
    private async void OutlineKindsChanged(object sender, RoutedEventArgs e)
    {
        if (OutlineBox.IsChecked != true) return;
        var mask = OutlineCategories();
        if (mask == 0) { OutlineContainersBox.IsChecked = true; mask = 1; }
        try { await _bridge.SetOutlineAsync(AppContext.BaseDirectory, true, mask, _lifetime.Token); OutlineStatusText.Text = "Categories changed."; }
        catch (Exception ex) { OutlineStatusText.Text = "Not available: " + ex.Message; }
    }

    // the colour of one obstacle kind was chosen (the boxes also carry the module's default colours until the first choice)
    private async void ObstacleColorsChanged(object? sender, Avalonia.Controls.SelectionChangedEventArgs e)
    {
        // SelectionChanged fires while the window is still being built, when the named controls are not assigned yet: do nothing then (test119 crashed the app at start here)
        if (ObsColorDecorationsBox is null || ObsColorBreakablesBox is null || ObsColorScriptedBox is null || ObsColorSetPiecesBox is null || !ObsColorSetPiecesBox.IsLoaded || _profileApplying) return;
        try
        {
            await _bridge.SetObstacleColorsAsync(AppContext.BaseDirectory, Math.Max(0, ObsColorDecorationsBox.SelectedIndex), Math.Max(0, ObsColorBreakablesBox.SelectedIndex), Math.Max(0, ObsColorScriptedBox.SelectedIndex), Math.Max(0, ObsColorSetPiecesBox.SelectedIndex), _lifetime.Token);
            MinimapModesStatusText.Text = "Obstacle colours changed.";
        }
        catch (Exception ex) { MinimapModesStatusText.Text = "Not available: " + ex.Message; }
    }

    private async void ObstacleKindsChanged(object sender, RoutedEventArgs e) => await ObstacleKindsChangedAsync();

    private async Task ObstacleKindsChangedAsync()
    {
        var kinds = (ObsDecorationsBox.IsChecked == true ? 1 : 0) | (ObsBreakablesBox.IsChecked == true ? 2 : 0) | (ObsScriptedBox.IsChecked == true ? 8 : 0) | (ObsLargeMonstersBox.IsChecked == true ? 16 : 0);
        try { await _bridge.SetObstacleKindsAsync(AppContext.BaseDirectory, kinds, _lifetime.Token); MinimapModesStatusText.Text = "Obstacle kinds changed (" + kinds + ")."; }
        catch (Exception ex) { MinimapModesStatusText.Text = "Not available: " + ex.Message; }
    }

    private async void ListNearbyObjects(object sender, RoutedEventArgs e)
    {
        try
        {
            WalkabilityStatusText.Text = "Reading …";
            var position = await _bridge.GetPlayerPositionAsync(_lifetime.Token);
            var answer = await _bridge.ListNearbyObjectsAsync(AppContext.BaseDirectory, 25, position.X, position.Z, _lifetime.Token);
            WalkabilityStatusText.Text = answer + "\nCopy the temp folder (/tmp on Linux, %TEMP% on Windows): gdc-navobj.txt and attach it to a bug report (stand next to the obstacle you mean first).";
        }
        catch (Exception ex) { WalkabilityStatusText.Text = "Not done: " + ex.Message; }
    }

    private async void RunFogProbe(object sender, RoutedEventArgs e)
    {
        try
        {
            WalkabilityStatusText.Text = "Reading …";
            var position = await _bridge.GetPlayerPositionAsync(_lifetime.Token);
            var answer = await _bridge.ProbeFogOfWarAsync(AppContext.BaseDirectory, position.X, position.Z, _lifetime.Token);
            WalkabilityStatusText.Text = answer + "\nCopy the temp folder (/tmp on Linux, %TEMP% on Windows): gdc-fogprobe.txt and attach it to a bug report.";
        }
        catch (Exception ex) { WalkabilityStatusText.Text = "Not done: " + ex.Message + "\nIf the game module wrote details they are in the temp folder (/tmp on Linux, %TEMP% on Windows): gdc-fogprobe.txt: attach it to a bug report."; }
    }

    private async void RunWalkabilityProbe(object sender, RoutedEventArgs e)
    {
        try
        {
            WalkabilityStatusText.Text = "Reading …";
            var position = await _bridge.GetPlayerPositionAsync(_lifetime.Token);
            var answer = await _bridge.ProbeWalkabilityAsync(AppContext.BaseDirectory, position.X, position.Z, _lifetime.Token);
            WalkabilityStatusText.Text = answer + "\nCopy the temp folder (/tmp on Linux, %TEMP% on Windows): gdc-navprobe.txt and the temp folder (/tmp on Linux, %TEMP% on Windows): gdc-navdata.bin and attach them to a bug report.";
        }
        catch (Exception ex) { WalkabilityStatusText.Text = "Not done: " + ex.Message + "\nIf the game module wrote details they are in the temp folder (/tmp on Linux, %TEMP% on Windows): gdc-navprobe.txt: attach it to a bug report."; }
    }

    private void MinimapZoomSliderChanged(object? sender, Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (MinimapZoomValueText is not null) MinimapZoomValueText.Text = $"{e.NewValue:0.0} x";
        ScheduleMinimapApply();
    }

    // the sliders and the colour of the minimap and outline map apply by themselves a moment after the last change (they used to need the Apply button, which sits far above them)
    private Avalonia.Threading.DispatcherTimer? _minimapApplyTimer;
    private void ScheduleMinimapApply()
    {
        if (MinimapKeyBox is null || OutlineMapBox is null || !MinimapKeyBox.IsLoaded || _profileApplying || !_viewModel.IsConnected || MinimapKeyBox.IsChecked != true) return;
        _minimapApplyTimer ??= new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        _minimapApplyTimer.Tick -= MinimapApplyTick; _minimapApplyTimer.Tick += MinimapApplyTick;
        _minimapApplyTimer.Stop(); _minimapApplyTimer.Start();
    }
    private async void MinimapApplyTick(object? sender, EventArgs e)
    {
        _minimapApplyTimer?.Stop();
        // the state may have changed in the 450 ms since the slider moved: disconnect, game closed, profile being applied, switch off
        if (_shutdownStarted || _extStopping || _profileApplying || !_viewModel.IsConnected || !_bridge.IsGameProcessRunning || MinimapKeyBox.IsChecked != true) return;
        await ApplyMinimapModesAsync(automatic: true);
    }
    private void OutlineLookSelectionChanged(object? sender, Avalonia.Controls.SelectionChangedEventArgs e) => ScheduleMinimapApply();

    private void OutlineSliderChanged(object? sender, Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (ReferenceEquals(sender, OutlineAlphaSlider) && OutlineAlphaValueText is not null) OutlineAlphaValueText.Text = $"{(int)Math.Round(e.NewValue)} %";
        else if (ReferenceEquals(sender, OutlineScaleSlider) && OutlineScaleValueText is not null) OutlineScaleValueText.Text = $"{(int)Math.Round(e.NewValue)} px/unit";
        else if (ReferenceEquals(sender, OutlineWidthSlider) && OutlineWidthValueText is not null) OutlineWidthValueText.Text = $"{(int)Math.Round(e.NewValue)} px";
        else if (ReferenceEquals(sender, OutlineRadiusSlider) && OutlineRadiusValueText is not null) OutlineRadiusValueText.Text = $"{(int)Math.Round(e.NewValue)} units";
        ScheduleMinimapApply();
    }

    private void MinimapSizeSliderChanged(object? sender, Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (MinimapSizeValueText is not null) MinimapSizeValueText.Text = $"{e.NewValue:0.0} x";
        ScheduleMinimapApply();
    }

    private async void ForgetOutlineMap(object sender, RoutedEventArgs e)
    {
        try { await _bridge.ForgetOutlineMapAsync(AppContext.BaseDirectory, _lifetime.Token); MinimapModesStatusText.Text = "The remembered outline was forgotten; it builds up again as you explore."; }
        catch (Exception ex) { MinimapModesStatusText.Text = "Not available: " + ex.Message; }
    }

    private async void ApplyMinimapModes(object sender, RoutedEventArgs e) => await ApplyMinimapModesAsync();

    private async Task ApplyMinimapModesAsync(bool automatic = false)
    {
        var on = MinimapKeyBox.IsChecked == true;
        try
        {
            await _bridge.SetMinimapModesAsync(AppContext.BaseDirectory, on, Math.Round(MinimapZoomSlider.Value, 1), Math.Round(MinimapSizeSlider.Value, 1), _lifetime.Token);
            var outline = on && OutlineMapBox.IsChecked == true;
            double? px = null, pz = null;
            if (outline) { try { var pos = await _bridge.GetPlayerPositionAsync(_lifetime.Token); px = pos.X; pz = pos.Z; } catch (Exception) { } }   // the module finds where the character's position is stored by comparing with this
            var outAnswer = await _bridge.SetOutlineMapAsync(AppContext.BaseDirectory, outline, OutlineAlphaSlider.Value / 100.0, OutlineScaleSlider.Value, OutlineRadiusSlider.Value, px, pz, _lifetime.Token);
            if (outline) await _bridge.SetOutlineLookAsync(AppContext.BaseDirectory, (int)Math.Round(OutlineWidthSlider.Value), OutlineGlowBox.IsChecked == true, Math.Max(0, OutlineColorBox.SelectedIndex), _lifetime.Token);
            if (outline) await _bridge.SetObstacleColorsAsync(AppContext.BaseDirectory, Math.Max(0, ObsColorDecorationsBox.SelectedIndex), Math.Max(0, ObsColorBreakablesBox.SelectedIndex), Math.Max(0, ObsColorScriptedBox.SelectedIndex), Math.Max(0, ObsColorSetPiecesBox.SelectedIndex), _lifetime.Token);
            if (outline) await _bridge.SetOutlineFullScreenAsync(AppContext.BaseDirectory, OutlineFullBox.IsChecked == true, _lifetime.Token);
            if (outline) await _bridge.SetOutlineFogAsync(AppContext.BaseDirectory, OutlineFogBox.IsChecked == true, _lifetime.Token);
            MinimapModesStatusText.Text = on ? $"On: press N in the game to switch between the normal minimap, {MinimapZoomSlider.Value:0.0} x the area in a {MinimapSizeSlider.Value:0.0} x bigger window" + (outline ? " and the outline map." + (outAnswer.Contains("position=ok", StringComparison.Ordinal) ? "" : " Character position: " + outAnswer[(outAnswer.IndexOf("position=", StringComparison.Ordinal) + 9)..]) : ".") : "Off.";
        }
        catch (Exception ex)
        {
            if (!automatic) MinimapKeyBox.IsChecked = false;   // a failed automatic apply (a slider moved) only says so: the next change tries again, the switch is not touched behind the user's back
            MinimapModesStatusText.Text = "Not available: " + ex.Message;
        }
    }

    private void MapAlphaSliderChanged(object? sender, Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        var text = $"{(int)Math.Round(e.NewValue)} %";
        if (ReferenceEquals(sender, MapAlphaSlider) && MapAlphaValueText is not null) MapAlphaValueText.Text = text;
        else if (ReferenceEquals(sender, BigMapAlphaSlider) && BigMapAlphaValueText is not null) BigMapAlphaValueText.Text = text;
    }

    private async void ApplyMapAlpha(object sender, RoutedEventArgs e) => await SetMapAlphaUiAsync(MapAlphaSlider.Value, false);
    private async void ResetMapAlpha(object sender, RoutedEventArgs e) { MapAlphaSlider.Value = 65; await SetMapAlphaUiAsync(65, false); }
    private async void ApplyBigMapAlpha(object sender, RoutedEventArgs e) => await SetMapAlphaUiAsync(BigMapAlphaSlider.Value, true);
    private async void ResetBigMapAlpha(object sender, RoutedEventArgs e) { BigMapAlphaSlider.Value = 100; await SetMapAlphaUiAsync(100, true); }

    private async Task SetMapAlphaUiAsync(double percent, bool bigMap)
    {
        try
        {
            await _bridge.SetMapAlphaAsync(AppContext.BaseDirectory, percent / 100.0, bigMap, _lifetime.Token);
            if (bigMap) _bigMapAlphaChanged = percent < 99.5; else _mapAlphaChanged = Math.Abs(percent - 65) > 0.5;
            MapAlphaStatusText.Text = $"{(bigMap ? "Big map" : "Minimap")} set to {(int)Math.Round(percent)} %." + (bigMap ? " Open the big map (M) to see it." : "");
        }
        catch (Exception ex) { MapAlphaStatusText.Text = "Not available: " + ex.Message; }
    }

    private async void ToggleOutline(object sender, RoutedEventArgs e) => await ToggleOutlineAsync();

    private async Task ToggleOutlineAsync()
    {
        var on = OutlineBox.IsChecked == true;
        OutlineBox.IsEnabled = false;
        try
        {
            var answer = await _bridge.SetOutlineAsync(AppContext.BaseDirectory, on, OutlineCategories() == 0 ? 3 : OutlineCategories(), _lifetime.Token);
            OutlineStatusText.Text = on ? "On (" + answer["OK OUTLINE 1".Length..].Trim() + "). New objects are picked up while you walk. Leave it on for the whole session or switch it off here." : "Off.";
        }
        catch (Exception ex)
        {
            OutlineBox.IsChecked = !on;
            OutlineStatusText.Text = "Not available: " + ex.Message;
        }
        finally { OutlineBox.IsEnabled = _viewModel.IsConnected; }
    }

    private async void ShowPerfectRollsStats(object sender, RoutedEventArgs e)
    {
        try
        {
            var text = await GameBridgeClient.PerfectRollsStatsAsync(_lifetime.Token);
            PerfectRollsStatsText.Text = "Calls since switched on (spawn or load an item, then press again):\n" + string.Join("\n", text.Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0 && x != "END" && !x.StartsWith("ROLLSTATS", StringComparison.Ordinal)));
        }
        catch (Exception ex) { PerfectRollsStatsText.Text = "Not available: " + ex.Message; }
    }
}
