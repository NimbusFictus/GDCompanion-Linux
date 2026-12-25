using System.Reflection;
using GrimDawnCompanion.Core;

namespace GrimDawnCompanion.App;

public static class AppVersion
{
    /// <summary>"GDCompanion Linux 1.64.0 · Update 137 · based on GDCompanion 2.3.94": the version of the Linux build (the update number the updater recorded, or the one of the full package, looked up in the version table) and the upstream number it is based on. Without an update number it is the plain assembly version.</summary>
    public static string Display { get; } = Compose(ForAssembly(typeof(AppVersion).Assembly), UpdateNumber(AppContext.BaseDirectory));

    public static string Compose(string assemblyVersion, int? update)
    {
        if (update is not { } n) return assemblyVersion;
        var upstream = assemblyVersion.StartsWith("Version ", StringComparison.Ordinal) ? assemblyVersion[8..] : assemblyVersion;
        return UpdateVersions.For(n) is { } v ? $"GDCompanion Linux {v} · Update {n} · based on GDCompanion {upstream}" : $"GDCompanion Linux · Update {n} · based on GDCompanion {upstream}";
    }

    /// <summary>HTTP User-Agent value: "GDCompanion/2.3.94 (Linux build test68)". Plain ASCII, one product token: the display text ("Version 2.3.94 · test68") has spaces and a middle dot, which HttpClient rejects as a header value.</summary>
    public static string UserAgent(string display)
    {
        var linux = System.Text.RegularExpressions.Regex.Match(display, @"^GDCompanion Linux(?:\s+(\d+\.\d+\.\d+))?\s+·\s+Update\s+(\d+)(?:\s+·\s+based on GDCompanion\s+(\S+))?");
        if (linux.Success) return $"GDCompanion-Linux/{(linux.Groups[1].Success ? linux.Groups[1].Value : "unknown")} (Update {linux.Groups[2].Value}" + (linux.Groups[3].Success ? $"; based on GDCompanion {linux.Groups[3].Value}" : "") + ")";
        var m = System.Text.RegularExpressions.Regex.Match(display, @"^Version\s+(\S+)(?:\s+\S\s+test(\d+))?");
        var version = m.Success ? m.Groups[1].Value : "unknown";
        return m.Success && m.Groups[2].Success ? $"GDCompanion/{version} (Linux build test{m.Groups[2].Value})" : $"GDCompanion/{version}";
    }

    public static string LinuxBuild(string appDirectory) => UpdateNumber(appDirectory) is { } n ? $" · test{n}" : "";

    /// <summary>The update number the updater recorded (updates/applied.json), else the one of the full package (RELEASE); null when neither says one.</summary>
    public static int? UpdateNumber(string appDirectory)
    {
        foreach (var path in new[] { Path.Combine(appDirectory, "updates", "applied.json"), Path.Combine(appDirectory, "RELEASE") })
        {
            try
            {
                if (!File.Exists(path)) continue;
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
                if (doc.RootElement.TryGetProperty("app", out var app) && app.TryGetInt32(out var number) && number > 0) return number;
            }
            catch (Exception) { }
        }
        return null;
    }

    public static string ForAssembly(Assembly assembly)
    {
        // The SDK generates this from the project's Version. Omit the optional
        // source revision suffix, but retain release labels such as "-beta.1".
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion.Split('+')[0];
        if (string.IsNullOrWhiteSpace(version))
        {
            var numeric = assembly.GetName().Version;
            version = numeric is null ? null : numeric.ToString(numeric.Revision > 0 ? 4 : 3);
        }
        return string.IsNullOrWhiteSpace(version) ? "Version unavailable" : $"Version {version}";
    }
}
