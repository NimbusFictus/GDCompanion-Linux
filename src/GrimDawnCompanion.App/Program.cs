using Avalonia;
using Avalonia.Markup.Xaml;
using GrimDawnCompanion.App;
using GrimDawnCompanion.Core;

class Program
{
    private static void Log(string kind, object? error)
    {
        try
        {
            var path = Path.Combine(CompanionDataPaths.DirectoryPath, "crash.log");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{kind}] {error}{Environment.NewLine}{Environment.NewLine}");
        }
        catch { /* logging must never crash the app */ }
    }

    [STAThread]
    static void Main(string[] args)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log("unhandled", e.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, e) => Log("task", e.Exception);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Log("exit", "process exit");
        var dump = Array.IndexOf(args, "--dump-placements");
        if (dump >= 0)
        {
            Environment.ExitCode = DumpPlacements(dump + 1 < args.Length ? args[dump + 1] : "placements.tsv.gz");
            return;
        }
        var levels = Array.IndexOf(args, "--dump-levels");
        if (levels >= 0)
        {
            Environment.ExitCode = DumpLevels(levels + 1 < args.Length ? args[levels + 1] : "levels.tsv");
            return;
        }
        var findIds = Array.IndexOf(args, "--find-ids");
        if (findIds >= 0 && findIds + 2 < args.Length)
        {
            try
            {
                var game = GameLocator.Locate(AppSettings.LoadAsync().GetAwaiter().GetResult().GameDirectory);
                if (game is null) { Console.Error.WriteLine("Grim Dawn was not found."); Environment.ExitCode = 2; return; }
                var n = WorldMarkerCatalogService.FindIdsAsync(game, args[findIds + 1].Split(',', StringSplitOptions.RemoveEmptyEntries), args[findIds + 2], Console.WriteLine).GetAwaiter().GetResult();
                Console.WriteLine($"Done: {n} hits written to {Path.GetFullPath(args[findIds + 2])}");
            }
            catch (Exception ex) { Console.Error.WriteLine("Failed: " + ex.Message); Environment.ExitCode = 1; }
            return;
        }
        var mapIndex = Array.IndexOf(args, "--dump-map-index");
        if (mapIndex >= 0)
        {
            try
            {
                var game = GameLocator.Locate(AppSettings.LoadAsync().GetAwaiter().GetResult().GameDirectory);
                if (game is null) { Console.Error.WriteLine("Grim Dawn was not found."); Environment.ExitCode = 2; return; }
                var folder = mapIndex + 1 < args.Length ? args[mapIndex + 1] : "map-index";
                var n = WorldMarkerCatalogService.DumpMapIndexAsync(game, folder, Console.WriteLine).GetAwaiter().GetResult();
                Console.WriteLine($"Done: {n} index file(s) written to {Path.GetFullPath(folder)}");
            }
            catch (Exception ex) { Console.Error.WriteLine("Failed: " + ex.Message); Environment.ExitCode = 1; }
            return;
        }
        var collectibles = Array.IndexOf(args, "--dump-collectibles");
        if (collectibles >= 0)
        {
            Environment.ExitCode = DumpCollectibles(collectibles + 1 < args.Length ? args[collectibles + 1] : "collectibles.tsv");
            return;
        }
        // a second copy would overwrite the settings of the first (each writes the whole file) and could load the game module twice
        FileStream? instanceLock = null;
        if (Environment.GetEnvironmentVariable("GDC_ALLOW_SECOND_INSTANCE") != "1")
        {
            try
            {
                Directory.CreateDirectory(CompanionDataPaths.DirectoryPath);
                instanceLock = new FileStream(Path.Combine(CompanionDataPaths.DirectoryPath, "instance.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);   // held until the process ends; the system lets go of it when the app dies
            }
            catch (IOException) when (!LockFileOpenable()) { /* the folder or file cannot be opened at all (disk full, read-only): that is not a second copy, do not block the start */ }
            catch (IOException)
            {
                var message = "GDCompanion is already running (a second copy would overwrite its settings and could load the game module twice). Close the other window first, or start with GDC_ALLOW_SECOND_INSTANCE=1.";
                Console.Error.WriteLine(message); Log("instance", message); Environment.ExitCode = 4;
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("notify-send", ["GDCompanion", "GDCompanion is already running. Close the other window first."]) { UseShellExecute = false })?.Dispose(); } catch (Exception) { /* no desktop notification tool: stderr and the log have it */ }   // the launcher has no terminal
                return;
            }
            catch (UnauthorizedAccessException) { /* a data folder that cannot be written: the settings say so later; do not block the start */ }
        }
        try { BuildAvaloniaApp().StartWithClassicDesktopLifetime(args); }
        finally { instanceLock?.Dispose(); }
    }

    /// <summary>True when the lock file can be opened for sharing: then the exclusive open failed because another copy holds it. False when it cannot be opened at all (read-only folder, disk full).</summary>
    private static bool LockFileOpenable()
    {
        try { using var probe = new FileStream(Path.Combine(CompanionDataPaths.DirectoryPath, "instance.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite); return true; }
        catch (Exception) { return false; }
    }

    /// <summary>Command line: GDCompanion --dump-collectibles [file]  writes the placements of devotion shrines, one-shot chests and lore notes with their entity ids (no window, changes nothing).</summary>
    private static int DumpCollectibles(string output)
    {
        try
        {
            var game = GameLocator.Locate(AppSettings.LoadAsync().GetAwaiter().GetResult().GameDirectory);
            if (game is null) { Console.Error.WriteLine("Grim Dawn was not found (start GDCompanion once and choose the folder in Settings)."); return 2; }
            Console.WriteLine($"Grim Dawn: {game.RootDirectory}");
            var n = WorldMarkerCatalogService.DumpCollectiblesAsync(game, output, Console.WriteLine).GetAwaiter().GetResult();
            Console.WriteLine($"Done: {n:N0} placements written to {Path.GetFullPath(output)}");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine("Failed: " + ex.Message); return 1; }
    }

    /// <summary>Command line: GDCompanion --dump-levels [file]  writes the level table of the game maps (level ids, shrine records; no window, changes nothing).</summary>
    private static int DumpLevels(string output)
    {
        try
        {
            var game = GameLocator.Locate(AppSettings.LoadAsync().GetAwaiter().GetResult().GameDirectory);
            if (game is null) { Console.Error.WriteLine("Grim Dawn was not found (start GDCompanion once and choose the folder in Settings)."); return 2; }
            Console.WriteLine($"Grim Dawn: {game.RootDirectory}");
            var n = WorldMarkerCatalogService.DumpLevelIndexAsync(game, output, Console.WriteLine).GetAwaiter().GetResult();
            Console.WriteLine($"Done: {n:N0} levels written to {Path.GetFullPath(output)}");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine("Failed: " + ex.Message); return 1; }
    }

    /// <summary>Command line: GDCompanion --dump-placements [file]  writes the monster and spawn-group placements of the game maps (no window, changes nothing).</summary>
    private static int DumpPlacements(string output)
    {
        try
        {
            var game = GameLocator.Locate(AppSettings.LoadAsync().GetAwaiter().GetResult().GameDirectory);
            if (game is null) { Console.Error.WriteLine("Grim Dawn was not found (start GDCompanion once and choose the folder in Settings, or run it again after Steam is set up)."); return 2; }
            Console.WriteLine($"Grim Dawn: {game.RootDirectory}");
            var n = WorldMarkerCatalogService.DumpCreaturePlacementsAsync(game, output, Console.WriteLine).GetAwaiter().GetResult();
            Console.WriteLine($"Done: {n:N0} placements written to {Path.GetFullPath(output)}");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine("Failed: " + ex.Message); return 1; }
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
}
