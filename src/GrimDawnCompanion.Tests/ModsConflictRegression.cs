internal static class ModsConflictRegression
{
    public static void Run(string root, Action<bool, string> require)
    {
        var source = File.ReadAllText(Path.Combine(root, "src", "GrimDawnCompanion.App", "MainWindow.Mods.cs"));
        require(source.Contains("ModConflictWarnings(_modEntries)") && source.Contains("Untested combination") && source.Contains("were run together in the real game"),
            "mods: the page shows a warning for plugins loaded or ticked Auto together (tested pair vs untested combination)");
        require(source.Contains("TestedTogether") && source.Contains("\"uniquetab.asi\"") && source.Contains("\"gdcompare.asi\""),
            "mods: the tested pair table names Unique Tab and GrimCompare");
        require(source.Contains("exists in") && source.Contains("Keep one copy"), "mods: two copies of one plugin name (x64 and compat) are reported");
        require(source.Contains("_unloadRefused.Contains(mod.Name)") && source.Contains("_unloadRefused.Add(name)") && source.Contains("_unloadRefused.Remove(mod.Name)"),
            "mods: a plugin that answered 'still loaded' is refused a second Unload (the second FreeLibrary closed the game)");
        var guard = source.IndexOf("_unloadRefused.Contains(mod.Name)", StringComparison.Ordinal);
        var bridge = source.IndexOf("_bridge.UnloadPluginAsync", StringComparison.Ordinal);
        require(guard > 0 && bridge > guard, "mods: the refusal comes before the bridge call that frees the plugin");
    }
}
