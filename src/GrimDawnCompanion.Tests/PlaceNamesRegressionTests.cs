using GrimDawnCompanion.Core;

/// <summary>Place names for the checklist: the zone of a rift-gate map entry and the journal name of a devotion shrine, read from DBR lines (formats copied from the game data).</summary>
internal static class PlaceNamesRegressionTests
{
    private static string[] Dbr(params string[] pairs) => pairs.Select(p => p + ",").ToArray();

    public static void Run(Action<bool, string> require)
    {
        var tags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["tagRiftDevilsCrossing"] = "Devil's Crossing Rift", ["tagDevotionShrineA02"] = "Foggy Bank", ["tagGDX2DevotionShrineN01"] = "Port Valbury", ["tagEmpty"] = "",
        };
        var zone = PlaceNames.Read("records\\ui\\riftgatemap\\locations\\riftgatemap1a_devilscrossing.dbr",
            Dbr("templateName,database/templates/zone.tpl", "TeleportNameTag,tagRiftDevilsCrossing", "ZoneNameTag,tagRiftDevilsCrossing"), tags);
        require(zone is { Key: "records/ui/riftgatemap/locations/riftgatemap1a_devilscrossing.dbr", Value: "Devil's Crossing Rift" }, "place names: a rift-gate map zone is read by its ZoneNameTag under a normalized record path");
        require(PlaceNames.ZoneLabel("Devil's Crossing Rift") == "Devil's Crossing" && PlaceNames.ZoneLabel("Homestead") == "Homestead", "place names: the trailing ' Rift' is dropped from a zone name");
        var shrine = PlaceNames.Read("records/interactive/devotionshrinen01.dbr", Dbr("FileDescription,Port Valbury - Pre UG (Corrupted)", "journalTag,tagGDX2DevotionShrineN01"), tags);
        require(shrine is { Key: "records/interactive/devotionshrinen01.dbr", Value: "Port Valbury" }, "place names: a devotion shrine is read by its journalTag (not by the developer's FileDescription)");
        require(PlaceNames.Read("records/interactive/devotionshrinea02.dbr", Dbr("journalTag,tagDevotionShrineA02"), tags)?.Value == "Foggy Bank", "place names: a base-game shrine is read the same way");
        require(PlaceNames.Read("records/items/lootchests/a01_chest.dbr", Dbr("ZoneNameTag,tagRiftDevilsCrossing"), tags) is null, "place names: other records are ignored");
        require(PlaceNames.Read("records/interactive/devotionshrinea02.dbr", Dbr("journalTag,tagUnknown"), tags) is null && PlaceNames.Read("records/interactive/devotionshrinea02.dbr", Dbr("journalTag,tagEmpty"), tags) is null,
            "place names: a tag without text gives no name (the checklist then shows the old id label)");
    }
}
