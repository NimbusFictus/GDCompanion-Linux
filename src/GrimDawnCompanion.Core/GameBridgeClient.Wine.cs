using System.Diagnostics;
using System.Net.Sockets;
using System.Text;

namespace GrimDawnCompanion.Core;

// Linux side of the connection. GrimDawnBridge.dll (the official file with this fork's binary patches, see linux-scripts/patch-bridge-build-20261113.py) is loaded into Grim Dawn inside Proton by
// GrimDawnWineHelper.exe ("inject"); the same helper ("relay") forwards the bridge's Windows named pipe to a local TCP
// port, which this client reads. This client does not touch game memory; the optional GDCompanionExt module does (see GameBridgeClient.Ext.cs).
public sealed partial class GameBridgeClient
{
    public const int RelayPort = 27631;
    private const string HelperFileName = "GrimDawnWineHelper.exe";

    /// <summary>WINEPREFIX of the running game (set by ConnectAsync); the character save folders live inside it.</summary>
    public string? WinePrefix { get; private set; }

    private sealed record WineTarget(int Pid, string WineBinary, string Prefix, Dictionary<string, string> Environment);

    public async Task<string> ConnectAsync(GameInstallation game, string bridgeDllPath, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(bridgeDllPath))
            throw new FileNotFoundException("The official GrimDawnBridge.dll is missing next to the app.", bridgeDllPath);
        var target = LocateGame();
        ProcessId = target.Pid;
        WinePrefix = target.Prefix;

