using System.Net.Sockets;
using System.Text;

namespace GrimDawnCompanion.Core;

/// <summary>Talks to GDCompanionExt.dll, the small extension module that runs inside the game next to the official bridge (pets invincible).</summary>
public sealed partial class GameBridgeClient
{
    public const int ExtPort = 27632;
    public const string ExtFileName = "GDCompanionExt.dll";

    public static async Task<string> ExtCommandAsync(string command, CancellationToken cancellationToken)
    {
        using var client = new TcpClient();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));
        await client.ConnectAsync("127.0.0.1", ExtPort, timeout.Token);
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes(command + "\n"), timeout.Token);
        var buffer = new byte[512];
        var length = await stream.ReadAsync(buffer, timeout.Token);
        return Encoding.ASCII.GetString(buffer, 0, length).Trim();
    }

    /// <summary>Sends a command whose answer has many lines and ends with a line "END".</summary>
    public static async Task<string> ExtLinesAsync(string command, TimeSpan limit, CancellationToken cancellationToken)
    {
        using var client = new TcpClient();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(limit);
        await client.ConnectAsync("127.0.0.1", ExtPort, timeout.Token);
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes(command + "\n"), timeout.Token);
        var text = new StringBuilder(); var buffer = new byte[8192];
        while (!text.ToString().TrimEnd().EndsWith("END", StringComparison.Ordinal))
        {
            var length = await stream.ReadAsync(buffer, timeout.Token);
            if (length == 0) break;
            text.Append(Encoding.ASCII.GetString(buffer, 0, length));
        }
        return text.ToString();
    }

    /// <summary>Reads the game's map widget objects (read-only) for the map probe. The table rva belongs to one game build.</summary>
    public async Task<string> ProbeMapAsync(string appDirectory, uint tableRva, CancellationToken cancellationToken = default)
    {
        var ping = await EnsureExtensionAsync(appDirectory, cancellationToken);
        if (!ping.StartsWith("PONG EXT", StringComparison.Ordinal)) throw new InvalidOperationException(ping);
        return await ExtLinesAsync($"PROBE {tableRva:X}", TimeSpan.FromSeconds(60), cancellationToken);
    }

    private static async Task<bool> ExtAnswersAsync(CancellationToken cancellationToken)
    {
        try { return (await ExtCommandAsync("PING", cancellationToken)).StartsWith("PONG EXT", StringComparison.Ordinal); }
        catch (Exception ex) when (ex is SocketException or IOException or OperationCanceledException) { return false; }
    }

    /// <summary>Loads the extension module into the running game (once) and returns its PING answer.</summary>
    public async Task<string> EnsureExtensionAsync(string appDirectory, CancellationToken cancellationToken = default)
    {
        if (await ExtAnswersAsync(cancellationToken)) return await ExtCommandAsync("PING", cancellationToken);
        var dll = Path.Combine(appDirectory, ExtFileName);
        var helper = Path.Combine(appDirectory, HelperFileName);
        if (!File.Exists(dll)) throw new FileNotFoundException($"{ExtFileName} is missing next to the app (it comes with the update package).", dll);
        if (!File.Exists(helper)) throw new FileNotFoundException($"{HelperFileName} is missing next to the app.", helper);
        var target = LocateGame();
        var loadable = $"/tmp/GDCompanionExt_{target.Pid}.dll";   // spaceless path for LoadLibraryW inside Wine
        File.Copy(dll, loadable, overwrite: true);
        var inject = await RunHelperAsync(target, helper, ["inject", "Z:" + loadable.Replace('/', '\\')], TimeSpan.FromSeconds(25), cancellationToken);
        if (inject.ExitCode != 0) throw new InvalidOperationException($"Loading the extension failed (helper exit {inject.ExitCode}): {inject.Output.Trim()}");
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            if (await ExtAnswersAsync(cancellationToken)) return await ExtCommandAsync("PING", cancellationToken);
            await Task.Delay(300, cancellationToken);
        }
        throw new InvalidOperationException("The extension was loaded but did not answer on port 27632.");
    }

    /// <summary>Switches pet invincibility on or off. Returns the extension's answer ("OK PETS 1"); throws with its reason otherwise.</summary>
    public async Task<string> SetPetsInvincibleAsync(string appDirectory, bool on, CancellationToken cancellationToken = default)
    {
        var ping = await EnsureExtensionAsync(appDirectory, cancellationToken);
        if (ping.StartsWith("PONG EXT 0", StringComparison.Ordinal)) throw new InvalidOperationException("The extension cannot work with this game build: " + ping[10..].Trim());
        var answer = await ExtCommandAsync(on ? "PETS 1" : "PETS 0", cancellationToken);
        if (!answer.StartsWith("OK PETS", StringComparison.Ordinal)) throw new InvalidOperationException(answer);
        return answer;
    }

    /// <summary>Puts the game table back and unloads the module (no error when it was never loaded).</summary>
    public static async Task ShutdownExtensionAsync(CancellationToken cancellationToken = default)
    {
        try { if (await ExtAnswersAsync(cancellationToken)) await ExtCommandAsync("SHUTDOWN", cancellationToken); }
        catch (Exception ex) when (ex is SocketException or IOException or OperationCanceledException) { }
    }
}
