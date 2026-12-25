using Avalonia.Interactivity;
using GrimDawnCompanion.Core;

namespace GrimDawnCompanion.App;

public partial class MainWindow
{
    private async void TogglePetsInvincible(object sender, RoutedEventArgs e) => await TogglePetsInvincibleAsync();

    private async Task TogglePetsInvincibleAsync()
    {
        var on = PetsInvincibleBox.IsChecked == true;
        PetsInvincibleBox.IsEnabled = false;
        try
        {
            await _bridge.SetPetsInvincibleAsync(AppContext.BaseDirectory, on, _lifetime.Token);
            PetsStatusText.Text = on ? "On: your pets take no damage. Summon them (again) if they are already out; the change applies to every pet right away." : "Off: pets take damage again.";
        }
        catch (Exception ex)
        {
            PetsInvincibleBox.IsChecked = !on;
            PetsStatusText.Text = "Not available: " + ex.Message;
        }
        finally { PetsInvincibleBox.IsEnabled = _viewModel.IsConnected; }
    }

    /// <summary>After connecting: when the module is still loaded in the game (the app was closed or crashed without unloading it), show its real switches instead of "off".</summary>
    private async Task SyncExtensionSwitchesAsync()
    {
        var state = await GameBridgeClient.ExtSwitchesAsync(_lifetime.Token);
        if (state is null) return;
        PetsInvincibleBox.IsChecked = state.Value.Pets;
        PerfectRollsBox.IsChecked = state.Value.Rolls;
        // the module is still in the game (the app was killed): the PING does not report the map switches, and the app starts with them off, so put the module in line instead of leaving pins, the N key and the outline map running behind boxes that show off
        // best effort, one command each (the first answers an error while the map is not watched, the rest must still run): the next switch the user touches sends its own state
        try { await GameBridgeClient.SetMapDrawAsync(false, false, _lifetime.Token); } catch (Exception) { }
        try { await GameBridgeClient.SetMapPinsMiniAsync(false, _lifetime.Token); } catch (Exception) { }
        try { await _bridge.SetMapRadarPinsAsync(AppContext.BaseDirectory, [], _lifetime.Token, loadIfNeeded: false); } catch (Exception) { }
        try { await _bridge.SetOutlineMapAsync(AppContext.BaseDirectory, false, 0.5, 8, 150, null, null, _lifetime.Token); } catch (Exception) { }
        try { await _bridge.SetMinimapModesAsync(AppContext.BaseDirectory, false, Math.Round(MinimapZoomSlider.Value, 1), Math.Round(MinimapSizeSlider.Value, 1), _lifetime.Token); } catch (Exception) { }
        var outline = await GameBridgeClient.ExtOutlineAsync(_lifetime.Token);
        if (outline == true && OutlineBox is not null) { OutlineBox.IsChecked = true; OutlineStatusText.Text = "Already on (the module was still loaded in the game)."; }
        if (state.Value.Pets) PetsStatusText.Text = "Already on (the module was still loaded in the game).";
        if (state.Value.Rolls) PerfectRollsStatusText.Text = "Already on (the module was still loaded in the game).";
    }

    /// <summary>Puts the game's table back and unloads the module; called on disconnect and on close.</summary>
    private async Task StopPetsExtensionAsync(bool gameRunning = true)
    {
        _extStopping = true;   // nothing may load the module again from here on (the radar update, the minimap timer); the next connect lifts it
        if (gameRunning) { try { await ClearRadarPinsAsync(); } catch (Exception) { } }   // while the module is still there
        _radarPinsSent = false; _radarPinsKey = "";
        if (PetsInvincibleBox is not null) PetsInvincibleBox.IsChecked = false;
        if (PetsStatusText is not null) PetsStatusText.Text = "";
        if (PerfectRollsBox is not null) PerfectRollsBox.IsChecked = false;
        if (PerfectRollsStatusText is not null) PerfectRollsStatusText.Text = "";
        if (MinimapKeyBox is not null) MinimapKeyBox.IsChecked = false;
        if (OutlineMapBox is not null) OutlineMapBox.IsChecked = false;
        if (MinimapModesStatusText is not null) MinimapModesStatusText.Text = "";
        if (OutlineBox is not null) OutlineBox.IsChecked = false;
        if (OutlineStatusText is not null) OutlineStatusText.Text = "";
        if (MapCrossBox is not null) MapCrossBox.IsChecked = false;
        if (MapPinsBox is not null) MapPinsBox.IsChecked = false;
        if (MapPinsMiniBox is not null) MapPinsMiniBox.IsChecked = false;
        if (EntrancePinsBox is not null) EntrancePinsBox.IsChecked = false;   // the pins are gone with the module
        if (!gameRunning) { _mapAlphaChanged = false; _bigMapAlphaChanged = false; return; }   // the game that had the module is gone: it died with it. Any call now would inject the module into a NEW game that is a few seconds old
        if (_mapAlphaChanged) { try { await _bridge.SetMapAlphaAsync(AppContext.BaseDirectory, 0.65, false, CancellationToken.None); } catch (Exception) { } _mapAlphaChanged = false; }   // the game keeps the value after the module is gone: put the game's own back
        string? answer = null;
        try { answer = await GameBridgeClient.ShutdownExtensionAsync(CancellationToken.None); } catch (Exception) { }
        if (answer is not null && answer.StartsWith("ERROR", StringComparison.Ordinal))
        {   // the module stays loaded and the game may still have the patches: show the truth instead of "off"
            try
            {
                var state = await GameBridgeClient.ExtSwitchesAsync(CancellationToken.None);
                if (state is not null)
                {
                    if (PetsInvincibleBox is not null) PetsInvincibleBox.IsChecked = state.Value.Pets;
                    if (PerfectRollsBox is not null) PerfectRollsBox.IsChecked = state.Value.Rolls;
                }
            }
            catch (Exception) { }
            if (PerfectRollsStatusText is not null) PerfectRollsStatusText.Text = "The module could not restore the game and stays loaded: " + answer;
        }
    }
}
