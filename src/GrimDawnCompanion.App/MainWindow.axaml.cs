using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.Layout;
using GrimDawnCompanion.Core;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using Application = Avalonia.Application;

namespace GrimDawnCompanion.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel = new();
    private readonly CatalogService _catalog = new();
    private readonly CompatibilityService _compatibility = new();
    private readonly QuestTokenCatalogService _tokenCatalog = new();
    private readonly WorldMarkerCatalogService _worldMarkerCatalog = new();
    private readonly GameBridgeClient _bridge = new();
    private readonly PositionBookmarkStore _bookmarkStore = new();
    private bool _bookmarkBusy;
    private string? _bookmarkProgressText;
    private readonly CancellationTokenSource _lifetime = new();
    private GameInstallation? _game;
    private CatalogDocument? _document;
    private WorldMarkerCatalog? _navigationCatalog;
    private DispatcherTimer? _navigationTimer;
    private const double NavigationCatalogRange = 48;
    private IReadOnlyList<string> _activeQuestPaths = [];
    private QuestNavigationState _questNavigationState = new();
    private bool _questStageDataReady;
    private ulong _nativeRadarContext;
    private bool _nativeRadarSubmitted;
    private IReadOnlyList<LiveMapMarkerRecord> _liveMapMarkers = [];
    private IReadOnlyList<LiveMapMarkerRecord> _regionalQuestMarkers = [];
    private string? _currentLevelPath;
    private MinimapGeometry? _minimapGeometry;
    private readonly RegionalQuestMarkerCache _questMarkerCache = new();
    private AppSettings _settings = new();
    private bool _shutdownStarted;
    private bool _shutdownComplete;
    private bool _settingsLoaded;
    private bool _navigationBusy;
    private bool _navigationPollBusy;
    private bool _refreshDataBusy;
    private int _navigationPollCount;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _viewModel;
        Loaded += async (_, _) =>
        {
            await InitializeAsync();
            var arguments = Environment.GetCommandLineArgs();
            if (arguments.Contains("--preview-dropdown", StringComparer.OrdinalIgnoreCase))
                SourceFilter.IsDropDownOpen = true;
            if (arguments.Contains("--smoke-test-window", StringComparer.OrdinalIgnoreCase))
            {
                UpdateLayout();
                Directory.CreateDirectory(CompanionDataPaths.DirectoryPath);
                var passed = _document is { Items.Count: > 0 }
                    && _navigationCatalog is not null && _bridge.ProcessId is null
                    && File.Exists(_catalog.CachePath);
                await File.WriteAllTextAsync(Path.Combine(CompanionDataPaths.DirectoryPath, "startup-result.json"),
                    JsonSerializer.Serialize(new { Passed = passed, Items = _document?.Items.Count,
                        NavigationMarkers = _navigationCatalog?.Markers.Count, Cache = _catalog.CachePath,
                        Connected = _bridge.ProcessId is not null, Status = _viewModel.StatusTitle, Detail = _viewModel.StatusDetail }));
                if (!passed)
                {
                    (Application.Current.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown(2);
                    return;
                }
                Close();
            }
        };
        Loaded += (_, _) => StartBookmarkHotkeys();
        Opened += (_, _) => FitToScreen();
        PropertyChanged += (_, e) => { if (e.Property == WindowStateProperty) WindowStateChanged(this, EventArgs.Empty); };
        Closing += CloseCompanion;
    }

    private void MinimizeWindow(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void ToggleMaximize(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void CloseWindow(object sender, RoutedEventArgs e) => Close();

    private void TitleBarPointerPressed(object sender, Avalonia.Input.PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            BeginMoveDrag(e);
    }

    /// <summary>The window has its own title bar: on a small screen (1280x800, 1366x768) a centred window of the default size would put it out of reach.</summary>
    private void FitToScreen()
    {
        if (WindowState != WindowState.Normal || (Screens.ScreenFromWindow(this) ?? Screens.Primary) is not { } screen) return;
        var width = screen.WorkingArea.Width / screen.Scaling; var height = screen.WorkingArea.Height / screen.Scaling;
        if (Width <= width && Height <= height) return;
        MinWidth = Math.Min(MinWidth, width); MinHeight = Math.Min(MinHeight, height);
        Width = Math.Min(Width, width); Height = Math.Min(Height, height);
        Position = new PixelPoint(
            screen.WorkingArea.X + (int)((width - Width) * screen.Scaling / 2),
            screen.WorkingArea.Y + (int)((height - Height) * screen.Scaling / 2));
    }

    private void WindowStateChanged(object? sender, EventArgs e)
    {
        var isMaximized = WindowState == WindowState.Maximized;
        if (MaximizeButton != null)
            MaximizeButton.Content = MaximizeIcon(isMaximized);
        if (MaximizeButton != null)
            ToolTip.SetTip(MaximizeButton, isMaximized ? "Restore Down" : "Maximize");
    }

    private async Task InitializeAsync()
    {
        _viewModel.IsBusy = true;
        try
        {
            _settingsLoaded = false;
            _settings = await AppSettings.LoadAsync();
            try { ShowStoredBookmarks(await _bookmarkStore.LoadAsync(_lifetime.Token)); }
            catch (Exception ex) { await ShowDialogAsync("Bookmarks could not be loaded. The existing file has not been changed.\n" + ex.Message, "Bookmark storage"); }
            AutoUnbridgeBox.IsChecked = _settings.AutoUnbridgeOnExit;
            AutoConnectBox.IsChecked = _settings.AutoConnect;
            SettingsRefreshProfileList();
            StartWithGameBox.IsChecked = _settings.StartWithGame;
            RefreshAutomationStatus();
            StartAutoConnectTimer();
            LoadSpawnProfiles();
            RestoreTableLayouts();
            NavigationQuestBox.IsChecked = _settings.ShowActiveQuestMarkers;
            NavigationPoiBox.IsChecked = _settings.ShowPointOfInterestMarkers;
            foreach (var box in PoiTypesPanel.Children.OfType<CheckBox>())
                box.IsChecked = (_settings.EnabledPoiTypes & Enum.Parse<PoiFilter>((string)box.Tag!)) != 0;
            _settingsLoaded = true;
            _game = GameLocator.Locate(_settings.GameDirectory);
            if (_game is null)
            {
                SetStatus("Game not found", "Choose the Grim Dawn installation folder in Settings.", 0);
                OpenGroup(SettingsGroupPage, "General");
                return;
            }
            _viewModel.GameDirectory = _game.RootDirectory;
            var tokenTask = _tokenCatalog.BuildAsync(_game, _lifetime.Token);
            _document = await _catalog.LoadAsync(cancellationToken: _lifetime.Token);
            if (_document is not null)
            {
                _viewModel.SetCatalog(_document);
                SetStatus("Catalog loaded", $"{_document.Items.Count:N0} items available while updates are checked.", 0);
            }
            await VerifyCompatibilityAsync();
            var installedFingerprint = await CatalogService.ComputeSourceFingerprintAsync(_game, _lifetime.Token);
            if (_document is null || _document.SchemaVersion < CatalogService.CurrentSchema || !string.Equals(_document.SourceFingerprint, installedFingerprint, StringComparison.OrdinalIgnoreCase))   // a catalog of an older schema lacks newer data (pets, skill names, place names): rebuild it by itself
                await RebuildCatalogAsync(automatic: true);
            else
                SetStatus("Ready", $"Catalog verified against the installed game • {_document.Items.Count:N0} items", 100);
            _viewModel.SetQuestTokens(await tokenTask);
            try
            {
                _navigationCatalogFailed = false;
                _navigationCatalog = await _worldMarkerCatalog.BuildAsync(
                    _game, _document?.QuestRecordAssociations, _lifetime.Token, _document?.QuestNavigationRecords);
            }
            catch (Exception ex)
            {
                _navigationCatalog = null; _navigationCatalogFailed = true;
                SetStatus("Navigation catalog unavailable", ex.Message, 0);
            }
            UpdateNavigationUi();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { SetStatus("Attention required", ex.Message, 0); await ShowDialogAsync(ex.Message, "Startup check"); }
        finally { _viewModel.IsBusy = false; }
    }

    private async Task VerifyCompatibilityAsync()
    {
        if (_game is null) return;
        SetStatus("Checking compatibility", "Resolving exported game symbols and refreshing fingerprints…", 12);
        var report = await _compatibility.VerifyAndUpdateAsync(_game, _lifetime.Token);
        _viewModel.SetCompatibility(report);
        if (report.Level == VerificationLevel.Failed)
            SetStatus("Bridge disabled", "A required game export is missing. Compatibility failed closed.", 0);
    }

    private async Task RebuildCatalogAsync(bool automatic)
    {
        if (_game is null) return;
        var wasBusy = _viewModel.IsBusy;
        _viewModel.IsBusy = true;
        try
        {
            var progress = new Progress<CatalogProgress>(value => SetStatus(value.Stage, value.Detail, value.Percent));
            _document = await _catalog.RebuildAsync(_game, progress: progress, cancellationToken: _lifetime.Token);
            _viewModel.SetCatalog(_document);
            _catalogGeneration++; _monsterLocator = null;   // built from the old spawn groups: rebuilt when monsters are pinned next time
            _entrancesLoaded = false; _shrines = null; _riftGates = null;   // read again from the new game files when asked for
            SetStatus("Catalog ready", $"Verified {_document.Items.Count:N0} records across {_document.Sources.Count} installed content archives.", 100);
        }
        catch (Exception ex) when (automatic && _document is not null)
        {
            SetStatus("Using cached catalog", "Automatic update failed: " + ex.Message, 0);
        }
        finally { _viewModel.IsBusy = wasBusy; }
    }

    private async void RefreshData(object sender, RoutedEventArgs e)
    {
        if (_viewModel.IsBusy || _refreshDataBusy) return;
        if (_game is null) { await ShowDialogAsync("Choose a valid Grim Dawn installation first.", "Force Refresh Data"); return; }
        if (!await ShowConfirmDialogAsync(
            "Rebuild the item catalogue and refresh compatibility, quest and navigation data from the installed game files?\n\nThis may take some time. No game archives or character saves are changed.\n\nContinue?",
            "Force Refresh Data")) return;
        _refreshDataBusy = true;
        _viewModel.IsBusy = true;
        ForceRefreshDataButton.IsEnabled = false;
        try
        {
            await VerifyCompatibilityAsync();
            await RebuildCatalogAsync(automatic: false);
            if (_game is not null)
            {
                SetStatus("Refreshing companion data", "Updating quest and navigation indexes…", 95);
                var tokens = _tokenCatalog.BuildAsync(_game, _lifetime.Token);
                var navigation = _worldMarkerCatalog.BuildAsync(_game, _document?.QuestRecordAssociations, _lifetime.Token, _document?.QuestNavigationRecords);
                _viewModel.SetQuestTokens(await tokens);
                _navigationCatalog = await navigation;
                UpdateNavigationUi();
            }
            SetStatus("Data refreshed", "Item catalog, compatibility, quest, and navigation data are up to date.", 100);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex) { await ShowDialogAsync(ex.Message, "Refresh failed"); }
        finally
        {
            _refreshDataBusy = false;
            _viewModel.IsBusy = false;
            ForceRefreshDataButton.IsEnabled = true;
        }
    }

    private async void ConnectGame(object sender, RoutedEventArgs e)
    {
        if (_viewModel.IsConnected)
        {
            _manualDisconnectPid = _bridge.ProcessId ?? AutoStart.FindRunningGame()?.Pid;   // no automatic reconnect to this game run
            await DisconnectGameAsync();
            return;
        }
        await ConnectCoreAsync(silent: false);
    }

    /// <summary>Connects to the running game. silent = automatic attempt: no dialogs, failures only show in the status line.</summary>
    private bool _connectInFlight;

    private async Task<bool> ConnectCoreAsync(bool silent)
    {
        if (_connectInFlight) { if (!silent) SetStatus("Connecting", "A connection attempt is already running.", 40); return false; }   // a manual click and the auto-connect tick must not both inject and open a relay
        _connectInFlight = true;
        try
        {
            var connected = await ConnectCoreInnerAsync(silent);
            if (connected && !silent) _manualDisconnectPid = null;   // connected by hand again: an earlier Disconnect no longer keeps auto-connect away
            return connected;
        }
        finally { _connectInFlight = false; }
    }

    private async Task<bool> ConnectCoreInnerAsync(bool silent)
    {
        if (_game is null) { if (!silent) await ShowDialogAsync("Choose a valid Grim Dawn installation first."); return false; }
        if (_viewModel.Compatibility?.CanConnect != true) { if (!silent) await ShowDialogAsync("Compatibility verification has not passed. Open Compatibility for details."); return false; }
        try
        {
            ConnectButton.IsEnabled = false;
            SetStatus("Connecting", $"Loading the {_game.ArchitectureName} bridge into the running game via Wine…", 50);
            var bridgePath = Path.Combine(AppContext.BaseDirectory, "GrimDawnBridge.dll");
            ResourceCapBypassBox.IsChecked=false;
            var handshake = await _bridge.ConnectAsync(_game, bridgePath, _lifetime.Token);
            _viewModel.IsConnected = true;
            _extStopping = false;
            try { await SyncExtensionSwitchesAsync(); } catch (Exception) { }   // before the assist poll: that poll may apply a startup profile, which the sync must not undo
            StartGameplayAssistUi();
            _ = AutoLoadPluginsAsync();   // optional, only the ticked plugins; reports in the status line and on the Mods page
            _viewModel.NotifyConnectionChanged();
            _viewModel.NavigationAvailable = _bridge.SupportsNavigationOverlay && _navigationCatalog is not null;
            _viewModel.NavigationActive = false;
            ConnectButton.Content = "Disconnect";
            ConnectButton.Background = (Brush)this.FindResource("Danger");
            ConnectButton.Foreground = Brushes.White;
            UpdateNavigationUi();
            SetStatus("Bridge active", $"Game process {_bridge.ProcessId} • {handshake}", 100);
            if (_bridge.SupportsUtilities)
            {
                try { _viewModel.Resources = await _bridge.GetResourcesAsync(_lifetime.Token); await RefreshResourceLimitsAsync(); }
                catch { }
            }
            return true;
        }
        catch (Exception ex)
        {
            SetStatus("Connection failed", ex.Message, 0);
            if (!silent) await ShowDialogAsync(ex.Message, "Could not connect");
            return false;
        }
        finally { ConnectButton.IsEnabled = true; }
    }

    private bool _disconnectInFlight;

    private async Task DisconnectGameAsync(bool silent = false)
    {
        if (_disconnectInFlight) return;   // the button and the timer must not both run it: the second one would take down a connection made in between
        _disconnectInFlight = true;
        ConnectButton.IsEnabled = false;
        try { await DisconnectGameInnerAsync(silent); }
        finally { _disconnectInFlight = false; ConnectButton.IsEnabled = true; }
    }

    private async Task DisconnectGameInnerAsync(bool silent)
    {
        var gameRunningAtStart = _bridge.IsGameProcessRunning;   // asked before anything else: the old process id, not whatever game runs now
        SuspendGameplayAssistUi();
        await StopPetsExtensionAsync(gameRunningAtStart);
        try
        {
            var gameWasRunning = _bridge.IsGameProcessRunning;
            SetStatus("Disconnecting", gameWasRunning ? "Removing the game-thread hook and unloading the bridge…" : "Clearing the closed game connection…", 60);
            await DisableNavigationOverlayAsync(clearBridgeState: gameWasRunning);
            var unloaded = await _bridge.UnloadAsync(_lifetime.Token);
            // Still connected: nothing changed, the user can try again. Connection gone without a confirmation: there is nothing left to disconnect,
            // so the window must go back to "not connected" too (it used to stay on "connected" until the app was restarted).
            if (!unloaded && _bridge.IsConnected)
                throw new InvalidOperationException("The running game did not confirm that the bridge unloaded. Close Grim Dawn before reconnecting.");
            SetAssistIndicator(false);
            _viewModel.IsConnected = false;
            ResourceCapBypassBox.IsChecked=false;
            _viewModel.Resources = null;
            CharacterLevelCapText.Text = "Connect and refresh to read the active level cap.";
            MoneyLimitText.Text = SkillLimitText.Text = AttributeLimitText.Text = DevotionLimitText.Text = "Refresh to read the current limit.";
            _viewModel.NavigationAvailable = false;
            _viewModel.NavigationActive = false;
            _viewModel.NotifyConnectionChanged();
            ConnectButton.Content = "Connect to Game";
            ConnectButton.Background = (Brush)this.FindResource("Accent");
            ConnectButton.Foreground = (Brush)this.FindResource("AccentForeground");
            UpdateNavigationUi();
            if (!unloaded)
            {
                _bridge.DisconnectLocally();
                const string lost = "The connection to the game was lost before the bridge confirmed that it unloaded. It may still be loaded in the game. The switches of the game module (pets, rolls, maps) were turned off. You can connect again; if that fails, restart Grim Dawn.";
                SetStatus("Connection lost", lost, 0);
                if (!silent) await ShowDialogAsync(lost, "Connection lost");
                return;
            }
            SetStatus(gameWasRunning ? "Bridge disabled" : "Connection cleared",
                gameWasRunning ? "The hook was removed and the bridge unloaded. Grim Dawn can remain open." : "Grim Dawn had already closed; the stale local connection was cleared.", 100);
        }
        catch (Exception ex)
        {
            if (_viewModel.IsConnected) _extStopping = false;   // still connected after all: the module may be loaded again by the next switch (the flag only blocks it while a disconnect is under way)
            SetStatus("Disconnect failed", ex.Message, 0);
            if (!silent) await ShowDialogAsync(ex.Message, "Could not disconnect");
        }
    }

    private async void SpawnItem(object sender, RoutedEventArgs e)
    {
        if (_itemSpawnBusy) return;
        if (_viewModel.SelectedItem is null) { await ShowDialogAsync("Select an item first."); return; }
        if (!int.TryParse(QuantityBox.Text, out var quantity) || quantity is < 1 or > 1000)
        {
            await ShowDialogAsync("Quantity must be a whole number from 1 to 1000."); return;
        }
        _itemSpawnBusy=true;
        if(sender is Button spawnButton) spawnButton.IsEnabled=false;
        try
        {
            if(_viewModel.SelectedPrefix.RecordPath.Length>0 || _viewModel.SelectedSuffix.RecordPath.Length>0)
            {
                await _bridge.SpawnAffixedItemAsync(_viewModel.SelectedItem,_viewModel.SelectedPrefix,_viewModel.SelectedSuffix,quantity,_viewModel.AffixIndex,_lifetime.Token);
                SetStatus("Affixed items created",$"{quantity} × {_viewModel.SelectedItem.Name}. Check inventory or nearby ground if full.",100);
                return;
            }
            var result = await _bridge.SpawnItemAsync(_viewModel.SelectedItem, quantity, CompleteComponentBox.IsChecked == true, _lifetime.Token);
            if (!result.StartsWith("OK LUA", StringComparison.Ordinal)) throw new InvalidOperationException(result);
            SetStatus("Items created", $"{quantity} × {_viewModel.SelectedItem.Name}. Check inventory or nearby ground if full.", 100);
        }
        catch (Exception ex) { await ShowDialogAsync(ex.Message, "Item spawning not completed"); }
        finally { _itemSpawnBusy=false;if(sender is Button button) button.IsEnabled=true; }
    }
    private async void SpawnSet(object sender, RoutedEventArgs e)
    {
        if (_itemSpawnBusy) return;
        var pieces = _viewModel.SelectedSetPieces;
        if (pieces.Count < 2) { await ShowDialogAsync("The selected item is not part of a set."); return; }
        if (!await ShowConfirmDialogAsync($"Spawn all {pieces.Count} pieces of '{_viewModel.SelectedItem?.SetName}'?\n\n" + string.Join("\n", pieces.Select(p => "• " + p.Name)) +
            "\n\nThe pieces are fixed items with their normal stats. They are delivered to the loaded character (inventory or nearby ground).", "Spawn entire set")) return;
        _itemSpawnBusy = true;
        if (sender is Button spawnButton) spawnButton.IsEnabled = false;
        var done = new List<string>(); string? failure = null;
        try
        {
            foreach (var piece in pieces)
            {
                var result = await _bridge.SpawnItemAsync(piece, 1, false, _lifetime.Token);
                if (!result.StartsWith("OK LUA", StringComparison.Ordinal)) { failure = $"{piece.Name}: {result}"; break; }
                done.Add(piece.Name);
            }
            if (failure is null) SetStatus("Set created", $"{_viewModel.SelectedItem?.SetName}: {done.Count} pieces. Check inventory or nearby ground if full.", 100);
            else await ShowDialogAsync($"Created {done.Count} of {pieces.Count} pieces ({string.Join(", ", done)}).\nStopped at {failure}", "Set spawning not completed");
        }
        catch (Exception ex) { await ShowDialogAsync($"Created {done.Count} of {pieces.Count} pieces.\n{ex.Message}", "Set spawning not completed"); }
        finally { _itemSpawnBusy = false; if (sender is Button button) button.IsEnabled = true; }
    }

    private bool _itemSpawnBusy;

    private async void RefreshCharacterResources(object sender, RoutedEventArgs e)
    {
        try
        {
            _viewModel.Resources = await _bridge.GetResourcesAsync(_lifetime.Token);
            await RefreshResourceLimitsAsync();
            SetStatus("Resources refreshed", "Current values read from the loaded local character.", 100);
        }
        catch (Exception ex) { await ShowDialogAsync(ex.Message, "Resource refresh failed"); }
    }

    private bool _characterResourceBusy;
    private async void ResourceCapBypassChanged(object sender, RoutedEventArgs e)
    {
        if (!_settingsLoaded || !_bridge.IsConnected) return;
        try { await RefreshResourceLimitsAsync(); }
        catch (Exception ex) { SetStatus("Resource limits unavailable", ex.Message, 0); }
    }
    private string CampaignLine(CharacterResourceLimits limits)
    {
        string who = "";
        try
        {
            var found = CampaignDetection.ForNewestCharacter(_bridge.WinePrefix);
            if (found is { } f) who = f.ModName.Length > 0 ? $"Campaign: {f.ModName} (character {f.Character})\n" : $"Campaign: base game (character {f.Character})\n";
        }
        catch (Exception) { }
        return who + limits.CampaignSummary();
    }

    private async Task<CharacterResourceLimits> RefreshResourceLimitsAsync()
    {
        var limits=await _bridge.GetResourceLimitsAsync(_lifetime.Token);
        var bypass=ResourceCapBypassBox.IsChecked==true;
          CharacterLevelCapText.Text=$"Current level: {limits.Level} • Maximum: {limits.LevelCap} • {(limits.UsesModRules ? "Active mod progression" : "Standard game/DLC progression")}\n"+CampaignLine(limits);
        MoneyLimitText.Text=$"Maximum: {limits.Caps[0]:N0}";
        string pointLimit(int kind) => $"Maximum unspent: {limits.Available(kind,bypass):N0} • Allocated: {limits.Spent[kind]:N0} • Natural cap: {limits.Caps[kind]:N0}"+(bypass ? $" • Bypass total: {limits.EffectiveCap(kind,true):N0}" : "");
        SkillLimitText.Text=pointLimit(1);
        AttributeLimitText.Text=pointLimit(2);
        DevotionLimitText.Text=pointLimit(3);
          if(!limits.DevotionAccountingValid) DevotionLimitText.Text += $"\nChanges blocked: allocated + unspent = {(ulong)limits.Spent[3]+limits.Unspent[3]}, earned = {limits.DevotionEarned}. Open Skills/Devotion and refresh.";
        return limits;
    }
    private async void SetCharacterResource(object sender, RoutedEventArgs e)
    {
        if (_characterResourceBusy || _characterLevelBusy || _viewModel.IsBusy) return;
        if (sender is not Button button || button.Tag is not string resource) return;
        var box = resource switch { "money" => MoneyAmountBox, "skill" => SkillAmountBox, "attribute" => AttributeAmountBox, "devotion" => DevotionAmountBox, _ => null };
        if (box is null || !uint.TryParse(box.Text, out var amount))
        {
            await ShowDialogAsync("Enter a non-negative whole number for the desired balance.", "Invalid amount"); return;
        }
        _characterResourceBusy=true;button.IsEnabled=false;ResourceCapBypassBox.IsEnabled=false;
        try
        {
            await RefreshResourceLimitsAsync();
            var bypass=ResourceCapBypassBox.IsChecked==true && resource!="money";
            var prepared=await _bridge.PrepareResourceAsync(resource,amount,_lifetime.Token,bypass);
            var label=resource=="money" ? "money" : $"unspent {resource} points";
            if(!await ShowConfirmDialogAsync($"Set {prepared.Name}'s {label} from {prepared.Current:N0} to {prepared.Target:N0}?\n\n"+
                $"Maximum available: {prepared.Maximum:N0}\n"+
                (resource=="money" ? "\n" : $"Already allocated: {prepared.Spent:N0}\nPermitted total: {prepared.Cap:N0}\n\n"+
                    "Allocated skills, attributes and devotions will not be removed.\n\n"+
                    "Quests and future rewards are unchanged. Further rewards may take a character whose points are already filled beyond its normal total.\n\n")+
                (bypass ? "Natural Cap Bypass is enabled. Attempted safety caps are in place, but save and mod compatibility above normal limits is not guaranteed.\n\n" : "")+
                "Back up the character first; Cloud saving is not a backup.",
                "Confirm Resource Balance")) return;
            if (!await BackupBeforeChangeAsync(prepared.Name, "resource-" + resource)) return;
            _viewModel.Resources=await _bridge.CommitResourceAsync(prepared,_lifetime.Token);
            await RefreshResourceLimitsAsync();
            SetStatus("Character updated",$"Set {label} to {amount:N0}.",100);
        }
        catch (Exception ex) { await ShowDialogAsync(ex.Message, "Resource update not completed"); }
        finally { _characterResourceBusy=false;button.IsEnabled=true;ResourceCapBypassBox.IsEnabled=true; }
    }

    private async void SpawnBlueprint(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedBlueprint is null) { await ShowDialogAsync("Select a blueprint first."); return; }
        await SpawnUtilityItemAsync(_viewModel.SelectedBlueprint, "Blueprint spawned", "Use the blueprint from inventory to learn its formula.");
    }

    private async Task SpawnUtilityItemAsync(ItemRecord item, string title, string detail)
    {
        try
        {
            var response = await _bridge.SpawnItemAsync(item, 1, false, _lifetime.Token);
            if (!response.StartsWith("QUEUED", StringComparison.Ordinal) && !response.StartsWith("OK LUA", StringComparison.Ordinal)) throw new InvalidOperationException(response);   // LUA_SYNC answers "OK LUA" (upstream still expects "QUEUED")
            SetStatus(title, $"{item.Name} • {detail}", 100);
        }
        catch (Exception ex) { await ShowDialogAsync(ex.Message, "Item delivery not completed"); }
    }

    private async void CheckQuestToken(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedToken is null) { await ShowDialogAsync("Select a token first."); return; }
        try
        {
            var present = await _bridge.HasTokenAsync(_viewModel.SelectedToken.Name, _lifetime.Token);
            _viewModel.TokenState = present ? "Present" : "Absent";
            SetStatus("Token inspected", $"{_viewModel.SelectedToken.Name} is {_viewModel.TokenState.ToLowerInvariant()}.", 100);
        }
        catch (Exception ex) { await ShowDialogAsync(ex.Message, "Token inspection failed"); }
    }

    private async void SetQuestToken(object sender, RoutedEventArgs e)
    {
        // the token is fixed here: a catalog refresh during the dialogs below moves the selection
        if (_viewModel.SelectedToken is not { } token || sender is not Button button || button.Tag is not string action) return;
        var present = action == "grant";
        var verb = present ? "grant" : "remove";
        if (!await ShowConfirmDialogAsync($"{char.ToUpperInvariant(verb[0]) + verb[1..]} quest token \"{token.Name}\"?\n\nThis changes quest progression and can affect related quests. Back up the character first, and continue only if you understand this token's effect.",
            "Confirm Quest Token Change")) return;
        try
        {
            string? tokenCharacter = null; try { tokenCharacter = CharacterBackup.NewestCharacter(_bridge.WinePrefix); } catch (Exception) { }   // best guess: the character played last
            if (tokenCharacter is null)
            {   // never skip the backup silently: the dialog above said "back up first"
                if (!await ShowConfirmDialogAsync("I could not find out which character to back up (no save folder found).\n\nContinue WITHOUT a backup?", "No backup possible")) return;
            }
            else if (!await ShowConfirmDialogAsync($"The token change affects the character loaded in the game. I will back up '{tokenCharacter}' (the character played most recently). If that is not the character you are playing, cancel and back up the right one by hand first.\n\nBack up '{tokenCharacter}' and continue?", "Back up before the token change")) return;
            else if (!await BackupBeforeChangeAsync(tokenCharacter, "token")) return;
            var state = await _bridge.SetTokenAsync(token.Name, present, _lifetime.Token);
            if (_viewModel.SelectedToken?.Name == token.Name) _viewModel.TokenState = state ? "Present" : "Absent";
            SetStatus("Token repaired", $"{token.Name} is now {(state ? "present" : "absent")}.", 100);
        }
        catch (Exception ex) { await ShowDialogAsync(ex.Message, "Quest token change not completed"); }
    }

    private async void SavePositionBookmark(object sender, RoutedEventArgs e)
    {
        if (_bookmarkBusy) return;
        var name = PositionNameBox.Text?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(name)) name = $"Bookmark {_viewModel.PositionBookmarks.Count + 1}";
        if (name.Length > 60) { await ShowDialogAsync("Bookmark names may be up to 60 characters."); return; }
        _bookmarkBusy = true;
        UpdateBookmarkUi();
        try
        {
            if (_navigationCatalog is null) throw new InvalidOperationException("Wait for the installed map data to finish loading.");
            var location = (await _bridge.ReadBookmarkLocationAsync(_lifetime.Token)).Location;
            var areaName = await _bridge.ReadBookmarkNameAsync(location, _lifetime.Token);
            var bookmark = new PositionBookmark(Guid.NewGuid(), name, DateTimeOffset.Now, location, _navigationCatalog.SourceFingerprint) { LocationName = areaName };
            ShowStoredBookmarks(await _bookmarkStore.AddAsync(bookmark, _lifetime.Token));
            _viewModel.SelectedBookmark = bookmark;
            PositionNameBox.Text = "";
            SetStatus("Position saved", $"{name} is saved locally and will remain available after restarting Companion or Grim Dawn.", 100);
        }
        catch (Exception ex) { await ShowDialogAsync(ex.Message, "Could not save bookmark"); }
        finally { _bookmarkBusy = false; UpdateBookmarkUi(); }
    }

    private async void RestorePositionBookmark(object sender, RoutedEventArgs e)
    {
        if (_bookmarkBusy) return;
        if (_viewModel.SelectedBookmark is not { } bookmark) { await ShowDialogAsync("Select a bookmark first."); return; }
        await ReturnToPositionBookmarkAsync(bookmark, fromHotkey: false);
    }

    private async Task ReturnToPositionBookmarkAsync(PositionBookmark bookmark, bool fromHotkey)
    {
        if (_bookmarkBusy || _shutdownStarted || (fromHotkey && !BookmarkGameHasFocus())) return;
        if(!_bookmarkReturnGuard.TryBegin(Environment.TickCount64,fromHotkey)) return;
        _bookmarkBusy = true;
        UpdateBookmarkUi();
        try
        {
            if (_navigationCatalog is null || bookmark.MapFingerprint != _navigationCatalog.SourceFingerprint)
                throw new InvalidOperationException("The installed map data changed or is unavailable. This bookmark has been kept, but returning is blocked. Revisit the location and save a new bookmark.");
            var process = _bridge.ProcessId;
            var inspectionStarted=Environment.TickCount64;
            var current = await _bridge.ReadBookmarkLocationAsync(_lifetime.Token);
            if(fromHotkey && Environment.TickCount64-inspectionStarted>BookmarkActivationGuard.MaxReadMs) return;
            if (!bookmark.Location.MatchesContext(current.Location))
                throw new InvalidOperationException("This bookmark belongs to different campaign map data. Any character, difficulty or hardcore mode can use it when the map data is compatible.");
            if (!_bridge.IsConnected || _bridge.ProcessId != process) throw new InvalidOperationException("The connection changed. No return was submitted.");
            if (fromHotkey && !BookmarkGameHasFocus()) return;
            await _bridge.ReturnToBookmarkAsync(bookmark.Location, current.PlayerId, _lifetime.Token, message =>
            {
                _bookmarkProgressText = BookmarkAvailabilityText.Text = message;
                SetStatus("Loading destination", message, 0);
            });
            SetStatus("Position restored", $"Verified return to {bookmark.Name}.", 100);
        }
        catch (Exception ex)
        {
            if (fromHotkey) SetStatus("Bookmark return stopped", ex.Message, 0);
            else await ShowDialogAsync(ex.Message, "Could not return to bookmark");
        }
        finally { _bookmarkReturnGuard.Complete(Environment.TickCount64); _bookmarkProgressText = null; _bookmarkBusy = false; UpdateBookmarkUi(); }
    }

    private async void DeletePositionBookmark(object sender, RoutedEventArgs e)
    {
        if (_bookmarkBusy || _viewModel.SelectedBookmark is not { } bookmark) return;
        _bookmarkBusy = true; UpdateBookmarkUi();
        try { if (await ShowConfirmDialogAsync($"Delete the bookmark \"{bookmark.Name}\"? This cannot be undone.", "Delete bookmark")) ShowStoredBookmarks(await _bookmarkStore.DeleteAsync(bookmark.Id, _lifetime.Token)); }
        catch (Exception ex) { await ShowDialogAsync(ex.Message, "Could not delete bookmark"); }
        finally { _bookmarkBusy = false; UpdateBookmarkUi(); }
    }

    private void ShowStoredBookmarks(IReadOnlyList<PositionBookmark> bookmarks)
    {
        var selected = _viewModel.SelectedBookmark?.Id;
        _viewModel.PositionBookmarks.Clear();
        foreach (var bookmark in bookmarks) _viewModel.PositionBookmarks.Add(bookmark);
        _viewModel.SelectedBookmark = bookmarks.FirstOrDefault(b => b.Id == selected) ?? bookmarks.FirstOrDefault();
    }

    private void UpdateBookmarkUi()
    {
        var available = !_bookmarkBusy && _bridge.IsConnected && _bridge.SupportsPersistentBookmarks && _navigationCatalog is not null;
        SaveBookmarkButton.IsEnabled = available;
        ReturnBookmarkButton.IsEnabled = available;
        DeleteBookmarkButton.IsEnabled = !_bookmarkBusy;
        AssignBookmarkHotkeyButton.IsEnabled = !_bookmarkBusy;
        ClearBookmarkHotkeyButton.IsEnabled = !_bookmarkBusy;
        BookmarkHotkeyBox.IsEnabled = !_bookmarkBusy;
        RefreshBookmarkNamesButton.IsEnabled = available && _bridge.SupportsBookmarkLabels;
        BookmarkAvailabilityText.Text = _bookmarkBusy ? _bookmarkProgressText ?? "Checking bookmark…" :
            !_bridge.IsConnected ? "Connect to Grim Dawn to save or return. Saved bookmarks can be viewed and deleted offline." :
            !_bridge.SupportsPersistentBookmarks ? "Reconnect with this build. Persistent bookmarks require a supported game patch." :
            _navigationCatalog is null ? "Waiting for verified installed map data." :
            !_bridge.SupportsBookmarkLoading ? "Ready for loaded areas. Reconnect with this build to enable destination loading." :
            "Ready. Unloaded surface destinations use game-managed travel. Keep a character backup.";
    }

    private async void ToggleNavigationMarkers(object sender, RoutedEventArgs e)
    {
        if (_navigationBusy) return;
        if (!_bridge.IsConnected || !_bridge.SupportsNavigationOverlay || _navigationCatalog is null)
        {
            await ShowDialogAsync("Connect with the current bridge and wait for the navigation catalog to finish loading. If Grim Dawn still has an older bridge loaded, restart the game once.",
                "Navigation unavailable");
            return;
        }

        var quests = NavigationQuestBox.IsChecked == true;
        var points = NavigationPoiBox.IsChecked == true;
        if (!_viewModel.NavigationActive && !quests && !points)
        {
            await ShowDialogAsync("Select Active Quest Objectives, Points Of Interest, or both.", "Choose marker types");
            return;
        }

        try
        {
            _navigationBusy = true;
            UpdateNavigationUi();
            if (_viewModel.NavigationActive)
            {
                await DisableNavigationOverlayAsync(clearBridgeState: true);
            }
            else
            {
                await EnableNavigationBridgeAsync(quests, points);
                _viewModel.NavigationActive = true;
                StartNavigationOverlay();
            }
        }
        catch (Exception ex)
        {
            await DisableNavigationOverlayAsync(clearBridgeState: false);
            await ShowDialogAsync(ex.Message, "Could not update navigation markers");
        }
        finally
        {
            _navigationBusy = false;
            UpdateNavigationUi();
        }
    }

    private async void NavigationFilterChanged(object sender, RoutedEventArgs e)
    {
        if (!_settingsLoaded) return;
        _settings.ShowActiveQuestMarkers = NavigationQuestBox.IsChecked == true;
        _settings.ShowPointOfInterestMarkers = NavigationPoiBox.IsChecked == true;
        _settings.EnabledPoiTypes = PoiTypesPanel.Children.OfType<CheckBox>()
            .Where(box => box.IsChecked == true).Aggregate(PoiFilter.None, (mask, box) => mask | Enum.Parse<PoiFilter>((string)box.Tag!));
        _nativeRadarSubmitted = false;
        try { await _settings.SaveAsync(); }
        catch (Exception ex) { await ShowDialogAsync(ex.Message, "Could not save navigation filters"); }

        if (!_viewModel.NavigationActive || _navigationBusy || !_bridge.SupportsNavigationOverlay) return;
        try
        {
            _navigationBusy = true;
            UpdateNavigationUi();
            var quests = NavigationQuestBox.IsChecked == true;
            var points = NavigationPoiBox.IsChecked == true;
            if (!quests && !points)
            {
                await DisableNavigationOverlayAsync(clearBridgeState: true);
            }
            else
            {
                await EnableNavigationBridgeAsync(quests, points);
            }
        }
        catch (Exception ex)
        {
            await DisableNavigationOverlayAsync(clearBridgeState: false);
            await ShowDialogAsync(ex.Message, "Could not update navigation filters");
        }
        finally
        {
            _navigationBusy = false;
            UpdateNavigationUi();
        }
    }

    private void UpdateNavigationUi()
    {
        UpdateMasteryAuditUi();
        UpdateBookmarkUi();
        var available = _bridge.IsConnected && _bridge.SupportsNativeRadar && _navigationCatalog is not null;
        _viewModel.NavigationAvailable = available;
        NavigationToggleButton.IsEnabled = available && !_navigationBusy;
        NavigationQuestBox.IsEnabled = available && !_navigationBusy;
        NavigationPoiBox.IsEnabled = available && !_navigationBusy;
        NavigationToggleButton.Content = _viewModel.NavigationActive ? "Disable In-Game Radar" : "Enable In-Game Radar";
        NavigationToggleButton.Background = (Brush)this.FindResource(_viewModel.NavigationActive ? "Danger" : "Accent");
        NavigationToggleButton.Foreground = _viewModel.NavigationActive ? Brushes.White : (Brush)this.FindResource("AccentForeground");
        RadarIndicatorText.Text = _viewModel.NavigationActive ? "Radar Active" : "Radar Inactive";
        RadarIndicatorDot.Fill = (Brush)this.FindResource(_viewModel.NavigationActive ? "Accent" : "SecondaryText");
        NavigationStatusDot.Fill = (Brush)this.FindResource(_viewModel.NavigationActive ? "Accent" : "SecondaryText");
        _viewModel.NavigationStatusText = _navigationBusy ? "Updating the radar filters…" :
            _viewModel.NavigationActive ? "Active — markers are rendered inside Grim Dawn while its minimap is visible." :
            available ? $"Ready — {_navigationCatalog!.Markers.Count:N0} installed locations indexed." :
            _bridge.IsConnected && _bridge.SupportsNativeRadar && _navigationCatalog is null && _navigationCatalogFailed ? "The map locations of the game could not be indexed (the status line at the bottom says why): the radar is unavailable." :
            _bridge.IsConnected && _bridge.SupportsNativeRadar && _navigationCatalog is null ? "Indexing the map locations of the game … the radar is available when this is done." :
            _bridge.IsConnected ? "Native in-game radar is unavailable for this game build." :
            "Connect to Grim Dawn to enable the in-game radar.";
    }

    private void StartNavigationOverlay()
    {
        _navigationPollCount = 0;
        _nativeRadarContext = 0;
        _nativeRadarSubmitted = false;
        _questNavigationState = new();
        _questStageDataReady = false;
        _activeQuestPaths = [];
        _liveMapMarkers = [];
        _regionalQuestMarkers = [];
        _currentLevelPath = null;
        _questMarkerCache.Clear();
        _navigationTimer ??= new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(33)
        };
        _navigationTimer.Tick -= PollNavigationOverlay;
        _navigationTimer.Tick += PollNavigationOverlay;
        _navigationTimer.Start();
        PollNavigationOverlay(this, EventArgs.Empty);
    }

    private async void PollNavigationOverlay(object? sender, EventArgs e)
    {
        if (_navigationPollBusy || !_viewModel.NavigationActive || _navigationCatalog is null) return;
        _navigationPollBusy = true;
        try
        {
            var player = await _bridge.GetPlayerPositionAsync(_lifetime.Token);
            if (_navigationPollCount++ % 15 == 0)
            {
                _currentLevelPath = _bridge.SupportsRegion
                    ? await _bridge.GetPlayerRegionPathAsync(_lifetime.Token)
                    : null;
                var nextQuestState = NavigationQuestBox.IsChecked == true
                    ? await _bridge.GetQuestNavigationStateAsync(_lifetime.Token) : null;
                _questStageDataReady = nextQuestState is not null;
                nextQuestState ??= new();
                var taskSignature = nextQuestState.Signature;
                var neededTokens = nextQuestState.NeededTokens(_navigationCatalog.Markers).ToArray();
                foreach (var token in neededTokens)
                    nextQuestState.Tokens[token] = await _bridge.HasTokenAsync(token, _lifetime.Token);
                if (neededTokens.Length > 0)
                {
                    var afterTokens = await _bridge.GetQuestNavigationStateAsync(_lifetime.Token);
                    if (afterTokens?.Signature != taskSignature)
                    {
                        nextQuestState = new();
                        _questStageDataReady = false;
                    }
                }
                if (_questNavigationState.Signature != nextQuestState.Signature) _questMarkerCache.Clear();
                _questNavigationState = nextQuestState;
                _activeQuestPaths = nextQuestState.Tasks.Keys.ToArray();
                var catalogObjectives = NavigationOverlayProjection.Build(player, _navigationCatalog.Markers,
                    _activeQuestPaths, NavigationQuestBox.IsChecked == true, false,
                    NavigationCatalogRange, _currentLevelPath, questState: nextQuestState);
                NavigationQuestDiagnosticsText.Text = NavigationQuestBox.IsChecked != true
                    ? "Quest objectives are off."
                    : !_bridge.SupportsLiveQuestTasks
                        ? "Reconnect with the updated bridge for reliable long-range quest data."
                        : !_questStageDataReady
                            ? "Quest data unavailable — long-range objectives cannot be resolved yet."
                            : $"Quest data: {_activeQuestPaths.Count} active tracked quests • {catalogObjectives.Count} catalog targets in this map region.";
                _liveMapMarkers = await _bridge.GetLiveMapMarkersAsync(_lifetime.Token);
                var region = NavigationOverlayProjection.ResolveRegionFamily(_currentLevelPath) ??
                             NavigationOverlayProjection.ResolveCurrentRegionFamily(
                                 player, _navigationCatalog.Markers, NavigationCatalogRange);
                _regionalQuestMarkers = _questMarkerCache.Update(region, _activeQuestPaths, _liveMapMarkers, player,
                    Math.Max(120, NavigationCatalogRange * 1.75));
            }
            // Fetch the coherent render frame last, after slower quest/catalog queries.
            _minimapGeometry = await _bridge.GetMinimapFrameAsync(_lifetime.Token);
            var liveMarkers = _liveMapMarkers.Where(marker => marker.Type != 21)
                .Concat(_regionalQuestMarkers)
                .Select(ToOverlayMarker);
            if (_viewModel.NavigationActive && RadarOnMapsBox.IsChecked == true && (OutlineMapBox.IsChecked == true || MinimapKeyBox.IsChecked == true) && (_navigationPollCount % 3 == 1 || !_radarPinsSent)) await SendRadarPinsAsync(player, liveMarkers);
            if (_minimapGeometry?.Projection is null || _minimapGeometry.RenderContext == 0)
            {
                if (_nativeRadarSubmitted) await _bridge.ClearNativeRadarAsync(_lifetime.Token);
                _nativeRadarSubmitted = false;
                NavigationAlignmentStatusText.Text = "Waiting for a supported visible minimap; in-game radar hidden.";
                _viewModel.NavigationStatusText = "Radar enabled — waiting for the game's minimap.";
                return;
            }
            if (_nativeRadarContext != 0 && _nativeRadarContext != _minimapGeometry.RenderContext)
            {
                await _bridge.ClearNativeRadarAsync(_lifetime.Token);
                _nativeRadarContext = _minimapGeometry.RenderContext;
                _nativeRadarSubmitted = false;
                _navigationPollCount = 0; // Refresh map/quest selection before using the new render context.
                return;
            }
            _nativeRadarContext = _minimapGeometry.RenderContext;
            if (!_nativeRadarSubmitted || _navigationPollCount % 3 == 1)
            {
                var selected = NavigationOverlayProjection.Build(player, _navigationCatalog.Markers.Concat(liveMarkers), _activeQuestPaths,
                    NavigationQuestBox.IsChecked == true, NavigationPoiBox.IsChecked == true, NavigationCatalogRange,
                    _currentLevelPath, _minimapGeometry.Projection, _questNavigationState, _settings.EnabledPoiTypes);
                if (_monsterPins.Count > 0)
                {
                    var pins = NavigationOverlayProjection.Build(player, _monsterPins, [], false, true, NavigationCatalogRange, _currentLevelPath, _minimapGeometry.Projection, null, PoiFilter.All);
                    selected = selected.Concat(pins.Take(Math.Max(0, 112 - selected.Count))).ToList();
                }
                if (!_viewModel.NavigationActive) return;   // switched off while this update was running: no frame after the clear
                await _bridge.SetNativeRadarFrameAsync(_nativeRadarContext, selected, _lifetime.Token);
                _nativeRadarSubmitted = true;
            }
            NavigationAlignmentStatusText.Text = $"In-game rendering • minimap {_minimapGeometry.Width:0} px • fullscreen and windowed modes";
            if (_navigationPollCount % 15 == 1)
            {
                var native = await _bridge.GetNativeRadarStatusAsync(_lifetime.Token);
                _viewModel.NavigationStatusText = native.Rendering
                    ? $"Active — {native.Drawn} markers rendered inside Grim Dawn."
                    : "Radar enabled — waiting for a foreground game render.";
                if (NavigationQuestBox.IsChecked == true && !_bridge.SupportsLiveQuestTasks)
                    _viewModel.NavigationStatusText += " Restart Grim Dawn and reconnect for reliable long-range quest stages.";
                else if (NavigationQuestBox.IsChecked == true && !_questStageDataReady)
                    _viewModel.NavigationStatusText += " Waiting for tracked quest stages; nearby stars only.";
            }
        }
        catch (OperationCanceledException) { }
        catch
        {
            await DisableNavigationOverlayAsync(clearBridgeState: false);
            SetStatus("Radar stopped", "The game connection ended or position data became unavailable.", 0);
            UpdateNavigationUi();
        }
        finally { _navigationPollBusy = false; }
    }

    private async Task DisableNavigationOverlayAsync(bool clearBridgeState)
    {
        _navigationTimer?.Stop();
        _viewModel.NavigationActive = false;   // first: an update that is still running sees it and sends nothing after the clear
        if (_bridge.IsConnected && _bridge.SupportsNativeRadar)
        {
            try { await _bridge.ClearNativeRadarAsync(_lifetime.Token); } catch { }
        }
        _nativeRadarSubmitted = false;
        _nativeRadarContext = 0;
        await ClearRadarPinsAsync();
        NavigationQuestDiagnosticsText.Text = "";
        _activeQuestPaths = [];
        _liveMapMarkers = [];
        _regionalQuestMarkers = [];
        _currentLevelPath = null;
        _minimapGeometry = null;
        _questMarkerCache.Clear();
        _viewModel.NavigationActive = false;
        if (clearBridgeState && _bridge.IsConnected && _bridge.SupportsNavigationOverlay)
        {
            try { await _bridge.ClearNavigationAsync(_lifetime.Token); }
            catch { }
        }
    }

    private async Task EnableNavigationBridgeAsync(bool quests, bool points)
    {
        // Capture the game-owned minimap records while temporarily asking the
        // map builder to include long-range quest targets and undiscovered
        // travel utilities. The bridge restores every game object field after
        // each map pass and never writes marker discovery or quest state.
        await _bridge.SetRadarCaptureAsync(quests, points, _lifetime.Token);
        try
        {
            await _bridge.SetNavigationAsync(quests, points, _lifetime.Token);
        }
        catch
        {
            try { await _bridge.ClearNavigationAsync(_lifetime.Token); }
            catch { }
            throw;
        }
    }

    private static WorldMarkerRecord ToOverlayMarker(LiveMapMarkerRecord marker)
    {
        var category = marker.Type switch
        {
            3 => "Travel Utility",
            21 => "Quest Objective",
            2 => "NPC or Site",
            7 => "Vendor",
            13 => "Smuggler",
            16 => "Devotion Shrine",
            18 => "Illusionist",
            19 => "Monster Shrine",
            20 => "Travel Utility",
            _ => "Point of Interest"
        };
        var position = marker.Position;
        var id = $"live:{marker.Type}:{BitConverter.SingleToUInt32Bits(position.X):x8}:{BitConverter.SingleToUInt32Bits(position.Z):x8}";
        return new WorldMarkerRecord(id, category, $"live://minimap/{marker.Type}", "live://current-map",
            position.X, position.Y, position.Z, ["$live"],
            CleanMinimapLabel(marker.Label) ?? (marker.Type == 21 ? "Active quest objective" : category));
    }

    private static string? CleanMinimapLabel(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var cleaned = System.Text.RegularExpressions.Regex.Replace(value, @"\{\^[^}]*\}", "").Trim();
        return cleaned.Length == 0 ? null : cleaned;
    }

    // --- Automation (Settings): connect automatically / start with the game ---
    private DispatcherTimer? _autoConnectTimer;
    private int? _manualDisconnectPid, _autoConnectPid;
    private int _autoConnectFailures;
    private bool _autoConnectBusy;
    private const double AutoConnectMinGameAgeSeconds = 25;   // the bridge needs the engine up; connecting at the title screen is fine, not in the first seconds
    private const int AutoConnectMaxFailures = 6;

    private void StartAutoConnectTimer()
    {
        _autoConnectTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _autoConnectTimer.Tick -= AutoConnectTick;
        _autoConnectTimer.Tick += AutoConnectTick;
        _autoConnectTimer.Start();
    }

    private async void AutoConnectTick(object? sender, EventArgs e)
    {
        if (_autoConnectBusy || _viewModel.IsBusy || _shutdownStarted) return;
        try
        {
            if (_viewModel.IsConnected && !_bridge.IsConnected && ConnectButton.IsEnabled)
            {   // the connection broke (the game closed, or a command timed out) and nobody pressed Disconnect: show it and offer Connect again
                _autoConnectBusy = true;
                await DisconnectGameAsync(silent: true);
                return;
            }
            if (!_settings.AutoConnect) return;
            var game = AutoStart.FindRunningGame();
            if (game is null) { _autoConnectPid = null; _autoConnectFailures = 0; return; }
            if (_viewModel.IsConnected)
            {
                if (_bridge.IsGameProcessRunning) return;
                _autoConnectBusy = true;   // before the await: the next tick must not start a second disconnect
                await DisconnectGameAsync(silent: true);   // the game that was connected is gone (crash, restart): drop the old connection so the new run is connected
            }
            if (_autoConnectPid != game.Value.Pid) { _autoConnectPid = game.Value.Pid; _autoConnectFailures = 0; _manualDisconnectPid = _manualDisconnectPid == game.Value.Pid ? _manualDisconnectPid : null; }
            if (_manualDisconnectPid == game.Value.Pid || _autoConnectFailures >= AutoConnectMaxFailures) return;
            if (game.Value.AgeSeconds < AutoConnectMinGameAgeSeconds) return;
            if (_game is null || _viewModel.Compatibility?.CanConnect != true) return;   // data still loading: wait, do not count as a failure
            _autoConnectBusy = true;
            SetStatus("Auto-connect", "Grim Dawn is running, connecting the bridge…", 30);
            if (!await ConnectCoreAsync(silent: true)) _autoConnectFailures++;
            else _autoConnectFailures = 0;
        }
        catch (Exception) { _autoConnectFailures++; }
        finally { _autoConnectBusy = false; }
    }

    private async void AutoConnectChanged(object sender, RoutedEventArgs e)
    {
        if (!_settingsLoaded) return;
        _settings.AutoConnect = AutoConnectBox.IsChecked == true;
        _autoConnectFailures = 0; _manualDisconnectPid = null;
        try { await _settings.SaveAsync(); }
        catch (Exception ex) { await ShowDialogAsync(ex.Message, "Could not save setting"); }
    }

    private async void StartWithGameChanged(object sender, RoutedEventArgs e)
    {
        if (!_settingsLoaded) return;
        _settings.StartWithGame = StartWithGameBox.IsChecked == true;
        try
        {
            await _settings.SaveAsync();
            if (_settings.StartWithGame) AutoStart.WriteWrapper(AppContext.BaseDirectory);
        }
        catch (Exception ex) { await ShowDialogAsync(ex.Message, "Could not save setting"); }
        RefreshAutomationStatus();
    }

    private void RefreshAutomationStatus()
    {
        if (SteamLaunchOptionText is null) return;
        try { if (_settings.StartWithGame && !File.Exists(AutoStart.WrapperPath)) AutoStart.WriteWrapper(AppContext.BaseDirectory); } catch (IOException) { }
        SteamLaunchOptionText.Text = AutoStart.SteamLaunchOption;
        var stored = AutoStart.ReadSteamLaunchOption();
        AutomationStatusText.Text = stored is null ? "Steam launch option for Grim Dawn: none found (or Steam's settings could not be read)."
            : stored.Contains("steam-launch.sh", StringComparison.Ordinal) ? "Steam launch option for Grim Dawn: set. The companion starts with the game when the switch above is on."
            : "Steam launch option for Grim Dawn is set to something else: " + stored + "\nCombine it, e.g. put the text below in front of your command and keep your own options after %command%.";
    }

    private async void CopyLaunchOption(object sender, RoutedEventArgs e)
    {
        try { if (Clipboard is not null) await Clipboard.SetTextAsync(AutoStart.SteamLaunchOption); AutomationStatusText.Text = "Copied. In Steam: right-click Grim Dawn > Properties > General > Launch options, paste it there."; }
        catch (Exception ex) { AutomationStatusText.Text = "Could not copy: " + ex.Message; }
    }

    private async void AutoUnbridgeChanged(object sender, RoutedEventArgs e)
    {
        if (!_settingsLoaded) return;
        _settings.AutoUnbridgeOnExit = AutoUnbridgeBox.IsChecked == true;
        try { await _settings.SaveAsync(); }
        catch (Exception ex) { await ShowDialogAsync(ex.Message, "Could not save setting"); }
    }

    private async void CloseCompanion(object? sender, CancelEventArgs e)
    {
        if (_shutdownComplete) return;
        e.Cancel = true;
        if (_shutdownStarted) return;
        _shutdownStarted = true;
        var gameRunningAtClose = _bridge.IsGameProcessRunning;   // asked before anything else: a game that was restarted meanwhile must not get the module
        try { await SaveTableLayoutsAsync(); } catch (Exception) { /* the layouts are a convenience; the shutdown below must still run (it puts the game's tables back) */ }
        StopBookmarkHotkeys();
        SuspendGameplayAssistUi();
        try
        {
            _navigationTimer?.Stop();
            _viewModel.NavigationActive = false;
            _lifetime.Cancel();
            await StopPetsExtensionAsync(gameRunningAtClose);
            if (_settings.AutoUnbridgeOnExit && _bridge.ProcessId is not null)
            {
                if (_bridge.IsGameProcessRunning)
                    SetStatus("Disconnecting", "Removing the game-thread hook and unloading the companion bridge…", 75);
                _ = await _bridge.UnloadAsync(CancellationToken.None);
            }
        }
        catch { }
        finally
        {
            await _bridge.DisposeAsync();
            _lifetime.Dispose();
            _shutdownComplete = true;
            await Dispatcher.UIThread.InvokeAsync(Close);
        }
    }

    private async void ChooseGameFolder(object sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Choose the Grim Dawn installation folder",
            AllowMultiple = false
        });
        if (folders.Count == 0) return;
        if (_viewModel.IsBusy) { await ShowDialogAsync("The catalog is being built. Wait until it is done, then choose the folder."); return; }
        var folder = folders[0].Path.LocalPath;
        if (!GameLocator.IsValid(folder)) { await ShowDialogAsync("That folder does not contain the x64 Grim Dawn installation and database."); return; }
        _settings.GameDirectory = folder;
        try { await _settings.SaveAsync(); } catch (Exception ex) { await ShowDialogAsync("The setting could not be saved (it is used for this run only): " + ex.Message); }
        _game = GameLocator.Locate(folder);
        _viewModel.GameDirectory = _game!.RootDirectory;
        await InitializeAsync();
    }

    private void SetStatus(string title, string detail, double progress)
    {
        _viewModel.StatusTitle = title;
        _viewModel.StatusDetail = detail;
        _viewModel.Progress = progress;
    }

    // Sidebar: one entry per group; the groups with several tabs are TabControls (the Checklist uses a tab strip over two bodies). A click opens the group on the tab that was last used.
    private void ShowCatalog(object sender, RoutedEventArgs e) => OpenGroup(DatabasePage);
    private void ShowBuilds(object sender, RoutedEventArgs e) => OpenGroup(BuildsGroupPage);
    private void ShowChecklist(object sender, RoutedEventArgs e) => OpenGroup(ChecklistGroupPage);
    private void ShowNavigation(object sender, RoutedEventArgs e) => ShowPage(NavigationPage, "Navigation", "Track quest objectives and points of interest, or return to saved locations.", NavigationNav);
    private void ShowUtilities(object sender, RoutedEventArgs e) => ShowPage(UtilitiesPage, "Character Utilities", "Character and progression tools.", UtilitiesNav);
    private void ShowSettings(object sender, RoutedEventArgs e) => OpenGroup(SettingsGroupPage);

    private void OpenDropsPage(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedItem is { } item) _viewModel.ShowDropsFor(item);
        OpenGroup(DatabasePage, "Drop Catalog");
    }

    // A monster name under "Dropped by": open Drop Catalog for the item and select that monster in its list
    private async void DroppedByClicked(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is not DropIndex.DropMonster monster) return;
        OpenDropsPage(sender!, e);
        await Task.Delay(120);   // let the lists fill
        foreach (var list in new[] { DropBossList, DropHeroList, DropChampionList, DropRegularList })
        {
            list.SelectedItems?.Clear();
            var match = list.Items.OfType<DropIndex.DropMonster>().FirstOrDefault(m => m.Name == monster.Name);
            if (match is null) continue;
            if (list.Parent is Expander expander) expander.IsExpanded = true;
            list.SelectedItem = match;
            list.ScrollIntoView(match);
            list.BringIntoView();
        }
    }

    private static readonly Dictionary<string, string> TabSubtitles = new()
    {
        ["Database|Blueprint Catalog"] = "Search installed recipes and spawn a blueprint.",
        ["Database|Item Catalog"] = "Search installed items and deliver your selection to the loaded character.",
        ["Database|Monster Catalog"] = "Every monster type of the game data and the items its loot tables can produce (the reverse of Drop Catalog).",
        ["Database|Pet Catalog"] = "Pet-summoning skills of the masteries, devotion and items: the pets, how many can be out and for how long.",
        ["Database|Drop Catalog"] = "Which bosses and monsters drop an item (from the game's monster and loot data).",
        ["Builds|Builds"] = "Enter the link of a Grim Tools build: the Companion loads it, lists the gear, skills and devotion, finds the items in your catalog and compares the build with a saved character.",
        ["Builds|Spawn Profiles"] = "Named lists of items (with quantity, prefix and suffix) that you can deliver to the character in one go.",
        ["Checklist|Quests"] = "What is done, in progress or not started, read from a saved character.",
        ["Settings|Compatibility"] = "Patch-aware symbol verification and local module fingerprints.",
        ["Settings|General"] = "Choose the installed game directory and manage local data.",
        ["Settings|Tests"] = "Research probes and module statistics for development; nothing here changes your character.",
        ["Settings|Profiles"] = "Save the assist, map and radar settings under a name and load them again.",
    };

    private TabControl? TabsOf(Control page) => ReferenceEquals(page, ChecklistGroupPage) ? ChecklistTabs : page as TabControl;

    private (string Title, Button Nav) GroupInfo(Control page) =>
        ReferenceEquals(page, DatabasePage) ? ("Database", DatabaseNav) :
        ReferenceEquals(page, BuildsGroupPage) ? ("Builds", BuildsNav) :
        ReferenceEquals(page, ChecklistGroupPage) ? ("Checklist", ChecklistNav) : ("Settings", SettingsNav);

    private void SelectTab(Control page, string header)
    {
        if (TabsOf(page) is not { } tabs) return;
        foreach (var item in tabs.Items.OfType<TabItem>())
            if ((item.Header as string) == header) { tabs.SelectedItem = item; return; }
    }

    private async void OpenGroup(Control page, string? tab = null)
    {
        var tabs = TabsOf(page);
        var wasVisible = page.IsVisible;
        var before = tabs?.SelectedItem;
        if (tab is not null) SelectTab(page, tab);
        var changed = !ReferenceEquals(before, tabs?.SelectedItem);
        var (title, nav) = GroupInfo(page);
        ShowPage(page, title, "", nav);
        if (!(wasVisible && changed)) await ActivateTabAsync(page);   // a tab change on a visible group is activated by GroupTabChanged
    }

    private async void GroupTabChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, sender) || sender is not TabControl tabs) return;   // selections inside the tab content bubble up: ignore them
        var page = ReferenceEquals(tabs, ChecklistTabs) ? (Control)ChecklistGroupPage : tabs;
        if (!page.IsVisible) return;
        await ActivateTabAsync(page);
    }

    // Subtitle of the selected tab, and whatever the tab needs when it comes up (load the checklist, the saved characters, the backup list)
    private async Task ActivateTabAsync(Control page)
    {
        var header = (TabsOf(page)?.SelectedItem as TabItem)?.Header as string ?? "";
        var (title, _) = GroupInfo(page);
        if (PageTitle is not null) PageTitle.Text = title;
        if (PageSubtitle is not null && TabSubtitles.TryGetValue(title + "|" + header, out var subtitle)) PageSubtitle.Text = subtitle;
        else if (PageSubtitle is not null && title == "Checklist") PageSubtitle.Text = "What a saved character has already collected.";
        if (title == "Checklist")
        {
            var quests = header == "Quests";
            ChecklistPage.IsVisible = !quests; QuestsPage.IsVisible = quests;
            if (quests) await ActivateQuestsAsync(); else await ActivateChecklistAsync(header);
        }
        else if (title == "Builds" && header == "Builds") await LoadBuildCharactersAsync();
        else if (title == "Settings" && header == "General") RefreshBackupList();
    }

    private void ShowPage(Control page, string title, string subtitle, Button active)
    {
        var pages = new Control[] { DatabasePage, BuildsGroupPage, NavigationPage, UtilitiesPage, ChecklistGroupPage, ModsPage, SettingsGroupPage };
        foreach (var element in pages)
            if (element is not null) element.IsVisible = element == page;
        var navs = new[] { DatabaseNav, BuildsNav, NavigationNav, UtilitiesNav, ChecklistNav, ModsNav, SettingsNav };
        var accent = new SolidColorBrush(Color.Parse("#163F43"));
        foreach (var button in navs)
            if (button is not null) button.Background = button == active ? accent : Brushes.Transparent;
        if (PageTitle is not null) PageTitle.Text = title;
        if (PageSubtitle is not null) PageSubtitle.Text = subtitle;
    }

    // window button icon drawn as lines (no font glyph): a square, or two overlapping squares when the window is maximized
    private static Control MaximizeIcon(bool restore)
    {
        var path = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse(restore ? "M2.5,0.5 L9.5,0.5 L9.5,7.5 M0.5,2.5 L7.5,2.5 L7.5,9.5 L0.5,9.5 Z" : "M0.5,0.5 L9.5,0.5 L9.5,9.5 L0.5,9.5 Z"),
            StrokeThickness = 1.2,
        };
        path.Bind(Avalonia.Controls.Shapes.Shape.StrokeProperty, new Avalonia.Data.Binding("Foreground") { RelativeSource = new Avalonia.Data.RelativeSource(Avalonia.Data.RelativeSourceMode.FindAncestor) { AncestorType = typeof(Button) } });
        return path;
    }

    private async Task ShowDialogAsync(string message, string title = "GDCompanion")
    {
        var dialog = new Window
        {
            Title = title,
            Width = 420,
            SizeToContent = SizeToContent.Height, MinHeight = 200, MaxHeight = 800,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = (IBrush)Application.Current.FindResource("AppBackground")!,
            SystemDecorations = SystemDecorations.None,
            CanResize = false,
            Content = new Border
            {
                Background = (IBrush)Application.Current.FindResource("PanelBackground")!,
                BorderBrush = (IBrush)Application.Current.FindResource("BorderBrush")!,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(20),
                Child = new StackPanel
                {
                    Children =
                    {
                        new TextBlock
                        {
                            Text = title,
                            FontSize = 16,
                            FontWeight = FontWeight.SemiBold,
                            Foreground = (IBrush)Application.Current.FindResource("Accent")!,
                            Margin = new Thickness(0, 0, 0, 12)
                        },
                        new ScrollViewer   // a long message must not push the button out of the window
                        {
                            MaxHeight = 480,
                            Content = new TextBlock
                            {
                                Text = message,
                                TextWrapping = TextWrapping.Wrap,
                                FontSize = 14,
                                Foreground = (IBrush)Application.Current.FindResource("PrimaryText")!
                            }
                        },
                        new Button
                        {
                            Content = "OK", IsDefault = true, IsCancel = true,
                            Classes = { "primary" },
                            HorizontalAlignment = HorizontalAlignment.Right,
                            Margin = new Thickness(0, 16, 0, 0),
                            Tag = true
                        }
                    }
                }
            }
        };
        // Wire up OK button to close dialog
        if (dialog.Content is Border b && b.Child is StackPanel sp && sp.Children[2] is Button okBtn)
        {
            okBtn.Click += (_, _) => dialog.Close();
        }
        await dialog.ShowDialog(this);
    }

    private async Task<bool> ShowConfirmDialogAsync(string message, string title = "Confirm")
    {
        var result = false;
        var dialog = new Window
        {
            Title = title,
            Width = 480,
            SizeToContent = SizeToContent.Height, MinHeight = 280, MaxHeight = 800,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = (IBrush)Application.Current.FindResource("AppBackground")!,
            SystemDecorations = SystemDecorations.None,
            CanResize = false,
            Content = new Border
            {
                Background = (IBrush)Application.Current.FindResource("PanelBackground")!,
                BorderBrush = (IBrush)Application.Current.FindResource("BorderBrush")!,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(20),
                Child = new StackPanel
                {
                    Children =
                    {
                        new TextBlock
                        {
                            Text = title,
                            FontSize = 16,
                            FontWeight = FontWeight.SemiBold,
                            Foreground = (IBrush)Application.Current.FindResource("Accent")!,
                            Margin = new Thickness(0, 0, 0, 12)
                        },
                        new ScrollViewer   // long lists (spawn profiles) must not push the buttons out of the window
                        {
                            MaxHeight = 480,
                            Margin = new Thickness(0, 0, 0, 16),
                            Content = new TextBlock
                            {
                                Text = message,
                                TextWrapping = TextWrapping.Wrap,
                                FontSize = 14,
                                Foreground = (IBrush)Application.Current.FindResource("PrimaryText")!
                            }
                        },
                        new StackPanel
                        {
                            Orientation = global::Avalonia.Layout.Orientation.Horizontal,
                            HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Right,
                            Children =
                            {
                                new Button { Content = "No", IsCancel = true, Classes = { "secondary" }, Margin = new Thickness(0, 0, 8, 0), Tag = false },
                                new Button { Content = "Yes", Classes = { "primary" }, Tag = true }
                            }
                        }
                    }
                }
            }
        };
        // Wire up buttons
        if (dialog.Content is Border b && b.Child is StackPanel sp)
        {
            if (sp.Children[2] is StackPanel btnPanel)
            {
                if (btnPanel.Children[0] is Button noBtn)
                    noBtn.Click += (_, _) => { result = false; dialog.Close(); };
                if (btnPanel.Children[1] is Button yesBtn)
                    yesBtn.Click += (_, _) => { result = true; dialog.Close(); };
            }
        }
        await dialog.ShowDialog(this);
        return result;
    }
}
