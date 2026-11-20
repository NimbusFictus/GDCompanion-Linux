using System.Text;

namespace GrimDawnCompanion.Core;

/// <summary>
/// Reads formulas.gst (softcore) / formulas.gsh (hardcore): the crafting formulas (blueprints) a player has learned, shared by all characters of that kind.
/// The file is NOT encrypted: length-prefixed key names with values (formulasVersion, numEntries, expansionStatus, then per formula itemName and formulaRead).
/// It lies in the main save folder, next to the folders main and user.
/// </summary>
public static class FormulasReader
{
    public static IReadOnlySet<string> Read(string path) => Parse(File.ReadAllBytes(path));

    public static IReadOnlySet<string> Parse(byte[] data)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pos = 0;
        string Str()
        {
            if (pos + 4 > data.Length) throw new InvalidDataException("The formulas file ends unexpectedly.");
            var n = BitConverter.ToUInt32(data, pos); pos += 4;
            if (n > 10_000 || pos + n > data.Length) throw new InvalidDataException("A string in the formulas file is implausible.");
            var s = Encoding.Latin1.GetString(data, pos, (int)n); pos += (int)n; return s;
        }
        if (Str() != "begin_block") throw new InvalidDataException("This is not a Grim Dawn formulas file.");
        pos += 4;   // block id
        while (pos + 4 <= data.Length)
        {
            var key = Str();
            switch (key)
            {
                case "formulasVersion": case "numEntries": case "formulaRead": pos += 4; break;
                case "expansionStatus": pos += 1; break;
                case "itemName": result.Add(Str().Replace('\\', '/').ToLowerInvariant()); break;
                case "end_block": return result;
                default: throw new InvalidDataException("An unknown field in the formulas file: " + key);
            }
        }
        return result;
    }

    /// <summary>The formulas file that belongs to a character: its folder is .../save/main/_Name or .../save/user/_Name, the file lies in .../save/. Hardcore characters use .gsh, the others .gst; falls back to the other one when only that exists.</summary>
    public static string? Locate(string characterFolder, bool hardcore)
    {
        var saveRoot = Path.GetDirectoryName(Path.GetDirectoryName(characterFolder.TrimEnd('/', '\\')) ?? "");
        if (string.IsNullOrEmpty(saveRoot)) return null;
        var preferred = Path.Combine(saveRoot, hardcore ? "formulas.gsh" : "formulas.gst");
        var other = Path.Combine(saveRoot, hardcore ? "formulas.gst" : "formulas.gsh");
        return File.Exists(preferred) ? preferred : File.Exists(other) ? other : null;
    }
}
