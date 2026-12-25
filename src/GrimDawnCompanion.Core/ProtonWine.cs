namespace GrimDawnCompanion.Core;

/// <summary>Where the Wine binary sits inside a Proton folder. The layout differs between Proton versions, so every caller uses this one list.</summary>
public static class ProtonWine
{
    private static readonly string[] RelativePaths = ["files/bin/wine64", "files/lib/wine/x86_64-unix/wine64", "bin/wine64", "dist/bin/wine64", "files/bin/wine", "dist/bin/wine"];

    public static string? Find(string protonDirectory) =>
        RelativePaths.Select(relative => Path.Combine(protonDirectory, relative)).FirstOrDefault(File.Exists);

    /// <summary>The Proton folders that really contain a Wine (the "Proton EasyAntiCheat Runtime" does not), newest version first; names without a number (Experimental, Hotfix) come first.</summary>
    public static IEnumerable<string> Newest(IEnumerable<string> protonDirectories) =>
        protonDirectories.Where(d => Find(d) is not null).OrderByDescending(d => VersionOf(Path.GetFileName(d))).ThenByDescending(d => d, StringComparer.OrdinalIgnoreCase);

    private static Version VersionOf(string name)
    {
        var number = new string(name.SkipWhile(c => !char.IsAsciiDigit(c)).TakeWhile(c => char.IsAsciiDigit(c) || c == '.').ToArray()).Trim('.');
        if (number.Length == 0) return new Version(int.MaxValue, 0);
        return Version.TryParse(number.Contains('.') ? number : number + ".0", out var version) ? version : new Version(0, 0);
    }
}
