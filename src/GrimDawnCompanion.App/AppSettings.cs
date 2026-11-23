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
    /// <summary>Saved settings profiles (Settings > Profiles): profile name -> value of every remembered control (check box 0 or 1, slider value, list index), keyed by the control's name.</summary>
    public Dictionary<string, Dictionary<string, double>> SettingsProfiles { get; set; } = new();
    /// <summary>Character name -> the settings profile applied whenever that character is loaded (Settings > Profiles).</summary>
    public Dictionary<string, string> CharacterProfiles { get; set; } = new();
    /// <summary>The profile that is applied when a character is loaded, if ApplyStartupProfile is ticked.</summary>
    public string? StartupProfile { get; set; }
    public bool ApplyStartupProfile { get; set; }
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
                loaded.AutoLoadPlugins.RemoveAll(x => x is null);
                loaded.CharacterProfiles ??= new();
                foreach (var key in loaded.CharacterProfiles.Where(kv => kv.Value is null || kv.Key is null).Select(kv => kv.Key).ToList()) loaded.CharacterProfiles.Remove(key ?? "");
                loaded.SettingsProfiles ??= new();   // null or damaged entries must not crash the Profiles tab
                foreach (var key in loaded.SettingsProfiles.Where(kv => kv.Value is null || kv.Key is null).Select(kv => kv.Key).ToList()) loaded.SettingsProfiles.Remove(key ?? "");
                loaded.TableLayouts ??= new();
                foreach (var key in loaded.TableLayouts.Where(kv => kv.Value is null).Select(kv => kv.Key).ToList()) loaded.TableLayouts.Remove(key);   // {"Items": null}
                foreach (var list in loaded.TableLayouts.Values) list.RemoveAll(x => x is null);
                try { File.Delete(PathName + ".tmp"); } catch { }   // the fixed temp name older builds used
                return loaded;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // a read error is not a damaged file: start from the defaults for this run but never save over the good file that could not be read
            return new AppSettings { SaveBlocked = true };
        }
        catch
        {
            // unreadable or damaged file: keep it as a copy (the next save would overwrite it) and start from the defaults
            try { if (File.Exists(PathName)) File.Copy(PathName, PathName + ".bad-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"), overwrite: true); } catch { }
        }
        return new AppSettings();
    }

    private static readonly SemaphoreSlim SaveLock = new(1, 1);

    /// <summary>Set when settings.json existed but could not be read (permissions, I/O): nothing is written, so the good file survives.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool SaveBlocked { get; private set; }

    public async Task SaveAsync()
    {
        if (SaveBlocked) return;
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