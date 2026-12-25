namespace GrimDawnCompanion.Core;

/// <summary>Normal user storage is unchanged; window smoke tests get a fresh, isolated profile.</summary>
public static class CompanionDataPaths
{
    public static string DirectoryPath { get; } = Environment.GetCommandLineArgs()
        .Contains("--smoke-test-window", StringComparer.OrdinalIgnoreCase)
        ? Path.Combine(Path.GetTempPath(), "GrimDawnCompanionSmoke", Guid.NewGuid().ToString("N"))
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GrimDawnCompanion");

    private static readonly Lazy<string> WorkDirectory = new(() =>
    {
        var directory = Path.Combine(DirectoryPath, "tmp");
        try { Directory.CreateDirectory(directory); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Path.GetTempPath(); }
        foreach (var file in Directory.GetFiles(directory, "gdc-*.map"))   // left behind by an app that was killed
            try { if (File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddHours(-12)) File.Delete(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return directory;
    });

    /// <summary>A place for the unpacked map files. They are larger than 2 GB, and /tmp is held in memory on many distributions.</summary>
    public static string WorkFile(string name) => Path.Combine(WorkDirectory.Value, name);
}
