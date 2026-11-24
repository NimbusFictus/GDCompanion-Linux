using System.Security.Cryptography;
using System.Text;

namespace GrimDawnCompanion.Core;

// Loads a third-party plugin (.asi = a normal DLL) into the running game through the Wine helper, without the plugin loader (dinput8.dll). Experimental (1.15).
// The path is kept real so the plugin finds its ini/log/data files next to itself; a folder with spaces (Steam's "Grim Dawn") is reached through a spaceless directory symlink in /tmp,
// because LoadLibraryW inside Wine breaks on spaces in the path passed over the command line.
public sealed partial class GameBridgeClient
{
    public sealed record ModLoadResult(bool Started, bool Loaded, string Message);

    /// <summary>Loads the plugin file into the running game. Returns what happened; throws only when no game is running.</summary>
    public async Task<ModLoadResult> LoadPluginAsync(string appDirectory, string pluginPath, CancellationToken cancellationToken = default)
    {
        var helper = Path.Combine(appDirectory, HelperFileName);
        if (!File.Exists(helper)) return new(false, false, $"{HelperFileName} is missing next to the app.");
        if (!File.Exists(pluginPath)) return new(false, false, "The plugin file does not exist: " + pluginPath);
        var target = LocateGame();
        var name = Path.GetFileName(pluginPath);
        if (name.Any(c => c <= ' ' || c > '~' || c == '"' || c == '\\' || c == ':'))
            return new(false, false, "The plugin file name contains a space or a special character (" + name + "). Rename it to plain letters, digits, '-' or '_' first: the game's loader cannot take such a name over the command line.");
        var directory = Path.GetDirectoryName(Path.GetFullPath(pluginPath))!;
        var viaPath = directory;
        if (directory.Contains(' '))
        {
            var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(directory)))[..8].ToLowerInvariant();
            // The link must be in /tmp: the game runs inside Steam's container, which sees /tmp but NOT the private runtime directory ($XDG_RUNTIME_DIR; test50 used it and
            // no plugin could be loaded any more). Safety instead comes from the checks below: a pre-existing REAL directory or file is refused, a link that points elsewhere cannot be
            // replaced by another user (sticky /tmp), and the file name carries our own user id.
            var linkRoot = "/tmp";
            var user = new string(Environment.UserName.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());   // no space or special character: the path goes through Wine's command line
            viaPath = $"{linkRoot}/gdc-plugins-{user}-{id}";
            try
            {
                var existing = new DirectoryInfo(viaPath);
                if (existing.LinkTarget is null && (existing.Exists || File.Exists(viaPath)))
                    return new(false, false, $"{viaPath} already exists and is not a link made by the companion. Remove it (rm -r) and try again; it could have been made by another user to get a different plugin loaded.");
                if (existing.LinkTarget is null) Directory.CreateSymbolicLink(viaPath, directory);
                else if (Path.GetFullPath(existing.LinkTarget, linkRoot) != directory) { File.Delete(viaPath); Directory.CreateSymbolicLink(viaPath, directory); }
            }
            catch (Exception ex) { return new(false, false, "Could not create the helper link for a folder with spaces: " + ex.Message); }
        }
        var wineName = "Z:" + (viaPath.TrimEnd('/') + "/" + name).Replace('/', '\\');
        var run = await RunHelperAsync(target, helper, new[] { "inject", wineName }, TimeSpan.FromSeconds(25), cancellationToken);
        if (run.ExitCode != 0) return new(true, false, $"Loading failed (helper exit {run.ExitCode}): {run.Output.Trim()}");
        await Task.Delay(1500, cancellationToken);
        var loaded = IsPluginMapped(target.Pid, name);
        return new(true, loaded, loaded ? "Loaded." : "The helper reported success, but the plugin is not listed in the game's memory map yet.");
    }

    /// <summary>Unloads a plugin from the running game (FreeLibrary inside the game, done by the game module). Returns the module's answer.</summary>
    public async Task<string> UnloadPluginAsync(string appDirectory, string fileName, CancellationToken cancellationToken = default)
    {
        var ping = await EnsureExtensionAsync(appDirectory, cancellationToken);
        if (!ping.StartsWith("PONG EXT 1", StringComparison.Ordinal)) throw new InvalidOperationException("The game module cannot work with this game build: " + ping);
        return await ExtCommandAsync("FREEPLUGIN " + fileName, cancellationToken, 15);
    }

    /// <summary>True when a plugin file with this name is mapped into the running game (read from the process's memory map).</summary>
    public static bool IsPluginLoaded(string fileName)
    {
        try { return IsPluginMapped(LocateGame().Pid, fileName); } catch (Exception) { return false; }
    }

    /// <summary>Full real paths of all plugins (.asi) currently mapped into the running game; empty when no game runs. One scan for the whole list.</summary>
    public static HashSet<string> LoadedPluginPaths()
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var line in File.ReadLines($"/proc/{LocateGame().Pid}/maps"))
            {
                var path = MapsPath(line);
                if (path is not null) paths.Add(path);
            }
        }
        catch (Exception) { }
        return paths;
    }

    /// <summary>File names of all plugins (.asi) currently mapped into the running game.</summary>
    public static HashSet<string> LoadedPluginNames() =>
        new(LoadedPluginPaths().Select(Path.GetFileName)!, StringComparer.OrdinalIgnoreCase);

    /// <summary>The file path of a /proc/pid/maps line when it is a mapped .asi (the path may contain spaces and may end in " (deleted)"); otherwise null.</summary>
    public static string? MapsPath(string line)
    {
        var path = MapsFile(line);
        return path is not null && path.EndsWith(".asi", StringComparison.OrdinalIgnoreCase) ? path : null;
    }

    /// <summary>The file path of a /proc/pid/maps line, whatever its extension (the Ext module is a .dll: the guard against loading it twice has to see it); otherwise null.</summary>
    public static string? MapsFile(string line)
    {
        var parts = line.Split(' ', 6, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 6) return null;
        var path = parts[5].Trim();
        if (path.EndsWith(" (deleted)", StringComparison.Ordinal)) path = path[..^10];
        return path.Length > 0 ? path : null;
    }

    /// <summary>Puts a copy of a module where Wine can load it (a spaceless path). Not rewritten when that file is already in the game, and never truncated in place: it is written under a temporary name and renamed.</summary>
    private static void PlaceLoadableCopy(string source, string destination, int pid)
    {
        if (IsPluginMappedOrUnknown(pid, Path.GetFileName(destination)) && File.Exists(destination)) return;
        var temporary = destination + ".new";
        File.Copy(source, temporary, overwrite: true);
        File.Move(temporary, destination, overwrite: true);
    }

    /// <summary>Like IsPluginMapped, but a maps file that cannot be read counts as "mapped": a second LoadLibrary can never be unloaded again, so when in doubt nothing is injected.</summary>
    private static bool IsPluginMappedOrUnknown(int pid, string fileName)
    {
        try
        {
            return File.ReadLines($"/proc/{pid}/maps").Select(MapsFile)
                .Any(p => p is not null && string.Equals(Path.GetFileName(p), fileName, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception) { return true; }
    }

    private static bool IsPluginMapped(int pid, string fileName)
    {
        try
        {
            return File.ReadLines($"/proc/{pid}/maps").Select(MapsFile)
                .Any(p => p is not null && string.Equals(Path.GetFileName(p), fileName, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception) { return false; }
    }
}
