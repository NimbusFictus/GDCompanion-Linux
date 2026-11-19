using Avalonia.Controls;
using Avalonia.Interactivity;
using GrimDawnCompanion.Core;

namespace GrimDawnCompanion.App;

// Mods page (experimental, goal 1.15): lists plugin (.asi) files in the game folder and loads one into the running game by its real path, without the plugin loader.
public partial class MainWindow
{
    private sealed record ModFile(string Name, string Folder, string Path, long Size, bool LoaderInFolder, bool Loaded)
    {
        public override string ToString() => $"{Name}    ({Folder}, {Size / 1024:N0} KB)" + (Loaded ? "    [loaded in the running game]" : "") + (LoaderInFolder ? "    [a dinput8/winmm loader is in this folder]" : "");
    }

    private void ShowMods(object sender, RoutedEventArgs e)
    {
        ShowPage(ModsPage, "Mods (experimental)", "Load a plugin (.asi) into the running game without the plugin loader.", ModsNav);
        RefreshModList();
    }

    private void RefreshModsClick(object sender, RoutedEventArgs e) => RefreshModList();

    private void RefreshModList()
    {
        var items = new List<ModFile>();
        var root = _game?.RootDirectory;
        if (!string.IsNullOrEmpty(root) && Directory.Exists(root))
        {
            foreach (var sub in new[] { "x64", "compat", Path.Combine("x64", "scripts"), Path.Combine("compat", "scripts") })
            {
                var dir = Path.Combine(root, sub);
                if (!Directory.Exists(dir)) continue;
                var loader = File.Exists(Path.Combine(dir, "dinput8.dll")) || File.Exists(Path.Combine(dir, "winmm.dll"));
                foreach (var file in Directory.EnumerateFiles(dir, "*.asi").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                    items.Add(new ModFile(System.IO.Path.GetFileName(file), sub.Replace('\\', '/'), file, new FileInfo(file).Length, loader, GameBridgeClient.IsPluginLoaded(System.IO.Path.GetFileName(file))));
            }
        }
        ModsList.ItemsSource = items;
        ModsStatusText.Text = items.Count == 0
            ? "No .asi files found in the x64 or compat folder of the game. Copy the plugin file (for example uniquetab.asi) into that folder first."
            : $"{items.Count} plugin file(s) found. Start the game, wait for the main menu, select one and press Load now.";
    }

    private async void LoadSelectedMod(object sender, RoutedEventArgs e)
    {
        if (ModsList.SelectedItem is not ModFile mod) { ModsStatusText.Text = "Select a plugin first."; return; }
        if (mod.Loaded) { ModsStatusText.Text = mod.Name + " is already loaded in the running game."; return; }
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
        }
        catch (Exception ex) { ModsStatusText.Text = "Not possible: " + ex.Message + "\n(The game must be running.)"; }
        finally { LoadModButton.IsEnabled = true; RefreshModListKeepText(); }
    }

    private void RefreshModListKeepText()
    {
        var text = ModsStatusText.Text;
        RefreshModList();
        ModsStatusText.Text = text;
    }

    /// <summary>The newest log file the plugin keeps beside itself (name.log, name*.log, name/*.log), last 25 lines.</summary>
    private static string ReadPluginLog(ModFile mod)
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
