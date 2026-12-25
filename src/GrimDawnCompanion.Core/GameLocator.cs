using System.Text.RegularExpressions;

namespace GrimDawnCompanion.Core;

public static partial class GameLocator
{
    private const string RelativeGamePath = "steamapps/common/Grim Dawn";

    public static GameInstallation? Locate(string? preferredPath = null, GameArchitecture? architecture = null)
    {
        var selected = architecture ?? (Environment.Is64BitProcess ? GameArchitecture.X64 : GameArchitecture.X86);
        foreach (var candidate in EnumerateCandidates(preferredPath).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (IsValid(candidate, selected)) return new GameInstallation(Path.GetFullPath(candidate), selected);
        }
        return null;
    }

    public static bool IsValid(string? root) => IsValid(root,
        Environment.Is64BitProcess ? GameArchitecture.X64 : GameArchitecture.X86);

    public static bool IsValid(string? root, GameArchitecture architecture)
    {
        var binaryDirectory = architecture == GameArchitecture.X64 ? Path.Combine(root ?? "", "x64") : root;
        return
        !string.IsNullOrWhiteSpace(root) &&
        !string.IsNullOrWhiteSpace(binaryDirectory) &&
        File.Exists(Path.Combine(binaryDirectory, "Grim Dawn.exe")) &&
        File.Exists(Path.Combine(binaryDirectory, "Engine.dll")) &&
        File.Exists(Path.Combine(binaryDirectory, "Game.dll")) &&
        File.Exists(Path.Combine(root, "database", "database.arz"));
    }

    public static IReadOnlyList<GameArchive> GetInstalledArchives(GameInstallation game)
    {
        var definitions = new[]
        {
            ("base", "Base Game", "database/database.arz", "resources/Text_EN.arc"),
            ("gdx1", "Ashes of Malmouth", "gdx1/database/GDX1.arz", "gdx1/resources/Text_EN.arc"),
            ("gdx2", "Forgotten Gods", "gdx2/database/GDX2.arz", "gdx2/resources/Text_EN.arc"),
            ("gdx3", "Fangs of Asterkarn", "gdx3/database/GDX3.arz", "gdx3/resources/Text_EN.arc"),
            ("crucible1", "The Crucible", "survivalmode1/database/SurvivalMode1.arz", "survivalmode1/resources/Text_EN.arc"),
            ("crucible2", "The Crucible Update II", "survivalmode2/database/SurvivalMode2.arz", "survivalmode2/resources/text_en.arc"),
            ("crucible3", "The Crucible Update III", "survivalmode3/database/SurvivalMode3.arz", "survivalmode3/resources/Text_EN.arc"),
        };

        return definitions
            .Select(x => new GameArchive(x.Item1, x.Item2, Path.Combine(game.RootDirectory, x.Item3), Path.Combine(game.RootDirectory, x.Item4)))
            .Where(x => File.Exists(x.DatabasePath))
            .ToArray();
    }

    private static IEnumerable<string> EnumerateCandidates(string? preferred)
    {
        if (!string.IsNullOrWhiteSpace(preferred)) yield return preferred;

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        // Default Steam install
        yield return Path.Combine(home, ".local/share/Steam", RelativeGamePath);

        // Alternative Steam install
        yield return Path.Combine(home, ".steam/steam", RelativeGamePath);

        // Flatpak Steam
        yield return Path.Combine(home, ".var/app/com.valvesoftware.Steam/data/Steam", RelativeGamePath);

        // Parse libraryfolders.vdf for additional library locations
        var steamRoots = new[]
        {
            Path.Combine(home, ".local/share/Steam"),
            Path.Combine(home, ".steam/steam"),
            Path.Combine(home, ".var/app/com.valvesoftware.Steam/data/Steam"),
        };

        foreach (var steam in steamRoots)
        {
            var libraries = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(libraries)) continue;
            string content;
            try { content = File.ReadAllText(libraries); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }   // unreadable: the user can still choose the folder
            foreach (Match match in LibraryPathRegex().Matches(content))
            {
                var root = match.Groups[1].Value.Replace("\\\\", "/");
                yield return Path.Combine(root, RelativeGamePath);
            }
        }
    }

    [GeneratedRegex("\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex LibraryPathRegex();
}