using System.Reflection;
using GrimDawnCompanion.App;
using GrimDawnCompanion.Core;

/// <summary>Item Catalog search box: MainViewModel's private FilterItem matches name, record path and properties (called by reflection, no UI needed).</summary>
internal static class ItemSearchRegressionTests
{
    public static void Run(Action<bool, string> require)
    {
        var vm = new MainViewModel();
        var filter = typeof(MainViewModel).GetMethod("FilterItem", BindingFlags.Instance | BindingFlags.NonPublic, [typeof(ItemRecord)]);
        var search = typeof(MainViewModel).GetField("_searchText", BindingFlags.Instance | BindingFlags.NonPublic);
        require(filter is not null && search is not null, "item search: view-model filter and search field exist");
        if (filter is null || search is null) return;
        var item = new ItemRecord("Crimson Spike", "records/items/gearweapons/swords1h/d001_sword.dbr", "Base Game", "Weapons", "Legendary", 50, "tag", "WeaponMelee_Sword")
            { Properties = "Bleeding, Pierce; grants Bloodthirst" };
        bool Matches(string text) { search.SetValue(vm, text); return (bool)filter.Invoke(vm, [item])!; }
        require(Matches("") && Matches("   "), "item search: empty search shows the item");
        require(Matches("crimson") && Matches("SPIKE"), "item search: matches the name, ignoring case");
        require(Matches("swords1h/d001"), "item search: matches the record path");
        require(Matches("bloodthirst") && Matches("Pierce"), "item search: matches the properties text");
        require(!Matches("zzz-no-such-item"), "item search: an unrelated term hides the item");
    }
}
