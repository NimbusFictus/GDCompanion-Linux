using GrimDawnCompanion.Core;

/// <summary>Character file reader (bio, inventory with bags and equipment, skills) on synthetic encrypted files, and the comparison of a Grim Tools build with a character.</summary>
internal static class CharacterCompareRegressionTests
{
    private sealed record Spec(string Base, string Prefix = "", string Suffix = "", string Component = "", string Augment = "", string Ascended = "");

    private static void Item(QuestSaveRegressionTests.Writer w, Spec s, uint version)
    {
        w.Str(s.Base); w.Str(s.Prefix); w.Str(s.Suffix); w.Str(""); w.Str(""); w.U32(1234);
        w.Str(s.Component); w.Str(""); w.U32(5678); w.Str(s.Augment); w.U32(0); w.U32(9);
        if (version >= 11) { w.Str(s.Ascended); w.Str(""); }
        w.U32(0); w.U32(1);
        if (version >= 11) { w.U32(0); w.U32(0); }
    }

    private static byte[] BuildFile(uint inventoryVersion, uint skillVersion, Spec[] equipment, Spec[] set1, Spec[] set2, (string Name, uint Level, bool Devotion)[] skills, int bagItems = 3, uint seed = 0x0BADF00Du)
    {
        var w = new QuestSaveRegressionTests.Writer(seed);
        w.U32(0x58434447u); w.U32(2); w.U32(4); foreach (var c in "Test") { w.U8((byte)c); w.U8(0); }
        w.Block(1, () => { w.U32(5); w.U32(0); w.U32(0); });   // character info, as in real files: its end marker is the state block 2 is decoded with
        w.Block(2, () =>
        {
            w.U32(8); w.U32(39); w.U32(894047); w.U32(17); w.U32(10); w.U32(6); w.U32(6);
            foreach (var f in new[] { 186f, 50f, 114f, 686f, 378f }) w.U32(BitConverter.SingleToUInt32Bits(f));
        });
        w.Block(3, () =>
        {
            w.U32(inventoryVersion); w.U8(1); w.U32(2); w.U32(0); w.U32(0);
            for (var bag = 0; bag < 2; bag++)
                w.Block(0, () =>
                {
                    w.U8(0); w.U32((uint)(bag == 0 ? bagItems : 1));
                    for (var i = 0; i < (bag == 0 ? bagItems : 1); i++) { Item(w, new Spec("records/items/bag/item" + bag + i + ".dbr"), inventoryVersion); w.U32((uint)i); w.U32((uint)bag); }
                });
            w.U8(0);
            foreach (var e in equipment) { Item(w, e, inventoryVersion); w.U8(0); }
            w.U8(1); foreach (var e in set1) { Item(w, e, inventoryVersion); w.U8(0); }
            w.U8(0); foreach (var e in set2) { Item(w, e, inventoryVersion); w.U8(0); }
        });
        w.Block(4, () => { w.U32(5); w.U32(0); });
        w.Block(8, () =>
        {
            w.U32(skillVersion); w.U32((uint)skills.Length);
            foreach (var (name, level, devotion) in skills)
            {
                w.Str(name); w.U32(level); w.U8(1); if (skillVersion == 8) w.U8(0);
                w.U32(devotion ? level : 0); w.U32(0); w.U32(0); w.U8(0); w.U8(0); w.Str(""); w.Str("");
            }
            w.U32(2); w.U32(0); w.U32(0);
            w.U32(1); w.Str("records/skills/itemskills/x.dbr"); w.Str(""); w.Str(""); w.U32(3); w.Str("records/items/gearweapons/y.dbr");
            if (skillVersion > 5) { w.U32(1); w.Str("records/skills/playerclass06/sub.dbr"); w.Str(""); w.Str(""); w.Str("records/skills/playerclass06/parent.dbr"); }
        });
        w.Block(10, () => { w.U32(2); w.U32(0); }, bareState: false);
        return w.ToArray();
    }

