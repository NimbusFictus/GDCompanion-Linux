using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Text;

namespace GrimDawnCompanion.Core;

/// <summary>No Grim Dawn process exists (as opposed to one that could not be read).</summary>
public sealed class GameNotRunningException : InvalidOperationException { public GameNotRunningException(string message) : base(message) { } }

/// <summary>A command gave up waiting for the connection (another command held it too long). Nothing was sent and the connection is intact. It is an OperationCanceledException so older handlers treat it as before.</summary>
public sealed class BridgeBusyException(int waitedSeconds) : OperationCanceledException($"The game connection was busy for more than {waitedSeconds} s.");

public sealed partial class GameBridgeClient : IAsyncDisposable
{
    private TcpClient? _tcp;
    private StreamReader? _reader;
    private StreamWriter? _writer;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    public int? ProcessId { get; private set; }
    public bool IsConnected => _tcp?.Connected == true;
    public bool IsGameProcessRunning => ProcessId is int id && IsProcessRunning(id);
    public int ProtocolVersion { get; private set; }
    public IReadOnlySet<string> Capabilities { get; private set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    public bool SupportsUtilities => ProtocolVersion >= 2 && Capabilities.Contains("LUA_SYNC");
    public bool SupportsNavigation => ProtocolVersion >= 4 && Capabilities.Contains("NAVIGATION");
    public bool SupportsPosition => ProtocolVersion >= 13 && Capabilities.Contains("POSITION");
    public bool SupportsRegion => ProtocolVersion >= 18 && Capabilities.Contains("REGION");
    public bool SupportsMinimapGeometry => ProtocolVersion >= 19 && Capabilities.Contains("MINIMAP");
    public bool SupportsMinimapProjection => ProtocolVersion >= 23 && SupportsMinimapGeometry && Capabilities.Contains("MINIMAP_PROJECTION");
    public bool SupportsNavigationOverlay => ProtocolVersion >= 16 && SupportsPosition && Capabilities.Contains("QUESTS") && Capabilities.Contains("RADAR");
    public bool SupportsQuestTasks => ProtocolVersion >= 30 && Capabilities.Contains("QUEST_TASKS");
    public bool SupportsLiveQuestTasks => ProtocolVersion >= 33 && SupportsQuestTasks && Capabilities.Contains("QUEST_TASKS_LIVE");
    public bool SupportsCharacterLevel => ProtocolVersion >= 36 && Capabilities.Contains("CHARACTER_LEVEL") && SupportsResourceSet;
    public bool SupportsNativeRadar => ProtocolVersion >= 31 && SupportsMinimapProjection && Capabilities.Contains("RADAR_CANVAS");

    private void ParseHandshake(string response)
    {
        var parts = response.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        ProtocolVersion = parts.Length > 1 && int.TryParse(parts[1], out var version) ? version : 1;
        var capabilityPart = parts.FirstOrDefault(x => x.StartsWith("CAPS=", StringComparison.OrdinalIgnoreCase));
        Capabilities = new HashSet<string>(capabilityPart?[5..].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [], StringComparer.OrdinalIgnoreCase);
    }

    public async Task<string> SpawnItemAsync(ItemRecord item, int quantity, bool completeComponent, CancellationToken cancellationToken = default)
    {
        if (!IsConnected) throw new InvalidOperationException("Connect to Grim Dawn before spawning an item.");
        quantity = Math.Clamp(quantity, 1, 1000);
        var path = item.RecordPath.Replace("\\", "/").Replace("\"", "\\\"");
        var lua = $"local p=Game.GetLocalPlayer(); if p~=nil then p:GiveItem(\"{path}\",{quantity},{completeComponent.ToString().ToLowerInvariant()}) end";
        return await RunLuaSynchronousAsync(lua, cancellationToken);
    }

    public async Task<string> RunLuaAsync(string script, CancellationToken cancellationToken = default) =>
        await SendAsync("LUA\t" + script.Replace('\r', ' ').Replace('\n', ' '), cancellationToken);

    public async Task<bool> UnloadAsync(CancellationToken cancellationToken = default)
    {
        var processId = ProcessId;
        if (processId is int exitedId && !IsProcessRunning(exitedId))
        {
            DisconnectLocally();
            return true;
        }
        if (!IsConnected || ProtocolVersion < 3 || !Capabilities.Contains("UNLOAD")) return false;
        if (SupportsGameplayAssists) await StopGameplayAssistsAsync(cancellationToken);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            var response = await SendAsync("SHUTDOWN", timeout.Token);
            var accepted = string.Equals(response, "OK UNLOADING", StringComparison.Ordinal);
            AbortConnection();
            if (accepted && processId is int id)
            {   // its own budget: the bridge waits for its game-thread hook, and every probe takes up to 1.5 s
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                wait.CancelAfter(TimeSpan.FromSeconds(13));
                try { await WaitForBridgeUnloadAsync(id, wait.Token); }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { /* accepted, only slow to disappear */ }
            }
            ResetConnectionState();
            return accepted;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            var gameExited = processId is int id && !IsProcessRunning(id);
            DisconnectLocally();
            return gameExited;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {   // ObjectDisposed: another thread closed the connection under the running command
            var gameExited = processId is int id && !IsProcessRunning(id);
            DisconnectLocally();
            return gameExited;
        }
    }

    private static bool IsProcessRunning(int processId)
    {
        try
        {
            // the process must still be the game: a reused process id (the game ended, another program got the number) is not the game
            if (!File.Exists($"/proc/{processId}/stat")) return false;
            var comm = File.ReadAllText($"/proc/{processId}/comm").Trim();
            return comm.StartsWith("Grim Dawn", StringComparison.OrdinalIgnoreCase) || comm.StartsWith("GrimDawn", StringComparison.OrdinalIgnoreCase)
                || File.ReadAllText($"/proc/{processId}/cmdline").Contains("Grim Dawn.exe", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    public async Task<CharacterResources> GetResourcesAsync(CancellationToken cancellationToken = default)
    {
        EnsureCapability("RESOURCES");
        return ParseResources(await SendAsync("RESOURCE\tGET", cancellationToken));
    }

    public async Task<bool> HasTokenAsync(string token, CancellationToken cancellationToken = default)
    {
        EnsureCapability("TOKENS");
        token = ValidateToken(token);
        var response = await SendAsync("TOKEN\tHAS\t" + token, cancellationToken);
        if (response == "OK TOKEN PRESENT") return true;
        if (response == "OK TOKEN ABSENT") return false;
        throw new InvalidOperationException(response);
    }

    public async Task<bool> SetTokenAsync(string token, bool present, CancellationToken cancellationToken = default)
    {
        EnsureCapability("TOKENS"); EnsureCapability("LUA_SYNC");
        token = ValidateToken(token);
        var action = present
            ? $"if not p:HasToken(\"{token}\") then p:GiveToken(\"{token}\") end"
            : $"if p:HasToken(\"{token}\") then p:RemoveToken(\"{token}\") end";
        var response = await RunLuaSynchronousAsync($"local p=Game.GetLocalPlayer(); if p~=nil then {action} end", cancellationToken);
        if (!response.StartsWith("OK", StringComparison.Ordinal)) throw new InvalidOperationException(response);
        return await HasTokenAsync(token, cancellationToken);
    }

    public async Task SetNavigationAsync(bool activeQuests, bool pointsOfInterest, CancellationToken cancellationToken = default)
    {
        EnsureCapability("NAVIGATION");
        if (!activeQuests && !pointsOfInterest) throw new ArgumentException("Select at least one marker category.");
        var response = await SendAsync($"NAVIGATION\tSET\t{(activeQuests ? 1 : 0)}\t{(pointsOfInterest ? 1 : 0)}", cancellationToken);
        if (!response.StartsWith("OK NAVIGATION", StringComparison.Ordinal)) throw new InvalidOperationException(response);
    }

    public async Task ClearNavigationAsync(CancellationToken cancellationToken = default)
    {
        EnsureCapability("NAVIGATION");
        var response = await SendAsync("NAVIGATION\tCLEAR", cancellationToken);
        if (!response.StartsWith("OK NAVIGATION", StringComparison.Ordinal)) throw new InvalidOperationException(response);
    }

    public async Task ReplaceWorldMarkersAsync(IEnumerable<WorldMarkerRecord> markers, bool useNativeKinds = true,
        CancellationToken cancellationToken = default)
    {
        EnsureCapability("NAVIGATION");
        var clear = await SendAsync("NAVIGATION\tMARKERS\tCLEAR", cancellationToken);
        if (!clear.StartsWith("OK NAVIGATION", StringComparison.Ordinal)) throw new InvalidOperationException(clear);
        foreach (var marker in markers.Take(512))
        {
            // Type 3 is the only synthetic record kind currently enabled.
            // Other kinds carry additional type-specific payload fields and
            // must not be created by retagging a generic record.
            const uint type = 3;
            var command = FormattableString.Invariant($"NAVIGATION\tMARKER\tADD\t{type}\t{marker.WorldX:R}\t{marker.WorldY:R}\t{marker.WorldZ:R}");
            var response = await SendAsync(command, cancellationToken);
            if (!response.StartsWith("OK NAVIGATION", StringComparison.Ordinal)) throw new InvalidOperationException(response);
        }
    }

    public async Task<string> GetNavigationStatusAsync(CancellationToken cancellationToken = default)
    {
        EnsureCapability("NAVIGATION");
        var response = await SendAsync("NAVIGATION\tSTATUS", cancellationToken);
        if (!response.StartsWith("OK NAVIGATION", StringComparison.Ordinal)) throw new InvalidOperationException(response);
        return response;
    }

    public async Task<MinimapGeometry?> GetMinimapGeometryAsync(CancellationToken cancellationToken = default)
    {
        EnsureCapability("MINIMAP");
        return MinimapGeometry.Parse(await SendAsync("MINIMAP\tBOUNDS", cancellationToken));
    }

    public async Task<MinimapGeometry?> GetMinimapFrameAsync(CancellationToken cancellationToken = default)
    {
        if (!SupportsMinimapProjection) return null;
        return MinimapProjection.ParseFrame(await SendAsync(SupportsNativeRadar ? "MINIMAP\tFRAME2" : "MINIMAP\tFRAME", cancellationToken));
    }

    public async Task<WorldPosition> GetPlayerPositionAsync(CancellationToken cancellationToken = default)
    {
        EnsureCapability("POSITION");
        var response = await SendAsync("PLAYER\tPOSITION", cancellationToken);
        var parts = response.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 5 && parts[0] == "OK" && parts[1] == "POSITION" &&
            float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var x) &&
            float.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var y) &&
            float.TryParse(parts[4], NumberStyles.Float, CultureInfo.InvariantCulture, out var z))
            return new WorldPosition(x, y, z);
        throw new InvalidOperationException(response);
    }

    public async Task<string> GetPlayerRegionPathAsync(CancellationToken cancellationToken = default)
    {
        EnsureCapability("REGION");
        var response = await SendAsync("PLAYER\tREGION", cancellationToken);
        const string prefix = "OK REGION\t";
        if (response.StartsWith(prefix, StringComparison.Ordinal) && response.Length > prefix.Length)
            return response[prefix.Length..].Replace('\\', '/');
        throw new InvalidOperationException(response);
    }

    public async Task<IReadOnlyList<string>> GetActiveQuestPathsAsync(CancellationToken cancellationToken = default)
    {
        EnsureCapability("QUESTS");
        var response = await SendAsync("QUEST\tACTIVE", cancellationToken);
        var parts = response.Split('\t', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0 || !parts[0].StartsWith("OK ACTIVE_QUESTS ", StringComparison.Ordinal))
            throw new InvalidOperationException(response);
        return parts.Skip(1).ToArray();
    }

    public async Task<QuestNavigationState?> GetQuestNavigationStateAsync(CancellationToken cancellationToken = default)
    {
        if (!SupportsQuestTasks) return null;
        return QuestNavigationState.Parse(await SendAsync("QUEST\tTASKS", cancellationToken));
    }

    public async Task SetNativeRadarFrameAsync(ulong context, IEnumerable<NavigationOverlayPoint> points,
        CancellationToken cancellationToken = default)
    {
        EnsureCapability("RADAR_CANVAS");
        foreach (var command in NativeRadarFrame.Commands(context, points))
        {
            var response = await SendAsync(command, cancellationToken);
            if (response != "OK RADAR_CANVAS") throw new InvalidOperationException(response);
        }
    }

    public async Task ClearNativeRadarAsync(CancellationToken cancellationToken = default)
    {
        if (!SupportsNativeRadar) return;
        var response = await SendAsync("RADAR\tCANVAS\tCLEAR", cancellationToken);
        if (response != "OK RADAR_CANVAS") throw new InvalidOperationException(response);
    }

    public async Task<NativeRadarStatus> GetNativeRadarStatusAsync(CancellationToken cancellationToken = default) =>
        NativeRadarStatus.Parse(await SendAsync("RADAR\tCANVAS\tSTATUS", cancellationToken));

    public async Task<IReadOnlyList<LiveMapMarkerRecord>> GetLiveMapMarkersAsync(CancellationToken cancellationToken = default)
    {
        EnsureCapability("RADAR");
        var response = await SendAsync("RADAR\tMARKERS", cancellationToken);
        var parts = response.Split('\t', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0 || !parts[0].StartsWith("OK RADAR_MARKERS ", StringComparison.Ordinal))
            throw new InvalidOperationException(response);
        var markers = new List<LiveMapMarkerRecord>();
        foreach (var part in parts.Skip(1))
        {
            var fields = part.Split(',', 5);
            if (fields.Length >= 4 && uint.TryParse(fields[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var type) &&
                float.TryParse(fields[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var x) &&
                float.TryParse(fields[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var y) &&
                float.TryParse(fields[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var z))
                markers.Add(new LiveMapMarkerRecord(type, new WorldPosition(x, y, z),
                    fields.Length == 5 && fields[4].Length > 0 ? fields[4] : null));
        }
        return markers;
    }

    public async Task SetRadarCaptureAsync(bool activeQuests, bool pointsOfInterest = false,
        CancellationToken cancellationToken = default)
    {
        EnsureCapability("RADAR");
        var response = await SendAsync($"RADAR\tSET\t{(activeQuests ? 1 : 0)}\t{(pointsOfInterest ? 1 : 0)}", cancellationToken);
        if (!response.StartsWith("OK RADAR", StringComparison.Ordinal)) throw new InvalidOperationException(response);
    }

    public async Task SetNearPlayerMarkerAsync(float xOffset, float yOffset = 0, float zOffset = 0,
        uint markerType = 3, bool clearExisting = true, CancellationToken cancellationToken = default)
    {
        EnsureCapability("NAVIGATION");
        EnsureCapability("POSITION");
        if (markerType != 3) throw new ArgumentOutOfRangeException(nameof(markerType));
        if (clearExisting)
        {
            var clear = await SendAsync("NAVIGATION\tMARKERS\tCLEAR", cancellationToken);
            if (!clear.StartsWith("OK NAVIGATION", StringComparison.Ordinal)) throw new InvalidOperationException(clear);
        }
        var command = FormattableString.Invariant($"NAVIGATION\tMARKER\tNEAR\t{markerType}\t{xOffset:R}\t{yOffset:R}\t{zOffset:R}");
        var response = await SendAsync(command, cancellationToken);
        if (!response.StartsWith("OK NAVIGATION", StringComparison.Ordinal)) throw new InvalidOperationException(response);
    }

    private async Task<string> RunLuaSynchronousAsync(string script, CancellationToken cancellationToken) =>
        await SendAsync("LUA_SYNC\t" + script.Replace('\r', ' ').Replace('\n', ' '), cancellationToken);

    private static CharacterResources ParseResources(string response)
    {
        var parts = response.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 6 && parts[0] == "OK" && parts[1] == "RESOURCES" &&
            uint.TryParse(parts[2], out var money) && uint.TryParse(parts[3], out var skill) &&
            uint.TryParse(parts[4], out var attribute) && uint.TryParse(parts[5], out var devotion))
            return new(money, skill, attribute, devotion);
        throw new InvalidOperationException(response);
    }

    private void EnsureCapability(string capability)
    {
        if (!IsConnected) throw new InvalidOperationException("Connect to Grim Dawn first.");
        if (ProtocolVersion < 2) throw new InvalidOperationException("Grim Dawn is still running the previous bridge. Restart the game, reconnect, and the updated bridge will load.");
        if (!Capabilities.Contains(capability)) throw new InvalidOperationException($"The current game build did not pass verification for the {capability.ToLowerInvariant()} capability.");
    }

    private static string ValidateToken(string token)
    {
        token = token.Trim();
        if (token.Length is < 3 or > 159 || !token.Any(char.IsLetter) || token.Any(c => !(char.IsUpper(c) || char.IsDigit(c) || c is '_' or '-' or ':' or '.')))
            throw new ArgumentException("Choose a valid token from the installed script catalog.", nameof(token));
        return token;
    }

    private async Task<bool> TryConnectAndVerifyBridgeAsync(int port, int timeoutMs, CancellationToken cancellationToken)
    {
        if (IsConnected) return true;
        await DisposeTcpAsync();
        var tcp = new TcpClient();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(timeoutMs);
            await tcp.ConnectAsync("127.0.0.1", port, timeout.Token);
            _tcp = tcp;
            var stream = tcp.GetStream();
            _reader = new StreamReader(stream, new UTF8Encoding(false), false, 4096, true);
            _writer = new StreamWriter(stream, new UTF8Encoding(false), 4096, true) { AutoFlush = true, NewLine = "\n" };

            // Send PING and check if the response looks like the bridge protocol.
            // Bridge responds with "PONG <version> ..." or "ERROR INIT <code>".
            // Non-bridge services (HTTP servers, etc.) will return something else (e.g. "HTTP/1.1 400 Bad Request").
            using var pingTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            pingTimeout.CancelAfter(500);
            try
            {
                await _writer.WriteLineAsync("PING".AsMemory(), pingTimeout.Token);
                var response = await _reader.ReadLineAsync(pingTimeout.Token);
                if (response is not null &&
                    (response.StartsWith("PONG", StringComparison.Ordinal) ||
                     response.StartsWith("ERROR INIT", StringComparison.Ordinal)))
                {
                    return true; // This is the bridge
                }
                // Not the bridge — close and continue scanning (only the socket: ProcessId and capabilities belong to the caller's session)
                AbortConnection();
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                AbortConnection();
            }
            catch (IOException)
            {
                AbortConnection();
            }
            return false;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { tcp.Dispose(); return false; }
        catch (IOException) { tcp.Dispose(); return false; }
        catch (SocketException) { tcp.Dispose(); return false; }
    }

    private static readonly bool DebugLogEnabled = Environment.GetEnvironmentVariable("GDC_BRIDGE_LOG") == "1";

    private async Task<string> SendAsync(string command, CancellationToken cancellationToken, int lockWaitSeconds = 30)
    {
        // one line per command: a command of 4 KB or more can reach the bridge in two reads (it has no carry-over buffer) and a NUL, CR or LF in it ends or splits the line; the bridge would then answer twice for one request
        if (command.Length >= 4000 || command.AsSpan().IndexOfAny('\0', '\r', '\n') >= 0) throw new InvalidOperationException("The command is too long or contains a line break and was not sent.");
        // waiting for another command gets its own budget; the 10 s limit starts only when this command owns the connection (one budget for both made a command that queued behind a slow one time out in the middle of its own round trip and drop the whole connection)
        using (var waiting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            waiting.CancelAfter(TimeSpan.FromSeconds(lockWaitSeconds));
            try { await _sendLock.WaitAsync(waiting.Token); }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { throw new BridgeBusyException(lockWaitSeconds); }   // only the wait ran out: nothing was sent, the connection is fine
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            var writer = _writer;
            var reader = _reader;
            if (writer is null || reader is null) throw new InvalidOperationException("The game bridge is disconnected.");
            string response;
            try
            {
                await writer.WriteLineAsync(command.AsMemory(), timeout.Token);
                response = await reader.ReadLineAsync(timeout.Token) ?? throw new IOException("The game bridge disconnected.");
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
            {   // the command may have reached the bridge: its late reply must never be read as the answer to the next command
                if (ReferenceEquals(reader, _reader)) AbortConnection();
                throw;
            }
            // Debug log only on request (GDC_BRIDGE_LOG=1), size-capped: it used to grow without bound in /tmp
            if (DebugLogEnabled)
            {
                try
                {
                    var log = "/tmp/gdc-bridge.log";
                    if (File.Exists(log) && new FileInfo(log).Length > 2_000_000) File.Delete(log);
                    File.AppendAllText(log, $"{DateTime.Now:HH:mm:ss.fff} >> {command}\n{DateTime.Now:HH:mm:ss.fff} << {response}\n");
                }
                catch { }
            }
            return response;
        }
        finally { _sendLock.Release(); }
    }

    private Task DisposeTcpAsync()
    {
        AbortConnection();
        return Task.CompletedTask;
    }

    private void AbortConnection()
    {
        var tcp = _tcp;
        var reader = _reader;
        var writer = _writer;
        _tcp = null;
        _reader = null;
        _writer = null;
        try { tcp?.Dispose(); } catch { }
        try { reader?.Dispose(); } catch { }
        try { writer?.Dispose(); } catch { }
    }

    private void ResetConnectionState()
    {
        ProcessId = null;
        ProtocolVersion = 0;
        Capabilities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }

    public void DisconnectLocally()
    {
        AbortConnection();
        ResetConnectionState();
    }

    public ValueTask DisposeAsync()
    {
        DisconnectLocally();
        return ValueTask.CompletedTask;
    }
}