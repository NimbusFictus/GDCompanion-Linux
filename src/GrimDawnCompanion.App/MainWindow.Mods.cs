using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using GrimDawnCompanion.Core;

namespace GrimDawnCompanion.App;

// Mods page (goal 1.15): lists plugin (.asi) files in the game folder, loads one into the running game by its real path (no plugin loader needed),
// shows which ones are in the game, warns about conflicts, and can load ticked plugins automatically every time the companion connects (optional, per plugin).
public partial class MainWindow
{
    private sealed class ModEntry : INotifyPropertyChanged
    {
        private readonly Action<ModEntry> _autoChanged;
        private bool _loaded, _auto;
        public ModEntry(string name, string folder, string path, long size, bool loaderInFolder, bool loaded, bool auto, Action<ModEntry> autoChanged)
        { Name = name; Folder = folder; Path = path; Size = size; LoaderInFolder = loaderInFolder; _loaded = loaded; _auto = auto; _autoChanged = autoChanged; }
        public string Name { get; }
        public string Folder { get; }
        public string Path { get; }
        public long Size { get; }
        public bool LoaderInFolder { get; }
        public string Key => Folder + "/" + Name;
        /// <summary>Plugins known not to run under Wine/Proton at all.</summary>
        public bool Unsupported => Name.Equals("gd_automap.asi", StringComparison.OrdinalIgnoreCase);
        public bool CanAutoLoad => !Unsupported;
        public bool Loaded { get => _loaded; set { if (_loaded == value) return; _loaded = value; Raise(nameof(Loaded)); Raise(nameof(Title)); } }
        public bool AutoLoad { get => _auto; set { if (_auto == value) return; _auto = value; Raise(nameof(AutoLoad)); Raise(nameof(Note)); Raise(nameof(HasNote)); _autoChanged(this); } }
        public string Title => $"{Name}    ({Folder}, {Size / 1024:N0} KB)" + (Loaded ? "    ● loaded in the running game" : "");
        public string Note =>
            Unsupported ? "Not supported under Proton: it needs vertdll.dll, which Proton does not have." :
            LoaderInFolder && _auto ? "Warning: a dinput8/winmm loader is in this folder and loads plugins at game start. Automatic loading here would load this plugin twice. Remove the loader or untick Auto." :
            LoaderInFolder ? "A dinput8/winmm loader is in this folder and loads plugins at game start: do not load this one here as well." : "";
        public bool HasNote => Note.Length > 0;
        public event PropertyChangedEventHandler? PropertyChanged;
        private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    private List<ModEntry> _modEntries = new();
    // one gate for manual Load, manual Unload and the automatic run: they must never inject at the same time
    private readonly SemaphoreSlim _modsGate = new(1, 1);
    /// <summary>Plugins that answered 'still loaded' to an unload: a second FreeLibrary would drop the last reference and run the plugin's detach code with its hooks still in the game (GrimCompare closed the game that way, 2026-11-20). Cleared when the plugin is gone from the game.</summary>
    private readonly HashSet<string> _unloadRefused = new(StringComparer.OrdinalIgnoreCase);
    private DispatcherTimer? _modsTimer;

    private void ShowMods(object sender, RoutedEventArgs e)
    {
        ShowPage(ModsPage, "Mods (experimental)", "Load a plugin (.asi) into the running game without the plugin loader.", ModsNav);
        RefreshModList(true);
        _modsTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        _modsTimer.Tick -= ModsTimerTick;
        _modsTimer.Tick += ModsTimerTick;
        _modsTimer.Start();
    }

    private void ModsTimerTick(object? sender, EventArgs e)
    {
        if (!ModsPage.IsVisible) { _modsTimer?.Stop(); return; }
        if (_modsGate.CurrentCount == 0) return;
        var loaded = GameBridgeClient.LoadedPluginPaths();   // live: shows plugins that went in or out of the running game (by real path, so two copies of one name stay apart)
        foreach (var entry in _modEntries) entry.Loaded = loaded.Contains(RealPath(entry.Path));
        UpdateModWarnings();   // the combination note depends on what is loaded now
    }

