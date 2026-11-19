using Avalonia.Interactivity;
using GrimDawnCompanion.Core;

namespace GrimDawnCompanion.App;

public partial class MainWindow
{
    private async void TogglePetsInvincible(object sender, RoutedEventArgs e)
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

    /// <summary>Puts the game's table back and unloads the module; called on disconnect and on close.</summary>
    private async Task StopPetsExtensionAsync()
    {
        if (PetsInvincibleBox is not null) PetsInvincibleBox.IsChecked = false;
        if (PetsStatusText is not null) PetsStatusText.Text = "";
        if (PerfectRollsBox is not null) PerfectRollsBox.IsChecked = false;
        if (PerfectRollsStatusText is not null) PerfectRollsStatusText.Text = "";
        if (MapCrossBox is not null) MapCrossBox.IsChecked = false;
        if (MapPinsBox is not null) MapPinsBox.IsChecked = false;
        try { await GameBridgeClient.ShutdownExtensionAsync(CancellationToken.None); } catch (Exception) { }
    }
}