        if (!await TryConnectAndVerifyBridgeAsync(RelayPort, 300, cancellationToken))
        {
            var helper = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(bridgeDllPath))!, HelperFileName);
            if (!File.Exists(helper))
                throw new FileNotFoundException($"{HelperFileName} is missing next to the app (build it with src/GrimDawnWineHelper/build.sh).", helper);

            // Spaces in the Steam path break LoadLibraryW inside Wine: load a copy from a spaceless path.
            var loadable = $"/tmp/GrimDawnBridge_{target.Pid}.dll";
            PlaceLoadableCopy(bridgeDllPath, loadable, target.Pid);
            var inject = await RunHelperAsync(target, helper, new[] { "inject", "Z:" + loadable.Replace('/', '\\') }, TimeSpan.FromSeconds(25), cancellationToken);
            // exit 12 = the helper could not read the game's module list and refuses to guess (a second LoadLibrary can never be unloaded). Ask the kernel's own list instead: only when it is readable and does NOT show the bridge, load it with the helper's check switched off.
            if (inject.ExitCode == 12 && !IsPluginMappedOrUnknown(target.Pid, Path.GetFileName(loadable)))
                inject = await RunHelperAsync(target, helper, new[] { "inject", "Z:" + loadable.Replace('/', '\\'), "nocheck" }, TimeSpan.FromSeconds(25), cancellationToken);
            // exit 10 = the bridge is already loaded in the game (the earlier probe was only too slow): do not load it again, just start the relay
            if (inject.ExitCode == 13)
                throw new InvalidOperationException("Grim Dawn runs as the 32-bit version (x86 Legacy). The bridge needs the normal 64-bit version: choose it when Steam starts the game.");
            if (inject.ExitCode is not (0 or 10))
                throw new InvalidOperationException($"Loading the bridge failed (helper exit {inject.ExitCode}{(inject.ExitCode == 11 ? ", LoadLibrary did not finish in 15 s" : inject.ExitCode == 12 ? ", the game's module list cannot be read, so it is unknown whether the bridge is loaded: restart Grim Dawn" : "")}): {inject.Output.Trim()}");

            StartRelay(target, helper);
            var deadline = DateTime.UtcNow.AddSeconds(15);
            while (DateTime.UtcNow < deadline && !await TryConnectAndVerifyBridgeAsync(RelayPort, 300, cancellationToken))
                await Task.Delay(300, cancellationToken);
        }
        if (!IsConnected)
            throw new InvalidOperationException("The bridge was loaded but did not answer on the relay port. Check with: 'wine GrimDawnWineHelper.exe status' in the game's prefix.");

        // The bridge answers ERROR INIT <code> until it has finished installing its hooks.
        string response;
        var handshakeDeadline = DateTime.UtcNow.AddSeconds(20);
        while (true)
        {
            response = await SendAsync("PING", cancellationToken);
            if (response.StartsWith("PONG", StringComparison.Ordinal)) break;
            if (response.StartsWith("ERROR INIT", StringComparison.Ordinal))
            {
                if (DateTime.UtcNow >= handshakeDeadline)
                {
                    DisconnectLocally();   // the relay serves one client: an open socket would block the next attempt
                    throw new InvalidOperationException($"The bridge did not finish initializing. Last answer: {response}. If the code is not 0, this game build is probably not supported by this bridge version.");
                }
                await Task.Delay(300, cancellationToken);
                continue;
            }
            DisconnectLocally();
            throw new InvalidOperationException($"The bridge returned an unexpected answer: {response}");
        }
        ParseHandshake(response);
        return response;
    }

    // Polls until the relay no longer gets a bridge answer (the bridge unloaded itself after SHUTDOWN).
    private static async Task WaitForBridgeUnloadAsync(int processId, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!await ProbeBridgeAsync(RelayPort, cancellationToken)) return;
            await Task.Delay(250, cancellationToken);
        }
    }

    private static async Task<bool> ProbeBridgeAsync(int port, CancellationToken cancellationToken)
    {
        try
        {
            using var tcp = new TcpClient();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(1500);
            await tcp.ConnectAsync("127.0.0.1", port, timeout.Token);
            var stream = tcp.GetStream();
            await stream.WriteAsync(Encoding.ASCII.GetBytes("PING\n"), timeout.Token);
            var buffer = new byte[64];
            var n = await stream.ReadAsync(buffer, timeout.Token);
            return n > 0 && (Encoding.ASCII.GetString(buffer, 0, n).StartsWith("PONG") || Encoding.ASCII.GetString(buffer, 0, n).StartsWith("ERROR INIT"));
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested) { return false; }
    }

    private static Dictionary<string, string> ReadEnvironment(string procDir)
    {
        var environment = new Dictionary<string, string>();
        try
        {
            foreach (var entry in File.ReadAllText(Path.Combine(procDir, "environ")).Split('\0', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = entry.IndexOf('=');
                if (eq > 0) environment[entry[..eq]] = entry[(eq + 1)..];
            }
        }
        catch { /* not readable */ }
        return environment;
    }

    private static string? FindWineBinary(string? exeOfGameProcess, IEnumerable<Dictionary<string, string>> environments)
    {
        // 1) next to the game's own Wine process (works when the process runs outside a container)
        if (exeOfGameProcess is not null && Path.GetFileName(exeOfGameProcess).Contains("wine", StringComparison.OrdinalIgnoreCase))
        {
            var sibling = Path.Combine(Path.GetDirectoryName(exeOfGameProcess)!, "wine64");
            if (File.Exists(sibling)) return sibling;
            if (File.Exists(exeOfGameProcess) && !exeOfGameProcess.EndsWith("preloader")) return exeOfGameProcess;
        }
        // 2) the Proton that Steam started the game with (STEAM_COMPAT_TOOL_PATHS, colon separated)
        foreach (var environment in environments)
        {
            if (!environment.TryGetValue("STEAM_COMPAT_TOOL_PATHS", out var paths)) continue;
            foreach (var tool in paths.Split(':', StringSplitOptions.RemoveEmptyEntries))
                if (ProtonWine.Find(tool) is { } candidate) return candidate;
        }
        return null;
    }

    // Grim Dawn is found by its command line. Under Steam several processes mention "Grim Dawn.exe" (steam-runtime-launch-client,
    // reaper, proton script): the Wine process itself is the one whose name is "Grim Dawn.exe". Prefix and Proton come from the
    // environment Steam gave the game, so there is no guessing about library folders.
    /// <summary>True when a Grim Dawn process runs on this machine, whether or not the bridge is connected.</summary>
    public static bool IsAnyGameRunning()
    {
        try { LocateGame(); return true; }
        catch (GameNotRunningException) { return false; }
        catch (Exception) { return true; }   // a game process exists but could not be read: assume it runs
    }

    private static WineTarget LocateGame()
    {
        var candidates = new List<(int Pid, string Dir, string Comm, Dictionary<string, string> Env)>();
        foreach (var dir in Directory.GetDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(dir), out var pid)) continue;
            try
            {
                var cmdline = File.ReadAllText(Path.Combine(dir, "cmdline")).Replace('\0', ' ');
                var comm = File.ReadAllText(Path.Combine(dir, "comm")).Trim();
                var isWineProcess = comm.StartsWith("Grim Dawn", StringComparison.OrdinalIgnoreCase) || comm.StartsWith("GrimDawn", StringComparison.OrdinalIgnoreCase);
                if (comm.StartsWith("GrimDawnWine", StringComparison.OrdinalIgnoreCase)) continue;   // our own relay helper, it outlives the game by a second
                if (!isWineProcess && !cmdline.Contains("Grim Dawn.exe", StringComparison.OrdinalIgnoreCase)) continue;
                candidates.Add((pid, dir, comm, ReadEnvironment(dir)));
            }
            catch { /* process ended */ }
        }
        if (candidates.Count == 0)
            throw new GameNotRunningException("Grim Dawn is not running (no process named \"Grim Dawn.exe\"). Start the game through Steam first.");

        var game = candidates.FirstOrDefault(c => c.Comm.StartsWith("Grim Dawn", StringComparison.OrdinalIgnoreCase));
        if (game.Dir is null)
            throw new InvalidOperationException("Found only Steam launcher processes for Grim Dawn, not the game itself yet (processes: " +
                string.Join(", ", candidates.Select(c => $"{c.Pid} {c.Comm}")) + "). Wait until the game window is up and try again.");

        var environments = new[] { game.Env }.Concat(candidates.Where(c => c.Pid != game.Pid).Select(c => c.Env)).ToList();
        string? prefix = null;
        foreach (var environment in environments)
        {
            prefix = environment.GetValueOrDefault("WINEPREFIX")
                ?? (environment.TryGetValue("STEAM_COMPAT_DATA_PATH", out var compat) ? Path.Combine(compat, "pfx") : null);
            if (prefix is not null && Directory.Exists(prefix)) break;
            prefix = null;
        }
        if (prefix is null)
            throw new InvalidOperationException($"Found the game (PID {game.Pid}) but not its Wine prefix (WINEPREFIX / STEAM_COMPAT_DATA_PATH not visible).");

        string? exe = null;
        try { exe = new FileInfo(Path.Combine(game.Dir, "exe")).LinkTarget; } catch { }
        var wine = FindWineBinary(exe, environments)
            ?? throw new InvalidOperationException($"Found the game (PID {game.Pid}) and its prefix, but no Wine binary (process exe: {exe ?? "unreadable"}, STEAM_COMPAT_TOOL_PATHS: {environments.Select(e => e.GetValueOrDefault("STEAM_COMPAT_TOOL_PATHS")).FirstOrDefault(v => v is not null) ?? "not set"}).");
        var merged = new Dictionary<string, string>();
        foreach (var environment in Enumerable.Reverse(environments)) foreach (var pair in environment) merged[pair.Key] = pair.Value;
        return new WineTarget(game.Pid, wine, prefix, merged);
    }

    private static ProcessStartInfo HelperStartInfo(WineTarget target, string helper, IEnumerable<string> arguments)
    {
        var psi = new ProcessStartInfo { FileName = target.WineBinary, UseShellExecute = false };
        psi.ArgumentList.Add(helper);
        foreach (var argument in arguments) psi.ArgumentList.Add(argument);
        psi.Environment["WINEPREFIX"] = target.Prefix;
        psi.Environment["WINEDEBUG"] = "-all";
        // Same library search paths the game uses (Proton's own runtime), if they were set for the game.
        foreach (var key in new[] { "LD_LIBRARY_PATH", "WINEDLLPATH", "WINESERVER", "WINELOADER", "WINEARCH" })
            if (target.Environment.TryGetValue(key, out var value)) psi.Environment[key] = value;
        return psi;
    }

    private static async Task<(int ExitCode, string Output)> RunHelperAsync(WineTarget target, string helper, string[] arguments, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var psi = HelperStartInfo(target, helper, arguments);
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("Could not start Wine.");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        var output = process.StandardOutput.ReadToEndAsync(limit.Token);
        var error = process.StandardError.ReadToEndAsync(limit.Token);
        try { await process.WaitForExitAsync(limit.Token); }
        catch (OperationCanceledException) { try { process.Kill(true); } catch { } throw new TimeoutException($"{HelperFileName} {arguments[0]} did not finish in time."); }
        return (process.ExitCode, await output + await error);
    }

    // The relay keeps running while the game runs and ends by itself afterwards; a second start just fails to bind.
    private static void StartRelay(WineTarget target, string helper)
    {
        var psi = HelperStartInfo(target, helper, new[] { "relay", RelayPort.ToString() });
        psi.RedirectStandardOutput = false;
        Process.Start(psi);
    }
}
