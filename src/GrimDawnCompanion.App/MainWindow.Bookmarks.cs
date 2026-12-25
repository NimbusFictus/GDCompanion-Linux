using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using GrimDawnCompanion.Core;

namespace GrimDawnCompanion.App;

public partial class MainWindow
{
    private BookmarkHotkey? _pendingBookmarkHotkey;
    private DispatcherTimer? _bookmarkHotkeyTimer;
    private readonly Dictionary<BookmarkHotkey, BookmarkHotkeyEdge> _bookmarkKeyEdges = new();
    private bool _bookmarkPollPrimed;
    private readonly BookmarkActivationGuard _bookmarkReturnGuard = new();
    private bool _bookmarkReadinessBusy;
    private long _bookmarkNextReadinessCheck;

    private async Task PollBookmarkReadinessAsync()
    {
        _bookmarkReadinessBusy=true;
        var started=Environment.TickCount64;
        var process=_bridge.ProcessId;
        try
        {
            var capture=await _bridge.ReadBookmarkLocationAsync(_lifetime.Token);
            if(!BookmarkGameHasFocus() || _bookmarkBusy || _viewModel.IsBusy || process!=_bridge.ProcessId)
                _bookmarkReturnGuard.InvalidateReadiness();
            else _bookmarkReturnGuard.ObserveReady(started,Environment.TickCount64,
                $"{process}:{capture.PlayerId}:{capture.Location.CharacterName}:{capture.Location.World}:{capture.Location.Region}");
        }
        catch { _bookmarkReturnGuard.InvalidateReadiness(); }
        finally { _bookmarkReadinessBusy=false; _bookmarkNextReadinessCheck=Environment.TickCount64+300; }
    }

