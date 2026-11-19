using GrimDawnCompanion.App;

/// <summary>AppVersion.LinuxBuild: the " · testNN" suffix comes from updates/applied.json (the updater) or RELEASE (the full package).</summary>
internal static class LinuxBuildVersionRegressionTests
{
    public static void Run(Action<bool, string> require)
    {
        var dir = Path.Combine(Path.GetTempPath(), "gdc-version-test-" + Guid.NewGuid().ToString("N")[..8]);
        var updates = Path.Combine(dir, "updates");
        Directory.CreateDirectory(updates);
        var release = Path.Combine(dir, "RELEASE");
        var applied = Path.Combine(updates, "applied.json");
        try
        {
            require(AppVersion.LinuxBuild(dir) == "", "LinuxBuild: no RELEASE and no applied.json gives no suffix");
            File.WriteAllText(release, "{\"app\": 43, \"bridge\": 7}");
            require(AppVersion.LinuxBuild(dir) == " · test43", "LinuxBuild: RELEASE app number is shown");
            File.WriteAllText(applied, "{\"app\": 48}");
            require(AppVersion.LinuxBuild(dir) == " · test48", "LinuxBuild: updates/applied.json wins over RELEASE");
            File.WriteAllText(applied, "{\"app\": 48");
            require(AppVersion.LinuxBuild(dir) == " · test43", "LinuxBuild: damaged applied.json falls back to RELEASE");
            File.WriteAllText(applied, "{\"app\": 0}");
            require(AppVersion.LinuxBuild(dir) == " · test43", "LinuxBuild: app 0 in applied.json is ignored");
            File.WriteAllText(release, "{\"app\": 0}");
            require(AppVersion.LinuxBuild(dir) == "", "LinuxBuild: app 0 everywhere gives no suffix");
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }
}
