using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Threading;
using GrimDawnCompanion.Core;

namespace GrimDawnCompanion.App;

// How the pins look and which are shown (goals 1.27 and 1.28): marker size, colour and visibility per kind of pin, arrows at the edge of the outline map for pins that are off the map, and a filter by name.
public partial class MainWindow
{
    // the 16 pin kinds of the module in order; a kind without a row here is always shown in its own colour (kinds 3, 5, 6 and 9 are unused)
    private static readonly (int Kind, string Show, string Color)[] PinKindControls =
    {
        (0, "PinShowSpawnBox", "PinColorSpawnBox"), (1, "PinShowRegularBox", "PinColorRegularBox"), (2, "PinShowHeroBox", "PinColorHeroBox"), (4, "PinShowChampionBox", "PinColorChampionBox"),
        (7, "PinShowBossBox", "PinColorBossBox"), (8, "PinShowShrineBox", "PinColorShrineBox"), (9, "PinShowEntranceBox", "PinColorEntranceBox"), (10, "PinShowLoreBox", "PinColorLoreBox"), (11, "PinShowRiftBox", "PinColorRiftBox"),
        (12, "PinShowRadarQuestBox", "PinColorRadarQuestBox"), (13, "PinShowRadarPoiBox", "PinColorRadarPoiBox"),
    };

    private string _pinFilter = "";
    private DispatcherTimer? _pinFilterTimer;

    private bool PinsOnAnyMap => MapPinsBox?.IsChecked == true || MapPinsMiniBox?.IsChecked == true;

    /// <summary>Sends size, arrows and the per-kind visibility and colour to the module (when pins are on a map; otherwise they are sent when the pins are switched on).</summary>
    private async Task SendPinLookAsync()
    {
        var kinds = new (bool Shown, int Color)[16];
        for (var i = 0; i < kinds.Length; i++) kinds[i] = (true, -1);
        foreach (var (kind, show, color) in PinKindControls)
        {
            var box = this.FindControl<CheckBox>(show); var list = this.FindControl<ComboBox>(color);
            kinds[kind] = (box?.IsChecked != false, Math.Max(0, list?.SelectedIndex ?? 0) - 1);   // list item 0 = the kind's own colour
        }
        await GameBridgeClient.SetMapPinStyleAsync(PinSizeSlider.Value, PinArrowsBox.IsChecked == true, kinds, _lifetime.Token);
    }

    private async Task PinLookChangedAsync()
    {
        if (_profileApplying || !_viewModel.IsConnected || !PinsOnAnyMap) return;
        try { await SendPinLookAsync(); PinLookStatusText.Text = "Pin look changed."; }
        catch (Exception ex) { PinLookStatusText.Text = "Not available: " + ex.Message; }
    }

    private async void PinLookClicked(object sender, RoutedEventArgs e) => await PinLookChangedAsync();

    private async void PinLookSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        // SelectionChanged fires while the window is being built, when the named controls are not assigned yet
        if (PinSizeSlider is null || PinArrowsBox is null || PinLookStatusText is null || PinColorRiftBox is null || !PinColorRiftBox.IsLoaded) return;
        await PinLookChangedAsync();
    }

    private void PinSizeChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (PinSizeValueText is null || PinLookStatusText is null) return;
        PinSizeValueText.Text = $"{e.NewValue:0.#} x";
        if (PinSizeSlider is null || !PinSizeSlider.IsLoaded) return;
        _pinSizeTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _pinSizeTimer.Tick -= PinSizeCommit; _pinSizeTimer.Tick += PinSizeCommit;
        _pinSizeTimer.Stop(); _pinSizeTimer.Start();
    }
    private DispatcherTimer? _pinSizeTimer;
    private async void PinSizeCommit(object? sender, EventArgs e) { _pinSizeTimer?.Stop(); await PinLookChangedAsync(); }

    // ---- filter by name (1.28) ----

    private void PinFilterChanged(object? sender, TextChangedEventArgs e)
    {
        if (PinFilterBox is null) return;
        _pinFilter = (PinFilterBox.Text ?? "").Trim();
        _pinFilterTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _pinFilterTimer.Tick -= PinFilterCommit; _pinFilterTimer.Tick += PinFilterCommit;
        _pinFilterTimer.Stop(); _pinFilterTimer.Start();
    }

    private async void PinFilterCommit(object? sender, EventArgs e)
    {
        _pinFilterTimer?.Stop();
        if (!_viewModel.IsConnected || !PinsOnAnyMap) return;
        try { await SyncBigMapPinsAsync(); }
        catch (Exception ex) { DropPinStatusText.Text = "Pins not updated: " + ex.Message; }
    }
}
