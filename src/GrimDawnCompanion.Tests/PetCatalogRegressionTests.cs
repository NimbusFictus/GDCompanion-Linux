using GrimDawnCompanion.App;
using GrimDawnCompanion.Core;

/// <summary>Pet list: pet-summoning skills and pet records read from DBR lines (formats copied from the game data), joined into the catalog's Pets list.</summary>
internal static class PetCatalogRegressionTests
{
    private static string[] Dbr(params string[] pairs) => pairs.Select(p => p + ",").ToArray();

    public static void Run(Action<bool, string> require)
    {
        var tags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["tagClass04SkillName08A"] = "Blade Swarm", ["tagClass04SkillName00"] = "Nightblade", ["tagPetBladeSwarmA01"] = "{^y}Blade Swarm",
            ["tagPetBladeSwarmA02"] = "Blade Swarm Greater", ["tagDevotionEffectC14"] = "Living Shadow", ["tagDevotionPet_LivingShadow"] = "Living Shadow",
        };

        var bladeSwarm = Dbr("Class,Skill_TargetedSpawnPet", "petLimit,2;2;2;3;3;4", "skillCooldownTime,20.000000", "skillDisplayName,tagClass04SkillName08A", "skillMaxLevel,16",
            "spawnObjects,records/skills/playerclass04/pets/bladeswarm_a01.dbr;records/skills/playerclass04/pets/bladeswarm_a02.dbr");
        var skill = PetCatalogReader.ReadSkill("records\\skills\\playerclass04\\summon_bladeswarm.dbr", bladeSwarm, tags);
        require(skill is not null && skill.Group == "Mastery" && skill.Source == "Mastery 04" && skill.Name == "Blade Swarm", "pets: a class skill is read with its localized name and mastery number");
        require(skill!.SkillClass == "Skill_TargetedSpawnPet" && skill.MaxLevel == 16 && skill.Cooldown == 20 && skill.PetLimit.SequenceEqual([2, 2, 2, 3, 3, 4]), "pets: class, maximum level, cooldown and pet limits are read");
        require(skill.PetRecords.SequenceEqual(["records/skills/playerclass04/pets/bladeswarm_a01.dbr", "records/skills/playerclass04/pets/bladeswarm_a02.dbr"]), "pets: pet records are normalized to lower case with slashes");

        var devotion = PetCatalogReader.ReadSkill("records/skills/devotion/tier3_13g_skill.dbr", Dbr("Class,Skill_SpawnPet", "skillDisplayName,tagDevotionEffectC14", "spawnObjects,records/skills/devotion/pets/pet_shadowclone_01.dbr", "spawnObjectsTimeToLive,10.000000;20.000000"), tags);
        require(devotion is not null && devotion.Group == "Devotion" && devotion.Source == "Devotion" && devotion.TimeToLive.SequenceEqual([10, 20]), "pets: a devotion skill is read with its lifetimes");
        var itemSkill = PetCatalogReader.ReadSkill("records/skills/itemskills/bonus_summoncrate.dbr", Dbr("Class,Skill_SpawnMiniPet", "spawnObjects,records/items/pets/crate.dbr"), tags);
        require(itemSkill is not null && itemSkill.Group == "Item" && itemSkill.Name == "Bonus Summoncrate", "pets: an item skill without a localized name falls back to the file name");
        require(PetCatalogReader.ReadSkill("records/skills/nonplayerskills/boss/summon_guards.dbr", Dbr("Class,Skill_SpawnPet", "spawnObjects,records/creatures/enemies/guard.dbr"), tags) is null, "pets: monster summons are not part of the pet list");
        require(PetCatalogReader.ReadSkill("records/skills/playerclass04/bladetrap1.dbr", Dbr("Class,Skill_AttackProjectile", "spawnObjects,records/x.dbr"), tags) is null, "pets: skills of another class are ignored");
        require(PetCatalogReader.ReadSkill("records/skills/playerclass04/empty.dbr", Dbr("Class,Skill_SpawnPet", "skillDisplayName,tagClass04SkillName08A"), tags) is null, "pets: a spawn skill without pet records is ignored");

        var pet1 = PetCatalogReader.ReadCreature("records/skills/playerclass04/pets/bladeswarm_a01.dbr", Dbr("Class,PetPlayerScaling", "description,tagPetBladeSwarmA01", "defensivePhysical,90.000000", "defensiveFire,200.000000", "defensiveStun,500.000000", "skillName2,records/skills/playerclass04/pets/petskill_b.dbr", "skillName1,records/skills/playerclass04/pets/petskill_a.dbr"), tags);
        require(pet1 is not null && pet1.Name == "Blade Swarm" && pet1.Resistances == "Physical 90, Fire 200", "pets: a pet record gives its cleaned name and only the damage resistances");
        require(pet1!.SkillPaths.SequenceEqual(["records/skills/playerclass04/pets/petskill_a.dbr", "records/skills/playerclass04/pets/petskill_b.dbr"]), "pets: pet skills are listed in slot order");
        var pet2 = PetCatalogReader.ReadCreature("records/skills/playerclass04/pets/bladeswarm_a02.dbr", Dbr("Class,Pet", "description,tagPetBladeSwarmA02", "defensivePhysical,99", "defensiveAether,0"), tags);
        require(pet2 is not null && pet2.Resistances == "Physical 99", "pets: zero resistances are left out");
        require(PetCatalogReader.ReadCreature("records/creatures/enemies/zombie.dbr", Dbr("Class,Monster", "description,tagZ"), tags) is null, "pets: monster records are not pet records");

