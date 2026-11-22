using Avalonia.Interactivity;
using GrimDawnCompanion.Core;

namespace GrimDawnCompanion.App;

public partial class MainWindow
{
    private async void TogglePerfectRolls(object sender, RoutedEventArgs e)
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

    private bool _mapAlphaChanged;

    private void MapAlphaSliderChanged(object? sender, Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (MapAlphaValueText is not null) MapAlphaValueText.Text = $"{(int)Math.Round(e.NewValue)} %";
    }

    private async void ApplyMapAlpha(object sender, RoutedEventArgs e) => await SetMapAlphaUiAsync(MapAlphaSlider.Value);

    private async void ResetMapAlpha(object sender, RoutedEventArgs e) { MapAlphaSlider.Value = 65; await SetMapAlphaUiAsync(65); _mapAlphaChanged = false; }

    private async Task SetMapAlphaUiAsync(double percent)
    {
        try
        {
            await _bridge.SetMapAlphaAsync(AppContext.BaseDirectory, percent / 100.0, _lifetime.Token);
            _mapAlphaChanged = Math.Abs(percent - 65) > 0.5;
            MapAlphaStatusText.Text = $"Set to {(int)Math.Round(percent)} %. Open the big map (M) again to see it.";
        }
        catch (Exception ex) { MapAlphaStatusText.Text = "Not available: " + ex.Message; }
    }

    private async void ToggleOutline(object sender, RoutedEventArgs e)
    {
        var on = OutlineBox.IsChecked == true;
        OutlineBox.IsEnabled = false;
        try
        {
            var answer = await _bridge.SetOutlineAsync(AppContext.BaseDirectory, on, _lifetime.Token);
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
            PerfectRollsStatusText.Text = "Calls since switched on (spawn or load an item, then press again):\n" + string.Join("\n", text.Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0 && x != "END" && !x.StartsWith("ROLLSTATS", StringComparison.Ordinal)));
        }
        catch (Exception ex) { PerfectRollsStatusText.Text = "Not available: " + ex.Message; }
    }
}
