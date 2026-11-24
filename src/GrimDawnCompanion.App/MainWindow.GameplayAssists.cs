using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using GrimDawnCompanion.Core;

namespace GrimDawnCompanion.App;

public partial class MainWindow
{
    private DispatcherTimer? _assistTimer, _assistSpeedTimer;
    private readonly SemaphoreSlim _assistGate = new(1, 1);
    private GameplayAssistStatus? _assistStatus;
    private bool _assistChanging, _assistRendering, _assistSuspended;
    private int _assistOperation;

    private void StartGameplayAssistUi()
    {
        ++_assistOperation;
        _assistSuspended = false;
        _assistStatus = null;
        _profileAppliedPlayer = 0;   // a new connection: the startup profile is applied again for the character that gets loaded
        ResetAssistSelection();
        AssistOptionsPanel.IsEnabled = false;
        _assistTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(750) };
        _assistTimer.Tick -= PollGameplayAssists;
        _assistTimer.Tick += PollGameplayAssists;
        if (!_bridge.SupportsGameplayAssists)
        {
            AssistStatusText.Text = "Unavailable: reconnect with the new bridge and a supported game build.";
            return;
        }
        _assistTimer.Start();
        PollGameplayAssists(this, EventArgs.Empty);
    }

    private void ResetAssistSelection()
    {
        _assistSpeedTimer?.Stop();
        _assistRendering = true;
        try
        {
            if (AssistInvincibleBox is not null) AssistInvincibleBox.IsChecked = false;
            if (AssistEnergyBox is not null) AssistEnergyBox.IsChecked = false;
            if (AssistCooldownBox is not null) AssistCooldownBox.IsChecked = false;
            if (AssistSpeedBox is not null) AssistSpeedBox.IsChecked = false;
            if (AssistSpeedSlider is not null) AssistSpeedSlider.Value = 100;
        }
        finally { _assistRendering = false; }
        SetAssistIndicator(false);
    }

    private void SetAssistIndicator(bool active, bool stopping = false)
    {
        if (AssistIndicatorText is not null)
            AssistIndicatorText.Text = stopping ? "Assists Stopping" : active ? "Assists Active" : "Assists Inactive";
        var badgeColor = active || stopping ? "#163F43" : "#17243A";
        var dotColor = active || stopping ? "#55D6BE" : "#9AAAC2";
        if (AssistStatusBadge is not null) AssistStatusBadge.Background = new SolidColorBrush(Color.Parse(badgeColor));
        if (AssistStatusDot is not null) AssistStatusDot.Fill = new SolidColorBrush(Color.Parse(dotColor));
    }

    private void RenderAssistStatus(GameplayAssistStatus state, bool forceSelection = false)
    {
        if (forceSelection || (!_assistChanging && (_assistStatus is null || state.PlayerId != _assistStatus.PlayerId || state.Mask != _assistStatus.Mask || state.SpeedPercent != _assistStatus.SpeedPercent)))
        {
            _assistSpeedTimer?.Stop();
            _assistRendering = true;
            try
            {
                AssistInvincibleBox.IsChecked = (state.Mask & 1) != 0;
                AssistEnergyBox.IsChecked = (state.Mask & 2) != 0;
                AssistCooldownBox.IsChecked = (state.Mask & 4) != 0;
                AssistSpeedBox.IsChecked = (state.Mask & 8) != 0;
                AssistSpeedSlider.Value = state.SpeedPercent;
            }
            finally { _assistRendering = false; }
        }
        _assistStatus = state;
        ProfileCharacterLoaded(state.PlayerId);
        SetAssistIndicator(state.Active);
        AssistStatusText.Text = state.PlayerId == 0 ? "Load a single-player character to use assists." :
            state.Active ? "Assists active for the current character. Uncheck an assist to turn it off." : "All assists are off.";
        AssistOptionsPanel.IsEnabled = state.PlayerId != 0 && !_assistSuspended && !_assistChanging;
    }

    private void FailGameplayAssistUi(string message, Exception ex)
    {
        // Never retry an enable or renew a stale lease after uncertainty.
        var mayBeActive = _assistStatus?.Active == true || _assistChanging;
        _assistStatus = null;
        _assistSuspended = true;
        ResetAssistSelection();
        if (mayBeActive) SetAssistIndicator(false, stopping: true);
        AssistOptionsPanel.IsEnabled = false;
        AssistStatusText.Text = message + " Connection renewal has stopped; overrides expire within four seconds. Resume the game to finish movement cleanup, then disconnect and reconnect to recheck. " + ex.Message;
    }

    private async void PollGameplayAssists(object? sender, EventArgs e)
    {
        if (_assistSuspended || _shutdownStarted || !_assistGate.Wait(0)) return;
        var operation = _assistOperation;
        try
        {
            var state = _assistStatus?.Active == true
                ? await _bridge.PulseGameplayAssistsAsync(_assistStatus.Revision, _lifetime.Token)
                : await _bridge.GetGameplayAssistsAsync(_lifetime.Token);
            if (operation == _assistOperation && !_assistSuspended) RenderAssistStatus(state);
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("ASSISTS_EXPIRED_OR_STOPPED", StringComparison.Ordinal))
        {   // the connection was busy for longer than the 4 s lease: the game ended the assists by itself. That is a state, not a lost connection: show it as it is
            // the answer may also mean a request the game thread ran too late: the status read says what the game really holds, and only a status that still shows the assists as active leads to another renewal
            try { var now = await _bridge.GetGameplayAssistsAsync(_lifetime.Token); if (operation == _assistOperation && !_assistSuspended) RenderAssistStatus(now); }
            catch (BridgeBusyException) { /* busy again: the next tick reads the status */ }
            catch (Exception ex2) { if (operation == _assistOperation && !_assistSuspended) FailGameplayAssistUi("Assists stopped or connection check lost.", ex2); }
        }
        catch (BridgeBusyException) { /* another command held the connection: this renewal is skipped, the next tick tries again (the lease runs out by itself if it stays busy) */ }
        catch (Exception ex)
        {
            if (operation == _assistOperation && !_assistSuspended)
                FailGameplayAssistUi("Assists stopped or connection check lost.", ex);
        }
        finally { _assistGate.Release(); }
    }

    private async void ToggleGameplayAssist(object sender, RoutedEventArgs e)
    {
        if (_assistChanging || _assistSuspended || _assistStatus is null || _assistStatus.PlayerId == 0) return;
        var box = (CheckBox)sender;
        uint flag = box == AssistInvincibleBox ? 1u : box == AssistEnergyBox ? 2u : box == AssistCooldownBox ? 4u : 8u;
        var change = GameplayAssistSelection.Toggle(_assistStatus, flag, box.IsChecked == true, (uint)AssistSpeedSlider.Value);
        await ChangeGameplayAssistsAsync(_assistStatus, change);
    }

    private void GameplayAssistSpeedChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (_assistRendering || _assistChanging || _assistSuspended || _assistStatus is null || (_assistStatus.Mask & 8) == 0) return;
        _assistSpeedTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _assistSpeedTimer.Tick -= CommitGameplayAssistSpeed;
        _assistSpeedTimer.Tick += CommitGameplayAssistSpeed;
        _assistSpeedTimer.Stop();
        _assistSpeedTimer.Start();
    }

    private async void CommitGameplayAssistSpeed(object? sender, EventArgs e)
    {
        _assistSpeedTimer?.Stop();
        if (_assistChanging || _assistSuspended || _assistStatus is null || (_assistStatus.Mask & 8) == 0) return;
        await ChangeGameplayAssistsAsync(_assistStatus,
            GameplayAssistSelection.Toggle(_assistStatus, 8, true, (uint)AssistSpeedSlider.Value));
    }

    private async Task ChangeGameplayAssistsAsync(GameplayAssistStatus inspected, GameplayAssistSelection change)
    {
        _assistSpeedTimer?.Stop();
        _assistChanging = true;
        AssistOptionsPanel.IsEnabled = false;
        var operation = _assistOperation;
        var gateHeld = false;
        try
        {
            await _assistGate.WaitAsync(_lifetime.Token);
            gateHeld = true;
            if (operation != _assistOperation || _assistSuspended || _shutdownStarted || !change.MatchesContext(inspected, _assistStatus)) return;
            if (change.Mask == inspected.Mask && change.SpeedPercent == inspected.SpeedPercent) return;
            AssistStatusText.Text = "Updating gameplay assist…";
            var result = change.Mask == 0
                ? await _bridge.StopGameplayAssistsAsync(_lifetime.Token)
                : await _bridge.SetGameplayAssistsAsync(inspected.Revision, change.Mask, change.SpeedPercent, _lifetime.Token);
            if (operation == _assistOperation && !_assistSuspended) RenderAssistStatus(result, true);
        }
        catch (Exception ex)
        {
            if (operation == _assistOperation && !_assistSuspended)
                FailGameplayAssistUi("The assist change was not confirmed.", ex);
        }
        finally
        {
            if (gateHeld) _assistGate.Release();
            _assistChanging = false;
            if (!_assistSuspended && _assistStatus is not null) RenderAssistStatus(_assistStatus, true);
        }
    }

    private void SuspendGameplayAssistUi()
    {
        var mayBeActive = _assistStatus?.Active == true || _assistChanging;
        ++_assistOperation;
        _assistSuspended = true;
        _assistTimer?.Stop();
        _assistStatus = null;
        ResetAssistSelection();
        if (mayBeActive) SetAssistIndicator(false, stopping: true);
        AssistOptionsPanel.IsEnabled = false;
        AssistStatusText.Text = "Gameplay assists are off or stopping. Reconnect to check availability.";
    }
}