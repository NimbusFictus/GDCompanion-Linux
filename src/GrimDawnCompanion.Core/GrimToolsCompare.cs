using System.Globalization;
using System.Text;

namespace GrimDawnCompanion.Core;

public enum GtCompareState { Match, Different, Missing, Extra, Unknown }

/// <summary>One row of the comparison between a Grim Tools build and a saved character.</summary>
public sealed record GtCompareLine(string Area, string Label, string Build, string Character, GtCompareState State, string Note = "");

public sealed record GtComparison(string CharacterName, IReadOnlyList<GtCompareLine> Lines, bool SkillNamesAvailable)
{
    public int Count(GtCompareState state) => Lines.Count(l => l.State == state);
}

/// <summary>
/// Compares what a Grim Tools build wants with what a character file has: level and attributes, the gear slot by slot (item, component, augment)
/// and the skills with their points. Only values that can be told apart for certain are compared; everything else is listed as unknown.
/// </summary>
public static class GtComparer
{
    private static string Norm(string path) => path.Replace('\\', '/').Trim().ToLowerInvariant();

    private static string Leaf(string path) => path.Length == 0 ? "" : path[(path.LastIndexOf('/') + 1)..];

    public static GtComparison Compare(GtResolved build, string characterName, CharacterSave character, IReadOnlyDictionary<string, string> skillNames, IEnumerable<ItemRecord> catalog)
    {
        var nameOf = catalog.GroupBy(i => Norm(i.RecordPath)).ToDictionary(g => g.Key, g => g.First().Name);
        string ItemName(string path) => path.Length == 0 ? "" : nameOf.TryGetValue(Norm(path), out var n) ? n : Leaf(path);
        var lines = new List<GtCompareLine>();

        // ---- level and attributes (base values, without gear)
        var b = build.Build; var bio = character.Bio;
        GtCompareLine Num(string label, double wanted, double has, string note = "") =>
            new("Character", label, wanted.ToString("0.#", CultureInfo.InvariantCulture), has.ToString("0.#", CultureInfo.InvariantCulture),
                Math.Abs(wanted - has) < 0.5 ? GtCompareState.Match : GtCompareState.Different, note);
        lines.Add(Num("Level", b.Level, bio.Level));
        lines.Add(Num("Physique", b.Physique, bio.Physique, "base value without gear"));
        lines.Add(Num("Cunning", b.Cunning, bio.Cunning, "base value without gear"));
        lines.Add(Num("Spirit", b.Spirit, bio.Spirit, "base value without gear"));

        // ---- gear
        var equipped = new Dictionary<string, SaveItem>(StringComparer.Ordinal);
        for (var i = 0; i < CharacterSave.EquipmentSlots.Length && i < character.Equipment.Count; i++) equipped[CharacterSave.EquipmentSlots[i]] = character.Equipment[i];
        if (character.WeaponSet1.Count > 0) equipped["weapon1"] = character.WeaponSet1[0];
        if (character.WeaponSet1.Count > 1) equipped["weapon2"] = character.WeaponSet1[1];
        if (character.WeaponSet2.Count > 0) equipped["weapon1Alt"] = character.WeaponSet2[0];
        if (character.WeaponSet2.Count > 1) equipped["weapon2Alt"] = character.WeaponSet2[1];

        // the two rings are interchangeable: pair them by item instead of by slot
        var ringHas = new[] { "ring1", "ring2" }.Select(s => equipped.TryGetValue(s, out var r) ? r : null).Where(r => r is { IsEmpty: false }).Select(r => r!).ToList();
        foreach (var line in build.Gear)
        {
            SaveItem? has;
            if (line.Slot is "ring1" or "ring2")
            {
                has = line.Item is null ? null : ringHas.FirstOrDefault(r => Norm(r.BaseName) == Norm(line.Item.RecordPath));
                if (has is not null) ringHas.Remove(has);
                else if (ringHas.Count > 0) { has = ringHas[0]; ringHas.RemoveAt(0); }
            }
            else equipped.TryGetValue(line.Slot, out has);
            var wanted = line.Item is not null ? line.Item.Name : line.Name;
            if (has is null || has.IsEmpty) { lines.Add(new("Gear", line.SlotLabel, wanted, "(empty)", GtCompareState.Missing)); continue; }
            var haveName = ItemName(has.BaseName);
            if (line.Item is null) { lines.Add(new("Gear", line.SlotLabel, wanted, haveName, GtCompareState.Unknown, "the build's item is not in your catalog")); continue; }
            var same = Norm(line.Item.RecordPath) == Norm(has.BaseName);
            var affixes = string.Join(" ", new[] { Leaf(has.Prefix), Leaf(has.Suffix) }.Where(a => a.Length > 0));
            lines.Add(new("Gear", line.SlotLabel, wanted, haveName + (affixes.Length > 0 ? " (" + affixes + ")" : ""), same ? GtCompareState.Match : GtCompareState.Different));
            // component and augment
            void Extra(string label, ItemRecord? wantedItem, string wantedName, string haveRecord)
            {
                if (wantedName.Length == 0 && haveRecord.Length == 0) return;
                if (wantedName.Length == 0) { lines.Add(new("Gear", "  " + label, "(none)", ItemName(haveRecord), GtCompareState.Extra)); return; }
                if (haveRecord.Length == 0) { lines.Add(new("Gear", "  " + label, wantedName, "(none)", GtCompareState.Missing)); return; }
                if (wantedItem is null) { lines.Add(new("Gear", "  " + label, wantedName, ItemName(haveRecord), GtCompareState.Unknown, "not in your catalog")); return; }
                lines.Add(new("Gear", "  " + label, wantedItem.Name, ItemName(haveRecord), Norm(wantedItem.RecordPath) == Norm(haveRecord) ? GtCompareState.Match : GtCompareState.Different));
            }
            Extra("component", line.ComponentItem, line.Component, has.Component);
            Extra("augment", line.AugmentItem, line.Augment, has.Augment);
        }
        // equipped items in slots the build leaves empty
        var buildSlots = build.Gear.Select(g => g.Slot).ToHashSet(StringComparer.Ordinal);
        foreach (var (slot, item) in equipped)
            if (!item.IsEmpty && !buildSlots.Contains(slot) && slot is not ("ring1" or "ring2") && !slot.EndsWith("Alt", StringComparison.Ordinal))
                lines.Add(new("Gear", GtResolver.SlotLabel(slot), "(empty)", ItemName(item.BaseName), GtCompareState.Extra));

        // ---- skills (names come from the catalog: record path to display name)
        var haveSkills = new Dictionary<string, (string Name, uint Level)>(StringComparer.OrdinalIgnoreCase);
        var namesAvailable = skillNames.Count > 0;
        if (namesAvailable)
            foreach (var s in character.Skills)
                if (skillNames.TryGetValue(s.Name, out var display) && display.Length > 0 && s.Level > 0 && !s.Name.StartsWith("records/skills/default/", StringComparison.Ordinal))
                    haveSkills[display] = (s.Name, Math.Max(haveSkills.TryGetValue(display, out var o) ? o.Level : 0, s.Level));
        var buildSkillNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!namesAvailable) lines.Add(new("Skills", "(not compared)", "", "", GtCompareState.Unknown, "your catalog has no skill names yet: press Force Refresh Data in Settings > General once"));
        else
        {
            foreach (var s in build.Skills.Where(s => !s.IsDevotion))
            {
                buildSkillNames.Add(s.Name);
                if (!haveSkills.TryGetValue(s.Name, out var have)) { lines.Add(new("Skills", s.Name, s.Level.ToString(CultureInfo.InvariantCulture), "0", GtCompareState.Missing)); continue; }
                lines.Add(new("Skills", s.Name, s.Level.ToString(CultureInfo.InvariantCulture), have.Level.ToString(CultureInfo.InvariantCulture),
                    have.Level == (uint)s.Level ? GtCompareState.Match : GtCompareState.Different));
            }
            foreach (var (display, have) in haveSkills.Where(h => !buildSkillNames.Contains(h.Key) && !h.Value.Name.Contains("/devotion/", StringComparison.Ordinal)).OrderBy(h => h.Key, StringComparer.CurrentCultureIgnoreCase))
                lines.Add(new("Skills", display, "0", have.Level.ToString(CultureInfo.InvariantCulture), GtCompareState.Extra));

            // devotion: the stars and powers of the build against the devotion skills of the character
            var buildDevotion = build.Skills.Where(s => s.IsDevotion).Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var haveDevotion = haveSkills.Where(h => h.Value.Name.Contains("/devotion/", StringComparison.Ordinal)).Select(h => h.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var d in buildDevotion.OrderBy(d => d, StringComparer.CurrentCultureIgnoreCase))
                lines.Add(new("Devotion", d, "yes", haveDevotion.Contains(d) ? "yes" : "no", haveDevotion.Contains(d) ? GtCompareState.Match : GtCompareState.Missing));
            foreach (var d in haveDevotion.Where(d => !buildDevotion.Contains(d)).OrderBy(d => d, StringComparer.CurrentCultureIgnoreCase))
                lines.Add(new("Devotion", d, "no", "yes", GtCompareState.Extra));
        }
        return new GtComparison(characterName, lines, namesAvailable);
    }

    public static string Describe(GtComparison c)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Build against {c.CharacterName}:  {c.Count(GtCompareState.Match)} match, {c.Count(GtCompareState.Different)} differ, {c.Count(GtCompareState.Missing)} missing, {c.Count(GtCompareState.Extra)} extra" +
                      (c.Count(GtCompareState.Unknown) > 0 ? $", {c.Count(GtCompareState.Unknown)} cannot be compared" : ""));
        string Sign(GtCompareState s) => s switch { GtCompareState.Match => "[=]", GtCompareState.Different => "[~]", GtCompareState.Missing => "[-]", GtCompareState.Extra => "[+]", _ => "[?]" };
        foreach (var group in c.Lines.GroupBy(l => l.Area))
        {
            sb.AppendLine();
            sb.AppendLine(group.Key + "   ([=] same, [~] different, [-] the build has it and you do not, [+] you have it and the build does not)");
            foreach (var l in group)
                sb.AppendLine($"  {Sign(l.State)} {l.Label.PadRight(26)} build: {l.Build,-34} you: {l.Character}" + (l.Note.Length > 0 ? "   (" + l.Note + ")" : ""));
        }
        return sb.ToString().TrimEnd();
    }
}