    private void RefreshModsClick(object sender, RoutedEventArgs e) => RefreshModList(true);

    private List<ModEntry> ScanMods()
    {
        var items = new List<ModEntry>();
        var loadedNow = GameBridgeClient.LoadedPluginPaths();
        var root = _game?.RootDirectory;
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return items;
        foreach (var sub in new[] { "x64", "compat", "x64/scripts", "compat/scripts" })
        {
            var dir = Path.Combine(root, sub);
            if (!Directory.Exists(dir)) continue;
            var loader = File.Exists(Path.Combine(dir, "dinput8.dll")) || File.Exists(Path.Combine(dir, "winmm.dll"));
            foreach (var file in Directory.EnumerateFiles(dir, "*.asi").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(file);
                items.Add(new ModEntry(name, sub, file, new FileInfo(file).Length, loader, loadedNow.Contains(RealPath(file)),
                    _settings.AutoLoadPlugins.Contains(sub + "/" + name), ModAutoLoadChanged));
            }
        }
        return items;
    }

    /// <summary>The path with every symbolic link resolved (/proc/pid/maps shows the real path; a Steam library behind a link would never match otherwise).</summary>
    private static string RealPath(string path)
    {
        try
        {
            var current = "/";
            foreach (var part in Path.GetFullPath(path).Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Combine(current, part);
                for (var hops = 0; hops < 16; hops++)
                {
                    var target = new FileInfo(current).LinkTarget is not null ? new FileInfo(current).ResolveLinkTarget(true)?.FullName
                        : new DirectoryInfo(current).LinkTarget is not null ? new DirectoryInfo(current).ResolveLinkTarget(true)?.FullName : null;
                    if (target is null) break;
                    current = target;
                }
            }
            return current;
        }
        catch (Exception) { return Path.GetFullPath(path); }
    }

    private void ModAutoLoadChanged(ModEntry entry)
    {
        var list = _settings.AutoLoadPlugins;
        if (entry.AutoLoad) { if (!list.Contains(entry.Key)) list.Add(entry.Key); }
        else list.Remove(entry.Key);
        _ = SaveSettingsObservedAsync();
        UpdateModWarnings();
    }

    private async Task SaveSettingsObservedAsync()
    {
        try { await _settings.SaveAsync(); }
        catch (Exception ex) { ModsStatusText.Text = "The setting could not be saved (it is lost when the app closes): " + ex.Message; }
    }

    private void RefreshModList(bool resetText)
    {
        _modEntries = ScanMods();
        ModsList.ItemsSource = _modEntries;
        UpdateModWarnings();
        if (!resetText) return;
        ModsStatusText.Text = _modEntries.Count == 0
            ? "No .asi files found in the x64 or compat folder of the game. Copy the plugin file (for example uniquetab.asi) into that folder first."
            : $"{_modEntries.Count} plugin file(s) found. Select one and press Load now while the game is running, or tick Auto to load it every time the companion connects.";
    }

    private void UpdateModWarnings()
    {
        var withLoader = _modEntries.Where(m => m.LoaderInFolder).Select(m => m.Folder).Distinct().ToList();
        var auto = _modEntries.Count(m => m.AutoLoad);
        var text = new List<string>();
        if (withLoader.Count > 0) text.Add($"A plugin loader (dinput8.dll or winmm.dll) is in: {string.Join(", ", withLoader)}. It loads the plugins of that folder when the game starts. Use either the loader or this page, not both.");
        if (auto > 0) text.Add($"{auto} plugin(s) load automatically when the companion connects (the game must be running; this happens a few seconds after it started).");
        text.AddRange(ModConflictWarnings(_modEntries));
        ModsWarningText.Text = string.Join("\n", text);
        ModsWarningText.IsVisible = text.Count > 0;
    }

    /// <summary>Plugins that were run together in the real game and worked (tests of 2026-11-19). Everything else is reported as untested: the app cannot see which engine functions a plugin hooks, so this is a table of what was tried, not a detection.</summary>
    private static readonly string[] TestedTogether = { "uniquetab.asi", "gdcompare.asi" };

