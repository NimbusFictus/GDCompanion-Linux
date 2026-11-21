using System.Text.Json;
using GrimDawnCompanion.App;
using GrimDawnCompanion.Core;

/// <summary>Monster database (reverse of Where It Drops): monsters from the loot nodes, search, groups and the items their loot tables reach. Fixture = real records of the game data.</summary>
internal static class MonsterDatabaseRegressionTests
{
    private sealed record Sample(List<LootNode> LootNodes, List<ItemRecord> Items);

    public static void Run(Action<bool, string> require)
    {
        var root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "src", "GrimDawnCompanion.Tests", "Fixtures", "monster-db-sample.json"))) root = Path.GetDirectoryName(root);
        require(root is not null, "monster database: the fixture file is found");
        if (root is null) return;
        var sample = JsonSerializer.Deserialize<Sample>(File.ReadAllText(Path.Combine(root, "src", "GrimDawnCompanion.Tests", "Fixtures", "monster-db-sample.json")), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        var db = new MonsterDatabase(sample.LootNodes, sample.Items);

        var monsterNodes = sample.LootNodes.Count(n => n.Class == "Monster");
        require(db.All.Count == monsterNodes && monsterNodes >= 4, $"monster database: every monster node becomes an entry ({db.All.Count} of {monsterNodes})");
        require(db.All.All(m => m.Name.Length > 0 && !m.Name.Contains('|')), "monster database: names are split from the classification label");
        require(db.All.Zip(db.All.Skip(1)).All(p => string.Compare(p.First.Name, p.Second.Name, StringComparison.CurrentCultureIgnoreCase) <= 0), "monster database: the list is sorted by name");

        var valdaran = db.Search("valdaran").SingleOrDefault();
        require(valdaran is not null && valdaran.Group == "Boss" && valdaran.KindLabel == "Boss", "monster database: search ignores case and finds the boss");
        require(db.Search("   ").Count == db.All.Count, "monster database: an empty search lists every monster");
        require(db.Search("zzz-no-such-monster").Count == 0, "monster database: an unrelated term finds nothing");
        require(db.Search("", "Hero").All(m => m.Group == "Hero") && db.Search("", "Hero").Count >= 1, "monster database: the Hero filter keeps only heroes");
        require(db.Search("", "All").Count == db.All.Count && db.Search("", "Boss").All(m => m.Group == "Boss"), "monster database: All keeps everything, Boss only bosses");
        require(db.Search("", "All", 2).Count == 2, "monster database: the result limit applies");
        require(new MonsterEntry("X", "Quest", "p", []).Group == "Boss" && new MonsterEntry("X", "SuperBoss", "p", []).Group == "Boss", "monster database: quest and super boss monsters count as bosses");
        require(new MonsterEntry("X", "Quest", "p", []).KindLabel == "Quest monster", "monster database: the quest monster label is readable");

        var drops = db.Drops(valdaran!);
        require(drops.Count > 0, $"monster database: Valdaran's loot tables reach items ({drops.Count})");
        require(drops.Select(i => i.RecordPath).Distinct(StringComparer.OrdinalIgnoreCase).Count() == drops.Count, "monster database: every item is listed once");
        require(drops.All(i => i.Slot.Length > 0 && i.Category != "Blueprints"), "monster database: only wearable or usable items, no blueprints");
        require(drops.Zip(drops.Skip(1)).All(p => MonsterDatabase.ClassificationRank(p.First.Classification) <= MonsterDatabase.ClassificationRank(p.Second.Classification)), "monster database: better classifications come first");

        // independent walk over the raw nodes: the reachable item paths of the first loot table chain must all be found
        var nodes = sample.LootNodes.Where(n => n.Class != "Monster").ToDictionary(n => n.Path, StringComparer.Ordinal);
        var itemsByPath = sample.Items.ToDictionary(i => i.RecordPath.Replace('\\', '/').ToLowerInvariant(), StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal); var stack = new Stack<string>(valdaran!.LootTables); var expected = new HashSet<string>(StringComparer.Ordinal);
        while (stack.Count > 0)
        {
            var p = stack.Pop(); if (!seen.Add(p)) continue;
            if (itemsByPath.TryGetValue(p, out var it)) { if (it.Slot.Length > 0 && it.Category != "Blueprints") expected.Add(p); continue; }
            if (nodes.TryGetValue(p, out var n)) foreach (var c in n.Children) stack.Push(c);
        }
        require(expected.SetEquals(drops.Select(i => i.RecordPath.Replace('\\', '/').ToLowerInvariant())), $"monster database: the drop list equals an independent walk over the loot nodes ({expected.Count} items)");

        var summary = MonsterDatabase.Summarize(drops);
        require(summary.StartsWith(drops.Count + " items can drop: ", StringComparison.Ordinal), "monster database: the summary starts with the item count");
        require(MonsterDatabase.Summarize([]).StartsWith("No items found", StringComparison.Ordinal), "monster database: an empty drop list says so");

        var cycle = new MonsterDatabase([
            new LootNode("records/creatures/enemies/m1.dbr", "Monster", ["records/items/a.dbr"], [], "Hero|Loop Walker"),
            new LootNode("records/items/a.dbr", "LootItemTable", ["records/items/b.dbr"], [], ""),
            new LootNode("records/items/b.dbr", "LootItemTable", ["records/items/a.dbr", "records/items/gearweapons/x.dbr"], [], "")],
            [new ItemRecord("Test Sword", "Records\\Items\\GearWeapons\\X.dbr", "Base Game", "Weapons", "Legendary", 40, "t", "WeaponMelee_Sword") { Slot = "Sword 1H" }]);
        var loop = cycle.Drops(cycle.All[0]);
        require(loop.Count == 1 && loop[0].Name == "Test Sword", "monster database: loot tables that point at each other do not loop and paths ignore case and slashes");
        require(MonsterDatabase.Empty.IsEmpty && MonsterDatabase.Empty.Search("x").Count == 0, "monster database: the empty database is empty and safe");

        // the Monsters page view-model: list, search, group filter, selection, drop filter
        var vm = new MainViewModel();
        require(vm.MonsterList.Count == 0 && vm.MonsterTitle == "Choose a monster" && vm.MonsterSubtitle.Contains("after the item catalog is loaded"), "monsters page: empty before a catalog is loaded");
        vm.SetCatalog(new CatalogDocument { LootNodes = sample.LootNodes, Items = sample.Items });
        require(vm.MonsterList.Count == db.All.Count && vm.MonsterCountText == $"{db.All.Count:N0} monsters", "monsters page: the catalog fills the list");
        require(vm.SelectedMonster is null && vm.MonsterSubtitle.Contains("Pick a monster"), "monsters page: nothing is selected after loading");
        vm.MonsterSearch = "valdaran";
        require(vm.MonsterList.Count == 1, "monsters page: the search box narrows the list");
        vm.SelectedMonster = vm.MonsterList[0];
        require(vm.MonsterTitle.StartsWith("Valdaran", StringComparison.Ordinal) && vm.MonsterDrops.Count == drops.Count, "monsters page: selecting a monster shows all its drops");
        require(vm.MonsterSubtitle.StartsWith("Boss  ·  ", StringComparison.Ordinal) && vm.MonsterSubtitle.Contains(drops.Count + " items can drop"), "monsters page: the subtitle names the kind and the drop summary");
        var first = vm.MonsterDrops[0];
        vm.MonsterDropSearch = first.Name.ToUpperInvariant();
        require(vm.MonsterDrops.Count >= 1 && vm.MonsterDrops.All(i => i.Name.Contains(first.Name, StringComparison.OrdinalIgnoreCase) || i.Slot.Contains(first.Name, StringComparison.OrdinalIgnoreCase) || i.Classification.Contains(first.Name, StringComparison.OrdinalIgnoreCase)), "monsters page: the drop filter matches the name ignoring case");
        vm.MonsterDropSearch = "zzz-nothing";
        require(vm.MonsterDrops.Count == 0 && vm.MonsterDropCountText.StartsWith("0 of " + drops.Count, StringComparison.Ordinal), "monsters page: an unrelated drop filter shows nothing and still counts the total");
        vm.MonsterSearch = ""; vm.MonsterGroup = "Hero";
        require(vm.MonsterList.Count >= 1 && vm.MonsterList.All(m => m.Group == "Hero"), "monsters page: the group box filters the list");
        vm.SelectedMonster = vm.MonsterList[0];
        require(vm.MonsterDropSearch == "" , "monsters page: choosing another monster clears the drop filter");
    }
}
