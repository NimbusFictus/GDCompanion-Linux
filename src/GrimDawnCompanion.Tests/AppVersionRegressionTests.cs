using System.Reflection;
using System.Reflection.Emit;
using GrimDawnCompanion.App;

internal static class AppVersionRegressionTests
{
    public static void Run(Action<bool, string> require)
    {
        static Assembly Sample(string? informational, Version numeric)
        {
            var assembly = AssemblyBuilder.DefineDynamicAssembly(
                new AssemblyName(Guid.NewGuid().ToString("N")) { Version = numeric }, AssemblyBuilderAccess.Run);
            if (informational is not null)
                assembly.SetCustomAttribute(new CustomAttributeBuilder(
                    typeof(AssemblyInformationalVersionAttribute).GetConstructor([typeof(string)])!, [informational]));
            return assembly;
        }
        require(AppVersion.ForAssembly(Sample("3.7.12+abcdef", new(1, 0, 0, 0))) == "Version 3.7.12",
            "sidebar version follows build metadata and omits source hash");
        require(AppVersion.ForAssembly(Sample("4.0.0-beta.2+abcdef", new(1, 0, 0, 0))) == "Version 4.0.0-beta.2",
            "sidebar version preserves prerelease labels");
        require(AppVersion.ForAssembly(Sample(null, new(5, 6, 7, 0))) == "Version 5.6.7" &&
                AppVersion.ForAssembly(Sample("", new(5, 6, 7, 8))) == "Version 5.6.7.8",
            "sidebar version falls back to the assembly version when metadata is absent");
    
        require(AppVersion.UserAgent("Version 2.3.94 \u00b7 test68") == "GDCompanion/2.3.94 (Linux build test68)" &&
                AppVersion.UserAgent("Version 2.3.94") == "GDCompanion/2.3.94" &&
                new System.Net.Http.HttpClient().DefaultRequestHeaders.UserAgent.TryParseAdd(AppVersion.UserAgent("Version 2.3.94 \u00b7 test68")),
            "User-Agent is a valid single ASCII product token (the display text with the middle dot was rejected by HttpClient)");
        // GDCompanion Linux numbering (SemVer per update, table generated from CHANGELOG.md)
        require(GrimDawnCompanion.Core.UpdateVersions.For(0) == "1.0.0" && GrimDawnCompanion.Core.UpdateVersions.For(1) == "1.1.0" && GrimDawnCompanion.Core.UpdateVersions.For(GrimDawnCompanion.Core.UpdateVersions.Latest) is { } latest && latest.StartsWith("1.") && GrimDawnCompanion.Core.UpdateVersions.For(100000) is null && GrimDawnCompanion.Core.UpdateVersions.For(-1) is null,
            "version table: update 0 is 1.0.0, update 1 is 1.1.0, unknown updates have no version");
        var shown = AppVersion.Compose("Version 2.3.94", GrimDawnCompanion.Core.UpdateVersions.Latest);
        require(shown == $"GDCompanion Linux {GrimDawnCompanion.Core.UpdateVersions.For(GrimDawnCompanion.Core.UpdateVersions.Latest)} \u00b7 Update {GrimDawnCompanion.Core.UpdateVersions.Latest} \u00b7 based on GDCompanion 2.3.94" && AppVersion.Compose("Version 2.3.94", null) == "Version 2.3.94" &&
                AppVersion.Compose("Version 2.3.94", 99999) == "GDCompanion Linux \u00b7 Update 99999 \u00b7 based on GDCompanion 2.3.94",
            "sidebar version: GDCompanion Linux version, update number and the upstream number; plain assembly version without an update");
        require(AppVersion.UserAgent("GDCompanion Linux 1.64.0 \u00b7 Update 137 \u00b7 based on GDCompanion 2.3.94") == "GDCompanion-Linux/1.64.0 (Update 137; based on GDCompanion 2.3.94)" &&
                new System.Net.Http.HttpClient().DefaultRequestHeaders.UserAgent.TryParseAdd(AppVersion.UserAgent("GDCompanion Linux 1.64.0 \u00b7 Update 137 \u00b7 based on GDCompanion 2.3.94")),
            "User-Agent of the GDCompanion Linux display text is valid");
    }
}