    /// <summary>Warnings for plugins that are loaded or ticked Auto at the same time. Pure function of the list (unit tested).</summary>
    private static List<string> ModConflictWarnings(IReadOnlyList<ModEntry> entries)
    {
        var warnings = new List<string>();
        var active = entries.Where(m => !m.Unsupported && (m.Loaded || m.AutoLoad)).ToList();
        foreach (var group in active.GroupBy(m => m.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            warnings.Add($"{group.Key} exists in {string.Join(" and ", group.Select(m => m.Folder))} and more than one copy is loaded or ticked Auto: the game can hold only one module of that name, so the second copy would not start or would clash with the first. Keep one copy.");
        var names = active.Select(m => m.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (names.Count >= 2)
        {
            var untested = names.Where(n => !TestedTogether.Contains(n, StringComparer.OrdinalIgnoreCase)).ToList();
            if (untested.Count == 0) warnings.Add("Unique Tab and GrimCompare were run together in the real game and worked.");
            else warnings.Add($"Untested combination: {string.Join(", ", names)} are loaded or ticked Auto together. The app cannot tell whether two plugins hook the same game function; if the game crashes or a plugin misbehaves, untick Auto for the newest one and restart the game.");
        }
        return warnings;
    }

    private async void LoadSelectedMod(object sender, RoutedEventArgs e)
    {
        if (ModsList.SelectedItem is not ModEntry mod) { ModsStatusText.Text = "Select a plugin first."; return; }
        if (mod.Unsupported) { ModsStatusText.Text = mod.Note; return; }
        if (mod.Loaded) { ModsStatusText.Text = mod.Name + " is already loaded in the running game."; return; }
        if (!_modsGate.Wait(0)) { ModsStatusText.Text = "Another plugin action is running (possibly the automatic load after connecting). Try again in a moment."; return; }
        LoadModButton.IsEnabled = false;
        ModsStatusText.Text = "Loading " + mod.Name + " …";
        try
        {
            var result = await _bridge.LoadPluginAsync(AppContext.BaseDirectory, mod.Path, _lifetime.Token);
            var text = $"{mod.Name}: {result.Message}";
            var log = ReadPluginLog(mod);
            if (log.Length > 0) text += "\n\nLog of the plugin (last lines):\n" + log;
            else if (result.Loaded) text += "\n\n(The plugin wrote no log file that I could find next to itself.)";
            ModsStatusText.Text = text;
            mod.Loaded = result.Loaded;
            UpdateModWarnings();
        }
        catch (Exception ex) { ModsStatusText.Text = "Not possible: " + ex.Message + "\n(The game must be running.)"; }
        finally { LoadModButton.IsEnabled = true; _modsGate.Release(); }
    }

    /// <summary>Removes the selected plugin from the running game again. Only from the main menu, after a warning: the plugin hooks game functions and has to take them out itself when it is unloaded.</summary>
    private bool _unloadBusy;

    // one Unload at a time from the first click on: before this, a second and third click while the confirm dialog or the first unload was still open ran past the 'still loaded' check and unloaded again (the game closed)
    private async void UnloadSelectedMod(object sender, RoutedEventArgs e)
    {
        if (_unloadBusy) return;
        _unloadBusy = true;
        UnloadModButton.IsEnabled = false;
        try { await UnloadSelectedModCore(); }
        finally { _unloadBusy = false; UnloadModButton.IsEnabled = true; }
    }

    private async Task UnloadSelectedModCore()
    {
        if (ModsList.SelectedItem is not ModEntry mod) { ModsStatusText.Text = "Select a plugin first."; return; }
        if (!mod.Loaded) { _unloadRefused.Remove(mod.Name); ModsStatusText.Text = mod.Name + " is not loaded in the running game."; return; }
        if (_unloadRefused.Contains(mod.Name)) { ModsStatusText.Text = mod.Name + " cannot be unloaded while the game runs (it already answered 'still loaded' once; pressing Unload again would close the game). Restart Grim Dawn to get rid of it."; return; }
        // a loaded character means a game is running: refuse, the plugin is in use there
        if (!_viewModel.IsConnected || !_bridge.SupportsUtilities)
        {
            ModsStatusText.Text = "I cannot tell whether a character is loaded (the companion is not connected to the game bridge). Connect first, go to the MAIN MENU, then press Unload again.";
            return;
        }
        try
        {
            await _bridge.GetResourcesAsync(_lifetime.Token);
            ModsStatusText.Text = "A character is loaded. Go to the MAIN MENU first (leave the game with 'Exit to Main Menu', do not quit Grim Dawn), then press Unload again.";
            return;
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("NO_LOCAL_PLAYER", StringComparison.Ordinal)) { /* the bridge says: no character, main menu, go on to the warning */ }
        catch (Exception ex)
        {   // timeout, disconnected bridge or an answer I do not understand: the game may be busy or loading, exactly when unloading is most dangerous
            ModsStatusText.Text = "I cannot tell whether a character is loaded (" + ex.Message + "). Wait until the game is idle in the MAIN MENU and try again.";
            return;
        }
        var warn = $"Unload {mod.Name} from the running game?\n\n• Do this only in the MAIN MENU, never in a game or on a loading screen.\n• The plugin hooks game functions and has to take them out itself when it is unloaded. Not every plugin does that cleanly. If the game crashes afterwards, this plugin does not support unloading: restart the game instead.\n• Nothing is deleted. You can load it again any time.\n\nContinue?";
        if (!await ShowConfirmDialogAsync(warn, "Unload plugin")) { ModsStatusText.Text = "Unload cancelled."; return; }
        if (!_modsGate.Wait(0)) { ModsStatusText.Text = "Another plugin action is running (possibly the automatic load after connecting). Try again in a moment."; return; }
        UnloadModButton.IsEnabled = false;
        ModsStatusText.Text = "Unloading " + mod.Name + " …";
        try
        {
            var answer = await _bridge.UnloadPluginAsync(AppContext.BaseDirectory, mod.Name, _lifetime.Token);
            await Task.Delay(800, _lifetime.Token);
            mod.Loaded = GameBridgeClient.LoadedPluginPaths().Contains(RealPath(mod.Path));
            UpdateModWarnings();
            ModsStatusText.Text = answer.StartsWith("OK FREEPLUGIN unloaded", StringComparison.Ordinal) && !mod.Loaded
                ? mod.Name + " was unloaded." + (mod.AutoLoad ? "\nAuto is ticked: it will be loaded again the next time the companion connects. Untick Auto to keep it out." : "")
                : answer.StartsWith("OK FREEPLUGIN still-loaded", StringComparison.Ordinal)
                    ? MarkRefused(mod.Name) + " is still loaded: it keeps itself pinned in the game (GrimCompare does this) or a plugin loader holds it. It cannot be removed while the game runs: restart Grim Dawn to get rid of it."
                    : "Not unloaded: " + answer;
        }
        catch (Exception ex) { ModsStatusText.Text = "Not possible: " + ex.Message + "\n(The game must be running.)"; }
        finally { UnloadModButton.IsEnabled = true; _modsGate.Release(); }
    }

    private string MarkRefused(string name) { _unloadRefused.Add(name); return name; }

    /// <summary>After connecting: loads the ticked plugins that are not in the game yet. A plugin whose last automatic load did not finish (game gone) is skipped once, so a plugin that crashes the game cannot do it on every start.</summary>
    private int _autoLoadRunning;
    private volatile bool _autoLoadAgain;

    private async Task AutoLoadPluginsAsync()
    {
        if (Interlocked.Exchange(ref _autoLoadRunning, 1) == 1) { _autoLoadAgain = true; return; }   // a second run would read the pending marker of the first as a crash; it runs once more after the first
        try
        {
            do { _autoLoadAgain = false; try { await AutoLoadCoreAsync(); } catch (OperationCanceledException) { throw; } catch (Exception ex) { ModsStatusText.Text = "Automatic loading stopped: " + ex.Message; } } while (_autoLoadAgain && !_lifetime.IsCancellationRequested);
        }
        finally { Interlocked.Exchange(ref _autoLoadRunning, 0); }
    }

    private async Task AutoLoadCoreAsync()
    {
        var wanted = _settings.AutoLoadPlugins.ToList();
        if (wanted.Count == 0 && _settings.AutoLoadPending is null) return;
        var messages = new List<string>();
        await _modsGate.WaitAsync(_lifetime.Token);
        try
        {
            var pending = _settings.AutoLoadPending;
            if (pending is not null)
            {
                messages.Add($"{pending} was NOT loaded automatically: the last automatic load of it did not finish (the game may have crashed). Auto is switched off for it; load it by hand once and tick Auto again if it works.");
                _settings.AutoLoadPlugins.Remove(pending); wanted.Remove(pending);
                _settings.AutoLoadPending = null; await _settings.SaveAsync();
            }
            var entries = ScanMods();
            foreach (var key in wanted)
            {
                var entry = entries.FirstOrDefault(m => m.Key == key);
                if (entry is null) { messages.Add($"{key}: file not found, skipped."); continue; }
                if (entry.Unsupported || entry.Loaded) continue;
                _settings.AutoLoadPending = key; await _settings.SaveAsync();
                try
                {
                    var result = await _bridge.LoadPluginAsync(AppContext.BaseDirectory, entry.Path, _lifetime.Token);
                    await Task.Delay(4000, _lifetime.Token);   // a plugin that brings the game down does so within seconds
                    if (!_bridge.IsGameProcessRunning)
                    {
                        // the game is gone: keep the marker on THIS plugin (the next one must not overwrite it) and load nothing more
                        messages.Add($"{entry.Name}: the game ended while loading it. Nothing more is loaded; at the next connect this plugin is switched off.");
                        break;
                    }
                    _settings.AutoLoadPending = null; await _settings.SaveAsync();
                    messages.Add($"{entry.Name}: " + (result.Loaded ? "loaded automatically." : result.Message));
                }
                catch (OperationCanceledException)
                {   // the app is closing: the game did not go down because of the plugin, so the marker must not stay (it would switch Auto off at the next start)
                    if (_bridge.IsGameProcessRunning) { _settings.AutoLoadPending = null; try { await _settings.SaveAsync(); } catch (Exception) { } }
                    throw;
                }
                catch (Exception ex)
                {
                    // clear the marker only when the game is demonstrably up and the helper did not time out: a hung game (or a crash dialog behind Wine) must not count as a harmless failure
                    if (ex is not TimeoutException && GameBridgeClient.IsAnyGameRunning()) { _settings.AutoLoadPending = null; await _settings.SaveAsync(); messages.Add($"{entry.Name}: {ex.Message}"); }
                    else { messages.Add($"{entry.Name}: {ex.Message}\nThe game may have hung or ended while loading it. Nothing more is loaded; at the next connect this plugin is switched off."); break; }
                }
            }
        }
        finally { _modsGate.Release(); }
        if (messages.Count == 0) return;
        var summary = string.Join("\n", messages);
        SetStatus("Plugins", summary.Replace("\n", " "), 100);
        ModsStatusText.Text = summary;
        RefreshModList(false);
    }

    /// <summary>The newest log file the plugin keeps beside itself (name.log, name*.log, name/*.log), last 25 lines.</summary>
    private static string ReadPluginLog(ModEntry mod)
    {
        try
        {
            var dir = System.IO.Path.GetDirectoryName(mod.Path)!;
            var baseName = System.IO.Path.GetFileNameWithoutExtension(mod.Path);
            var candidates = new List<string>();
            candidates.AddRange(Directory.EnumerateFiles(dir, baseName + "*.log"));
            var sub = System.IO.Path.Combine(dir, baseName);
            if (Directory.Exists(sub)) candidates.AddRange(Directory.EnumerateFiles(sub, "*.log"));
            var newest = candidates.Where(File.Exists).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
            if (newest is null || (DateTime.UtcNow - File.GetLastWriteTimeUtc(newest)).TotalMinutes > 10) return "";
            using var stream = new FileStream(newest, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream);
            var lines = reader.ReadToEnd().Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).ToList();
            return string.Join("\n", lines.Skip(Math.Max(0, lines.Count - 25)));
        }
        catch (Exception) { return ""; }
    }
}