    private static Spec[] Slots(Dictionary<int, Spec> filled, int count = 12) => Enumerable.Range(0, count).Select(i => filled.TryGetValue(i, out var s) ? s : new Spec("")).ToArray();

    public static void Run(Action<bool, string> require)
    {
        var equipment = Slots(new()
        {
            [0] = new("records/items/gearhead/b201a_head.dbr", "records/items/lootaffixes/prefix/b_ar034_ar.dbr", "records/items/lootaffixes/suffix/b_ar105_ar_a.dbr"),
            [1] = new("Records\\Items\\GearAccessories\\Necklaces\\C021_Necklace.dbr"),
            [6] = new("records/items/gearaccessories/rings/c001_ring.dbr"), [7] = new("records/items/gearaccessories/rings/c001_ring.dbr"),
            [9] = new("records/items/gearshoulders/b203a_shoulder.dbr", Component: "records/items/materia/compa_x.dbr", Augment: "records/items/enchants/y.dbr", Ascended: "records/items/lootaffixes/ascended/aa1.dbr"),
        });
        var set1 = Slots(new() { [0] = new("records/items/gearweapons/blunt1h/b201a_blunt.dbr"), [1] = new("records/items/gearweapons/focus/b009a_focus.dbr") }, 2);
        var set2 = Slots([], 2);
        var skills = new[] { ("records/skills/default/defaultmoveto.dbr", 1u, false), ("records/skills/playerclass06/summon_hellhound.dbr", 12u, false), ("records/skills/playerclass08/raiseskeletons.dbr", 8u, false), ("records/skills/devotion/tier1_01a_skill.dbr", 1u, true) };

        foreach (var (inv, sk) in new[] { (11u, 8u), (4u, 5u), (11u, 6u) })
        {
            var save = CharacterSaveReader.Parse(BuildFile(inv, sk, equipment, set1, set2, skills));
            var tag = $"character file (inventory v{inv}, skills v{sk})";
            require(save.Bio is { Level: 39, Experience: 894047, AttributePointsUnspent: 17, SkillPointsUnspent: 10, DevotionPointsUnspent: 6 } && save.Bio.Physique == 186f && save.Bio.Cunning == 50f && save.Bio.Spirit == 114f && save.Bio.Health == 686f && save.Bio.Energy == 378f, $"{tag}: level, points and attributes are read");
            require(save.Equipment.Count == 12 && save.Equipment[0].BaseName == "records/items/gearhead/b201a_head.dbr" && save.Equipment[0].Prefix.EndsWith("b_ar034_ar.dbr", StringComparison.Ordinal), $"{tag}: the 12 equipment slots are read with prefix and suffix");
            require(save.Equipment[1].BaseName == "records/items/gearaccessories/necklaces/c021_necklace.dbr" && save.Equipment[2].IsEmpty && save.Equipment[11].IsEmpty, $"{tag}: record paths are normalized and empty slots are empty");
            require(save.Equipment[9].Component == "records/items/materia/compa_x.dbr" && save.Equipment[9].Augment == "records/items/enchants/y.dbr" && (inv < 11 || save.Equipment[9].Ascended.EndsWith("aa1.dbr", StringComparison.Ordinal)), $"{tag}: component, augment and (from version 11) the ascended affix are read");
            require(save.WeaponSet1[0].BaseName.EndsWith("b201a_blunt.dbr", StringComparison.Ordinal) && save.WeaponSet1[1].BaseName.EndsWith("b009a_focus.dbr", StringComparison.Ordinal) && save.WeaponSet2.All(i => i.IsEmpty) && save.SelectedWeaponSet == 0, $"{tag}: weapon sets and the selected set are read");
            require(save.Bags.Count == 4, $"{tag}: the items of all bags are read (nested bag blocks)");
            require(save.Skills.Count == 4 && save.Skills[1] is { Name: "records/skills/playerclass06/summon_hellhound.dbr", Level: 12, Enabled: true } && save.Skills[3].DevotionLevel == 1, $"{tag}: skills are read with level and devotion level");
        }

        var ok = BuildFile(11, 8, equipment, set1, set2, skills);
        string Error(byte[] data) { try { CharacterSaveReader.Parse(data); return ""; } catch (InvalidDataException e) { return e.Message; } }
        require(Error(BuildFile(99, 8, equipment, set1, set2, skills)).Contains("unknown version (99)", StringComparison.Ordinal), "character file: an unknown inventory version is refused by name");
        require(Error(BuildFile(11, 7, equipment, set1, set2, skills)).Contains("no skill block", StringComparison.Ordinal), "character file: an unknown skill block version is refused");
        require(Error(ok[..(ok.Length / 2)]).Length > 0 && Error(new byte[100]).Contains("wrong magic", StringComparison.Ordinal) && Error(new byte[10]).Contains("too short", StringComparison.Ordinal), "character file: cut-off, wrong and tiny files are refused with a message");

        // ---- comparison with a Grim Tools build (fixtures of a real public build)
        var root = AppContext.BaseDirectory;
        while (root is not null && !Directory.Exists(Path.Combine(root, "src", "GrimDawnCompanion.Tests", "Fixtures", "grimtools"))) root = Path.GetDirectoryName(root);
        require(root is not null, "build comparison: the fixture folder is found");
        if (root is null) return;
        var fx = Path.Combine(root, "src", "GrimDawnCompanion.Tests", "Fixtures", "grimtools");
        var build = GtBuildParser.Parse(File.ReadAllText(Path.Combine(fx, "build.json")), "V9n5epaZ", "Ritualist, Level 100");
        var db = new GtDatabase(File.ReadAllText(Path.Combine(fx, "itemdb-excerpt.js")), File.ReadAllText(Path.Combine(fx, "texts-excerpt.js")), File.ReadAllText(Path.Combine(fx, "calc-excerpt.js")));
        ItemRecord Cat(string name, string tag, string cls, int level, string path) => new(name, path, "Base Game", "Gear", cls, level, tag, "ArmorJewelry_Ring") { Slot = "Ring" };
        var weaponInfo = db.Item("it9306")!; var weaponGear = build.Gear.First(g => g.Slot == "weapon1");
        var compTag = db.Item(weaponGear.ComponentId)!.NameTag; var augTag = db.Item(weaponGear.AugmentId)!.NameTag;
        var catalog = new List<ItemRecord>
        {
            Cat("Yugol's Ichor", "tagGDX2RingD203", "Legendary", 94, "records/items/gdx2/ring_d203.dbr"),
            Cat("Blightstone Invoker", weaponInfo.NameTag, "Epic", 84, "records/items/gearweapons/blunt1h/b201a_blunt.dbr"),
            Cat("Reaper of the Accursed", "tagGDX1FocusD101", "Legendary", 84, "records/items/gearweapons/focus/d101_focus.dbr"),
            Cat("Seal of Might", compTag, "Magical", 1, "records/items/materia/compa_x.dbr"),
            Cat("Black Augment", augTag, "Rare", 90, "records/items/enchants/y.dbr"),
            Cat("Eyes of Mogdrogen's Chosen", "tagGDX3HeadD319", "Legendary", 94, "records/items/gearhead/d319_head.dbr"),
        };
        var resolved = GtResolver.Resolve(build, db, catalog);
        var save11 = CharacterSaveReader.Parse(BuildFile(11, 8, equipment, set1, set2, skills));
        var emptyNames = new Dictionary<string, string>();
        var noNames = GtComparer.Compare(resolved, "Testchar", save11, emptyNames, catalog);
        require(!noNames.SkillNamesAvailable && noNames.Lines.Any(l => l.Area == "Skills" && l.State == GtCompareState.Unknown && l.Note.Contains("Force Refresh Data", StringComparison.Ordinal)), "build comparison: without skill names in the catalog the skills are not compared and the page says why");
        var wantSkill = resolved.Skills.First(s => !s.IsDevotion);
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["records/skills/playerclass06/summon_hellhound.dbr"] = wantSkill.Name,
            ["records/skills/playerclass08/raiseskeletons.dbr"] = "Some Other Skill",
            ["records/skills/devotion/tier1_01a_skill.dbr"] = "Some Star",
        };
        var cmp = GtComparer.Compare(resolved, "Testchar", save11, names, catalog);
        GtCompareLine Line(string area, string label) => cmp.Lines.First(l => l.Area == area && l.Label == label);
        require(Line("Character", "Level").State == GtCompareState.Different && Line("Character", "Level").Build == "100" && Line("Character", "Level").Character == "39", "build comparison: the level is compared");
        require(Line("Character", "Cunning").State == GtCompareState.Match && Line("Character", "Physique").State == GtCompareState.Different && Line("Character", "Physique").Character == "186" && Line("Character", "Physique").Build == "634", "build comparison: attributes are compared (base values)");
        require(Line("Gear", "Main hand").State == GtCompareState.Match && Line("Gear", "Main hand").Character == "Blightstone Invoker", "build comparison: the same main-hand item matches");
        require(Line("Gear", "Head").State == GtCompareState.Different && Line("Gear", "Head").Character.Contains("b_ar034_ar.dbr") && Line("Gear", "Head").Build == "Eyes of Mogdrogen's Chosen", "build comparison: a different head item is shown with its affixes");
        require(Line("Gear", "Chest").State == GtCompareState.Missing && Line("Gear", "Chest").Character == "(empty)", "build comparison: an empty slot counts as missing");
        var rings = cmp.Lines.Where(l => l.Area == "Gear" && l.Label.StartsWith("Ring", StringComparison.Ordinal)).ToList();
        require(rings.Count == 2 && rings.All(r => r.State == GtCompareState.Different), "build comparison: two rings are paired by item, a ring of another kind is 'different'");
        var shoulders = cmp.Lines.Where(l => l.Area == "Gear" && l.Label.Contains("Shoulders", StringComparison.Ordinal)).ToList();
        require(shoulders.Count >= 1, "build comparison: shoulders are compared");
        require(cmp.Lines.Any(l => l.Area == "Skills" && l.Label == wantSkill.Name && l.State == GtCompareState.Different && l.Character == "12" && l.Build == wantSkill.Level.ToString()), "build comparison: a skill with other points is 'different' and shows both values");
        require(cmp.Lines.Any(l => l.Area == "Skills" && l.Label == "Some Other Skill" && l.State == GtCompareState.Extra), "build comparison: a skill of the character that is not in the build is 'extra'");
        require(cmp.Lines.Any(l => l.Area == "Skills" && l.State == GtCompareState.Missing), "build comparison: skills of the build that the character lacks are 'missing'");
        require(cmp.Lines.Any(l => l.Area == "Devotion" && l.Label == "Some Star" && l.State == GtCompareState.Extra) && cmp.Lines.Any(l => l.Area == "Devotion" && l.State == GtCompareState.Missing), "build comparison: devotion stars are compared by name");
        var noRelic = new GtResolved(resolved.Build, resolved.ClassName, resolved.Gear.Where(g => g.Slot != "shoulders").ToList(), resolved.Skills);
        var extra = GtComparer.Compare(noRelic, "Testchar", save11, names, catalog);
        require(extra.Lines.Any(l => l.Area == "Gear" && l.Label == "Shoulders" && l.State == GtCompareState.Extra), "build comparison: an item in a slot the build leaves empty is 'extra'");
        var text = GtComparer.Describe(cmp);
        require(text.StartsWith("Build against Testchar:", StringComparison.Ordinal) && text.Contains("[=]") && text.Contains("[-]") && text.Contains("Devotion"), "build comparison: the text has a summary line and the signs");
    }
}
