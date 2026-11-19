using GrimDawnCompanion.Core;
using System.IO;
using System.Text.Json;

namespace GrimDawnCompanion.App;

internal sealed record ColumnLayout(string Header, int Index, double Width);

internal sealed class AppSettings
{
    private static readonly string PathName = Path.Combine(CompanionDataPaths.DirectoryPath, "settings.json");
    public string? GameDirectory { get; set; }
    public bool AutoUnbridgeOnExit { get; set; } = true;
    public Dictionary<string, List<ColumnLayout>> TableLayouts { get; set; } = new();
    public bool AutoConnect { get; set; }
    public bool StartWithGame { get; set; }
    public bool ShowActiveQuestMarkers { get; set; } = true;
    public bool ShowPointOfInterestMarkers { get; set; } = true;
    public PoiFilter EnabledPoiTypes { get; set; } = PoiFilter.All;
    /// <summary>Plugins ("x64/uniquetab.asi") the Mods page loads automatically when the companion connects. Empty = nothing is loaded automatically.</summary>
    public List<string> AutoLoadPlugins { get; set; } = new();
    /// <summary>The plugin whose automatic load has started but not finished; still set at the next connect = the game went down while loading it.</summary>
    public string? AutoLoadPending { get; set; }

    public static async Task<AppSettings> LoadAsync()
    {
        try
        {
            if (File.Exists(PathName))
            {
                var loaded = JsonSerializer.Deserialize<AppSettings>(await File.ReadAllTextAsync(PathName)) ?? new();
                loaded.AutoLoadPlugins ??= new();   // "AutoLoadPlugins": null in the file must not crash later
                loaded.TableLayouts ??= new();
                return loaded;
            }
        }
        catch
        {
            // unreadable or damaged file: keep it as a copy (the next save would overwrite it) and start from the defaults
            try { if (File.Exists(PathName)) File.Copy(PathName, PathName + ".bad-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"), overwrite: true); } catch { }
        }
        return new AppSettings();
    }

    private static readonly SemaphoreSlim SaveLock = new(1, 1);

    public async Task SaveAsync()
    {
        await SaveLock.WaitAsync();   // saves run one after the other: two at once would write the same temp file
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PathName)!);
            var temp = PathName + "." + Environment.ProcessId + ".tmp";
            await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, PathName, overwrite: true);   // atomic replace: a crash while saving never leaves a half-written settings.json
        }
        finally { SaveLock.Release(); }
    }
}