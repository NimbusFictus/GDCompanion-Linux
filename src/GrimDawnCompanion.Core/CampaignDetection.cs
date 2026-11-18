using System.Text;

namespace GrimDawnCompanion.Core;

/// <summary>
/// Finds out which mod/custom campaign a character belongs to. The game stores it in plain text in the character's
/// map.dat files (levels_world001.map/&lt;difficulty&gt;/map.dat): key "modName" followed by the value, both as length-prefixed strings.
/// </summary>
public static class CampaignDetection
{
    /// <summary>The mod name of the character folder, "" for the base game, null when no map.dat could be read.</summary>
    public static string? ReadModName(string characterFolder)
    {
        string? result = null;
        try
        {
            foreach (var file in Directory.EnumerateFiles(characterFolder, "map.dat", SearchOption.AllDirectories).OrderByDescending(File.GetLastWriteTimeUtc))
            {
                var name = ParseModName(File.ReadAllBytes(file));
                if (name is null) continue;
                if (name.Length > 0) return name;
                result = "";
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return result;
    }

    internal static string? ParseModName(byte[] data)
    {
        var key = Encoding.ASCII.GetBytes("modName");
        for (var i = 4; i + key.Length + 4 <= data.Length; i++)
        {
            if (BitConverter.ToInt32(data, i - 4) != key.Length || !data.AsSpan(i, key.Length).SequenceEqual(key)) continue;
            var p = i + key.Length;
            var len = BitConverter.ToInt32(data, p);
            if (len < 0 || len > 256 || p + 4 + len > data.Length) return null;
            return Encoding.UTF8.GetString(data, p + 4, len);
        }
        return null;
    }

    /// <summary>Mod name of the most recently saved character (the one being played), see CharacterBackup.NewestCharacter.</summary>
    public static (string Character, string ModName)? ForNewestCharacter(string? winePrefix)
    {
        var name = CharacterBackup.NewestCharacter(winePrefix);
        if (name is null) return null;
        var folder = CharacterBackup.FindCharacterFolder(winePrefix, name);
        if (folder is null) return null;
        var mod = ReadModName(folder);
        return mod is null ? null : (name, mod);
    }
}
