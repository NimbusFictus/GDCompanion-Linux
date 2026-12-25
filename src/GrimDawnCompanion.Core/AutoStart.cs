using System.Text.RegularExpressions;

namespace GrimDawnCompanion.Core;

/// <summary>Helpers for the two optional conveniences: connect automatically when the game runs, start with the game through a Steam launch option.</summary>
public static class AutoStart
{
    public static string WrapperPath { get; } = Path.Combine(CompanionDataPaths.DirectoryPath, "steam-launch.sh");

    /// <summary>The exact text for Steam > Grim Dawn > Properties > Launch options.</summary>
    public static string SteamLaunchOption => $"\"{WrapperPath}\" %command%";

    /// <summary>The running Grim Dawn game process (Linux: the Wine process named "Grim Dawn…") and how long it has been running.</summary>
    public static (int Pid, double AgeSeconds)? FindRunningGame()
    {
        try
        {
            foreach (var dir in Directory.GetDirectories("/proc"))
            {
                if (!int.TryParse(Path.GetFileName(dir), out var pid)) continue;
                try
                {
                    var comm = File.ReadAllText(Path.Combine(dir, "comm")).Trim();
                    if (comm.StartsWith("GrimDawnWine", StringComparison.OrdinalIgnoreCase)) continue;   // our own relay helper, not the game
                    if (!comm.StartsWith("Grim Dawn", StringComparison.OrdinalIgnoreCase) && !comm.StartsWith("GrimDawn", StringComparison.OrdinalIgnoreCase)) continue;
                    return (pid, AgeOf(dir));
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (IOException) { }
        return null;
    }

    private static double AgeOf(string procDir)
    {
        // field 22 of /proc/<pid>/stat is the start time in clock ticks since boot (comm may contain spaces and brackets: parse after the last ')')
        var stat = File.ReadAllText(Path.Combine(procDir, "stat"));
        var fields = stat[(stat.LastIndexOf(')') + 2)..].Split(' ');
        var startTicks = double.Parse(fields[19], System.Globalization.CultureInfo.InvariantCulture);
        var uptime = double.Parse(File.ReadAllText("/proc/uptime").Split(' ')[0], System.Globalization.CultureInfo.InvariantCulture);
        return Math.Max(0, uptime - startTicks / 100.0);
    }

    /// <summary>Writes (or refreshes) the small script Steam runs in front of the game. It starts the companion only while the setting is on.</summary>
    public static void WriteWrapper(string appDirectory)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(WrapperPath)!);
        var launcher = Path.Combine(appDirectory, "gdcompanion.sh");
        var settings = Path.Combine(CompanionDataPaths.DirectoryPath, "settings.json");
        var script = $"""
            #!/bin/bash
            # Written by GDCompanion (Settings > Automation). Steam launch option: "{WrapperPath}" %command%
            # Starts the companion together with Grim Dawn when the setting "StartWithGame" in settings.json is true; the game always starts.
            SETTINGS="{settings}"
            LAUNCHER="{launcher}"
            if [ -f "$SETTINGS" ] && grep -Eq '"StartWithGame"[[:space:]]*:[[:space:]]*true' "$SETTINGS" && [ -x "$LAUNCHER" ]; then
              pgrep -x GDCompanion >/dev/null 2>&1 || pgrep -f 'dotnet GDCompanion.dll' >/dev/null 2>&1 || (setsid nohup "$LAUNCHER" >/dev/null 2>&1 &)
            fi
            exec "$@"
            """.Replace("\r", "") + "\n";
        File.WriteAllText(WrapperPath, script.Replace("            ", ""));
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(WrapperPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);   // (no Unix permissions on Windows)
    }

    /// <summary>The launch options Steam has stored for Grim Dawn (app 219990), or null when none could be read.</summary>
    public static string? ReadSteamLaunchOption()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var steam in new[] { Path.Combine(home, ".local", "share", "Steam"), Path.Combine(home, ".steam", "steam") })
        {
            var userdata = Path.Combine(steam, "userdata");
            if (!Directory.Exists(userdata)) continue;
            foreach (var user in Directory.EnumerateDirectories(userdata))
            {
                var file = Path.Combine(user, "config", "localconfig.vdf");
                if (!File.Exists(file)) continue;
                try
                {
                    var text = File.ReadAllText(file);
                    var at = text.IndexOf("\"219990\"", StringComparison.Ordinal);
                    while (at >= 0)
                    {
                        var window = text.AsSpan(at, Math.Min(6000, text.Length - at)).ToString();
                        var m = Regex.Match(window, "\"LaunchOptions\"\\s+\"((?:[^\"\\\\]|\\\\.)*)\"");
                        if (m.Success) return m.Groups[1].Value.Replace("\\\"", "\"").Replace("\\\\", "\\");
                        at = text.IndexOf("\"219990\"", at + 8, StringComparison.Ordinal);
                    }
                }
                catch (IOException) { }
            }
        }
        return null;
    }
}