    private void CaptureBookmarkHotkey(object? sender, KeyEventArgs e)
    {
        // Preserve normal keyboard navigation out of the capture control.
        if (e.Key == Key.Tab) return;
        e.Handled = true;
        var key = e.Key;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift) return;
        // Map Avalonia key to a virtual key code for BookmarkHotkey
        var vk = (int)key;
        var modifiers = ((e.KeyModifiers & KeyModifiers.Control) != 0 ? 2 : 0) |
                        ((e.KeyModifiers & KeyModifiers.Alt) != 0 ? 1 : 0) |
                        ((e.KeyModifiers & KeyModifiers.Shift) != 0 ? 4 : 0);
        var candidate = new BookmarkHotkey(vk, modifiers);
        try { candidate.Validate(); _pendingBookmarkHotkey = candidate; BookmarkHotkeyBox.Text = candidate.ToString(); }
        catch (Exception ex) { _pendingBookmarkHotkey = null; BookmarkHotkeyBox.Text = ex.Message; }
    }

    private async void AssignBookmarkHotkey(object sender, RoutedEventArgs e)
    {
        if (_pendingBookmarkHotkey is null) { await ShowDialogAsync("Enter a key combination first.", "Bookmark hotkey"); return; }
        await SetBookmarkHotkeyAsync(_pendingBookmarkHotkey);
    }
    private async void ClearBookmarkHotkey(object sender, RoutedEventArgs e) => await SetBookmarkHotkeyAsync(null);

    private async Task SetBookmarkHotkeyAsync(BookmarkHotkey? hotkey)
    {
        if (_bookmarkBusy) return;
        if (_viewModel.SelectedBookmark is not { } bookmark) { await ShowDialogAsync("Select a bookmark first.", "Bookmark hotkey"); return; }
        _bookmarkBusy = true; UpdateBookmarkUi();
        try
        {
            ShowStoredBookmarks(await _bookmarkStore.SetHotkeyAsync(bookmark.Id, hotkey, _lifetime.Token));
            _pendingBookmarkHotkey = null;
            BookmarkHotkeyBox.Text = "Press a key combination here";
            SetStatus(hotkey is null ? "Hotkey removed" : "Hotkey saved", bookmark.Name + (hotkey is null ? " has no assigned hotkey." : $": {hotkey}. Saved, but hotkeys do not fire on Linux yet (the game window's key state cannot be read); use the Return button."), 100);
        }
        catch (Exception ex) { await ShowDialogAsync(ex.Message, "Could not update hotkey"); }
        finally { _bookmarkBusy = false; UpdateBookmarkUi(); }
    }

    private async void RefreshBookmarkNames(object sender, RoutedEventArgs e)
    {
        if (_bookmarkBusy) return;
        _bookmarkBusy = true; UpdateBookmarkUi();
        try
        {
            var names = new Dictionary<Guid, string>();
            foreach (var bookmark in _viewModel.PositionBookmarks.ToArray())
            {
                if (bookmark.LocationName is not null || bookmark.MapFingerprint != _navigationCatalog?.SourceFingerprint) continue;
                var name = await _bridge.ReadBookmarkNameAsync(bookmark.Location, _lifetime.Token);
                if (name is not null) names[bookmark.Id] = name;
            }
            if (names.Count != 0) ShowStoredBookmarks(await _bookmarkStore.SetLocationNamesAsync(names, _lifetime.Token));
            SetStatus("Location names refreshed", $"Identified {names.Count} locations. For remaining older bookmarks, travel near the saved area in the matching campaign world and refresh again. No character was moved.", 100);
        }
        catch (Exception ex) { await ShowDialogAsync(ex.Message, "Could not identify locations"); }
        finally { _bookmarkBusy = false; UpdateBookmarkUi(); }
    }

    private void StartBookmarkHotkeys()
    {
        if (!BookmarkHotkeysWork || _bookmarkHotkeyTimer is not null || _shutdownStarted) return;
        _bookmarkHotkeyTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        _bookmarkHotkeyTimer.Tick += PollBookmarkHotkeys;
        _bookmarkHotkeyTimer.Start();
    }

    private bool BookmarkGameHasFocus()
    {
        // On Linux, we can't easily check if the Wine process has foreground focus.
        // This is a stub — hotkeys will work only when the companion has focus
        // or can be extended with X11 event monitoring.
        if (!_bridge.IsConnected || _bridge.ProcessId is not int process || process <= 0 || _shutdownStarted) return false;
        return true; // TODO: X11 focus detection for Wine windows
    }

    // key detection is a stub on Linux (see BookmarkKeyDown): until it exists the readiness poll (a bridge read every 300 ms that competes with the radar and the assists) is not run
    private static readonly bool BookmarkHotkeysWork = false;   // the hotkey card is hidden and the poll timer is not started while this is false

    private static bool BookmarkKeyDown(int key)
    {
        // On Linux, use X11 key state polling or Avalonia's global key hooks.
        // For now, this is a stub that returns false.
        return false;
    }

    private void PollBookmarkHotkeys(object? sender, EventArgs e)
    {
        var focused = BookmarkGameHasFocus();
        var eligible = _bookmarkPollPrimed && focused && !_bookmarkBusy && !_viewModel.IsBusy &&
            _bridge.SupportsPersistentBookmarks && _navigationCatalog is not null;
        if(!eligible) _bookmarkReturnGuard.InvalidateReadiness();
        else if(BookmarkHotkeysWork && !_bookmarkReadinessBusy && Environment.TickCount64>=_bookmarkNextReadinessCheck && _viewModel.PositionBookmarks.Any(b=>b.Hotkey is not null))
            _=PollBookmarkReadinessAsync();
        eligible=eligible && _bookmarkReturnGuard.IsReady(Environment.TickCount64);
        PositionBookmark? activate = null;
        foreach (var bookmark in _viewModel.PositionBookmarks)
        {
            if (bookmark.Hotkey is not { } hotkey) continue;
            if (!_bookmarkKeyEdges.TryGetValue(hotkey, out var edge))
            {
                edge = new BookmarkHotkeyEdge(); _bookmarkKeyEdges.Add(hotkey, edge);
                edge.Update(BookmarkKeyDown(hotkey.Key), false);
            }
            if (edge.Update(BookmarkKeyDown(hotkey.Key), eligible)) activate ??= bookmark;
        }
        _bookmarkPollPrimed = true;
        if (activate is not null) _ = ReturnToPositionBookmarkAsync(activate, fromHotkey: true);
    }

    private void StopBookmarkHotkeys()
    {
        _bookmarkHotkeyTimer?.Stop();
    }
}