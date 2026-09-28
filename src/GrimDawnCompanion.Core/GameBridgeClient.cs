using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Text;

namespace GrimDawnCompanion.Core;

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

    public async Task<string> ConnectAsync(GameInstallation game, string bridgeDllPath, CancellationToken cancellationToken = default)
    {
        var pid = FindGrimDawnProcess()
            ?? throw new InvalidOperationException(
                "Grim Dawn is not running under Wine/Proton. Launch the game through Steam first.");

        ProcessId = pid;

        // The bridge DLL uses the Wine PID (Windows PID inside Proton), not the Linux PID.
        // Since we can't easily get the Wine PID from the Linux side, scan ports 27000-27999.
        if (!await TryConnectTcpScanAsync(cancellationToken))
        {
            // DLL not loaded yet — inject it using the Wine injector.
            // The DLL's import table has been patched (api-ms-win-crt-* → ucrtbase.dll)
            // so Wine's LoadLibraryW can resolve all imports.
            await Task.Run(() => InjectViaWine(pid, Path.GetFullPath(bridgeDllPath), game), cancellationToken);
            var deadline = DateTime.UtcNow.AddSeconds(15);
            while (DateTime.UtcNow < deadline && !await TryConnectTcpScanAsync(cancellationToken))
                await Task.Delay(200, cancellationToken);
        }

        if (!IsConnected)
            throw new InvalidOperationException(
                "The bridge did not open its TCP command channel after injection. " +
                "The DLL may have failed to load inside Wine.");

        // The bridge may still be initializing (waiting for Engine.dll/Game.dll to load,
        // installing MinHook hooks). It responds with "ERROR INIT <code>" until g_ready=true.
        // Retry the handshake for up to 15 seconds.
        string response;
        var handshakeDeadline = DateTime.UtcNow.AddSeconds(15);
        while (true)
        {
            response = await SendAsync("PING", cancellationToken);
            if (response.StartsWith("PONG", StringComparison.Ordinal))
                break;
            if (response.StartsWith("ERROR INIT", StringComparison.Ordinal))
            {
                if (DateTime.UtcNow >= handshakeDeadline)
                    throw new InvalidOperationException(
                        $"The bridge did not finish initializing within 15 seconds. Last response: {response}");
                await Task.Delay(300, cancellationToken);
                continue;
            }
            throw new InvalidOperationException($"The game bridge returned an unexpected handshake: {response}");
        }
        ParseHandshake(response);
        // Debug: write full handshake to file for diagnostics
        try { File.WriteAllText("/tmp/gdc-pong.txt", response); } catch { }
        return response;
    }

    private static int? FindGrimDawnProcess()
    {
        foreach (var dir in Directory.GetDirectories("/proc/"))
        {
            if (!int.TryParse(Path.GetFileName(dir), out var pid)) continue;
            try
            {
                var cmdline = File.ReadAllText(Path.Combine(dir, "cmdline"));
                if (cmdline.Contains("Grim Dawn") || cmdline.Contains("GrimDawn.exe"))
                    return pid;
            }
            catch { } // process may have exited
        }
        return null;
    }

    private void InjectViaWine(int targetPid, string dllPath, GameInstallation game)
    {
        // Resolve the actual DLL path — check the passed path, then the Grim Dawn install dir
        var resolvedDllPath = dllPath;
        if (!File.Exists(resolvedDllPath))
        {
            resolvedDllPath = Path.Combine(game.RootDirectory, "x64", "GrimDawnBridge.dll");
        }
        if (!File.Exists(resolvedDllPath))
            throw new InvalidOperationException($"GrimDawnBridge.dll not found. Checked: {dllPath}, {Path.Combine(game.RootDirectory, "x64")}");

        // Copy the DLL to a spaceless path — spaces in "Grim Dawn" break LoadLibraryW inside Wine.
        // Also use Z: drive (maps to / on Linux) which always works.
        var tempDllPath = $"/tmp/GrimDawnBridge_{targetPid}.dll";
        File.Copy(resolvedDllPath, tempDllPath, overwrite: true);
        var wineDllPath = "Z:" + tempDllPath.Replace('/', '\\');

        // Find the Proton Wine binary — check all Steam library paths
        var steamDirs = new[] {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local/share/Steam/steamapps/common"),
            "/mnt/data/SteamLibrary/steamapps/common",
        }.Where(Directory.Exists).ToArray();
        
        string? protonDir = null;
        foreach (var steamDir in steamDirs)
        {
            var found = Directory.GetDirectories(steamDir, "Proton*").FirstOrDefault();
            if (found is not null) { protonDir = found; break; }
        }
        if (protonDir is null)
            throw new InvalidOperationException("Proton installation not found in any Steam library.");
        
        var wineBin = Path.Combine(protonDir, "files", "lib", "wine", "x86_64-unix", "wine64");
        if (!File.Exists(wineBin)) wineBin = Path.Combine(protonDir, "files", "bin", "wine64");
        if (!File.Exists(wineBin)) wineBin = Path.Combine(protonDir, "bin", "wine64");
        if (!File.Exists(wineBin)) throw new InvalidOperationException($"Wine binary not found in {protonDir}");

        // Find the Wine prefix for Grim Dawn (appid 219990) — check all Steam library paths
        var prefixCandidates = new[] {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local/share/Steam/steamapps/compatdata/219990/pfx"),
            "/mnt/data/SteamLibrary/steamapps/compatdata/219990/pfx",
        };
        var winePrefix = prefixCandidates.FirstOrDefault(Directory.Exists)
            ?? throw new InvalidOperationException($"Wine prefix not found for Grim Dawn (appid 219990). Checked: {string.Join(", ", prefixCandidates)}");

        // Find the injector exe — check next to the bridge DLL, then in the Grim Dawn install dir
        var injectorPath = Path.Combine(Path.GetDirectoryName(dllPath)!, "GrimDawnInjector.exe");
        if (!File.Exists(injectorPath))
        {
            // Try the game install directory
            injectorPath = Path.Combine(game.RootDirectory, "x64", "GrimDawnInjector.exe");
        }
        if (!File.Exists(injectorPath)) throw new InvalidOperationException($"Injector not found. Checked: {Path.GetDirectoryName(resolvedDllPath)}, {Path.Combine(game.RootDirectory, "x64")}");

        // Launch the injector inside Wine — it finds Grim Dawn by process name
        var psi = new ProcessStartInfo
        {
            FileName = wineBin,
            Arguments = $"\"{injectorPath}\" \"{wineDllPath}\"",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            EnvironmentVariables =
            {
                ["WINEPREFIX"] = winePrefix,
                ["WINEDEBUG"] = "-all",
            },
        };
        var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start Wine injector.");
        proc.WaitForExit(15000);
        var output = proc.StandardOutput.ReadToEnd();
        var error = proc.StandardError.ReadToEnd();
        if (proc.ExitCode != 0)
            throw new InvalidOperationException($"Injector failed (exit {proc.ExitCode}): {error.Trim()}\n{output.Trim()}");
    }

    private static int? FindWineProcessId(string wineBin, string winePrefix, string processName)
    {
        // Use wineserver to list processes
        var psi = new ProcessStartInfo
        {
            FileName = Path.Combine(Path.GetDirectoryName(wineBin)!, "wineserver"),
            Arguments = "-p",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            EnvironmentVariables = { ["WINEPREFIX"] = winePrefix, ["WINEDEBUG"] = "-all" },
        };
        try
        {
            var proc = Process.Start(psi);
            if (proc is null) return null;
            proc.WaitForExit(5000);
            var output = proc.StandardOutput.ReadToEnd();
            // wineserver -p output format: "pid   exe   ..."
            // Fallback: use wine64 tasklist
        }
        catch { }

        // Fallback: use Wine's tasklist
        psi = new ProcessStartInfo
        {
            FileName = wineBin,
            Arguments = $"tasklist /FI \"IMAGENAME eq {processName}\" /FO CSV /NH",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            EnvironmentVariables = { ["WINEPREFIX"] = winePrefix, ["WINEDEBUG"] = "-all" },
        };
        try
        {
            var proc = Process.Start(psi);
            if (proc is null) return null;
            proc.WaitForExit(10000);
            var output = proc.StandardOutput.ReadToEnd();
            // CSV format: "Grim Dawn.exe","1234",...
            var match = System.Text.RegularExpressions.Regex.Match(output, @"\""([^\""]+)\""");
            if (match.Success && int.TryParse(match.Groups[1].Value, out var pid)) return pid;
        }
        catch { }

        return null;
    }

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
        return await SendAsync("LUA_SYNC\t" + lua, cancellationToken);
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
            if (accepted && processId is int id) await WaitForBridgeUnloadAsync(id, timeout.Token);
            ResetConnectionState();
            return accepted;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            var gameExited = processId is int id && !IsProcessRunning(id);
            DisconnectLocally();
            return gameExited;
        }
        catch (IOException)
        {
            var gameExited = processId is int id && !IsProcessRunning(id);
            DisconnectLocally();
            return gameExited;
        }
    }

    private static async Task WaitForBridgeUnloadAsync(int processId, CancellationToken cancellationToken)
    {
        // On Linux/Wine, there is no reliable module enumeration across the
        // Wine process boundary. Poll for the TCP port to stop accepting
        // connections as the bridge unloads.
        var port = 27000 + (processId % 1000);
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var probe = new TcpClient();
                await probe.ConnectAsync("127.0.0.1", port, cancellationToken);
                // Port still open — bridge still loaded.
            }
            catch
            {
                return; // Connection refused — bridge unloaded.
            }
            await Task.Delay(75, cancellationToken);
        }
    }

    private static bool IsProcessRunning(int processId)
    {
        try
        {
            return File.Exists($"/proc/{processId}/stat");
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

    private async Task<bool> TryConnectTcpScanAsync(CancellationToken cancellationToken)
    {
        // Scan ports 27000-27999 — Wine PID differs from Linux PID so we can't calculate the exact port.
        // Some ports in this range may be used by other services (e.g. HTTP servers on 27003).
        // Connect, send PING, and verify the response is from the bridge (PONG or ERROR INIT) before accepting.
        for (int port = 27000; port <= 27999; port++)
        {
            if (await TryConnectAndVerifyBridgeAsync(port, 50, cancellationToken))
                return true;
        }
        return false;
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
                // Not the bridge — close and continue scanning
                DisconnectLocally();
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                DisconnectLocally();
            }
            catch (IOException)
            {
                DisconnectLocally();
            }
            return false;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { tcp.Dispose(); return false; }
        catch (IOException) { tcp.Dispose(); return false; }
        catch (SocketException) { tcp.Dispose(); return false; }
    }

    private async Task<string> SendAsync(string command, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        await _sendLock.WaitAsync(timeout.Token);
        try
        {
            var writer = _writer;
            var reader = _reader;
            if (writer is null || reader is null) throw new InvalidOperationException("The game bridge is disconnected.");
            await writer.WriteLineAsync(command.AsMemory(), timeout.Token);
            var response = await reader.ReadLineAsync(timeout.Token) ?? throw new IOException("The game bridge disconnected.");
            // Debug logging
            try { File.AppendAllText("/tmp/gdc-bridge.log", $"{DateTime.Now:HH:mm:ss.fff} >> {command}\n{DateTime.Now:HH:mm:ss.fff} << {response}\n"); } catch { }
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