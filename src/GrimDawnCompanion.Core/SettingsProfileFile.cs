using System.Text.Json;

namespace GrimDawnCompanion.Core;

/// <summary>The file a settings profile is exported to and imported from (goal 1.29): {"format":"gdcompanion-settings-profile","version":1,"name":"...","values":{"ControlName":number,...}}.
/// A file from someone else is data, never trusted: only known control names, finite numbers in a sane range, a plain name.</summary>
public static class SettingsProfileFile
{
    public const string Format = "gdcompanion-settings-profile";
    public const int MaxBytes = 64 * 1024;

    public static string Serialize(string name, IReadOnlyDictionary<string, double> values) =>
        JsonSerializer.Serialize(new { format = Format, version = 1, name, values }, new JsonSerializerOptions { WriteIndented = true });

    /// <summary>Reads a profile file. Keys that are not in <paramref name="allowedKeys"/> are dropped (and counted in <paramref name="dropped"/>), so a file from a newer or older version still loads.</summary>
    public static bool TryParse(string json, ISet<string> allowedKeys, out string name, out Dictionary<string, double> values, out int dropped, out string error)
    {
        name = ""; values = new(); dropped = 0; error = "";
        if (json is null || json.Length > MaxBytes) { error = "The file is too large for a settings profile."; return false; }
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("format", out var f) || f.ValueKind != JsonValueKind.String || f.GetString() != Format) { error = "This is not a GDCompanion settings profile."; return false; }
            if (!root.TryGetProperty("version", out var v) || v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out var version) || version != 1) { error = "This profile has a version this app does not know."; return false; }
            name = CleanName(root.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null);
            if (name.Length == 0) { error = "The profile has no usable name."; return false; }
            if (!root.TryGetProperty("values", out var vals) || vals.ValueKind != JsonValueKind.Object) { error = "The profile has no values."; return false; }
            foreach (var p in vals.EnumerateObject())
            {
                if (p.Value.ValueKind != JsonValueKind.Number || !p.Value.TryGetDouble(out var d) || double.IsNaN(d) || double.IsInfinity(d) || Math.Abs(d) > 1e6) { dropped++; continue; }
                if (!allowedKeys.Contains(p.Name)) { dropped++; continue; }
                values[p.Name] = d;
            }
            if (values.Count == 0) { error = "The profile contains no setting this app knows."; return false; }
            return true;
        }
        catch (JsonException) { error = "The file is not valid JSON."; return false; }
    }

    /// <summary>A profile name: printable characters only, no path separators, at most 60 characters.</summary>
    public static string CleanName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";
        var text = new string(name.Where(c => !char.IsControl(c) && c is not ('/' or '\\')).Take(60).ToArray()).Trim();
        return text;
    }
}
