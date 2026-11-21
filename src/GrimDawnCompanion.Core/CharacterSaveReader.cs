using System.Text;

namespace GrimDawnCompanion.Core;

/// <summary>One item as stored in a character file (record paths; the seed values are what the game rolls the stats from).</summary>
public sealed record SaveItem(string BaseName, string Prefix, string Suffix, string Modifier, string Transmute, uint Seed,
    string Component, string RelicBonus, uint ComponentSeed, string Augment, uint AugmentSeed, uint StackCount, string Ascended = "")
{
    public bool IsEmpty => BaseName.Length == 0;
}

/// <summary>One skill entry of the character file: its record path and the points in it (devotion stars are skills too).</summary>
public sealed record SaveSkill(string Name, uint Level, bool Enabled, uint DevotionLevel, string AutoCastSkill);

public sealed record CharacterBio(uint Level, uint Experience, uint AttributePointsUnspent, uint SkillPointsUnspent, uint DevotionPointsUnspent,
    uint TotalDevotionUnlocked, float Physique, float Cunning, float Spirit, float Health, float Energy);

/// <summary>What the Companion reads from a character file for the build comparison: attributes, the 12 equipped slots, the weapon sets and the skills.</summary>
public sealed record CharacterSave(CharacterBio Bio, IReadOnlyList<SaveItem> Equipment, IReadOnlyList<SaveItem> WeaponSet1, IReadOnlyList<SaveItem> WeaponSet2,
    int SelectedWeaponSet, IReadOnlyList<SaveItem> Bags, IReadOnlyList<SaveSkill> Skills)
{
    /// <summary>The names of the 12 equipment slots in the order the file stores them (checked against real files).</summary>
    public static readonly string[] EquipmentSlots = ["head", "amulet", "chest", "legs", "feet", "hands", "ring1", "ring2", "waist", "shoulders", "medal", "relic"];
}

/// <summary>
/// Reads the parts of player.gdc the build comparison needs. Layout from the public descriptions of the format (the same block framing as
/// <see cref="GdSaveReader"/>): block 2 = bio, block 3 = inventory (bags as nested blocks, 12 equipment slots, two weapon sets), block 8 = skills.
/// Every block is read exactly to its end, the end marker has to match, otherwise the file is refused: nothing is guessed.
/// </summary>
public static class CharacterSaveReader
{
    public static CharacterSave Read(string path) => Parse(File.ReadAllBytes(path));

    public static CharacterSave Parse(byte[] data)
    {
        if (data.Length < 64) throw new InvalidDataException("The character file is too short.");
        if (new GdSaveReader(data).ReadUInt32() != 0x58434447u) throw new InvalidDataException("This is not a Grim Dawn character file (wrong magic).");

        var bio = FindBlock(data, 2, [8], out var bioEnd) is { } b ? ReadBio(b) : throw new InvalidDataException("The character file has no attribute block.");
        // block 3 follows block 2 directly: the end marker of block 2 is the state its kind is decoded with
        var inventory = ReadInventory(data, bioEnd, out var equipment, out var set1, out var set2, out var selectedSet);
        var skills = FindBlock(data, 8, [5, 6, 8], out _) is { } s ? ReadSkills(s) : throw new InvalidDataException("The character file has no skill block.");
        return new CharacterSave(bio, equipment, set1, set2, selectedSet, inventory, skills);
    }

    /// <summary>The body reader of the first correctly framed flat top-level block of this kind and version; <paramref name="endPosition"/> = position of its end marker.</summary>
    private static (GdSaveReader Body, int End)? FindBlock(byte[] data, uint kind, uint[] versions, out int endPosition)
    {
        endPosition = -1;
        for (var p = 8; p + 16 < data.Length; p++)
        {
            try
            {
                var r = GdSaveReader.AtBareState(data, p);
                if (r.ReadUInt32() != kind) continue;
                var size = r.ReadBlockSize();
                var start = r.Position;
                if (size < 8) continue;
                var body = r.Fork();
                if (!versions.Contains(body.ReadUInt32())) continue;
                var check = r.Fork(); check.SkipData(size);
                if (!check.BareStateMatches()) continue;
                endPosition = start + size;
                return (r.Fork(), start + size);
            }
            catch (InvalidDataException) { }
        }
        return null;
    }

    private static CharacterBio ReadBio((GdSaveReader Body, int End) block)
    {
        var r = block.Body;
        r.ReadUInt32();   // version
        var level = r.ReadUInt32(); var xp = r.ReadUInt32(); var attr = r.ReadUInt32(); var skill = r.ReadUInt32(); var dev = r.ReadUInt32(); var devTotal = r.ReadUInt32();
        float F() => BitConverter.UInt32BitsToSingle(r.ReadUInt32());
        var bio = new CharacterBio(level, xp, attr, skill, dev, devTotal, F(), F(), F(), F(), F());
        Finish(r, block.End);
        return bio;
    }

