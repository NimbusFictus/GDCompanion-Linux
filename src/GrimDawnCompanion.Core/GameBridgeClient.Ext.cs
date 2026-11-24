using System.Net.Sockets;
using System.Text;

namespace GrimDawnCompanion.Core;

/// <summary>Talks to GDCompanionExt.dll, the small extension module that runs inside the game next to the official bridge (pets invincible).</summary>
public sealed partial class GameBridgeClient
{
    public const int ExtPort = 27632;
    public const string ExtFileName = "GDCompanionExt.dll";

    public static async Task<string> ExtCommandAsync(string command, CancellationToken cancellationToken, int timeoutSeconds = 4)
    {
        using var client = new TcpClient();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        await client.ConnectAsync("127.0.0.1", ExtPort, timeout.Token);
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes(command + "\n"), timeout.Token);
        // one answer is one line; a single read can return part of it (TCP segments), so read until the line ends
        var buffer = new byte[4096]; var total = 0;
        while (total < buffer.Length)
        {
            var length = await stream.ReadAsync(buffer.AsMemory(total), timeout.Token);
            if (length == 0) break;
            total += length;
            if (Array.IndexOf(buffer, (byte)'\n', 0, total) >= 0) break;
        }
        return Encoding.ASCII.GetString(buffer, 0, total).Trim();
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
        while (!EndsWithEndLine(text.ToString()))
        {
            var length = await stream.ReadAsync(buffer, timeout.Token);
            if (length == 0) break;
            text.Append(Encoding.ASCII.GetString(buffer, 0, length));
        }
        return text.ToString();
    }

    /// <summary>True when the last line of the text is exactly END (a line that merely ends in the letters END is not the end).</summary>
    public static bool EndsWithEndLine(string text)
    {
        var t = text.TrimEnd();
        return t == "END" || t.EndsWith("\nEND", StringComparison.Ordinal);
    }

    /// <summary>Reads the game's map widget objects (read-only) for the map probe. The table rva belongs to one game build.</summary>
    public async Task<string> ProbeMapAsync(string appDirectory, uint tableRva, CancellationToken cancellationToken = default)
    {
        var ping = await EnsureExtensionAsync(appDirectory, cancellationToken);
        if (!ping.StartsWith("PONG EXT", StringComparison.Ordinal)) throw new InvalidOperationException(ping);
        return await ExtLinesAsync($"PROBE {tableRva:X}", TimeSpan.FromSeconds(60), cancellationToken);
    }

    /// <summary>What an already loaded extension reports (no loading, no changes): pets and rolls switches as the module has them. Null when the module is not loaded or does not answer.</summary>
    public static async Task<(bool Pets, bool Rolls)?> ExtSwitchesAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var pong = await ExtCommandAsync("PING", cancellationToken);
            if (!pong.StartsWith("PONG EXT 1", StringComparison.Ordinal)) return null;
            return (pong.Contains("pets=1", StringComparison.Ordinal), pong.Contains("rolls=1", StringComparison.Ordinal));
        }
        catch (Exception ex) when (ex is SocketException or IOException or OperationCanceledException) { return null; }
    }

    private static async Task<string?> ExtPingAsync(CancellationToken cancellationToken)
    {
        try { var answer = await ExtCommandAsync("PING", cancellationToken); return answer.StartsWith("PONG EXT", StringComparison.Ordinal) ? answer : null; }
        catch (Exception ex) when (ex is SocketException or IOException or OperationCanceledException) { return null; }
    }

    private static async Task<bool> ExtAnswersAsync(CancellationToken cancellationToken)
    {
        try { return (await ExtCommandAsync("PING", cancellationToken)).StartsWith("PONG EXT", StringComparison.Ordinal); }
        catch (Exception ex) when (ex is SocketException or IOException or OperationCanceledException) { return false; }
    }

    /// <summary>Loads the extension module into the running game (once) and returns its PING answer.</summary>
    private static readonly SemaphoreSlim ExtGate = new(1, 1);   // two callers at once must not both inject (the second inject only raises the module's reference count)

    public async Task<string> EnsureExtensionAsync(string appDirectory, CancellationToken cancellationToken = default)
    {
        await ExtGate.WaitAsync(cancellationToken);
        try { return await EnsureExtensionCoreAsync(appDirectory, cancellationToken); }
        finally { ExtGate.Release(); }
    }

    private async Task<string> EnsureExtensionCoreAsync(string appDirectory, CancellationToken cancellationToken)
    {
        { var answer = await ExtPingAsync(cancellationToken); if (answer is not null) return answer; }   // one PING: its answer is the result (a second one cost another connection, and each connection costs the module a tick)
        var dll = Path.Combine(appDirectory, ExtFileName);
        var helper = Path.Combine(appDirectory, HelperFileName);
        if (!File.Exists(dll)) throw new FileNotFoundException($"{ExtFileName} is missing next to the app (it comes with the update package).", dll);
        if (!File.Exists(helper)) throw new FileNotFoundException($"{HelperFileName} is missing next to the app.", helper);
        var target = LocateGame();
        var loadable = $"/tmp/GDCompanionExt_{target.Pid}.dll";   // spaceless path for LoadLibraryW inside Wine
        if (IsPluginMappedOrUnknown(target.Pid, Path.GetFileName(loadable)))
        {   // already in the game but silent: it is busy (parsing, unloading) or half unloaded. Injecting again would only raise its reference count and it could then never leave.
            var unmapped = false;
            for (var wait = 0; wait < 8; wait++)
            {
                await Task.Delay(1000, cancellationToken);
                { var answer = await ExtPingAsync(cancellationToken); if (answer is not null) return answer; }   // one PING: its answer is the result (a second one cost another connection, and each connection costs the module a tick)
                if (!IsPluginMappedOrUnknown(target.Pid, Path.GetFileName(loadable))) { unmapped = true; break; }   // it finished unloading (after SHUTDOWN): load it again below
            }
            if (!unmapped)
            throw new InvalidOperationException("The game module is loaded in the game but does not answer (busy, or it could not unload completely). Wait a moment and try again; if it keeps failing, restart Grim Dawn.");
        }
        if (LocateGame().Pid != target.Pid) throw new InvalidOperationException("The game was restarted while the module was being prepared. Try again.");   // the helper finds the game by its name, not by pid: it must be the one this copy was named for
        PlaceLoadableCopy(dll, loadable, target.Pid);
        var inject = await RunHelperAsync(target, helper, ["inject", "Z:" + loadable.Replace('/', '\\')], TimeSpan.FromSeconds(25), cancellationToken);
        if (inject.ExitCode != 0) throw new InvalidOperationException($"Loading the extension failed (helper exit {inject.ExitCode}): {inject.Output.Trim()}");
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            { var answer = await ExtPingAsync(cancellationToken); if (answer is not null) return answer; }   // one PING: its answer is the result (a second one cost another connection, and each connection costs the module a tick)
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

    /// <summary>Switches Perfect Rolls (maximum item stat rolls) on or off in the running game. Returns the extension's answer ("OK ROLLS 1 n=10"); throws with its reason otherwise.</summary>
    public async Task<string> SetPerfectRollsAsync(string appDirectory, bool on, CancellationToken cancellationToken = default)
    {
        var ping = await EnsureExtensionAsync(appDirectory, cancellationToken);
        if (!ping.StartsWith("PONG EXT", StringComparison.Ordinal)) throw new InvalidOperationException(ping);
        var answer = await ExtCommandAsync(on ? "ROLLS 1" : "ROLLS 0", cancellationToken);
        if (!answer.StartsWith("OK ROLLS", StringComparison.Ordinal)) throw new InvalidOperationException(RollsErrorText(answer));
        return answer;
    }

    /// <summary>Switches the outline of all destroyable and openable objects (crates, barrels, jugs, chests, stumps, stone walls) on or off in the running game. Returns the extension's answer ("OK OUTLINE 1 n=250 called=250 skipped=0"); throws with its reason otherwise.</summary>
    public async Task<string> SetOutlineAsync(string appDirectory, bool on, int categories = 3, CancellationToken cancellationToken = default)
    {
        var ping = await EnsureExtensionAsync(appDirectory, cancellationToken);
        if (!ping.StartsWith("PONG EXT 1", StringComparison.Ordinal)) throw new InvalidOperationException(ping);
        var answer = await ExtCommandAsync(on ? "OUTLINE 1 " + Math.Clamp(categories, 1, 3) : "OUTLINE 0", cancellationToken);
        if (!answer.StartsWith("OK OUTLINE", StringComparison.Ordinal)) throw new InvalidOperationException(OutlineErrorText(answer));
        return answer;
    }

    /// <summary>Sets the opacity of the minimap (the game's floating map; 0.05 to 1.0, the game's own value is 0.65, needs a loaded character) or, with bigMap, of the big map (M; the game's own value is 1.0).</summary>
    public async Task<string> SetMapAlphaAsync(string appDirectory, double value, bool bigMap = false, CancellationToken cancellationToken = default)
    {
        var ping = await EnsureExtensionAsync(appDirectory, cancellationToken);
        if (!ping.StartsWith("PONG EXT 1", StringComparison.Ordinal)) throw new InvalidOperationException(ping);
        if (bigMap) await WatchMapAsync(appDirectory, true, cancellationToken);   // the big map's opacity is written from the module's map render hook
        var answer = await ExtCommandAsync("MAPALPHA " + (bigMap ? "big " : "") + Math.Clamp(value, 0.05, 1.0).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture), cancellationToken, 90);
        if (!answer.StartsWith("OK MAPALPHA", StringComparison.Ordinal))
            throw new InvalidOperationException(answer.Contains("NO_HUD", StringComparison.Ordinal) ? "Load a character first: the map settings exist only in a running game." : answer);
        return answer;
    }

    /// <summary>Key N switches the minimap between the game's own view and the same minimap showing factor times more of the world (1.0 to 4.0) in a window windowSize times as wide and high (1.0 to 2.5; grows to the left and downwards). Starts the map hook that does the drawing change.</summary>
    public async Task<string> SetMinimapModesAsync(string appDirectory, bool keyOn, double factor, double windowSize, CancellationToken cancellationToken = default)
    {
        var ping = await EnsureExtensionAsync(appDirectory, cancellationToken);
        if (!ping.StartsWith("PONG EXT 1", StringComparison.Ordinal)) throw new InvalidOperationException(ping);
        if (keyOn) await WatchMapAsync(appDirectory, true, cancellationToken);
        var answer = await ExtCommandAsync($"MINIMAP {(keyOn ? 1 : 0)} " + Math.Clamp(factor, 1.0, 4.0).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + " " + Math.Clamp(windowSize, 1.0, 2.5).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture), cancellationToken);
        if (!answer.StartsWith("OK MINIMAP", StringComparison.Ordinal)) throw new InvalidOperationException(answer);
        return answer;
    }

    /// <summary>Research probe: the module reads the walkability grid around the given world position and writes it as text to the temp folder (/tmp on Linux, %TEMP% on Windows): gdc-navprobe.txt (Wine: Z:\\tmp). Changes nothing in the game.</summary>
    public async Task<string> ProbeWalkabilityAsync(string appDirectory, double x, double z, CancellationToken cancellationToken = default)
    {
        var ping = await EnsureExtensionAsync(appDirectory, cancellationToken);
        if (!ping.StartsWith("PONG EXT 1", StringComparison.Ordinal)) throw new InvalidOperationException(ping);
        var answer = await ExtCommandAsync("NAVPROBE " + x.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + " " + z.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture), cancellationToken, 60);
        if (!answer.StartsWith("OK NAVPROBE", StringComparison.Ordinal)) throw new InvalidOperationException(answer.Trim());
        return answer.Trim();
    }

    /// <summary>Research probe: the module reads the fog of war of the player's region and writes it as text to the temp folder (/tmp on Linux, %TEMP% on Windows): gdc-fogprobe.txt (Wine: Z:\\tmp). Changes nothing in the game.</summary>
    public async Task<string> ProbeFogOfWarAsync(string appDirectory, double x, double z, CancellationToken cancellationToken = default)
    {
        var ping = await EnsureExtensionAsync(appDirectory, cancellationToken);
        if (!ping.StartsWith("PONG EXT 1", StringComparison.Ordinal)) throw new InvalidOperationException(ping);
        string F(double v) => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        var answer = await ExtCommandAsync($"FOGPROBE {F(x)} {F(z)}", cancellationToken, 60);
        if (!answer.StartsWith("OK FOGPROBE", StringComparison.Ordinal)) throw new InvalidOperationException(answer.Trim());
        return answer.Trim();
    }

    /// <summary>Outline map as third mode of the N key: the level's walkable areas drawn as lines instead of the minimap (opacity 0.1 to 1, pixels per world unit 1 to 20, radius 20 to 150 world units).</summary>
    public async Task<string> SetOutlineMapAsync(string appDirectory, bool enabled, double opacity, double scale, double radius, double? playerX = null, double? playerZ = null, CancellationToken cancellationToken = default)
    {
        var ping = await EnsureExtensionAsync(appDirectory, cancellationToken);
        if (!ping.StartsWith("PONG EXT 1", StringComparison.Ordinal)) throw new InvalidOperationException(ping);
        string F(double v) => v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        var answer = await ExtCommandAsync($"MAPOUT {(enabled ? 1 : 0)} {F(Math.Clamp(opacity, 0.1, 1.0))} {F(Math.Clamp(scale, 1.0, 20.0))} {F(Math.Clamp(radius, 20.0, 150.0))}" + (playerX is { } px && playerZ is { } pz ? $" {F(px)} {F(pz)}" : ""), cancellationToken);
        if (!answer.StartsWith("OK MAPOUT", StringComparison.Ordinal)) throw new InvalidOperationException(answer.Trim());
        return answer.Trim();
    }

    /// <summary>How the outline map's lines look: width 1 to 3 pixels, soft glow, colour preset 0 ice blue, 1 white, 2 gold, 3 green, 4 red, 5 violet.</summary>
    public async Task<string> SetOutlineLookAsync(string appDirectory, int width, bool glow, int colorPreset, CancellationToken cancellationToken = default)
    {
        var ping = await EnsureExtensionAsync(appDirectory, cancellationToken);
        if (!ping.StartsWith("PONG EXT 1", StringComparison.Ordinal)) throw new InvalidOperationException(ping);
        var answer = await ExtCommandAsync($"MAPLOOK {Math.Clamp(width, 1, 3)} {(glow ? 1 : 0)} {Math.Clamp(colorPreset, 0, 5)}", cancellationToken);
        if (!answer.StartsWith("OK MAPLOOK", StringComparison.Ordinal)) throw new InvalidOperationException(answer.Trim());
        return answer.Trim();
    }

    /// <summary>Forgets the outline the module remembers of levels the game has unloaded and the explored areas (use after switching to another character).</summary>
    public async Task<string> ForgetOutlineMapAsync(string appDirectory, CancellationToken cancellationToken = default)
    {
        var ping = await EnsureExtensionAsync(appDirectory, cancellationToken);
        if (!ping.StartsWith("PONG EXT 1", StringComparison.Ordinal)) throw new InvalidOperationException(ping);
        var answer = await ExtCommandAsync("MAPFORGET", cancellationToken);
        if (!answer.StartsWith("OK MAPFORGET", StringComparison.Ordinal)) throw new InvalidOperationException(answer.Trim());
        return answer.Trim();
    }

    /// <summary>Colours of the obstacle boxes on the outline map, one preset per kind (decorations, breakables and containers, scripted objects, set pieces): 0 ice blue, 1 white, 2 gold, 3 green, 4 red, 5 violet, 6 orange.</summary>
    public async Task<string> SetObstacleColorsAsync(string appDirectory, int decorations, int breakables, int scripted, int setPieces, CancellationToken cancellationToken = default)
    {
        var ping = await EnsureExtensionAsync(appDirectory, cancellationToken);
        if (!ping.StartsWith("PONG EXT 1", StringComparison.Ordinal)) throw new InvalidOperationException(ping);
        static int C(int v) => Math.Clamp(v, 0, 6);
        var answer = await ExtCommandAsync($"MAPOBSCOL {C(decorations)} {C(breakables)} {C(scripted)} {C(setPieces)}", cancellationToken);
        if (!answer.StartsWith("OK MAPOBSCOL", StringComparison.Ordinal)) throw new InvalidOperationException(answer.Trim());
        return answer.Trim();
    }

    /// <summary>The outline map fills the whole screen (slower) or only a circle of the chosen radius around the character (default).</summary>
    public async Task<string> SetOutlineFullScreenAsync(string appDirectory, bool fullScreen, CancellationToken cancellationToken = default)
    {
        var ping = await EnsureExtensionAsync(appDirectory, cancellationToken);
        if (!ping.StartsWith("PONG EXT 1", StringComparison.Ordinal)) throw new InvalidOperationException(ping);
        var answer = await ExtCommandAsync("MAPFULL " + (fullScreen ? 1 : 0), cancellationToken);
        if (!answer.StartsWith("OK MAPFULL", StringComparison.Ordinal)) throw new InvalidOperationException(answer.Trim());
        return answer.Trim();
    }

    /// <summary>The outline map leaves out the parts of the map the character has not explored yet (fog of war); on by default.</summary>
    public async Task<string> SetOutlineFogAsync(string appDirectory, bool hideUnexplored, CancellationToken cancellationToken = default)
    {
        var ping = await EnsureExtensionAsync(appDirectory, cancellationToken);
        if (!ping.StartsWith("PONG EXT 1", StringComparison.Ordinal)) throw new InvalidOperationException(ping);
        var answer = await ExtCommandAsync("MAPFOG " + (hideUnexplored ? 1 : 0), cancellationToken);
        if (!answer.StartsWith("OK MAPFOG", StringComparison.Ordinal)) throw new InvalidOperationException(answer.Trim());
        return answer.Trim();
    }

    /// <summary>Research: lists the objects within the radius around a world point (class, footprint, distance) into the temp folder (/tmp on Linux, %TEMP% on Windows): gdc-navobj.txt (Wine: Z:\\tmp). Changes nothing in the game.</summary>
    public async Task<string> ListNearbyObjectsAsync(string appDirectory, double radius, double x, double z, CancellationToken cancellationToken = default)
    {
        var ping = await EnsureExtensionAsync(appDirectory, cancellationToken);
        if (!ping.StartsWith("PONG EXT 1", StringComparison.Ordinal)) throw new InvalidOperationException(ping);
        string F(double v) => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        var answer = await ExtCommandAsync($"NAVOBJ {F(radius)} {F(x)} {F(z)}", cancellationToken, 60);
        if (!answer.StartsWith("OK NAVOBJ", StringComparison.Ordinal)) throw new InvalidOperationException(answer.Trim());
        return answer.Trim();
    }

    /// <summary>Which obstacles the outline map draws as boxes: 1 decorations the game places later, 2 breakables and containers, 4 doors, 8 scripted objects and path blockers, 16 set piece areas (the game's prepared scenes).</summary>
    public async Task<string> SetObstacleKindsAsync(string appDirectory, int kinds, CancellationToken cancellationToken = default)
    {
        var ping = await EnsureExtensionAsync(appDirectory, cancellationToken);
        if (!ping.StartsWith("PONG EXT 1", StringComparison.Ordinal)) throw new InvalidOperationException(ping);
        var answer = await ExtCommandAsync("MAPOBS " + Math.Clamp(kinds, 0, 31), cancellationToken);
        if (!answer.StartsWith("OK MAPOBS", StringComparison.Ordinal)) throw new InvalidOperationException(answer.Trim());
        return answer.Trim();
    }

    public sealed record SetPieceInfo(string Pointer, double X, double Z, double SizeX, double SizeZ, double Distance);

    /// <summary>The "set piece" objects (prepared scenes of the game) around a world point, nearest first (research for the outline map).</summary>
    public async Task<IReadOnlyList<SetPieceInfo>> ListSetPiecesAsync(string appDirectory, double x, double z, CancellationToken cancellationToken = default)
    {
        var ping = await EnsureExtensionAsync(appDirectory, cancellationToken);
        if (!ping.StartsWith("PONG EXT 1", StringComparison.Ordinal)) throw new InvalidOperationException(ping);
        string F(double v) => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        var text = await ExtLinesAsync($"SPLIST 150 {F(x)} {F(z)}", TimeSpan.FromSeconds(20), cancellationToken);
        if (text.StartsWith("ERROR", StringComparison.Ordinal)) throw new InvalidOperationException(text.Split('\n')[0].Trim());
        var result = new List<SetPieceInfo>();
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var part = line.Trim().Split(' ');
            if (part.Length == 7 && part[0] == "SP" && double.TryParse(part[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var cx) && double.TryParse(part[3], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var cz)
                && double.TryParse(part[4], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var sx) && double.TryParse(part[5], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var sz) && double.TryParse(part[6], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d))
                result.Add(new SetPieceInfo(part[1], cx, cz, sx, sz, d));
        }
        return result;
    }

    /// <summary>Which set piece sizes (whole units, the longer side) the outline map draws: null = all sizes. The size is stable across the whole map, unlike object pointers.</summary>
    public async Task<string> SetSetPieceSizesAsync(string appDirectory, IReadOnlyCollection<int>? sizes, CancellationToken cancellationToken = default)
    {
        var ping = await EnsureExtensionAsync(appDirectory, cancellationToken);
        if (!ping.StartsWith("PONG EXT 1", StringComparison.Ordinal)) throw new InvalidOperationException(ping);
        var command = sizes is null ? "SPSIZES ALL" : "SPSIZES " + string.Join(" ", sizes.Take(30));
        var answer = await ExtCommandAsync(command, cancellationToken);
        if (!answer.StartsWith("OK SPSIZES", StringComparison.Ordinal)) throw new InvalidOperationException(answer.Trim());
        return answer.Trim();
    }

    /// <summary>True when the module reports the outline as switched on (after a reconnect), null when it does not answer.</summary>
    public static async Task<bool?> ExtOutlineAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var pong = await ExtCommandAsync("PING", cancellationToken);
            return pong.StartsWith("PONG EXT 1", StringComparison.Ordinal) ? pong.Contains("outline=1", StringComparison.Ordinal) : null;
        }
        catch (Exception ex) when (ex is SocketException or IOException or OperationCanceledException) { return null; }
    }

    /// <summary>Plain-words text for an error answer of the OUTLINE command.</summary>
    public static string OutlineErrorText(string answer) =>
        answer.Contains("NO_OBJECT_MANAGER", StringComparison.Ordinal) ? "Start or load a game first: the outline needs a running level (main menu has no objects)."
        : answer.Contains("OBJECT_LIST_FAILED", StringComparison.Ordinal) ? "The game's object list could not be read. Try again in a level; if it keeps failing, leave it off."
        : answer;

    /// <summary>How often each patched function was called since Perfect Rolls was switched on (lines "name count", ends with END).</summary>
    public static async Task<string> PerfectRollsStatsAsync(CancellationToken cancellationToken = default) => await ExtLinesAsync("ROLLSTATS", TimeSpan.FromSeconds(6), cancellationToken);

    /// <summary>Plain-words text for an error answer of the ROLLS command (the codes come from GDCompanionExt).</summary>
    public static string RollsErrorText(string answer)
    {
        var text = answer.StartsWith("ERROR ", StringComparison.Ordinal) ? answer[6..] : answer;
        if (text.StartsWith("BUILD_DIFFERS", StringComparison.Ordinal)) return "This game build is not the one Perfect Rolls was made for (" + text[13..].Trim() + "). Nothing was changed. A new Companion package is needed after a game update.";
        if (text.StartsWith("EXPORT_MISSING", StringComparison.Ordinal)) return "A game function was not found (" + text[14..].Trim() + "). Nothing was changed.";
        return text;
    }

    /// <summary>Map widget numbers of the game build of 2026-11-13: table in Grim Dawn.exe and the render function it holds.</summary>
    public const uint MapTableRva = 0x316A90, MapRenderRva = 0x176C10;

    /// <summary>Starts (true) or stops (false) watching the map widget's render calls. Stopping also removes everything drawn.</summary>
    public async Task WatchMapAsync(string appDirectory, bool on, CancellationToken cancellationToken = default)
    {
        var ping = await EnsureExtensionAsync(appDirectory, cancellationToken);
        if (!ping.StartsWith("PONG EXT", StringComparison.Ordinal)) throw new InvalidOperationException(ping);
        var answer = await ExtCommandAsync(on ? $"MAPWATCH {MapTableRva:X} {MapRenderRva:X}" : "MAPWATCH 0", cancellationToken);
        if (!answer.StartsWith("OK MAPWATCH", StringComparison.Ordinal)) throw new InvalidOperationException(answer);
    }

    public static async Task<string> MapStatsAsync(CancellationToken cancellationToken = default) => await ExtLinesAsync("MAPSTATS", TimeSpan.FromSeconds(6), cancellationToken);

    /// <summary>Which things to draw on the big map: the pins and/or a test cross at the point the map is centred on.</summary>
    public static async Task SetMapDrawAsync(bool pins, bool cross, CancellationToken cancellationToken = default)
    {
        var answer = await ExtCommandAsync($"MAPDRAW {(pins ? 1 : 0)} {(cross ? 1 : 0)}", cancellationToken);
        if (!answer.StartsWith("OK MAPDRAW", StringComparison.Ordinal)) throw new InvalidOperationException(answer);
    }

    /// <summary>Sends the pins to draw on the big map: world position, colour kind and the name that can be shown next to the pin (printable ASCII, at most 39 characters).</summary>
    public static async Task SetMapPinsAsync(IEnumerable<(float X, float Z, int Kind, string? Name)> pins, CancellationToken cancellationToken = default)
    {
        var list = pins.Take(3000).ToList();
        var body = new StringBuilder();
        var sent = 0;
        foreach (var p in list)
        {
            var line = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{p.X:0.##},{p.Z:0.##},{p.Kind},{CleanPinName(p.Name)};");
            if (body.Length + line.Length > 250000) break;   // the module reads one line of at most 256 KB
            body.Append(line); sent++;
        }
        var answer = await ExtCommandAsync($"MAPPINS {sent} " + body, cancellationToken);
        if (!answer.StartsWith("OK MAPPINS", StringComparison.Ordinal)) throw new InvalidOperationException(answer);
    }

    /// <summary>The In-Game Radar's markers (quest objectives, points of interest) for the outline map: world position, kind 12 (quest) or 13 (point of interest, or 8, 10, 11 for shrines, lore notes and rift gates) and a name. An empty list removes them.</summary>
    /// <returns>False only when loadIfNeeded is false and the module did not answer (nothing was sent).</returns>
    public async Task<bool> SetMapRadarPinsAsync(string appDirectory, IEnumerable<(float X, float Z, int Kind, string? Name)> pins, CancellationToken cancellationToken = default, bool loadIfNeeded = true)
    {
        string ping;
        if (loadIfNeeded) ping = await EnsureExtensionAsync(appDirectory, cancellationToken);
        else { var answer0 = await ExtPingAsync(cancellationToken); if (answer0 is null) return false; ping = answer0; }   // a clear must never load the module (it may be on its way out)
        if (!ping.StartsWith("PONG EXT 1", StringComparison.Ordinal)) throw new InvalidOperationException(ping);
        var list = pins.Take(600).ToList();
        var body = new StringBuilder();
        foreach (var p in list) body.Append(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{p.X:0.##},{p.Z:0.##},{p.Kind},{CleanPinName(p.Name)};"));
        var answer = await ExtCommandAsync($"MAPRADAR {list.Count} " + body, cancellationToken);
        if (!answer.StartsWith("OK MAPRADAR", StringComparison.Ordinal)) throw new InvalidOperationException(answer);
        return true;
    }

    /// <summary>Printable ASCII only, no ';' or ',' (the separators of the line), at most 39 characters.</summary>
    public static string CleanPinName(string? name)
    {
        if (string.IsNullOrEmpty(name)) return "";
        var text = new StringBuilder();
        foreach (var c in name) { if (text.Length >= 39) break; if (c is >= ' ' and < (char)127 && c != ';' && c != ',') text.Append(c); }
        return text.ToString().Trim();
    }

    /// <summary>How the pins look: marker size (1 to 3), arrows at the edge of the outline map for pins that are off the map, and for each of the 16 pin kinds whether it is shown and its colour (-1 = its own, else a preset 0 ice blue, 1 white, 2 gold, 3 green, 4 red, 5 violet, 6 orange).</summary>
    public static async Task SetMapPinStyleAsync(double size, bool arrows, IReadOnlyList<(bool Shown, int Color)> kinds, CancellationToken cancellationToken = default)
    {
        if (kinds.Count != 16) throw new ArgumentException("There are 16 pin kinds.", nameof(kinds));
        var text = new StringBuilder(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"MAPPINSTYLE {Math.Clamp(size, 1, 3):0.##} {(arrows ? 1 : 0)}"));
        foreach (var k in kinds) text.Append(' ').Append(k.Shown ? 1 : 0).Append(' ').Append(Math.Clamp(k.Color, -1, 6));
        var answer = await ExtCommandAsync(text.ToString(), cancellationToken);
        if (!answer.StartsWith("OK MAPPINSTYLE", StringComparison.Ordinal)) throw new InvalidOperationException(answer);
    }

    /// <summary>The pins also on the minimap (N modes 1 and 2) and on the outline map (mode 3).</summary>
    public static async Task SetMapPinsMiniAsync(bool on, CancellationToken cancellationToken = default)
    {
        var answer = await ExtCommandAsync("MAPPINSN " + (on ? 1 : 0), cancellationToken);
        if (!answer.StartsWith("OK MAPPINSN", StringComparison.Ordinal)) throw new InvalidOperationException(answer);
    }

    /// <summary>Names of the pins on the big map: 0 off, 1 only next to the mouse pointer, 2 always.</summary>
    public static async Task SetMapPinNamesAsync(int mode, CancellationToken cancellationToken = default)
    {
        var answer = await ExtCommandAsync("MAPNAMES " + Math.Clamp(mode, 0, 2), cancellationToken);
        if (!answer.StartsWith("OK MAPNAMES", StringComparison.Ordinal)) throw new InvalidOperationException(answer);
    }

    /// <summary>Puts the game table back and unloads the module (no error when it was never loaded).</summary>
    /// <summary>Returns the module's answer ("OK SHUTDOWN" or an ERROR line), or null when the module was not loaded or did not answer.</summary>
    public static async Task<string?> ShutdownExtensionAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            if (!await ExtAnswersAsync(cancellationToken)) return null;
            var answer = await ExtCommandAsync("SHUTDOWN", cancellationToken);
            if (!answer.StartsWith("OK SHUTDOWN", StringComparison.Ordinal)) return answer;
            // the module sends OK before its own check that no game thread is still inside it: it keeps running when that check fails, so look whether it really went
            for (var i = 0; i < 12; i++)
            {
                await Task.Delay(500, cancellationToken);
                if (!await ExtAnswersAsync(cancellationToken)) return answer;
            }
            return "OK SHUTDOWN still-loaded (a game thread was still inside the module; every switch is off and unloading can be repeated)";
        }
        catch (Exception ex) when (ex is SocketException or IOException or OperationCanceledException) { return null; }
    }
}
