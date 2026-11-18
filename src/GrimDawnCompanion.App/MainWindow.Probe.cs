using Avalonia.Interactivity;
using GrimDawnCompanion.Core;

namespace GrimDawnCompanion.App;

public partial class MainWindow
{
    // Address of the map widget's function table inside Grim Dawn.exe for the game build of 2026-11-13 (the same table the radar checks).
    private const uint MapTableRva = 0x316A90;
    private static string ProbeFile => Path.Combine(CompanionDataPaths.DirectoryPath, "map-probe.txt");

    private async void ProbeMapNow(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.IsConnected) { ProbeStatusText.Text = "Connect to the game first (and load a character)."; return; }
        if (sender is Avalonia.Controls.Button b) b.IsEnabled = false;
        ProbeStatusText.Text = "Looking through the game's memory (a few seconds)…";
        try
        {
            var text = await _bridge.ProbeMapAsync(AppContext.BaseDirectory, MapTableRva, _lifetime.Token);
            var label = string.IsNullOrWhiteSpace(ProbeLabelBox.Text) ? "(no label)" : ProbeLabelBox.Text.Trim();
            Directory.CreateDirectory(Path.GetDirectoryName(ProbeFile)!);
            File.AppendAllText(ProbeFile, $"===== {DateTime.Now:yyyy-MM-dd HH:mm:ss} | {label}{Environment.NewLine}{text}{Environment.NewLine}");
            var objects = text.Split('\n').Where(l => l.StartsWith("OBJ ", StringComparison.Ordinal)).ToList();
            ProbeStatusText.Text = $"Found {objects.Count} map object(s) for '{label}'.\n" + string.Join("\n", objects.Take(6)) + $"\nSaved in {ProbeFile} (all results of this session are appended; upload this file).";
        }
        catch (Exception ex) { ProbeStatusText.Text = "Probe failed: " + ex.Message; }
        finally { if (sender is Avalonia.Controls.Button b2) b2.IsEnabled = true; }
    }
}