        var training = PetCatalogReader.ReadMasteryName("records/skills/playerclass04/_classtraining_class04.dbr", Dbr("FileDescription,Nightblade fallback", "skillDisplayName,tagClass04SkillName00"), tags);
        require(training is { Key: "04", Value: "Nightblade" }, "pets: the mastery name comes from the training record's localized name");
        var fallback = PetCatalogReader.ReadMasteryName("records/skills/playerclass09/_classtraining_class09.dbr", Dbr("FileDescription,Oathkeeper"), tags);
        require(fallback is { Key: "09", Value: "Oathkeeper" }, "pets: without a localized name the file description is used");
        require(PetCatalogReader.ReadMasteryName("records/skills/playerclass04/bladetrap1.dbr", Dbr("Class,Skill_AttackProjectile"), tags) is null, "pets: other records are not training records");

        var creatures = new Dictionary<string, PetCreatureInfo> { [pet1.RecordPath] = pet1, [pet2!.RecordPath] = pet2 };
        var skillNames = new Dictionary<string, string> { ["records/skills/playerclass04/pets/petskill_a.dbr"] = "Spin", ["records/skills/playerclass04/pets/petskill_b.dbr"] = "records/skills/other.dbr" };
        var built = PetCatalogReader.Build([skill, devotion!, itemSkill!], creatures, skillNames, new Dictionary<string, string> { ["04"] = "Nightblade" });
        var blade = built.Single(b => b.Name == "Blade Swarm");
        require(blade.Source == "Nightblade" && blade.PetNames.SequenceEqual(["Blade Swarm", "Blade Swarm Greater"]), "pets: the mastery name and the pet names are joined");
        require(blade.Resistances == "Physical 99" && blade.PetSkills.Count == 0, "pets: resistances come from the strongest pet and unnamed pet skills are left out");
        require(built[0].Group == "Devotion" && built[1].Group == "Item" && built[2].Group == "Mastery", "pets: the list is ordered by group");
        require(built.Single(b => b.Group == "Devotion").PetNames.Count == 0 && built.Single(b => b.Group == "Devotion").Resistances == "", "pets: a pet record that is missing leaves the names empty without failing");

        require(PetCatalogReader.DescribeLimits([2, 2, 2, 3, 3, 4]) == "1-3: 2 pets, 4-5: 3 pets, 6: 4 pets", "pets: pet limits are grouped by level range");
        require(PetCatalogReader.DescribeLimits([1]) == "1: 1 pet" && PetCatalogReader.DescribeLimits([]) == "", "pets: a single limit and no limit read correctly");
        require(PetCatalogReader.DescribeLifetime([10, 20]) == "10 s at level 1 up to 20 s at level 2" && PetCatalogReader.DescribeLifetime([24]) == "24 s" && PetCatalogReader.DescribeLifetime([]) == "", "pets: lifetimes read correctly, none means it stays");

        // the Pets page view-model
        var vm = new MainViewModel();
        require(vm.PetList.Count == 0 && vm.PetTitle == "Choose a pet skill" && vm.PetSubtitle.Contains("after the item catalog is loaded"), "pets page: empty before a catalog is loaded");
        vm.SetCatalog(new CatalogDocument { SchemaVersion = 18, Items = [new ItemRecord("A", "records/items/a.dbr", "Base Game", "Weapons", "Rare", 1, "t", "WeaponMelee_Sword")], Pets = built });
        require(vm.PetList.Count == 3 && vm.PetCountText == "3 pet skills", "pets page: the catalog fills the list");
        vm.PetGroup = "Mastery";
        require(vm.PetList.Count == 1 && vm.PetList[0].Name == "Blade Swarm", "pets page: the group box filters the list");
        vm.PetGroup = "All"; vm.PetSearch = "shadow";
        require(vm.PetList.Count == 1 && vm.PetList[0].Group == "Devotion", "pets page: search matches the skill name");
        vm.PetSearch = "zzz-no-such-pet";
        require(vm.PetList.Count == 0, "pets page: an unrelated search shows nothing");
        vm.PetSearch = "greater";
        require(vm.PetList.Count == 1, "pets page: search finds a skill by the name of its pet");
        vm.SelectedPet = vm.PetList[0];
        require(vm.PetTitle == "Blade Swarm" && vm.PetSubtitle.StartsWith("Nightblade", StringComparison.Ordinal), "pets page: selecting a skill shows its title and source");
        require(vm.PetDetailText.Contains("Pets out at once: 1-3: 2 pets, 4-5: 3 pets, 6: 4 pets") && vm.PetDetailText.Contains("Cooldown: 20 s") && vm.PetDetailText.Contains("Resistances: Physical 99"), "pets page: the detail text names limits, cooldown and resistances");
        vm.SetCatalog(new CatalogDocument { SchemaVersion = 17, Items = [new ItemRecord("A", "records/items/a.dbr", "Base Game", "Weapons", "Rare", 1, "t", "WeaponMelee_Sword")] });
        require(vm.PetList.Count == 0 && vm.PetSubtitle.Contains("Force Refresh Data"), "pets page: an older catalog asks for a rebuild instead of showing an empty list silently");
    }
}
