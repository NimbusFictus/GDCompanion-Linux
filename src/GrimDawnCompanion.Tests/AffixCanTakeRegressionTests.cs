using GrimDawnCompanion.Core;

/// <summary>ItemAffixIndex.CanTake (the "needs prefix / needs suffix" item list filter) on a small synthetic loot graph: it must agree with Choices.</summary>
internal static class AffixCanTakeRegressionTests
{
    public static void Run(Action<bool, string> require)
    {
        var item = new ItemRecord("Test", "records/items/test.dbr", "Test", "Weapons", "Rare", 10, "tag", "WeaponMelee_Sword");
        const string rule = "records/items/loottables/test.dbr", pool = "records/items/lootaffixes/pool.dbr",
            nested = "records/items/lootaffixes/nested.dbr", affix = "records/items/lootaffixes/prefix/test.dbr";
        var tags = new Dictionary<string, string> { { "tagAffix", "Fiery" } };
        AffixCatalogRecord Read(string path, params string[] lines) => ItemAffixIndex.ReadRecord(path, lines, tags)!;
        // prefix side reaches an affix through two tables, suffix side has weight 0 (disabled)
        var table = Read(rule, "Class,LootItemTable_DynWeight,", "lootName1," + item.RecordPath + ",", "lootWeight1,1,",
            "prefixTableName1," + nested + ",", "prefixTableWeight1,10,", "suffixTableName1," + pool + ",", "suffixTableWeight1,0,");
        var nestedTable = Read(nested, "Class,LootRandomizerTable,", "randomizerName1," + pool + ",", "randomizerWeight1,100,");
        var poolTable = Read(pool, "Class,LootRandomizerTable,", "randomizerName1," + affix + ",", "randomizerWeight1,100,");
        var affixRecord = Read(affix, "Class,LootRandomizer,", "lootRandomizerName,tagAffix,", "levelRequirement,8,");
        var records = new[] { table, nestedTable, poolTable, affixRecord };

        var index = new ItemAffixIndex(records);
        require(index.CanTake(item, true) && !index.CanTake(item, false), "CanTake: prefix side true through nested tables, disabled suffix side false");
        require(index.CanTake(item, true) && !index.CanTake(item, false), "CanTake: cached second answer is the same as the first");

        var suffixOnly = Read(rule, "Class,LootItemTable_DynWeight,", "lootName1," + item.RecordPath + ",", "lootWeight1,1,",
            "rareSuffixTableName1," + pool + ",", "rareSuffixTableWeight1,5,");
        var suffixIndex = new ItemAffixIndex([suffixOnly, poolTable, affixRecord]);
        require(!suffixIndex.CanTake(item, true) && suffixIndex.CanTake(item, false), "CanTake: rare suffix table counts for the suffix side only");

        var relic = item with { InternalClass = "ItemRelic" };
        var quest = item with { Classification = "Quest" };
        var unrelated = item with { RecordPath = "records/items/unrelated.dbr" };
        var fresh = new ItemAffixIndex(records);
        require(!fresh.CanTake(null, true) && !fresh.CanTake(null, false), "CanTake: null item is false on both sides");
        require(!fresh.CanTake(relic, true) && !fresh.CanTake(relic, false), "CanTake: relic/component is false on both sides");
        require(!fresh.CanTake(quest, true) && !fresh.CanTake(quest, false), "CanTake: quest item is false on both sides");
        require(!fresh.CanTake(unrelated, true) && !fresh.CanTake(unrelated, false), "CanTake: item without loot table is false on both sides");

        var agrees = true;
        foreach (var idx in new[] { new ItemAffixIndex(records), new ItemAffixIndex([suffixOnly, poolTable, affixRecord]) })
            foreach (var candidate in new ItemRecord?[] { item, relic, quest, unrelated, null })
                foreach (var side in new[] { true, false })
                    agrees &= idx.CanTake(candidate, side) == (idx.Choices(candidate, side).Count > 1);   // Choices always holds "None"
        require(agrees, "CanTake agrees with Choices for every item and side");

        var selfCycle = Read(pool, "Class,LootRandomizerTable,", "randomizerName1," + pool + ",", "randomizerWeight1,100,");
        var cycleIndex = new ItemAffixIndex([table, nestedTable, selfCycle, affixRecord]);
        require(!cycleIndex.CanTake(item, true) && cycleIndex.Choices(item, true).Count == 1, "CanTake: a pool that only links to itself terminates and is false");
        var loopA = Read(nested, "Class,LootRandomizerTable,", "randomizerName1," + pool + ",", "randomizerWeight1,100,");
        var loopB = Read(pool, "Class,LootRandomizerTable,", "randomizerName1," + nested + ",", "randomizerWeight1,100,", "randomizerName2," + affix + ",", "randomizerWeight2,1,");
        var loopIndex = new ItemAffixIndex([table, loopA, loopB, affixRecord]);
        require(loopIndex.CanTake(item, true) && loopIndex.Choices(item, true).Count == 2, "CanTake: a two-table loop with an exit terminates and finds the affix");
    }
}
