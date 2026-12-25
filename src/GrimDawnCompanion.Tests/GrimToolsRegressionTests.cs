using System.Net;
using GrimDawnCompanion.App;
using GrimDawnCompanion.Core;

/// <summary>Grim Tools build reader: link, build JSON, id lookup in the Grim Tools data files, matching against the item catalog, spawn profile, and the client with a fake server. The fixtures are invented; only the format is the one of Grim Tools.</summary>
internal static class GrimToolsRegressionTests
{
    private sealed class FakeServer(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(answer(request));
        }
    }

    private static HttpResponseMessage Text(string body, HttpStatusCode code = HttpStatusCode.OK) => new(code) { Content = new StringContent(body) };

    public static async Task RunAsync(Action<bool, string> require)
    {
        var root = AppContext.BaseDirectory;
        while (root is not null && !Directory.Exists(Path.Combine(root, "src", "GrimDawnCompanion.Tests", "Fixtures", "grimtools"))) root = Path.GetDirectoryName(root);
        require(root is not null, "grim tools: the fixture folder is found");
        if (root is null) return;
        var fx = Path.Combine(root, "src", "GrimDawnCompanion.Tests", "Fixtures", "grimtools");
        string Read(string name) => File.ReadAllText(Path.Combine(fx, name));
        var buildJson = Read("build.json"); var pageHtml = Read("page.html");
        var dbText = Read("itemdb-excerpt.js"); var texts = Read("texts-excerpt.js"); var calc = Read("calc-excerpt.js");

        // ---- link
        require(GtLink.ExtractCode("https://www.grimtools.com/calc/V9n5epaZ") == "V9n5epaZ", "grim tools link: the full link gives the code");
        require(GtLink.ExtractCode("  http://GrimTools.com/calc/V9n5epaZ/?x=1#top ") == "V9n5epaZ", "grim tools link: scheme, case, spaces, query and fragment do not matter");
        require(GtLink.ExtractCode("grimtools.com/calc/V9n5epaZ") == "V9n5epaZ" && GtLink.ExtractCode("V9n5epaZ") == "V9n5epaZ", "grim tools link: no scheme and the bare code work");
        require(GtLink.ExtractCode("") is null && GtLink.ExtractCode(null) is null && GtLink.ExtractCode("hello world") is null, "grim tools link: empty and unrelated text are refused");
        require(GtLink.ExtractCode("https://example.com/calc/V9n5epaZ") is null && GtLink.ExtractCode("https://www.grimtools.com/db/") is null, "grim tools link: another site or another page is refused");

        // ---- build JSON
        var build = GtBuildParser.Parse(buildJson, "V9n5epaZ", "Ritualist, Level 100 (GD 1.3.0.0)");
        require(build.Level == 100 && build.Physique == 634 && build.Cunning == 50 && build.Spirit == 338, "grim tools build: level and attributes are read");
        require(build.Masteries.SequenceEqual(["08", "06"]) && build.GameVersion == "1.3.0.0", "grim tools build: the two masteries and the game version are read");
        require(build.Gear.Count == 14 && build.Gear.Any(g => g.Slot == "weapon1" && g.ItemId == "it9306" && g.AugmentId == "it7535"), "grim tools build: 14 equipped slots with item and augment ids");
        require(!build.Gear.Any(g => g.Slot.EndsWith("Alt", StringComparison.Ordinal)), "grim tools build: empty swap slots are left out");
        require(build.Skills.Count == 73 && build.Skills[0] is { Id: "sk2145", Level: 12, AutoCastId: "sk1009" }, "grim tools build: 73 skills with level and auto-cast skill");
        var bad = false; try { GtBuildParser.Parse("{ not json"); } catch (GrimToolsException) { bad = true; }
        var noData = false; try { GtBuildParser.Parse("{\"error\":\"expired\"}"); } catch (GrimToolsException e) { noData = e.Message.Contains("did not return a build", StringComparison.Ordinal); }
        require(bad && noData, "grim tools build: broken or empty answers give a readable error");

        // ---- id lookup
        var db = new GtDatabase(dbText, texts, calc);
        var info = db.Item("it9306");
        require(info is { NameTag: "tagWeaponCaster1hC017", Classification: "Epic", ItemLevel: 84 } && db.Text(info.NameTag) == "Blightstone Invoker", "grim tools data: an item id gives its name tag, classification, level and English name");
        require(db.Item("it00000") is null && db.Object("t9306") == "", "grim tools data: unknown ids and ids that only end like another id are not found");
        require(db.Item("it8902")?.NameTag == "tagGDX1CompA101Name" && db.Text("tagGDX1CompA101Name").Length > 0, "grim tools data: components carry their name tag in d");
        require(db.SkillTag("sk2145") == "tagGDX1Class08SkillName06A" && db.Text("tagGDX1Class08SkillName06A").Length > 0, "grim tools data: a class skill id gives its name");
        require(db.IsDevotion("sk2574") && !db.IsDevotion("sk2145"), "grim tools data: devotion stars are told apart from class skills");
        require(db.Text("tagNoSuchTag") == "" && db.Text("") == "", "grim tools data: an unknown tag gives an empty text");
        var asc = db.Ascended("aa16538");
        require(asc == ("tagClass06SkillName05A", "sk5058"), "grim tools data: an ascended affix names the skill it modifies");

        // ---- matching against the catalog
        ItemRecord Cat(string name, string tag, string cls, int level, string path) => new(name, path, "Base Game", "Rings", cls, level, tag, "ArmorJewelry_Ring") { Slot = "Ring" };
        var catalog = new List<ItemRecord>
        {
            Cat("Yugol's Ichor", "tagGDX2RingD203", "Epic", 80, "records/items/gdx2/ring_d203_epic.dbr"),
            Cat("Yugol's Ichor", "tagGDX2RingD203", "Legendary", 94, "records/items/gdx2/ring_d203.dbr"),
            Cat("Blightstone Invoker", "tagWeaponCaster1hC017", "Epic", 84, "records/items/weapons/c017_a.dbr"),
            Cat("Blightstone Invoker", "tagWeaponCaster1hC017", "Epic", 84, "records/items/weapons/c017_b.dbr"),
        };
        var resolved = GtResolver.Resolve(build, db, catalog);
        require(resolved.ClassName == "Necromancer + Shaman" && resolved.Gear.Count == 14, "grim tools resolve: mastery codes become class names");
        var ring = resolved.Gear.First(g => g.Slot == "ring1");
        require(ring.Item?.RecordPath == "records/items/gdx2/ring_d203.dbr" && !ring.Ambiguous && ring.Name == "Yugol's Ichor", "grim tools resolve: several catalog items with one tag are told apart by classification and level");
        var weapon = resolved.Gear.First(g => g.Slot == "weapon1");
        require(weapon.Item is not null && weapon.Ambiguous, "grim tools resolve: items that stay equal are flagged as ambiguous");
        var head = resolved.Gear.First(g => g.Slot == "head");
        require(!head.Found && head.Name == "Eyes of Mogdrogen's Chosen", "grim tools resolve: an item missing in the catalog keeps its name and is marked not found");
        require(resolved.FoundCount == 3 && resolved.Gear.Select(g => g.Slot).Take(3).SequenceEqual(["weapon1", "weapon2", "head"]), "grim tools resolve: gear is ordered by slot and counted");
        require(weapon.Component.Length > 0 && weapon.Augment.Length > 0 && weapon.Ascended.StartsWith("modifies ", StringComparison.Ordinal), "grim tools resolve: component, augment and ascended affix are named");
        require(resolved.Skills.Count == 73 && resolved.Skills.Count(s => s.IsDevotion) >= 1 && !resolved.Skills.Take(3).Any(s => s.IsDevotion), "grim tools resolve: class skills come before devotion");
        var text = GtResolver.Describe(resolved);
        require(text.Contains("Necromancer + Shaman") && text.Contains("Level 100") && text.Contains("Physique 634") && text.Contains("3 of 14 found in your item catalog") && text.Contains("(not in your catalog)") && text.Contains("Devotion ("), "grim tools resolve: the text lists class, attributes, gear counts and devotion");

        // ---- spawn profile
        var profile = GtResolver.ToSpawnProfile(resolved, includeComponentsAndAugments: false);
        require(profile.Name == "Build: Ritualist, Level 100 (GD 1.3.0.0)" && profile.Entries.Count == 2 && profile.Entries.Sum(e => e.Quantity) == 3, "grim tools profile: one entry per different gear item that was found, counted by use");
        require(profile.Entries.Single(e => e.RecordPath == "records/items/gdx2/ring_d203.dbr").Quantity == 2, "grim tools profile: two identical rings are one entry with quantity 2");
        var augment = Cat("Black Augment", "tagGDX1EnchantB133A", "Rare", 90, "records/items/enchants/b133.dbr");
        var withAug = GtResolver.ToSpawnProfile(GtResolver.Resolve(build, db, [.. catalog, augment]));
        require(withAug.Entries.Any(e => e.RecordPath == "records/items/enchants/b133.dbr" && e.Quantity >= 2), "grim tools profile: augments used several times are one entry with their count");

        // ---- client with a fake server
        var cache = Path.Combine(Path.GetTempPath(), "gdc-gt-" + Guid.NewGuid().ToString("N")[..8]);
        FakeServer Server() => new(r =>
        {
            var u = r.RequestUri!.AbsoluteUri;
            if (u == "https://www.grimtools.com/calc/V9n5epaZ") return Text(pageHtml);
            if (u.StartsWith("https://www.grimtools.com/load_calc_data.php?t=eyJiIjoiVEVTVCJ9.", StringComparison.Ordinal)) return r.Headers.Referrer?.AbsoluteUri == "https://www.grimtools.com/calc/V9n5epaZ" ? Text(buildJson) : Text("{}", HttpStatusCode.Forbidden);
            if (u == "https://www.grimtools.com/db/itemdb/itemdb.js?1795007663") return Text(dbText);
            if (u == "https://www.grimtools.com/db/itemdb/l10n/en.js?1795007663") return Text(texts);
            if (u == "https://www.grimtools.com/calc/calc.js?1795007663") return Text(calc);
            return Text("no", HttpStatusCode.NotFound);
        });
        var server = Server();
        var fetched = await GrimToolsClient.FetchAsync("https://www.grimtools.com/calc/V9n5epaZ", cache, "GDCompanion/test", server);
        require(fetched.Build.Title == "Ritualist, Level 100 (GD 1.3.0.0)" && fetched.Build.Code == "V9n5epaZ" && fetched.Build.Gear.Count == 14, "grim tools client: page, token, build data and title are read");
        require(fetched.Database.Text("tagWeaponCaster1hC017") == "Blightstone Invoker" && fetched.Database.IsDevotion("sk2574"), "grim tools client: the item database, texts and skill data are loaded");
        require(server.Requests.Count == 5 && server.Requests.All(r => r.Headers.UserAgent.ToString().StartsWith("GDCompanion/test", StringComparison.Ordinal)), "grim tools client: five requests, all with the app's own user agent");
        require(Directory.GetFiles(cache, "grimtools-*-1795007663.js").Length == 3, "grim tools client: the three data files are cached per version");
        var second = Server();
        await GrimToolsClient.FetchAsync("V9n5epaZ", cache, "GDCompanion/test", second);
        require(second.Requests.Count == 2, "grim tools client: with the files cached only the page and the build data are requested");
        File.WriteAllText(Path.Combine(cache, "grimtools-itemdb-1700000000.js"), new string('x', 2000));
        await GrimToolsClient.FetchAsync("V9n5epaZ", cache, "GDCompanion/test", Server());
        require(Directory.GetFiles(cache, "grimtools-itemdb-*.js").Length == 1, "grim tools client: an older cached version is removed when the new one is used");

        async Task<string> Fails(string link, Func<HttpRequestMessage, HttpResponseMessage> answer)
        {
            try { await GrimToolsClient.FetchAsync(link, cache, "GDCompanion/test", new FakeServer(answer)); return ""; }
            catch (GrimToolsException e) { return e.Message; }
        }
        require((await Fails("not a link", _ => Text(""))).Contains("not a Grim Tools build link", StringComparison.Ordinal), "grim tools client: a text that is no link is refused before any request");
        require((await Fails("V9n5epaZ", _ => Text("x", HttpStatusCode.NotFound))).Contains("404", StringComparison.Ordinal), "grim tools client: an unknown build says 404");
        require((await Fails("V9n5epaZ", _ => Text("x", HttpStatusCode.Forbidden))).Contains("refused", StringComparison.Ordinal), "grim tools client: a refusal is named as such");
        require((await Fails("V9n5epaZ", _ => Text("<html><title>x</title></html>"))).Contains("no build data token", StringComparison.Ordinal), "grim tools client: a page without the token is reported");
        require((await Fails("V9n5epaZ", r => r.RequestUri!.AbsoluteUri.Contains("load_calc_data", StringComparison.Ordinal) ? Text("[]") : Text(pageHtml))).Contains("did not return a build", StringComparison.Ordinal), "grim tools client: an unexpected build answer is reported");
        try { Directory.Delete(cache, true); } catch (IOException) { }

        // ---- the Builds page view-model
        var vm = new MainViewModel();
        require(vm.BuildText.Contains("Paste the link") && !vm.CanMakeBuildProfile && vm.CanLoadBuild, "builds page: starts with the hint, nothing to turn into a profile");
        vm.SetBuild(resolved, GtResolver.Describe(resolved));
        require(vm.CanMakeBuildProfile && vm.BuildText.Contains("Necromancer + Shaman"), "builds page: a build with found items allows a spawn profile and shows the list");
        vm.IsBuildBusy = true;
        require(!vm.CanLoadBuild && !vm.CanMakeBuildProfile, "builds page: while loading, the buttons are off");
        vm.IsBuildBusy = false;
        vm.SetBuild(GtResolver.Resolve(build, db, []), "none found");
        require(!vm.CanMakeBuildProfile && vm.BuildText == "none found", "builds page: a build without any found item offers no profile");
        vm.SetBuild(null, "Could not reach Grim Tools");
        require(!vm.CanMakeBuildProfile && vm.BuildText == "Could not reach Grim Tools", "builds page: an error message replaces the list");
        var cvm = new MainViewModel();
        cvm.SetBuild(resolved, "x");
        require(!cvm.CanCompareBuild && cvm.BuildCompareText.Contains("Pick a character"), "builds page: comparing needs a build and a chosen character");
        cvm.BuildCharacters.Add("Testchar"); cvm.SelectedBuildCharacter = "Testchar";
        require(cvm.CanCompareBuild, "builds page: with a build and a character the compare button is on");
        cvm.IsBuildBusy = true;
        require(!cvm.CanCompareBuild, "builds page: no comparing while a build is loading");
        cvm.IsBuildBusy = false; cvm.SetBuild(null, "gone");
        require(!cvm.CanCompareBuild && cvm.BuildCompareText == "", "builds page: an error clears the comparison");
    }
}
