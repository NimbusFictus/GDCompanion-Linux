using System.Reflection;

namespace GrimDawnCompanion.App;

public static class AppVersion
{
    /// <summary>"Version 2.3.94 · test42": the upstream number plus the Linux build of this fork (the update number the updater recorded, or the one of the full package).</summary>
    public static string Display { get; } = ForAssembly(typeof(AppVersion).Assembly) + LinuxBuild(AppContext.BaseDirectory);

    public static string LinuxBuild(string appDirectory)
    {
        foreach (var path in new[] { Path.Combine(appDirectory, "updates", "applied.json"), Path.Combine(appDirectory, "RELEASE") })
        {
            try
            {
                if (!File.Exists(path)) continue;
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
                if (doc.RootElement.TryGetProperty("app", out var app) && app.TryGetInt32(out var number) && number > 0) return $" · test{number}";
            }
            catch (Exception) { }
        }
        return "";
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