    /// <summary>One item. Version 11 of the inventory (game 1.3) adds the ascended affix, a second unknown string and two reroll counters.</summary>
    private static SaveItem ReadItem(GdSaveReader r, uint version)
    {
        var baseName = r.ReadString(); var prefix = r.ReadString(); var suffix = r.ReadString(); var modifier = r.ReadString(); var transmute = r.ReadString();
        var seed = r.ReadUInt32();
        var component = r.ReadString(); var relicBonus = r.ReadString(); var componentSeed = r.ReadUInt32(); var augment = r.ReadString();
        r.ReadUInt32();   // unknown
        var augmentSeed = r.ReadUInt32();
        var ascended = "";
        if (version >= 11) { ascended = r.ReadString(); r.ReadString(); }
        r.ReadUInt32();   // completion level of the component
        var stack = r.ReadUInt32();
        if (version >= 11) { r.ReadUInt32(); r.ReadUInt32(); }   // seed and affix rerolls
        return new SaveItem(Norm(baseName), Norm(prefix), Norm(suffix), Norm(modifier), Norm(transmute), seed, Norm(component), relicBonus, componentSeed, Norm(augment), augmentSeed, stack, Norm(ascended));
    }

    private static string Norm(string path) => path.Replace('\\', '/').Trim().ToLowerInvariant();

    private static void Finish(GdSaveReader r, int end)
    {
        if (r.Position != end) throw new InvalidDataException("A block of the character file did not end where it should (unknown version or damaged file).");
        if (!r.BareStateMatches()) throw new InvalidDataException("The end marker of a block in the character file is wrong (unknown version or damaged file).");
        r.ReadBareState();
    }

    private static IReadOnlyList<SaveItem> ReadInventory(byte[] data, int position, out IReadOnlyList<SaveItem> equipment, out IReadOnlyList<SaveItem> set1, out IReadOnlyList<SaveItem> set2, out int selectedWeaponSet)
    {
        var r = GdSaveReader.AtBareState(data, position);
        if (r.ReadUInt32() != 3) throw new InvalidDataException("The character file has no inventory block where it is expected.");
        var size = r.ReadBlockSize(); var end = r.Position + size;
        var version = r.ReadUInt32();
        if (version < 4 || version > 20) throw new InvalidDataException("The inventory of this character file has an unknown version (" + version + ").");
        var bags = new List<SaveItem>(); var eq = new List<SaveItem>(); var w1 = new List<SaveItem>(); var w2 = new List<SaveItem>();
        selectedWeaponSet = 0;
        if (r.ReadByte() != 0)
        {
            var numBags = r.ReadUInt32(); r.ReadUInt32(); r.ReadUInt32();   // focused and selected bag
            if (numBags > 64) throw new InvalidDataException("Implausible number of bags in the character file.");
            for (var i = 0; i < numBags; i++)
            {
                if (r.ReadUInt32() != 0) throw new InvalidDataException("A bag block of the character file is not framed as expected.");
                var bagSize = r.ReadBlockSize(); var bagEnd = r.Position + bagSize;
                r.ReadByte();
                var count = r.ReadUInt32();
                if (count > 5000) throw new InvalidDataException("Implausible number of items in a bag.");
                for (var k = 0; k < count; k++) { var item = ReadItem(r, version); r.ReadUInt32(); r.ReadUInt32(); if (!item.IsEmpty) bags.Add(item); }
                Finish(r, bagEnd);
            }
            selectedWeaponSet = r.ReadByte();
            for (var i = 0; i < 12; i++) { eq.Add(ReadItem(r, version)); r.ReadByte(); }
            r.ReadByte();   // weapon set 1 marker
            for (var i = 0; i < 2; i++) { w1.Add(ReadItem(r, version)); r.ReadByte(); }   // main hand, off hand
            r.ReadByte();   // weapon set 2 marker
            for (var i = 0; i < 2; i++) { w2.Add(ReadItem(r, version)); r.ReadByte(); }
        }
        Finish(r, end);
        equipment = eq; set1 = w1; set2 = w2;
        return bags;
    }

    private static IReadOnlyList<SaveSkill> ReadSkills((GdSaveReader Body, int End) block)
    {
        var r = block.Body;
        var version = r.ReadUInt32();   // 5, 6 or 8; version 8 adds a locked flag per skill, versions after 5 add the sub-skill list
        var count = r.ReadUInt32();
        if (count > 5000) throw new InvalidDataException("Implausible number of skills in the character file.");
        var skills = new List<SaveSkill>();
        for (var i = 0; i < count; i++)
        {
            var name = r.ReadString(); var level = r.ReadUInt32(); var enabled = r.ReadByte() != 0;
            if (version == 8) r.ReadByte();   // locked
            var devotion = r.ReadUInt32();
            r.ReadUInt32(); r.ReadUInt32(); r.ReadByte(); r.ReadByte();   // devotion experience, sublevel, aura flag, one unknown byte
            var auto = r.ReadString(); r.ReadString();                     // auto-cast skill and controller
            skills.Add(new SaveSkill(Norm(name), level, enabled, devotion, Norm(auto)));
        }
        r.ReadUInt32(); r.ReadUInt32(); r.ReadUInt32();                   // masteries allowed, skill and devotion points reclaimed
        var itemSkills = r.ReadUInt32();
        if (itemSkills > 5000) throw new InvalidDataException("Implausible number of item skills in the character file.");
        for (var i = 0; i < itemSkills; i++) { r.ReadString(); r.ReadString(); r.ReadString(); r.ReadUInt32(); r.ReadString(); }
        if (version > 5)
        {
            var subSkills = r.ReadUInt32();
            if (subSkills > 5000) throw new InvalidDataException("Implausible number of sub-skills in the character file.");
            for (var i = 0; i < subSkills; i++) { r.ReadString(); r.ReadString(); r.ReadString(); r.ReadString(); }
        }
        Finish(r, block.End);
        return skills;
    }
}
