using System.Diagnostics;
using System.Net.Sockets;
using System.Text;

namespace GrimDawnCompanion.Core;

// Linux side of the connection. The official, unmodified GrimDawnBridge.dll is loaded into Grim Dawn inside Proton by
// GrimDawnWineHelper.exe ("inject"); the same helper ("relay") forwards the bridge's Windows named pipe to a local TCP
// port, which this client reads. Nothing here touches game memory.
public sealed partial class GameBridgeClient
{
    public const int RelayPort = 27631;
    private const string HelperFileName = "GrimDawnWineHelper.exe";

    private sealed record WineTarget(int Pid, string WineBinary, string Prefix, Dictionary<string, string> Environment);

    public async Task<string> ConnectAsync(GameInstallation game, string bridgeDllPath, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(bridgeDllPath))
            throw new FileNotFoundException("The official GrimDawnBridge.dll is missing next to the app.", bridgeDllPath);
        var target = LocateGame()
            ?? throw new InvalidOperationException("Grim Dawn is not running under Wine/Proton. Start the game through Steam first.");
        ProcessId = target.Pid;

        if (!await TryConnectAndVerifyBridgeAsync(RelayPort, 300, cancellationToken))
        {
            var helper = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(bridgeDllPath))!, HelperFileName);
            if (!File.Exists(helper))
                throw new FileNotFoundException($"{HelperFileName} is missing next to the app (build it with src/GrimDawnWineHelper/build.sh).", helper);

            // Spaces in the Steam path break LoadLibraryW inside Wine: load a copy from a spaceless path.
            var loadable = $"/tmp/GrimDawnBridge_{target.Pid}.dll";
            File.Copy(bridgeDllPath, loadable, overwrite: true);
            var inject = await RunHelperAsync(target, helper, new[] { "inject", "Z:" + loadable.Replace('/', '\\') }, TimeSpan.FromSeconds(25), cancellationToken);
            if (inject.ExitCode != 0)
                throw new InvalidOperationException($"Loading the bridge failed (helper exit {inject.ExitCode}): {inject.Output.Trim()}");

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
                    throw new InvalidOperationException($"The bridge did not finish initializing. Last answer: {response}. If the code is not 0, this game build is probably not supported by this bridge version.");
                await Task.Delay(300, cancellationToken);
                continue;
            }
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

    // The game process is found by its command line; the Wine binary and prefix come from the running process itself
    // (so no guessing about Steam library folders or Proton versions).
    private static WineTarget? LocateGame()
    {
        foreach (var dir in Directory.GetDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(dir), out var pid)) continue;
            try
            {
                var cmdline = File.ReadAllText(Path.Combine(dir, "cmdline")).Replace('\0', ' ');
                if (!cmdline.Contains("Grim Dawn.exe", StringComparison.OrdinalIgnoreCase) && !cmdline.Contains("GrimDawn.exe", StringComparison.OrdinalIgnoreCase)) continue;
                var environment = new Dictionary<string, string>();
                foreach (var entry in File.ReadAllText(Path.Combine(dir, "environ")).Split('\0', StringSplitOptions.RemoveEmptyEntries))
                {
                    var eq = entry.IndexOf('=');
                    if (eq > 0) environment[entry[..eq]] = entry[(eq + 1)..];
                }
                var prefix = environment.GetValueOrDefault("WINEPREFIX")
                    ?? (environment.TryGetValue("STEAM_COMPAT_DATA_PATH", out var compat) ? Path.Combine(compat, "pfx") : null);
                if (prefix is null || !Directory.Exists(prefix)) continue;   // launcher/reaper processes have no prefix of their own
                var exe = new FileInfo(Path.Combine(dir, "exe")).LinkTarget;
                if (exe is null) continue;
                var wine = Path.Combine(Path.GetDirectoryName(exe)!, "wine64");
                if (!File.Exists(wine)) wine = exe;   // some builds run the game directly under wine64
                return new WineTarget(pid, wine, prefix, environment);
            }
            catch { /* process ended or is not readable */ }
        }
        return null;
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
