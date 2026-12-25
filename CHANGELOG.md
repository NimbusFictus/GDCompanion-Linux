# Changelog

GDCompanion Linux is based on GDCompanion 2.3.94 (Windows) by BunniBranch. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), the version numbers follow
[Semantic Versioning 2.0.0](https://semver.org/spec/v2.0.0.html). Every update has one entry (newest first);
the table at the end maps update numbers to versions. A new function raises the minor number, a fix, a
hardening, a research build or a cosmetic change raises the patch number. **1.0.0** is the state before Update 1.

## Known problems (all versions)

- Rare game crash with the object outline or the outline map (mode 3): the game module calls game functions from its own thread, so a freed object or an unloaded region can be read at the wrong moment. Never observed so far; the fix is prepared and follows when it is reported.
- Rare game crash possible at the moment of Disconnect (or when the app is closed while the game runs): the bridge, unchanged from the original here, unloads itself without waiting for a game thread that is still inside one of its hooks. Never observed so far. Whoever wants to rule it out switches off "Automatically Unload Bridge When Closing" and does not press Disconnect while the game runs.
- Respec Character refuses some characters (Berserker shapeshift skills, celestial powers with experience): the check of the original counts their points differently from the game. Nothing is changed in that case.
- Some parts are Linux-only (see `docs/windows-compatibility.md`).
- The game module and the relay accept connections from the same computer without a password (127.0.0.1 only).

## 1.65.0 - 2026-12-25 (Update 138)

### New
- Release packages are signed; the updater refuses a package without a valid signature (`--allow-unsigned` accepts one you built yourself).
- A damaged installation can be repaired with the package of the same version (`--apply --force`).
- The app fits its window to small screens, for example 1280 x 800.
- The full package contains the license texts of all libraries it ships.

### Fixed
- After a lost connection the app stayed on "connected" and could not connect again until it was restarted.
- A backup of a character whose `player.gdc` is a link was empty and still reported as successful. It is refused now.
- Backups made by hand are no longer removed by the limit of 20, and a new backup is never removed by it.
- After a restore, the next automatic backup could take an older copy of the character.
- Characters were listed up to three times when `~/.steam` links to the Steam folder.
- Outline map (N mode 3): a possible game crash after loading another character, and the map did not come back for the new character.
- Big map opacity: resetting it no longer writes to a map window the game has already thrown away.
- The item catalog could not be built with some Proton versions, and could use the personal `~/.wine`.
- Large temporary map files are written to the app's data folder instead of `/tmp`, which is held in memory on many systems.
- Web pages can no longer reach the bridge through the local port; the 32-bit game is refused with a message instead of being loaded into.
- Confirming a quest token change always changes the token named in the question.
- Saving a settings profile no longer overwrites another one without asking; deleting profiles and bookmarks asks first.
- The radar badge in the title bar shows the real state; long questions scroll instead of hiding their buttons.

### Changed
- The game module is the optimised build (-O2) again; Update 137 contained the slower one by mistake.
- The public name is GDCompanion Linux.
- Bookmark hotkeys are hidden: they never worked on Linux.

### Notes
- Restart the game and the app after installing.

## 1.64.0 - 2026-11-24 (Update 137)

### New
- In-Game Radar markers (quest objectives and points of interest, filtered like the radar) are also drawn on the enlarged minimap (key N, mode 2); the module now recognises that mode by the game's own flag instead of the window width.
- Minimap and outline map settings (zoom, window size, opacity, scale, radius, line width, colour, obstacle colours) apply by themselves a moment after the last change; the Apply button is no longer needed.
- The radar status text says when the map locations are still being indexed or could not be indexed.
- The sidebar shows the GDCompanion Linux version (`GDCompanion Linux 1.64.0 · Update 137 · based on GDCompanion 2.3.94`), taken from the update number the updater recorded.
- Only one copy of the app runs at a time (a second one would overwrite the settings of the first and could load the game module twice). A second start shows a short desktop notice; `GDC_ALLOW_SECOND_INSTANCE=1` allows a deliberate second copy.
- After the app was killed while the game module was still loaded, the map switches of the module (map pins, pins on the minimap, N key modes, outline map, radar pins) are brought in line with the app on the next connect.
- The update package now carries the Wine helper (`GrimDawnWineHelper.exe`), so fixes in it reach existing installs.
- Mod merge tool (`gd-mod-merge.py`): `--prefer first|last` is verified correctly, the output is written atomically, an input file cannot be used as the output, and leftovers from earlier runs are replaced.

### Fixed
- Disconnecting no longer loads the game module into the game again; the radar pins are cleared first and nothing loads the module while it is being stopped. The close path and the minimap timer check the game again before talking to it.
- The assists are no longer switched off for the whole session when the game connection is busy for a few seconds; an expired lease is shown as a state.
- Radar pins on the maps: switching them off during the first send removes them, and a failed update is sent again.
- Importing a spawn profile file with empty parts (for example an empty prefix) no longer closes the app, and a broken `spawn-profiles.json` no longer stops the start-up.
- The game module and the bridge are never loaded twice: an unreadable module list counts as "loaded", the Wine helper reports it (exit codes 10, 11, 12), and the app falls back to its own check.
- Large obstacle boxes on the outline map keep their lines near the screen edge and the circle.
- Perfect Rolls: after a patch that failed half way, switching it on first finishes the restore; the status no longer says "on" for a partial patch.
- Catalog rebuild: ArchiveTool with the system Wine uses its own Wine prefix (the game's prefix is not touched) and stops after 30 minutes; rebuilds that overlap no longer put old data back.
- The per-user work folder is checked (own folder, no link, writable) before use. Affix names (schema 21) no longer lose casting speed on 610 affixes.
- Automatic settings apply no longer unticks a switch after a short error, and a profile queued for another character is kept.
- The updater accepts packages up to 1000 updates ahead (a new user on the full package is normally 100 to 200 behind), keeps a bundle in place when part of it was skipped, and limits the memory a bundle can use.
- The N key only switches the minimap while the game window is active; the research recorder needs Ctrl+Shift+F8.
- The plugin auto-load reports an error instead of ending silently.

### Changed
- `export-full.sh` collects a save folder only with `--with-save`; all export scripts say "attach the file to a bug report".
- The project is now named GDCompanion Linux and documents that it is a modified version of GDCompanion 2.3.94 by BunniBranch (see `AUTHORS.md` and `COPYRIGHT.md`); third-party notices cover Avalonia, SkiaSharp, HarfBuzzSharp and .NET.

### Notes
- Restart the game and the app after installing. The catalog is rebuilt once at the first start (schema 21, 1-2 minutes).
- Collected from six code audit rounds; nothing of this update has been tested in the running game yet.

### Known problems
- See the list at the top of this file (rare crash with the object outline or outline map, Windows limits, ports without a password).

## 1.63.0 - 2026-11-23 (Update 136)

### New
- Radar markers on the outline map: with the In-Game Radar on (Navigation) and the outline map on, the markers the radar would show (quest objectives and points of interest, with the same quest and point-of-interest filters) are also drawn on the outline map; the name shows next to the mouse pointer. Tick box "Also show the In-Game Radar's markers .. on the outline map" in Transparent Map > Marks on the maps. Two new rows in "Pins on the maps" set their colour and visibility.
- Windows groundwork: the game module writes its log and probe files to the temp folder (/tmp under Wine, %TEMP% under Windows) and the app names the folder. docs/windows-compatibility.md lists what is still Linux only.

### Changed
- "What my character has not found yet" and "Mark the entrances" moved from the Drop Catalog to Navigation > Transparent Map > "Marks on the maps".
- In N mode 1 and 2 the radar draws itself as before.

### Notes
- Restart the game and the app after installing.

### Known problems
- The radar in N mode 2 was not checked.

## 1.62.0 - 2026-11-23 (Update 135)

### New
- Tick box in Database > Drop Catalog: "Mark the entrances of dungeons and caves (and exits, boats) on the minimap and the outline map". It marks every object of the class DungeonEntrance (doors, cave mouths, trapdoors, ladders, boats; 372 object records of the base game and the expansions) with a pin of its own kind (white-blue by default). The name shows next to the mouse pointer: Entrance, Exit, Boat or Door, and the object's name.
- Show, colour and size are set in Navigation > Transparent Map > Pins on the maps ("Entrances, exits and boats"). The setting is also stored in the settings profiles.

### Notes
- The first time, the app reads the game maps (about a minute, in the background); afterwards a small file is used.
- Entrances are not drawn on the big map (the game has its own icons there).
- Restart the game and the app after installing.

## 1.61.2 - 2026-11-23 (Update 134)

### Fixed
- "What my character has not found yet" switched the assists off (ASSISTS_EXPIRED_OR_STOPPED). Reading the game maps for the lore notes ran on the window's thread for about a minute, so the assists could not be renewed (they run out after four seconds). It now runs on a thread of its own.

### Changed
- The result text now tells to go to another map area and press the button again for the pins that lie there.

### Notes
- App only. Restart the app after installing.

## 1.61.1 - 2026-11-23 (Update 133)

### Fixed
- Collectible pins ("What my character has not found yet") now only show what lies in the map area of the loaded character. The base game and the expansions reuse the same coordinates, so Update 132 could show pins from the wrong area.

### Notes
- Same feature set as Update 132 (pin size, kinds and colours, edge arrows, name filter, collectible pins, profile apply, export and import, up to 3000 pins); use this instead of Update 132.
- Restart the game and the app after installing.

## 1.61.0 - 2026-11-23 (Update 132)

### New
- Navigation > Transparent Map > "Pins on the maps": marker size, which kinds of pins are shown, their colours, and arrows at the edge of the outline map for the nearest pins that are off the map (with the distance).
- Database > Drop Catalog: "Show only pins whose name contains" (filter), and "What my character has not found yet": pins for devotion shrines, rift gates and lore notes the loaded character does not have (one-shot chests are not included).
- Settings > Profiles: apply the selected profile whenever the loaded character is loaded; Export and Import of a profile as a file.

### Changed
- Up to 3000 pins are possible (was 800).
- All of the above is also stored in the settings profiles.

### Notes
- Restart the game and the app after installing. The game module is the -O2 build of Update 131.
- Superseded by Update 133.

## 1.60.1 - 2026-11-23 (Update 131)

### Changed
- The game module is built optimised (-O2) for more frames per second. It was built without optimisation (-O0) until now; the -O2 build is about 8 percent smaller. Only GDCompanionExt.dll differs; nothing else changed.

### Notes
- Restart the game after installing.
- If the game crashes, runs worse, or something that worked before stops working, Update 130 (with the -O0 module) can be installed again.

## 1.60.0 - 2026-11-23 (Update 130)

### New
- Tick box "Also show the pins on the minimap and the outline map (the N modes)" next to the big map pin switch (Database > Drop Catalog). Pins then show in N mode 1 (minimap), mode 2 (more area, inside the circle) and mode 3 (outline map).
- Names: next to the mouse pointer on all three modes; "Always" applies to the outline map and the big map (the minimap stays on the pointer).
- The setting is also stored in the settings profiles.

### Notes
- Restart the game after installing.

## 1.59.2 - 2026-11-23 (Update 129)

### Fixed
- Pins on the big map moved when crossing into another region. Pins are in world coordinates, while the map's camera counts in the coordinates of the region the map shows. The module now reads the region's offset every 1.5 s and subtracts it from the pins. In Devil's Crossing the offset is 0, so nothing changed there.

### Changed
- The log says "pins: the map shows a region with offset ..." when the region changes.

### Notes
- Restart the game after installing.

## 1.59.1 - 2026-11-23 (Update 128)

### Changed
- "Pin Monsters Near Me" now names the pins with real names: a monster pin shows the monster's name from the catalog, and a spawn group pin shows the monsters the group can spawn (for example "Kaiser / Hagnos"). The file name is used only when the catalog knows no name.
- A name that would run out of the map window on the right is drawn to the left of its pin.

### Notes
- Restart the game after installing.

## 1.59.0 - 2026-11-23 (Update 127)

### New
- Names of the pins on the big map: new list "Names of the pins on the big map" under the pin switch on the Drop Catalog tab (Database), with the values Off, Next to the mouse pointer (default: hold the pointer over a pin on the big map M) and Always. The name is drawn with the game's own text function and font style; the module checks that the game has the style before drawing anything. The setting is also stored in the settings profiles.

### Changed
- The button "Pin Monsters Near Me (test)" is now "Pin Monsters Near Me".

### Notes
- Restart the game after installing.

## 1.58.1 - 2026-11-23 (Update 126)

### New
- New tab Settings > Tests.

### Changed
- The development and probe cards moved to Settings > Tests: Map Probe with the big map watch and test cross (from Settings > General), the walkability probe with the fog of war probe and the object list (from Navigation > Transparent Map), and the Perfect Rolls statistics button (from Assists). Nothing else changed.

### Notes
- Restart the app after installing.

## 1.58.0 - 2026-11-23 (Update 125)

### New
- Settings profiles: new tab Settings > Profiles. It saves the current assist, Perfect Rolls, pets, object outline, minimap / outline map and radar settings under a name and loads them again with one click. Several profiles are possible; one can be the startup profile that is applied automatically when a character is loaded (tick box, off by default).

### Notes
- Profiles need a connected game and a loaded character.
- App only; the game module is that of Update 123. Restart the app after installing.

## 1.57.0 - 2026-11-23 (Update 124)

### New
- New tab "Transparent Map" in Navigation.

### Changed
- The cards "Map opacity", "Walkability probe" and the minimap / outline map settings moved from Character Utilities > Assists to Navigation > Transparent Map. Nothing else changed.

### Notes
- Only the app changed; the game module is that of Update 123. Restart the app after installing.

## 1.56.3 - 2026-11-23 (Update 123)

### Changed
- The outline map is a circle again by default: a circle of the chosen radius around the character (fast); the "Outline radius" slider is back.

### New
- Tick box "Fill the whole screen instead of a circle" (off by default; costs frames per second). It works like the full-screen mode of Updates 120 to 122.

### Notes
- Restart the game after installing.

## 1.56.2 - 2026-11-23 (Update 122)

### Changed
- Faster outline map: the outline is chained into contours and simplified (about 3.5 times fewer lines, tolerance half a world unit). Long lines are cut into pieces of at most 8 units for the fog test.
- The module log (/tmp/gdcompanion-ext.log) now says how many lines the last frame drew.

### Notes
- Restart the game after installing.

## 1.56.1 - 2026-11-23 (Update 121)

### Fixed
- The app closed itself right after starting since Update 119: the new obstacle colour lists fired SelectionChanged while the window was being built.

### Notes
- Use this instead of Update 119 and Update 120.
- Restart the game after installing.

## 1.56.0 - 2026-11-23 (Update 120)

### Changed
- The outline map covers the whole screen: lines and boxes are no longer cut off in a circle around the character; everything that falls on the screen is drawn, like the automap of Path of Exile. The "Outline radius" slider is gone (the screen is the limit); "Outline scale" decides how much of the map fits on the screen.
- Obstacle boxes are collected up to 200 units around the character (was 120).

### Notes
- Restart the game after installing.

### Known problems
- Like Update 119, the app closes right after starting; fixed in Update 121.

## 1.55.0 - 2026-11-23 (Update 119)

### New
- Colours of the obstacle boxes on the outline map: four lists under the outline map option (Decorations, Breakables and containers, Scripted objects and blockers, Set pieces). Each can be ice blue, white, gold, green, red, violet or orange, and applies at once. Defaults as before: orange, set pieces violet.

### Notes
- Restart the game after installing.

### Known problems
- Fixed in Update 121: this version makes the app close right after starting.

## 1.54.0 - 2026-11-23 (Update 118)

### New
- The outline map keeps what has been explored. When the game unloads a part of the map because the character walked away, its outline stays drawn: the module remembers the navigation meshes of the last 24 levels and which places were explored, until the game is restarted.
- New button "Forget remembered outline" (to use after switching to another character).

### Notes
- Restart the game after installing.

## 1.53.0 - 2026-11-23 (Update 117)

### New
- Look of the outline map, under the outline map option: Line width (1 to 3 px), Line colour (ice blue, white, gold, green, red, violet) and Soft glow. Press Apply. Defaults are the old look (1 px, ice blue, no glow).

### Notes
- Restart the game after installing.

## 1.52.0 - 2026-11-23 (Update 116)

### New
- Fog of war in the outline map: lines and obstacle boxes in parts of the map that have not been explored yet are no longer drawn (the game's own IsInFog is asked per line and per box). Controlled by the tick box "Leave out the parts of the map I have not explored yet" under the outline map option (on by default).

### Notes
- Restart the game after installing.

## 1.51.10 - 2026-11-23 (Update 115)

### New
- Research build: new button "Fog of war probe" next to "Run probe" (Character Utilities > Assists, Walkability probe). It only reads what the game knows about explored areas and writes /tmp/gdc-fogprobe.txt; it changes nothing in the game.

### Notes
- Restart the game after installing.

## 1.51.9 - 2026-11-22 (Update 114)

### Changed
- Wording of the set piece hint in the app: "10 x 10: mostly burning barricades, can also be junk piles etc. (or a stake with something on it). 6 x 6: mostly wooden or metal barricades, can also be bushes etc."

### Notes
- App only; the game module is that of Update 112.

## 1.51.8 - 2026-11-22 (Update 113)

### Changed
- The hint beside "Find set piece sizes near me" now says: 10 x 10 is mostly a burning barricade but also junk piles; 6 x 6 is mostly a wooden or metal barricade but sometimes a bush.

### Notes
- The game module is unchanged since Update 112; no game restart is needed if Update 112 is installed.

## 1.51.7 - 2026-11-22 (Update 112)

### Changed
- Found in testing: set pieces of size 10 x 10 are burning barricades, 6 x 6 are wooden or metal barricades. Both sizes are now drawn by default when "Set piece areas" is ticked.
- The violet set piece squares are drawn stronger (two pixels wide, at least 90 % opaque) so that they stand out from the outline lines.

### Notes
- Other sizes may be barricades too; "Find set piece sizes near me" shows what is around the character.
- Restart the game after installing: the game module changed.

## 1.51.6 - 2026-11-22 (Update 111)

### Changed
- Set pieces are now selected by size instead of by object pointer. The pointer selection of Update 110 expired when the game unloads and reloads parts of the map, and a new list did not change the drawing until "Draw only the ticked ones" was pressed.
- Found in testing: burning piles are set pieces of size 10 x 10; bushes and ovens are 1 x 1, 2 x 2 or 6 x 6.

### New
- Button "Find set piece sizes near me" lists the sizes around the character (with count and distance). Ticking a size applies at once, no extra button. By default only 10 x 10 is drawn when "Set piece areas" is ticked.

### Notes
- Restart the game after installing: the game module changed.

## 1.51.5 - 2026-11-22 (Update 110)

### New
- Research build: below "Set piece areas" in the obstacle list (Character Utilities > Assists > card "Switch the minimap with key N") there is a button "List set pieces near me". It lists the set pieces around the character (nearest first, with distance, size and position, all ticked). Unticking entries and pressing "Draw only the ticked ones" makes the outline map draw only those (violet; the set piece box above must be ticked). "Draw all again" goes back to all.

### Notes
- Built as a new number (110) so that the updater installs it over Update 109.
- Restart the game after installing: the game module changed.

## 1.51.4 - 2026-11-22 (Update 109)

### Changed
- "Large monsters" is removed again, because it boxed ordinary larger monsters.

### New
- Research option, off by default: "Set piece areas (the game's prepared scenes, violet; research)" in the obstacle list of the outline map. Set piece squares are 10 to 14 units wide (the size may be a default); when ticked, a violet square is drawn so it can be checked whether burning piles lie inside one.

### Notes
- Restart the game after installing: the game module changed.

## 1.51.3 - 2026-11-22 (Update 108)

### New
- Research build: obstacle list of the outline map has a new entry "Large monsters (barricades, burning blocks?)", on by default. A monster counts when its footprint is 3.5 units or more; bosses show too, as they do block the way.
- Reason: an object list near a burning pile showed 43 decorations (none placed later), 14 monsters, 3 "SetPiece" objects (squares of 10 to 14 units, places where the game builds a prepared scene), a few effects and decals, and no class named like a barricade. One monster was 11.2 x 4.3 units (normal monsters there: 2 to 3 units). Grim Dawn's barricades at Devil's Crossing are monsters, so it was the best candidate.

### Notes
- Restart the game after installing: the game module changed.

## 1.51.2 - 2026-11-22 (Update 107)

### Changed
- "Doors" is removed from the obstacle list of the outline map (doors are breakable walls and were already drawn).
- "Scripted objects and path blockers" is now off by default, because it also marks signposts and other props.

### Notes
- Restart the game after installing: the game module changed.

### Known problems
- The class of the burning blocks was still unknown. The "List objects within 25 units" file shows the classes around the character and a count of classes without a readable region; the block is one of them.

## 1.51.1 - 2026-11-22 (Update 106)

### Changed
- Assists > "Show destroyable and openable objects" has only two tick boxes again: Loot containers and Decoration (furniture, fences, barrels, walls, breakable doors). The extra "Doors" category of Update 105 is removed, since glowing doors are part of the breakable objects.
- The obstacle kinds of the outline map and the scripted objects and path blockers drawn there are unchanged from Update 105.

### Notes
- Restart the game after installing: the game module changed.

## 1.51.0 - 2026-11-22 (Update 105)

### New
- Assists > "Show destroyable and openable objects" (object outline): three new tick boxes choose what is outlined: Loot containers (chests), Breakable objects (furniture, fences, barrels, walls) and Doors. Default: containers and breakables on, doors off. They can be changed while the outline is on.
- Outline map, card "Switch the minimap with key N": new list "Obstacles drawn as orange boxes" with: Decorations the game places later (tables, chairs, fences), Breakable objects and containers, Doors, and Scripted objects and path blockers. All are on by default.
- The module now also draws "ScriptEntity" objects flagged as occluding pathing and "NavBlocker" objects (invisible blockers with a size); these are two more kinds of object the game uses to block paths.

### Notes
- Restart the game after installing: the game module changed.

### Known problems
- It was not yet known whether the burning block in front of the bridge is one of these two object kinds.

## 1.50.4 - 2026-11-22 (Update 104)

### Fixed
- Obstacle boxes had wrong footprints. The bounding box of an object is a centre plus half sizes, not min and max (checked: the player's centre plus the region offset equals the position the bridge reports). Update 100 read it wrongly, so its boxes were wrong or rejected.

### Changed
- The big burning structure was identified as a "Decoration" about 14 x 14 units wide and 19 high. Decorations come in two kinds: those that belong to the level (they are in the saved navigation mesh) and those the game places later (flag at Decoration+0x460); the burning piles are of the second kind.
- The outline map now draws orange boxes for later-placed decorations (and for destructibles, fixed items, containers and doors) with the correct footprint.
- The object list file shows "dyn=1" for later-placed decorations and counts which classes have no readable region.

### Notes
- Restart the game after installing: the game module changed. The app is unchanged since Update 101.

## 1.50.3 - 2026-11-22 (Update 103)

### Changed
- Research build: with the crash fixed, the object list still found no object within 25 units (only the header line), which cannot be right with monsters and pets nearby. /tmp/gdc-navobj.txt now also contains counts of why objects were skipped (no region, no box, implausible box, too far), a few raw samples (class, region offset, raw box numbers) and the 40 nearest valid objects whatever the radius.

### Notes
- Restart the game after installing: the game module changed. The app is unchanged since Update 101.

## 1.50.2 - 2026-11-22 (Update 102)

### Fixed
- Crash of the object list. The list function called Entity::GetRegion on every object of the game's object list; that function follows a parent pointer without any check and crashes on objects that are not entities. The module now reads the same fields with checked reads and skips whatever it cannot read. The outline map and the probes use the same checked reader.

### Notes
- Restart the game after installing: the game module changed. The app is unchanged since Update 101.

## 1.50.1 - 2026-11-22 (Update 101)

### New
- Research build: new button "List objects within 25 units" (Character Utilities > Assists > Walkability probe). It writes /tmp/gdc-navobj.txt, listing every object around the character with class name, footprint and distance. Purpose: find out which class the burning piles are, because the orange obstacle boxes of Update 100 did not show them.

### Changed
- The module log (/tmp/gdcompanion-ext.log, a line every 5 s in outline mode) now also says how many obstacle boxes were found.

### Notes
- Restart the game after installing: the game module changed.

## 1.50.0 - 2026-11-22 (Update 100)

### New
- Obstacles in the outline map: the footprints of destructibles, fixed items, containers and doors near the character (x/z extent of their bounding box) are drawn as orange boxes, refreshed every 1.5 s. Objects smaller than 0.8 units are left out.
- Reason: the large obstacle in front of the bridge (the burning pile) is not in the level's saved navigation mesh; the game adds such objects to its path finder while the level runs.

### Notes
- Restart the game after installing: the game module changed. The app is unchanged since Update 97. The silver-ring fix of Update 99 is included.

### Known problems
- It is not checked which of these objects really block the way, so some boxes may surround things that can be walked through.

## 1.49.3 - 2026-11-22 (Update 99)

### Fixed
- In outline mode (third N mode) the silver ring around the minimap is now moved away, as in the bigger-minimap mode, and comes back with N. Mode changes 1 to 2 to 3 to 1 and back are handled; the window size is restored when leaving.

### Notes
- Restart the game after installing: the game module changed. The app is unchanged since Update 97.

### Known problems
- Houses, fences and other blockers are not outlined yet; the navigation data of the Lower Crossing area was requested for investigation.

## 1.49.2 - 2026-11-22 (Update 98)

### Fixed
- The outline map went wrong after a region change. The character stores its position relative to its region. In Devil's Crossing the region offset is 0, so the module could not tell "relative" from "world" when searching for the position there, chose "world", and in every other region used the small relative numbers as world coordinates (which are the coordinates of Devil's Crossing). The relative reading is now chosen, so the position is region offset + stored position everywhere.

### Changed
- While mode 3 is on, the module log (/tmp/gdcompanion-ext.log) gets a line every 5 seconds: where the module thinks the character is, the region offset, and for how many levels it has a mesh.

### Notes
- Restart the game after installing: the game module changed. The app is unchanged since Update 97. Press Apply again after installing (Apply recalibrates the position), then N twice.

## 1.49.1 - 2026-11-22 (Update 97)

### Fixed
- The character did not move in the outline map, and the map did not change after leaving Devil's Crossing. The map centre was taken from the minimap window, which stops updating while the minimap is not drawn (mode 3). The module now reads the character's position from the character itself every frame, finding where it is stored by comparing with the position the app gives at Apply. If that fails, the status line under the sliders says "Character position: ...".

### Changed
- The outline now covers the level the character stands in and its connected neighbour levels (up to 9), so the map continues past a level's edge and follows the character across.

### Notes
- Restart the game after installing. After installing, tick the box and press Apply again, then press N twice.

### Known problems
- Fog of war is still missing (unexplored parts are drawn too), and the direction of the map was not yet checked against the game's minimap.

## 1.49.0 - 2026-11-22 (Update 96)

### New
- Outline map as a third minimap mode. In Character Utilities > Assists > "Switch the minimap with key N" there is a new tick box "Outline map as a third mode" with the sliders Outline opacity (default 60 %), Outline scale (6 px per world unit) and Outline radius (60 units). With the box ticked and Apply pressed, N cycles: normal minimap, more area, outline map.
- The outline map replaces the minimap with lines at the edges of the walkable areas, drawn around the centre of the screen. It has no window, is not clickable, and the character is marked.
- The navigation data of a level was found to be a Recast-style tile cache: 32 x 32 unit tiles, 128 x 128 cells of 0.25 units, one byte per cell for height, area and connections; area 0 means not walkable.

### Changed
- The game module is now built without C++ exceptions (smaller, as before).

### Notes
- Restart the game after installing: the game module changed.

### Known problems
- Only the level the character stands in is known; the lines end at its edge (128 x 128 units).
- Fog of war is not applied: unexplored parts are drawn too.
- The direction of the map follows the game's minimap camera; it was not checked against the game's minimap. If nothing appears, the module log /tmp/gdcompanion-ext.log tells whether the mesh was read.

## 1.48.4 - 2026-11-22 (Update 95)

### New
- Research build: the walkability probe now writes the level's saved navigation mesh (the data the game finds paths with) to /tmp/gdc-navdata.bin and notes this in /tmp/gdc-navprobe.txt.

### Notes
- The open-world terrain object is not the class the probe expected (the game's runtime terrain is a sibling of Terrain with unexported methods), so reading the grid stops there; this is why the mesh dump was added.
- Restart the game after installing: the game module changed.

## 1.48.3 - 2026-11-22 (Update 94)

### Changed
- Research build: in the open world the walkability probe stopped with "this level has no open-area Terrain". The probe now reads the real class name of the level's terrain object from the game's type information, prints it in the message and in /tmp/gdc-navprobe.txt, and accepts the object if it is a Terrain.

### Notes
- Restart the game after installing: the game module changed. The app is unchanged.

## 1.48.2 - 2026-11-22 (Update 93)

### New
- Research build: Character Utilities > Assists has a new card "Walkability probe" with a button "Run probe". The game module reads the engine's walkable/blocked grid around the character (only exported engine functions, every pointer checked first) and writes it as text to /tmp/gdc-navprobe.txt. It changes nothing in the game.

### Notes
- Restart the game after installing: the game module changed.

## 1.48.1 - 2026-11-22 (Update 92)

### Changed
- In more-area mode (mode 2 of the minimap key N) the silver ring around the minimap (two bitmap widgets inside the minimap window) is moved off the screen. It comes back when N is pressed again (the game's own size function restores it).
- New defaults: More area 2.0 x, Window size 1.7 x. The app keeps the last values only while it is running.

### Notes
- Restart the game after installing: the game module changed.

## 1.48.0 - 2026-11-22 (Update 91)

### New
- Character Utilities > Assists > "Switch the minimap with key N": new slider "Window size" (1.0 to 2.5, default 1.5). In mode 2 the minimap window grows to the left and downwards (right edge and top stay) and shows "More area" times the world.
- The window is resized with the game's own functions (the ones the game calls when it sets the minimap up), called from the minimap's drawing call. N back (or unticking the box, or disconnecting) puts size and position back.

### Notes
- Restart the game after installing (the game module changed).

### Known problems
- The frame picture around the minimap is a separate game graphic and does not grow with the window.

## 1.47.0 - 2026-11-22 (Update 90)

### New
- Character Utilities > Assists: new card "Switch the minimap with key N (experimental)". Tick it, set "More area" (default 2.0 x) and press Apply. In the game, N switches between the normal minimap and the same minimap (same window size) showing 2.0 x the area around the player. N is only used while the box is ticked.
- How it works: the minimap window keeps its zoom in one place; the module writes base zoom times the factor there before each drawing (the same numbers MegaMiniMapMod changes, but live and switchable).

### Known problems
- Not built yet: the outline map (third mode) and a bigger window.

### Notes
- Restart the game after installing (the game module changed).

## 1.46.0 - 2026-11-22 (Update 89)

### New
- Character Utilities > Assists > "Map opacity (experimental)": a second slider "Big map (M)" sets the opacity the big map is drawn with (the game's own value is 100 %). Apply, then open the big map (M). The "Minimap" slider works as in Update 88.
- How it works: the map window keeps its drawing opacity at one place; the module writes the chosen value there before each drawing of the big map (it starts the map hook for that). Back to 100 % puts the game's value back; disconnecting does it too.

### Notes
- Restart the game after installing (the game module changed).

## 1.45.0 - 2026-11-22 (Update 88)

### New
- Character Utilities > Assists: new card "Map opacity (experimental)" with a slider from 5 to 100 %, Apply and Back to 65 %. Needs a loaded character (connect first). After Apply, open the big map (M) again.

### Changed
- When disconnecting, the game's own value (65 %) is put back.
- The script mapalpha.sh of Update 87 is not needed any more; it only worked after something had started the game module (any switch on the Assists page does that), which is why it said "connection refused" before.

### Notes
- Restart the game only if it was not already restarted for Update 87 (the game module is the one of Update 87).

## 1.44.4 - 2026-11-22 (Update 87)

### New
- Research build: map opacity probe. New command line script scripts/mapalpha.sh: `./mapalpha.sh ?` shows what the module found; `./mapalpha.sh 0.3` sets the opacity of the game's floating map (the game's own value is 0.65); then the big map (M) is opened or re-opened. If the map does not get fainter the script prints the numbers it found.

### Notes
- Restart the game after installing (the game module changed). The app is unchanged since Update 86. Nothing else changes.

## 1.44.3 - 2026-11-22 (Update 86)

### Fixed
- Left menu: every entry has the same fixed icon column, so the text no longer depends on how wide a symbol font draws the icon (cut-off "Character Utilities" / "Checklist" and the short gap at "Builds").
- Window buttons (minimize, maximize, close): the symbols were not drawn at all; they are now drawn as lines and also show the right icon when the window is maximized.

### Notes
- Cosmetic update. The game module is unchanged since Update 81.

### Known problems
- Not checked on a screen by the author of the update; the left menu and the three window buttons were still to be looked at.

## 1.44.2 - 2026-11-22 (Update 85)

### New
- Settings > General > Character Backups: new button "Delete Selected" (asks first; deletes only a backup that the list shows, never the character).

### Changed
- Opening the app (and the Settings page) now starts on the first tab: Database > Blueprint Catalog, Settings > Compatibility.
- "Where It Drops" is now called "Drop Catalog" (tab order: Blueprint Catalog, Drop Catalog, Item Catalog, Monster Catalog, Pet Catalog).
- The left menu is alphabetical: Builds, Character Utilities, Checklist, Database, Mods (experimental), Navigation, Settings.

### Notes
- The game module is unchanged since Update 81.

## 1.44.1 - 2026-11-22 (Update 84)

### Fixed
- The place names of Update 83 did not show: they need a rebuilt catalog, and the instruction "Rebuild Catalog" named a button that does not exist (it is "Force Refresh Data" in Settings > General). The app now rebuilds a catalog of an older version by itself at the next start (it takes a while, like the first start), so nothing has to be pressed. Texts and notes now name the right button.

### Changed
- Checklist: the state filter fits the tab. Devotion Shrines: All / Restored / Found only / Missing. Blueprints: All / Learned / Missing. One-Shot Chests: All / Opened / Missing. Rift Gates: All / Activated / Missing. Lore Notes: All / Found / Missing.

### Notes
- The catalog is rebuilt once at the first start after this update. The game module is unchanged since Update 81.

## 1.44.0 - 2026-11-22 (Update 83)

### New
- Checklist > Rift Gates shows the zone of each gate (for example "Devil's Crossing") instead of the record and level ids.
- Checklist > Devotion Shrines shows the shrine name (for example "Port Valbury") with the zone in brackets when it differs, e.g. "The Hidden Path (Lower Crossing)".

### Notes
- The names come from the catalog. Open Settings > General and rebuild the catalog once after installing; until then the old id labels are shown, with a note. (Update 84 corrects the button name and rebuilds automatically.)
- The game module is unchanged since Update 81.

## 1.43.3 - 2026-11-22 (Update 82)

### Changed
- Left menu tidy-up: it now has 7 entries: Database, Builds, Navigation, Character Utilities, Checklist, Mods, Settings.
- Database (tabs): Blueprint Catalog, Item Catalog, Monster Catalog, Pet Catalog, Where It Drops. Builds (tabs): Builds, Spawn Profiles.
- Checklist: tabs Blueprints, Devotion Shrines, Lore Notes, One-Shot Chests, Quests, Rift Gates (instead of the drop-down; Quests moved in).
- Character Utilities: tabs Assists, Mastery Respec, Quest-Token Inspector, Resources (Blueprints moved to Database). Settings: tabs Compatibility, General.
- Item Catalog: the checkbox "Show where it drops" is gone; the details always show "Dropped by" with up to 8 monster names (no chests or pools). A click on a name opens Where It Drops on that monster.

### Notes
- The game module is unchanged since Update 81.

### Known problems
- Place names instead of ids in the Checklist (Rift Gates, Devotion Shrines) are not in this package yet.

## 1.43.2 - 2026-11-22 (Update 81)

### Changed
- The outline switch writes a line into the module log (/tmp/gdcompanion-ext.log) if more than 40000 objects would need an outline and the rest get none.
- The fix of Update 80 stays: the outline follows through areas and caves.

### Notes
- Restart the game after installing (the game module changed).

## 1.43.1 - 2026-11-22 (Update 80)

### Fixed
- The outline switch worked only in the first level entered: after walking into the next area nothing was outlined, and switching it on again said "The game's object list could not be read". Cause: the game's object list function appends to the list it is given, and the module did not empty it between calls, so old entries piled up and crowded out the new area. The list is now emptied, and it may hold far more objects (40000 instead of 4000).

### Notes
- Restart the game after installing (the game module changed).

## 1.43.0 - 2026-11-22 (Update 79)

### New
- Gameplay Assists page: new switch "Show destroyable and openable objects (outline, experimental)". Crates, barrels, jugs, chests, stumps and breakable stone walls get the outline the game shows on hover, without hovering. Start or load a game first. The F9 key of the test versions is gone; the switch replaces it.

### Changed
- Safer than the test versions: the object list is read again whenever the game adds or removes objects, the list memory is reused instead of leaking, nothing is called on an object that is gone, and switching off (or disconnecting, or closing the Companion) puts the outlines back.
- F8 still records 25 s of changes for research (log /tmp/gdc-hover.log); it is read-only.

### Notes
- Restart the game after installing (the game module changed).

## 1.42.10 - 2026-11-22 (Update 78)

### Changed
- Research build, outline experiment (fourth try). F9 (outline always on): the list of objects is read every 3 s instead of every 8 s, and every second the outline is switched on again for every object, also where the game still shows the byte as set (objects whose graphics were rebuilt while walking kept the byte but lost the outline). It stays on for 10 minutes (F9 again switches it off).

### Known problems
- Every list read leaves a small block of memory behind in the game (about 0.4 MB per read); it should not be left on for hours.

### Notes
- Only the game module GDCompanionExt.dll changed. Restart the game after installing.

## 1.42.9 - 2026-11-22 (Update 77)

### Changed
- Research build, outline experiment (third try). Update 76 skipped every object, because the game's table points to a small jump entry, not straight to the engine function. F9 now follows that jump (read only) and then calls the engine's outline function as described in Update 76. The last lines of /tmp/gdcompanion-ext.log after pressing F9 show "called on N objects".

### Notes
- Only the game module GDCompanionExt.dll changed. Restart the game after installing.

## 1.42.8 - 2026-11-22 (Update 76)

### Changed
- Research build, outline experiment (second try). F9 now calls the game's own function that switches an object's outline on (the same one the game calls on hover) for the objects around, instead of only writing the byte (which showed nothing in Update 75). It does this only for objects where the function is exactly the engine's, and switches itself off after 120 s; F9 again switches it off at once. The first line of /tmp/gdcompanion-ext.log after pressing F9 tells how many objects it called and how many it skipped.
- F8 recorder: the highlight/outline changes now have their own list, so the log cannot fill up with other bytes.

### Notes
- Only the game module GDCompanionExt.dll changed. Restart the game after installing.

## 1.42.7 - 2026-11-22 (Update 75)

### New
- Research build, outline experiment (first try). F9 switches "outline always on" on or off for the stone walls, chests, stumps, jugs and similar objects around. It only writes one byte per object, switches itself off after 120 s, and F9 again switches it off at once. The result of the attempt is written to /tmp/gdcompanion-ext.log.

### Changed
- F8 recorder now lists every change of the highlight/outline byte first in /tmp/gdc-hover.log and no longer fills the log with noisy bytes.

### Notes
- Only the game module GDCompanionExt.dll changed. Restart the game after installing.

## 1.42.6 - 2026-11-22 (Update 74)

### Fixed
- Mods page: pressing Unload several times in a row (while the confirm dialog or the first unload was still running) no longer starts a second unload, which closed the game.

### Notes
- The game module is the one of Update 73 (hover recorder, F8). Restart the game after installing.

## 1.42.5 - 2026-11-22 (Update 73)

### New
- Research build: hover recorder (research for an outline feature). In the game, F8 starts a recording of 25 seconds (one high beep when it starts; a low beep means it could not start). Moving the mouse over a wall, chest, stump or pile and away again, one after the other with pauses, records what changes. After 25 s two short beeps; the result is in /tmp/gdc-hover.log (and a short line in /tmp/gdcompanion-ext.log). No Alt-Tab or terminal needed.
- It reads the live object list of the game once and then only reads memory. Nothing is written into the game.

### Notes
- Only the game module GDCompanionExt.dll changed. Restart the game after installing.

## 1.42.4 - 2026-11-22 (Update 72)

### New
- Research build: hover probe v2 (research for an outline feature). Only the game module changed: HLDIFF now also lists, on every call, all scanned objects that carry the highlight or outline byte (FLAGS lines) and objects that are gone. Read-only.

### Notes
- Restart the game after installing.

## 1.42.3 - 2026-11-21 (Update 71)

### Fixed
- The tooltips of "Compare with Character" and "Create Spawn Profile from the Gear" now open below the button instead of under the mouse pointer, so they no longer flicker when the mouse moves over the button.

### Notes
- Game module unchanged from Update 70 (hover probe); no further restart is needed if the game was already restarted after Update 70.

## 1.42.2 - 2026-11-21 (Update 70)

### New
- Research build: hover probe for objects (research for a highlight feature). The game module GDCompanionExt.dll has two new read-only commands, HLSCAN <Class> and HLDIFF, on the control port 127.0.0.1:27632 (script hlprobe.sh, separate download). HLSCAN keeps a copy of the objects of a class (Destructible, FixedItemContainer, FixedItemBlastContainer, FixedItem); HLDIFF lists which bytes of which object changed, so the object under the mouse shows what the game sets when hovering it. Nothing is hooked or written.

### Notes
- App files unchanged. Restart the game after installing (the new module is loaded together with the game; an old one stays in memory until then).

## 1.42.1 - 2026-11-21 (Update 69)

### Fixed
- Builds: the error "The build could not be loaded: The format of value '· test68' is invalid." is fixed. The app sent its version text as the HTTP User-Agent, and the text contained a space and a middle dot, which the HTTP client rejects. It now sends "GDCompanion/2.3.94 (Linux build test69)".
- Mods: the note "Unique Tab and GrimCompare were run together .. and worked" now appears as soon as both plugins are loaded (before, it was only refreshed by the Refresh button).

### Notes
- App files changed; nothing else.

## 1.42.0 - 2026-11-21 (Update 68)

### New
- Builds page: after loading a Grim Tools build, pick a saved character and press "Compare with Character". The Companion reads the character's saved file (the game writes it when saving or leaving to the menu) and shows level, base attributes, every gear slot (item, component, augment), the skills with their points and the devotion stars. Markers: [=] matches, [~] differs, [-] the build has it and the character does not, [+] the character has it and the build does not.

### Notes
- Skills and devotion need skill names in the catalog: press Rebuild Catalog in Settings once (about 1-2 minutes). Without it the page says so and compares everything else.
- App files changed; nothing else.

### Known problems
- The attributes are the base values points were put into, without gear. The ascended affix of an item and the exact affixes of rare items are shown for the character's item but not compared.

## 1.41.0 - 2026-11-21 (Update 67)

### New
- Builds page: enter the link of a Grim Tools build (https://www.grimtools.com/calc/...) and press Load Build. The Companion loads the build and the item names from grimtools.com (the first time also the item database, about 10 MB, kept on the PC) and lists class, level, attributes, gear (with component, augment and ascended affix), skills and devotion. It says which gear items it found in the item catalog.
- "Create Spawn Profile from the Gear" puts the gear (with components and augments) into a new spawn profile.

### Notes
- The Companion identifies itself as GDCompanion and sends only the link that was entered. If Grim Tools refuses or changes its page, the page shows a readable message.
- App files changed; nothing else.

### Known problems
- The comparison with a character (what is already owned, what is missing) is not in this version.

## 1.40.0 - 2026-11-21 (Update 66)

### New
- Monsters page: every monster type of the game data (bosses, heroes, champions, common) with a search box and a group filter. Selecting one shows the items its loot tables can produce, best classification first, with a filter. This is the reverse of Where It Drops. Uses the existing catalog.
- Pets page: the pet-summoning skills of the masteries, devotion and items: the pets, how many can be out at the same time per skill level, how long they stay, cooldown, resistances of the strongest pet and its skills.

### Notes
- The Pets page needs a catalog built with this version: the page says so and Rebuild Catalog in Settings is pressed once (about 1-2 minutes). The old catalog keeps working for everything else until then.
- Not in these pages (the game computes it from skill level and equipment): life, damage and speed of monsters and pets.
- App files changed; nothing else.

## 1.39.1 - 2026-11-20 (Update 65)

### Fixed
- Mods page: a plugin that answered "still loaded" to Unload (GrimCompare pins itself) could be unloaded a second time, and the second click closed the game. The page now tells the user to restart Grim Dawn instead.

### New
- Mods page: new warning when plugins are loaded or ticked Auto together. Unique Tab plus GrimCompare are marked as tested; any other combination is reported as untested. Two copies of one plugin name (x64 and compat) are reported too. The app cannot see which game functions a plugin hooks, so this is a table of what was tried, not a detection.

### Notes
- App files changed; nothing else. No game restart needed.

## 1.39.0 - 2026-11-20 (Update 64)

### New
- Spawn Profiles can be exported and imported. "Export..." writes the selected profile to a file (*.gdc-profile.json); "Import..." reads such a file. The file is checked before it is used; items that are not in the catalog are reported first.
- A ready profile for a Ritualist with maximum pet damage (level 37) was provided separately (ritualist-pet-damage-lv37.gdc-profile.json).

### Notes
- App files changed; nothing else. No game restart needed.

## 1.38.1 - 2026-11-20 (Update 63)

### Fixed
- Checklist rift gates: Update 62 showed all 72 as found. The block in the save has three lists; the first two hold all gates of the game, the third holds the gates the character has activated (checked on three saves: 5, 6 and 3 gates).

### Notes
- App files changed; nothing else. No game restart needed.

## 1.38.0 - 2026-11-20 (Update 62)

### New
- The Checklist page now also shows the rift gates: the 72 gates of the game (from the index of the game maps) against the rift gate list of a saved character. Choose "Rift gates" (no difficulty). A gate counts as found when its id is in the rift gate list of the character file.

### Notes
- Checked on three saves: one character had 3 gates, two had all 72. (Corrected in Update 63.)
- App files changed; nothing else. No game restart needed.

## 1.37.0 - 2026-11-20 (Update 61)

### New
- The Checklist page now also shows the blueprints: learned formulas, read from formulas.gst (softcore) or formulas.gsh (hardcore) in the main save folder (next to the folders main and user).
- Choose "Blueprints" (no difficulty). The formulas are shared by all characters of that kind (hardcore or softcore); the app picks the file by the hardcore flag of the character.

### Notes
- Open Item Catalog once first. The game has about 1040 blueprint records (with randomised and special ones); other sites count fewer (677), so 100 % is not the goal.
- App files changed; nothing else. No game restart needed.

## 1.36.0 - 2026-11-20 (Update 60)

### New
- The Checklist page now also shows the one-shot chests: choose "One-shot chests" and the difficulty. A chest counts as opened when its quest token DUNGEONCHEST.. is set in the quest file of that difficulty (the game sets it when the chest is opened; seen in two saves).

### Changed
- Shrine texts are final: the first list of the save is the done ones (ruined shrine restored, desecrated shrine cleansed), the second the found ones (confirmed on one character).

### Notes
- The chest names are made from the token names (the game has no readable names for them), so they differ from other sites, and the list (about 51, with the expansions) may contain chests that other lists do not count.
- App files changed; nothing else. No game restart needed.

## 1.35.0 - 2026-11-20 (Update 59)

### New
- The Checklist page now also shows the devotion shrines: choose "Devotion shrines" and the difficulty. The shrines come from the index of the game maps (67 in the game), the state from the shrine lists of the character file.

### Notes
- Open Item Catalog once first (for the lore notes); the shrines are read from the game maps (a few seconds). App files changed; nothing else. No game restart needed.

### Known problems
- Which of the two lists in the save means "restored" and which "found" is a guess so far (the first list is shown as restored, the second as found).

## 1.34.0 - 2026-11-20 (Update 58)

### New
- Research build: command line option `./GDCompanion --dump-map-index map-index` writes the raw index of the compiled world map of every Levels.arc into a folder (index-resources.bin, index-gdx1.bin, ...). The tables of shrines, chests and other map objects with their ids are in there. No window, changes nothing.

### Notes
- App files changed; nothing else. The option is run in the app folder after the update.

## 1.33.1 - 2026-11-20 (Update 57)

### Fixed
- `--find-ids` failed on the Fangs of Asterkarn map (larger than 2 GB) with "The file is too long". The maps are now read in blocks.

### Notes
- App files changed; nothing else.

## 1.33.0 - 2026-11-20 (Update 56)

### New
- Research build: command line option `./GDCompanion --find-ids <hex ids separated by commas> <file>` searches the compiled world maps of the game for 16-byte ids and writes where they occur. No window, changes nothing. Used to find out how the shrine ids of a save file are formed.

### Notes
- App files changed; nothing else. The search takes a few minutes.

## 1.32.0 - 2026-11-20 (Update 55)

### New
- Research build: command line option `./GDCompanion --dump-collectibles collectibles.tsv` writes the placements of devotion shrines, one-shot chests and lore notes of the game maps with their entity ids. No window, changes nothing. Needed for the shrine and chest checklist.

### Notes
- App files changed; nothing else. The option is run in the app folder (about a minute).

## 1.31.0 - 2026-11-20 (Update 54)

### New
- Research build: command line option `./GDCompanion --dump-levels levels.tsv` writes the level table of the game maps (level ids and shrine records). No window, changes nothing. Needed to read shrines in the checklist.

### Notes
- App files changed; nothing else. After the update the option is run in the app folder (takes about a minute).

## 1.30.0 - 2026-11-20 (Update 53)

### New
- New page "Checklist (lore notes)": compares the lore notes of the game with those a saved character has found (read from player.gdc).
- Open Item Catalog once (so the catalog is loaded), then open the Checklist page; choose the character; filter Found / Missing; search. Press Refresh after playing.
- Nothing is written to the save. The game does not have to run.

### Notes
- App files changed; the game module and the Wine helper are the same as before. No game restart needed.

### Known problems
- Compared with one real save only (its 7 lore notes matched). Blueprints, shrines and chests follow later.

## 1.29.0 - 2026-11-20 (Update 52)

### New
- New page "Quests (progress)": reads the quest file (quests.gdd) of a saved character and shows every quest as done, in progress or not started, with its tasks.
- Choose the character and the difficulty, filter by kind or state, search, and select a quest to see its tasks. Press Refresh after playing.
- Nothing is written to the save. The game does not have to run.

### Notes
- App files changed; the game module and the Wine helper are the same as in Update 51. No game restart needed.

### Known problems
- Compared with one real save only (done and in-progress tasks matched the tokens of that save); a wrong state may occur.

## 1.28.5 - 2026-11-19 (Update 51)

### Fixed
- Update 50 could not load any plugin on the Mods page: its link folder had been moved out of /tmp and the Steam container does not see the new place. The link folder is in /tmp again, its name now carries the user name, and a pre-existing real folder or file of that name is refused.

### Notes
- Restart the app. The game module is the same as in Update 50 (no game restart needed if it was already loaded with Update 50). The audit fixes of Update 50 are included.

## 1.28.4 - 2026-11-19 (Update 50)

### Fixed
- Bridge connection: a failed probe no longer wipes the process id; a timed-out command no longer shifts the next replies (double spawns); Unload waits long enough for the bridge. The debug log is off unless GDC_BRIDGE_LOG=1.
- Game module (GDCompanionExt.dll): a failed undo after a partial Perfect Rolls patch keeps the module loaded and retries; restores of pets, rolls and the map check that the hook is still the module's own; unload waits for threads still inside the hooks; map pins are parsed outside the render lock; fewer reads per roll.
- Mods page: path-exact "loaded" state; Load, Unload and automatic loading cannot run at the same time; Unload is refused when it cannot tell that the game is in the main menu; a crashed or hung game is no longer treated as a harmless failure; the link folder lives in the private runtime directory.
- Backups: the moved-aside folder of a restore starts with a dot (the game never takes it for a character); a failed roll-back says where the character is; the token backup never skips silently.
- Settings: a read error no longer lets the next save overwrite a good settings.json; null entries no longer crash the start.
- Catalog: private work folder per rebuild, the Proton version recorded for the game is used, no fixed library paths. Affix levels with decimals are read correctly after the next catalog rebuild.
- Updater: Ctrl-C during an install restores the old files; a bridge is not installed when the game build cannot be read (use --game or --force); --rollback keeps the current updater (--with-updater restores the old one) and removes files the update added; the list next to a bundle wins over the bundle's own; looking at a wrong folder creates nothing; two runs at once are refused.

### Notes
- Audit fixes. Rebuild the catalog once (Settings > Force Refresh Data) to get correct affix levels with decimals.
- Not in this zip: the Wine helper (GrimDawnWineHelper.exe, relay fixes) comes with the full package r35 only.
- Restart the app, then restart Grim Dawn (the game module is new).

## 1.28.3 - 2026-11-19 (Update 49)

### Changed
- The updater is hardened: every file is written atomically, a failed install is rolled back, DLLs are checked to be real, a package number far above the installed one is refused without --force, bad packages are reported instead of stopping the run, a dry run changes nothing. If updates/SHA256SUMS exists, listed packages must match it.
- Texts: the Mods page says that Unload exists; the backup texts mention quest token changes.
- Docs (README, user guide, developer guide, Linux readme) now describe the Linux fork, the Mods page, Perfect Rolls, filters and backups.

### New
- Updater option --rollback <backup folder>.

### Notes
- No catalog rebuild. App files changed; the game module is the same as in Update 48.
- The updater inside this zip is the new one; the update that installs it is still run by the old updater.

## 1.28.2 - 2026-11-19 (Update 48)

### Fixed
- Backups made before Update 47 for characters with special characters in the name are still found and can be restored.
- Mods page: plugins are recognised as loaded also when the game folder is reached through a symbolic link; closing the companion right after an automatic load no longer switches Auto off; a connect during a running auto-load is queued instead of dropped.
- Backup check ignores symbolic links and also compares file times; the restore staging folder is hidden from the game's character list.
- Game module: SHUTDOWN refuses to unload when something else hooked the map table slot after the module; the stack check reads page by page.

### Notes
- Fixes found by the review of Update 47. No catalog rebuild. App files and the game module changed; restart the game after this update.

## 1.28.1 - 2026-11-19 (Update 47)

### Fixed
- Backup: the copy is made in a staging folder, compared with the source and only then kept; a save that changes during the copy is retried; two backups in the same second no longer mix; running out of disk space gives a clear message instead of a half copy.
- Restore: refuses while Grim Dawn is running at all (also after the companion disconnected); copies the backup next to the save first, then swaps; if a step fails the old state is put back; a forged origin.txt is refused.
- Mods page: automatic loading no longer forgets a crashed plugin when the next one starts, cannot run twice at once and stops when the game ends; plugin detection is exact (x64 and compat variants with the same name, spaces in the path); settings are saved one after another.
- Game module: SHUTDOWN reports a failed restore of pets, rolls or map instead of unloading; unloading also checks the stacks of game threads; the control port cannot be held longer than 4 s by a slow sender; map pin addresses must lie in a real readable, non-discardable section.

### Changed
- Quest token changes now make a backup first (of the character played last).
- Mods page: plugin names with spaces are refused with a clear message.

### Notes
- Audit fixes. No catalog rebuild. App files and the game module changed; restart the game after this update.

## 1.28.0 - 2026-11-19 (Update 46)

### New
- Mods page: new button "Unload" removes the selected plugin from the running game again (FreeLibrary inside the game, done by the game module).
- Unload refuses while a character is loaded: go to the main menu first ("Exit to Main Menu", do not quit Grim Dawn). A warning is shown before unloading: not every plugin removes its hooks cleanly; if the game crashes afterwards, that plugin does not support unloading and the game should be restarted instead.
- Nothing is deleted by Unload; the plugin can be loaded again at any time. If Auto is ticked for it, it is loaded again the next time the companion connects.
- Unique Tab writes "unique-tab unloaded" into its log when it is unloaded properly.

### Notes
- No catalog rebuild. App files and the game module changed; restart the game after this update.

## 1.27.0 - 2026-11-19 (Update 45)

### New
- Mods list: every plugin has an "Auto" checkbox. Ticked plugins are loaded into the game automatically every time the companion connects (a few seconds after the game started when "Connect automatically" is on). Optional: nothing loads automatically unless ticked; the ticks are remembered.
- The list shows live which plugins are in the running game (updates every 4 seconds while the page is open).
- Warnings for a dinput8.dll/winmm.dll loader in the same folder (the plugin would be loaded twice) and for Automap, marked as not supported under Proton (it needs vertdll.dll).
- Crash guard: if the game goes down while a plugin is being loaded automatically, that plugin is not loaded automatically the next time (Auto is switched off for it and a message says so). Load it by hand once and tick Auto again if it works.

### Notes
- Unique Tab needs the native Visual C++ runtime in the game's Proton prefix (`protontricks 219990 vcrun2022`); without it the game crashes when the plugin is loaded.
- Only the two app DLLs changed. Install with the updater, restart the app. No catalog rebuild.

## 1.26.0 - 2026-11-19 (Update 44)

### New
- Sidebar entry "Mods (experimental)". It lists the plugin files (.asi) found in the x64 and compat folder of the game (and their scripts subfolders) and can load one into the running game by its real path ("Load now"), without the plugin loader (dinput8.dll) and without a Steam launch option. After loading, the page shows whether the plugin is in the game's memory and the last lines of the plugin's own log.

### Notes
- Use this instead of a loader, not together with it (two loaders load every plugin twice). Remove any dinput8.dll/winmm.dll loader from that folder.
- Suggested use: put the .asi into the game's x64 (or compat) folder, start the game, wait for the main menu, open Mods (experimental), Refresh, select the plugin, Load now.
- Only the two app DLLs changed; the game module is the one from Updates 42/43. Install with the updater, restart the app (the game does not need a restart). No catalog rebuild.

### Known problems
- A plugin that expects to start with the game may not work when loaded late.
- Automap is not supported: it needs vertdll.dll, which Proton does not have.

## 1.25.2 - 2026-11-19 (Update 43)

### Fixed
- The game module checks the numbers of the map-pin command (table and render address must lie in the right sections of the game executable) instead of trusting them; a wrong value gives an error message instead of a crash.
- A second copy of the module that finds the control port already taken unloads itself instead of staying loaded without a server.
- The control connection has a send timeout, so a client that never reads cannot block the module for long.
- The Wine helper (GrimDawnWineHelper.exe) reports a failure when loading takes longer than 15 seconds.

### New
- The sidebar shows the build, e.g. the update number the updater recorded next to the version.

### Notes
- The Wine helper fix is only in the full package (r31), not in this update zip.
- App files and game module changed. Install with the updater, restart the game and the app. No catalog rebuild.

## 1.25.1 - 2026-11-19 (Update 42)

### Fixed
- Unloading the module (Disconnect, closing the app) now waits until no game thread is still running inside it; if one is, the module stays loaded and keeps working and the next Disconnect tries again. Before, it could unload under a running thread.
- When connecting while the module is still loaded in the game (the app was closed or crashed without unloading it), the switches "Pets invincible" and "Perfect Rolls" now show their real state instead of "off".
- settings.json is written atomically (temp file, then replace). A damaged settings.json is kept as settings.json.bad-<date> before the defaults are used.

### Notes
- Hardening update; app files and the game module changed. Install with the updater, restart the game and the app. No catalog rebuild.

## 1.25.0 - 2026-11-19 (Update 41)

### New
- Items page: search box above the Prefix list and above the Suffix list. Type one or more words (name, effect text, rarity or an exact level); every word must match. The chosen entry always stays in the list.
- Items page filter "Can take: [ ] Prefix [ ] Suffix": Prefix shows only items that can receive a prefix, Suffix only those that can receive a suffix, both items that can take both; off = all items. It works together with the other filters and Lvl from / Lvl to.

### Changed
- "Show where it drops" on the Items page is now off by default; tick it per item to see the drop text.

### Notes
- App files changed (GDCompanion.dll, GrimDawnCompanion.Core.dll); the game module is the one from Update 40 (Perfect Rolls unchanged). Install with the updater, restart the app (the game does not need a restart). No catalog rebuild.

## 1.24.4 - 2026-11-19 (Update 40)

### Fixed
- Perfect Rolls: damage conversion percentages (e.g. "x% Physical Damage converted to Cold Damage [11-19]") were still rolled normally. Items keep conversions in their own store whose jitter function is separate from the attribute classes; it is now redirected to the game's own maximum twin (one more function, 14 in total).
- Expected result: the conversion shows the top of its range (e.g. 19 on the Frostborn wand, 12 on the Gildam Arcanum pendant), every time. In "Show how often each part was used", a new line "ConversionStore::Jitter" should have a count above 0.

### Notes
- Only GDCompanionExt.dll changed. Install with the updater (zip into updates/), restart the game and the app. No catalog rebuild.
- If the game crashes or the new line stays at 0, switch Perfect Rolls off.

## 1.24.3 - 2026-11-19 (Update 39)

### Fixed
- Perfect Rolls: health and offensive ability were not at maximum because the game rolls those item stats through a second function (Jitter) that is called directly from the prefix/suffix tables, not only through AddJitter. Three more functions (character, skill and damage Jitter) are now redirected. Expected for the Subjugator's Ritual Wand of Bestial Rage: health 64 and offensive ability 17.

### Changed
- Safer patching: all game threads are paused while the code is changed, and nothing is written if a thread is inside a patched function. The patch also checks the Game.dll build (size and build stamp) and refuses on any other build.
- Shutdown: if the patch cannot be removed, the module stays loaded instead of unloading.

### Notes
- Only GDCompanionExt.dll changed. Install with the updater, restart the game and the app. No catalog rebuild.

## 1.24.2 - 2026-11-18 (Update 38)

### New
- Research build: the button "Show how often each part was used" now also lists the last calls: which part, the percent it was given (a maximum of 28 percent is expected for the Bestial Rage suffix), and the first value before and after.

### Notes
- Found in testing: damage values were at their maximum, but health (51 of 36-64) and offensive ability (14 of 11-17) were not, although the character-stat function was called 4 times. So the function runs but delivers too little.
- Install with the updater, restart the game and the app. No catalog rebuild.

## 1.24.1 - 2026-11-18 (Update 37)

### New
- Research build: Assists page > Perfect Rolls: button "Show how often each part was used". It lists the ten game functions that roll item stats (character, damage, defense, skill values) and how often each was called since Perfect Rolls was switched on. Purpose: find out why health and offensive ability were not at their maximum (0 for CharAttribute would mean those stats are not rolled by that part).
- Internally every patched function now jumps through a small counting trampoline (placed near Game.dll) to the game's own maximum function; behaviour for the stats that already worked is the same.

### Notes
- Install with the updater, restart the game and the app. No catalog rebuild.

## 1.24.0 - 2026-11-18 (Update 36)

### New
- Assists page: switch "Perfect Rolls: maximum item stat rolls (experimental)". Every random stat of an item (damage, defense, character and skill values, including cooldown reduction) takes its highest possible value.
- How it works: the game has a 'maximum' function next to the random one for every kind of stat. The extension (GDCompanionExt.dll) points the ten random functions at their maximum twin (found by name in Game.dll, first bytes checked first; nothing is written if the game build differs). Switching off, disconnecting or closing the app puts the original bytes back. Nothing is written to the save.
- Built from an own reading of Game.dll, not from the existing Perfect Rolls program.

### Notes
- Switch it on before loading the character (or return to the main menu and load again): items get their values when they are created or loaded.
- Install with the updater, then restart the game and the app. No catalog rebuild.

### Known problems
- Not tried in the game yet.
- Damage conversion percentages were not checked separately.

## 1.23.0 - 2026-11-18 (Update 35)

### New
- Where It Drops: checkbox "Also show the pins on the big map (M)". It starts the map watching by itself (no separate "Start Watching" in Settings) and restores the game's table when unchecked, on disconnect or when the app closes.
- Pin colours on the big map by monster class: red = boss or quest monster, purple = hero, orange = champion, teal = regular monster, gold = spawn area / "Pin Monsters Near Me" test pins.
- After pinning, the status line names the nearest pinned monsters and their distance (e.g. "Nearest to you: Walking Dead 34 units; ...").

### Changed
- Settings > Map Probe stays for developers (stats, test cross).

### Notes
- Found in testing: pins from an item (Walking Dead around Devil's Crossing) and the test around Lower Crossing appear in the right places on the big map. No catalog rebuild.

### Known problems
- Names on the big map are not shown: the game's text function needs a string in the game's own layout, which is a larger risk inside the game.

## 1.22.1 - 2026-11-18 (Update 34)

### New
- Where It Drops > "Pin Monsters Near Me (test)": pins every monster and spawn-group position within 120 world units around the character (up to 150) without choosing an item. Meant for checking the pins: radar (Navigation > In-Game Radar on) and, for the big map, tick "Draw my pinned monsters on the big map" in Settings > Map Probe (after "Start Watching"), then open M.
- Pins are labelled with the record name ("Spawn group: ..." / "Monster: ...") on the radar; on the big map they are small gold squares without names.

### Changed
- Test cross: red = projected map centre, purple = middle of the map window (the purple square is drawn on top of the red one; if only purple is visible, both coincide).

### Notes
- Found in testing: both map objects are called through the table (minimap 7956 calls, big map 7253), and the big map's render offset (483,163) and translation (17,70) are exactly what the formula uses, so the test cross lands in the middle.
- The first use reads the game maps once (about a minute). Install with the updater; no catalog rebuild.

## 1.22.0 - 2026-11-18 (Update 33)

### New
- Pins on the big map (M), first experimental version, under Settings > Map Probe > "Pins on the big map (experimental, step 2)".
- Finding from the probe: the game has three objects of the map widget class: the minimap (camera 1, viewport 152x152, mode 3), one unrelated stale block, and a second real instance for the big map, which exists with a camera and viewport only while the big map is open. The big map uses the same widget class as the minimap, with its own camera, viewport and offsets; the official radar rejects it (flag byte at +0x161 is 0 for the big map).
- "Start Watching" replaces the render function of the map widget table with a wrapper that first calls the original (the official radar's hook stays in place behind it) and counts calls per map object. "Stop Watching", Disconnect and closing the app put the game's table back.
- "Show Stats" shows per map object the number of calls, camera, viewport, offsets and the world point the map is centred on, and appends it to the probe file.
- Test cross: draws two squares on the big map with the game's own canvas function (RenderRect): red at the projected centre of the map (camera origin), teal at the geometric middle of the map window. If both sit in the middle of the big map, the coordinates are right.
- Pins: a small gold square per monster pinned in "Where It Drops" on the big map; pins outside the visible part are skipped.

### Notes
- Off until the boxes are ticked. Suggested order: Connect, Start Watching, press M, Show Stats, then the test cross.

### Known problems
- Everything is drawn inside the game's render call; a wrong call could crash the game (saved data is not touched).

## 1.21.1 - 2026-11-18 (Update 32)

### New
- Research build: Settings > "Map Probe (for development)". It scans the game's memory (read-only, writes nothing, hooks nothing) for the game's map widget objects and prints some of their fields, to find out whether the big map (M) is a second instance of the same widget as the minimap and which numbers describe its position, size and zoom. Usage: type a label in the box (e.g. "minimap only", "big map open", "big map zoomed") and press "Probe Now"; the output goes to ~/.local/share/GrimDawnCompanion/map-probe.txt.
- Each probe scans a few GB of memory, which takes a few seconds; the game may stutter briefly.

### Notes
- Install with the updater (it updates GDCompanionExt.dll too).

## 1.21.0 - 2026-11-18 (Update 31)

### Changed
- The updater (gdcompanion-update.py) now installs GDCompanionExt.dll together with the app and updates itself from now on. Before, it knew only the three main files and ignored the new module, so Update 30 was reported as "already installed" although GDCompanionExt.dll was missing.
- Backups of replaced files are now kept in updates/backup/<package>-<date>/ (next to updates/applied/) instead of backup-.. folders in the app folder. The updater moves existing backup-.. folders there when it runs.

### Notes
- Once, by hand: put the new gdcompanion-update.py into the app folder (e.g. `unzip -o -j updates/<the update zip> '*gdcompanion-update.py' -d .`), because the old updater cannot do this step. Then run `python3 gdcompanion-update.py --apply` as usual.
- Same app and GDCompanionExt.dll as Update 30 (pets invincible).

## 1.20.0 - 2026-11-18 (Update 30)

### New
- Character Utilities > Gameplay Assists: new card with the checkbox "Pets invincible (experimental)". Pets take no damage, also not from damage over time.
- New game module GDCompanionExt.dll. The game asks Character::IsInvincible before it subtracts life (12 places, including damage over time). The module replaces one entry in the pet's function table with a function that answers "yes" and restores the original when the box is unchecked, on Disconnect or when the app closes. No game code is changed. Everything is found by exported name in Game.dll; the module checks that the entry is found exactly once and that the player's table has the player's version in the same place, otherwise it does nothing and tells why.
- The app loads the module into the game the first time the box is ticked (same way as the bridge). It listens only on 127.0.0.1:27632 and writes a log to /tmp/gdcompanion-ext.log.

### Notes
- Install with the updater (it installs the DLLs including GDCompanionExt.dll), start the app, connect, then tick the box with a pet summoned. The catalog is not rebuilt.

### Known problems
- Experimental and never ran in the game yet; the table slot (263) and pointers were checked against Game.dll on disk only.
- If enemy summons use the same pet type as the player's, they could become invincible as well.
- Some scripted deaths may still happen (same as with the player's Invincibility).

## 1.19.0 - 2026-11-18 (Update 29)

### New
- Pin bosses and monsters on the radar. In "Where It Drops" the monster lists (bosses and quest monsters, heroes, champions, regular monsters) can be selected: click a name to select, click again to deselect, several at once.
- Buttons "Pin Selected on Radar", "Pin All Bosses and Heroes" (of the chosen item) and "Clear Pins".
- Pins appear as gold stars on the in-game radar (the same radar as the quest targets), with the monster's name on hover, and only those near the character / in the connected map region. Switch the In-Game Radar on in Navigation. Pins are kept until cleared or the app is closed.
- The first pin reads the game maps once (about a minute); the result is kept in ~/.local/share/GrimDawnCompanion/monster-placements.tsv.gz and rebuilt only if the game files change.
- Positions come from the spawn groups of the game maps. Where a group can spawn only one to three different monsters the star is exact; otherwise the label says "(possible spawn area)". Monsters without any placement in the maps get no pin (the message lists them). Coverage: of 1037 boss, nemesis and hero records inside spawn groups, 776 have a position.

### Notes
- The catalog is rebuilt once at the first start (schema 17, 1-2 minutes).

### Known problems
- The pin positions were checked against the placement data only, not in the game.

## 1.18.2 - 2026-11-18 (Update 28)

### New
- Command line option `./gdcompanion.sh --dump-placements placements.tsv.gz`: opens no window and changes nothing. It reads the maps of the installed game (Levels.arc, base game and expansions) and writes every placement of monsters and spawn groups (map level, kind, record path, world position) into one compressed file (about a minute; close GDCompanion first and run it in the app folder). Preparation for pinning bosses on the radar.

### Fixed
- Blueprints: all formulas are listed right after the catalog has loaded (before, they appeared only after typing a letter into the search box).

### Notes
- The catalog is not rebuilt this time. Install with the updater (`python3 gdcompanion-update.py --apply`).

## 1.18.1 - 2026-11-18 (Update 27)

### New
- Menu entry "Where It Drops": search an item on the left; the right side lists the bosses and quest monsters, heroes, champions and regular monsters that drop it (sections open and close). Chests and loot pools are hidden behind a checkbox, since the game shows no chest names.
- Item catalog details: checkbox "Show where it drops" and button "Full list: Where It Drops".
- Settings > "Reset Table Layouts" restores the default column layout (after a restart).
- Blueprints: dropdowns for the type of the created item, the group of the recipe and the content (base game/expansion/mod); new columns TYPE and GROUP.
- Item Catalog filters: "Lvl from / Lvl to" (equip level); Damage filter has "Pets" (items with a bonus to pets), and the properties show "Pet bonus: <name>".

### Changed
- Window: resizable by dragging the edge; the minimize/maximize/close buttons in the top right are visible again (their symbols had no colour); "Navigation" in the left menu now has a symbol like the other entries.
- Item catalog and blueprint tables: columns can be dragged and resized, and the layout is saved (settings.json) and restored at the next start. Long texts are cut with "..." in the cell; hover over the cell to read the full text.
- Level columns renamed to REQ. LEVEL (needed to equip) and ITEM LEVEL (the item's own tier).
- Filters: shorter search box; the dropdowns narrow each other, so after picking a category or type the other lists only offer values that still give results.
- The short "where it drops" text in the item details no longer lists chests and loot pools.
- Bottom-left status box shows the full text on hover (e.g. the complete bridge answer with the capability list).

### Notes
- The catalog is rebuilt once at the first start (schema 16, 1-2 minutes). Install by putting the zip into updates/ of the app folder and running `python3 gdcompanion-update.py --apply` (or copy the two DLLs over the old ones).

### Known problems
- The release note says none of this was looked at in the real window yet.

## 1.18.0 - 2026-11-18 (Update 26)

### New
- Item Catalog "Where it drops", second stage: it now names monsters. The source is the monster records of the game and installed mods; each monster is linked to every loot table it uses (weapon, armor, jewelry, misc slots).
- For the selected item the block shows: for few sources (up to 40 monster types) the bosses/quest monsters, heroes and other monsters by name; for generic drops a summary such as "Common drop: 322 monster types can drop it (40 bosses/quest monsters, 44 heroes, 144 champions, 102 regular types)" plus examples; and the chests that can hold it and loot pools without a known monster, with the monster level range.
- Monster names are the game's own names where the language data has them.

### Notes
- The catalog is rebuilt once at the first start (schema 15, 1-2 minutes; the monster records make it somewhat larger).

## 1.17.0 - 2026-11-18 (Update 25)

### New
- New page "Spawn Profiles" in the left menu. A profile is a named list of items delivered in one go (e.g. "Endgame kit", "Crafting materials").
- In the Item Catalog, choose item, quantity and prefix/suffix as usual, pick a profile in the "Spawn profile" box and press "Add to Profile" (with no profile yet, "Profile 1" is created).
- On the Spawn Profiles page: New / Rename / Delete profiles; Remove, Change Quantity and Move Up/Down for entries; "Spawn Profile" delivers everything in order (the confirmation lists the entries; it stops and says how many were created if one fails). Items with prefix/suffix keep their affixes (affixed items are limited to 100 per entry). Profiles are saved in ~/.local/share/GrimDawnCompanion/spawn-profiles.json.
- Item Catalog details: "Where it drops" (first stage) lists the chests that can hold the item and the random-drop loot pools that contain it, with the monster/area level range (e.g. "level 15-57"). It is built from the game's loot tables (loot table > level table > master table > chest). Boss-specific tables carry the boss name and are listed first.

### Notes
- The catalog is rebuilt once at the first start (schema 14, 1-2 minutes).

### Known problems
- "Where it drops" does not yet name individual monsters: the item data names tables and chests but not the monsters that use a master table.

## 1.16.0 - 2026-11-18 (Update 24)

### New
- Settings > "Automation (optional)" with two switches, both off by default.
- "Connect automatically when Grim Dawn is running": checks every 5 s; once the game process has run for 25 s it connects the bridge by itself (same as Connect, but without dialogs; problems show only in the status line, up to 6 attempts per game start). After Disconnect it does not reconnect to that game run; after a game restart it works again. Works with the app already open.
- "Start GDCompanion together with Grim Dawn": the app writes a script, ~/.local/share/GrimDawnCompanion/steam-launch.sh, and shows the line for Steam's launch options with a Copy button (`"/home/<user>/.local/share/GrimDawnCompanion/steam-launch.sh" %command%`). Set it once under Steam > Grim Dawn > Properties > General > Launch options. The script starts GDCompanion (if not already running) only while the switch is on, then starts the game as usual, so the switch can be changed in the app at any time. Existing launch options should be kept after %command%. The Settings card says whether Steam already has the launch option (read-only from Steam's config).
- With both on, GDCompanion opens with the game and connects by itself after about 25 seconds.

### Notes
-. App only.

### Known problems
- Not proven with the real game yet.

## 1.15.0 - 2026-11-18 (Update 23)

### New
- Item Catalog: new columns DPS and DMG/HIT for melee, ranged and magic weapons. Click a column header to sort (click again to reverse); pick a Type (e.g. Sword (2H)) in the filter to compare within one kind of weapon.
- The detail panel explains the number, e.g. "Per hit: Physical 348.5 +174% = 954.9 + Fire 38 +174% = 104.1 = 1059. Speed factor 1.00 (weapon base -0.19, bonus +19%). DPS index 1059."
- Calculation, from the weapon's own record only: average of base damage plus flat damage per damage type, times that type's % modifier of the weapon (plus all-damage %), summed; times the attack-speed factor = 1 + the weapon's base attack speed value + its own attack speed bonus %.

### Notes
- The catalog is rebuilt once at the first start (schema 13, 1-2 minutes).

### Known problems
- The value is an index for comparing weapons with each other, not the number the game shows. It does not include skills, character bonuses, critical hits, damage over time, affixes (prefix/suffix) or components/augments.

## 1.14.0 - 2026-11-18 (Update 22)

### New
- Item Catalog: new column SET (set name); the search also finds set names (type a set name to list its pieces).
- Selecting a set piece shows "Item Set" in the detail panel with the set name and all pieces (with slot), and a button "Spawn Entire Set (N pieces)". It asks for confirmation (lists the pieces), then spawns every piece one after another as a fixed item (normal stats, no prefix/suffix choice). If one fails it stops and says how many were created.
- Data: 140 set records in the game files, 554 items belong to a set (2 to 7 pieces; one set lists 16 because it has piece variants).

### Notes
- The catalog is rebuilt once at the first start (schema 12, 1-2 minutes).

## 1.13.0 - 2026-11-18 (Update 21)

### New
- Character Utilities > Blueprints: new columns CREATES (the crafted item with amount, e.g. "x3"), INGREDIENTS (e.g. "5x Aether Crystal, 1x Searing Ember ...") and COST (iron bits).
- Alternatives are written "A or B or 2 more" (a blueprint can take any of several base items); a random loot-table result reads "random item (...)".
- The blueprint search also finds text in CREATES and INGREDIENTS (search for an ingredient to see where it is used).
- The Item Catalog shows the same text in the PROPERTIES column of blueprints, so catalog search finds them too.

### Notes
- The catalog is rebuilt once at the first start (schema 11, 1-2 minutes).

## 1.12.0 - 2026-11-18 (Update 20)

### New
- Item Catalog columns TYPE (Head, Ring, Sword (1H), Sword (2H), Shield, Off-hand, Ranged (1H/2H), Relic, Blueprint, ...) and REQ LV (the item's level requirement), next to the existing ITEM, PROPERTIES, RARITY, SOURCE and LEVEL.
- New filters next to the search box: Type, Damage (items that deal or boost Fire, Cold, ..., e.g. weapons and damage-bonus gear) and Resistance (items granting e.g. Fire, Freeze, Chaos resist). All filters combine, and the search box also finds text in the properties.

### Notes
- The catalog is rebuilt once at the first start (schema 10, 1-2 minutes); wait for it to finish.
- Attribute requirements (physique/cunning/spirit) are not included: the item records contain only levelRequirement, the game computes the rest.

## 1.11.2 - 2026-11-18 (Update 19)

### Changed
- Bridge only: Update 17 plus the game-mode check for position bookmarks switched off (6 bytes at file offset 0xC07F, jne -> nop). Found in testing: with the Update 17 bridge the first town still answered BOOKMARK_CAMPAIGN_ONLY. After the mod-name check two checks stay behind that answer: GameInfo::GetMode() != 0 and the world file ending in "world001.map". The game mode was the likely reason, so Position Bookmarks should now work in the GrindlessMax campaign.
- Still checked: the world file ends in world001.map, a loaded outdoor area, not underground, no combat/teleport.

### Notes
- Replace GrimDawnBridge.dll in the app folder, restart Grim Dawn, load the character, Connect (with the Update 18 app) and save a bookmark outdoors.

### Known problems
- Not proven. If CAMPAIGN_ONLY is still answered, the world file name is the reason.

## 1.11.1 - 2026-11-18 (Update 18)

### Changed
- The bookmark error text now ends with the bridge's real answer in brackets, e.g. "[bridge answer: ERROR BOOKMARK_CAMPAIGN_ONLY]" or "[.. BOOKMARK_LOADED_OUTDOOR_AREA_REQUIRED]". The two codes had the same text before although they mean different things (campaign/mod/map check versus "not in a loaded outdoor area").

### Notes
- App only; use together with the Update 17 bridge.

## 1.11.0 - 2026-11-18 (Update 17)

### Changed
- Bridge only: everything from Update 12 plus Position Bookmarks in mod campaigns. The bridge used to refuse bookmarks with "Start bookmark travel from a ready outdoor campaign area, not a dungeon, custom game or challenge mode" because the mod name was not empty. That modName check is switched off (6 bytes at file offset 0xC096, jne -> nop).
- Still checked: game mode must be the campaign mode, the map must be levels/world001.map, a loaded outdoor area, and no combat.
- Bookmarks are stored as global coordinates of world001, so a bookmark made in the base game is valid in a mod that uses the same world map and the other way round. A mod that changes the map layout could place the character inside walls: save a bookmark and return to it in the same campaign first.

### Notes
- Replace GrimDawnBridge.dll in the app folder (keep the old one), restart the game, load the character, Connect, then use Navigation > Position Bookmarks and save a position in an outdoor area.

### Known problems
- Not proven. If the same message appears, the game mode of the campaign is not 0 and that check would also need to be switched off (done in Update 19).

## 1.10.0 - 2026-11-18 (Update 16)

### New
- Character Resources shows the campaign by name above the rules line, e.g. "Campaign: GrindlessMax (character Ritualist)" or "Campaign: base game (character <name>)".
- The name is read from the character's save: the game writes it as plain text ("modName") into levels_world001.map/<difficulty>/map.dat. The most recently saved character is used, which is normally the one being played.

### Notes
- App only. Connect, open Character Resources and use Refresh Values.

## 1.9.0 - 2026-11-18 (Update 15)

### New
- Mastery Respec has a new checkbox "Also give me the game's own Attribute Reset potion". The bridge's respec covers skills, masteries and devotion, not attribute points. With the box ticked, after a verified mastery respec the app puts the game's potion (records/items/misc/potions/potion_attributereset.dbr, class ItemAttributeReset, from Ashes of Malmouth) into the inventory; attributes change only when the potion is drunk.

### Changed
- The respec result text now reads "Mastery respec verified (skills, masteries and devotion; attribute points are not part of it)" instead of "Full respec".

### Notes
- The automatic backup covers only the respec itself, not the potion; use Back Up Now first.

### Known problems
- Not proven: drinking the potion in a GrindlessMax game was not tested.

## 1.8.0 - 2026-11-18 (Update 14)

### New
- Character Utilities > Character Resources shows a second line under the level cap when the campaign rules differ from the base game, e.g. "Campaign rules differ from the base game: level cap 100 (as base game) - skill points 508 (base game 250, +258) - attribute points .. - devotion points 136 (base game 55, +81)".
- The numbers come from the rules the game has loaded (read by the bridge); the base-game values are the known ones for the character's expansion level.

### Notes
- App only; the bridge stays as in Update 12. Connect and open Character Resources to see the line.

## 1.7.1 - 2026-11-18 (Update 13)

### Fixed
- Character backup now finds saves in Steam Cloud's local folder (~/.local/share/Steam/userdata/<id>/219990/remote/save/{main,user}/_<Name>), where Steam's Grim Dawn keeps them on Linux, as well as in the Wine prefix Documents.

### Changed
- "Back Up Now" backs up the most recently played character; the automatic backup before respec/level/resource uses the character's name.
- If nothing is found, the message lists the folders that were searched.
- Restore puts the folder back where it came from (the Steam Cloud folder; close Grim Dawn first, Steam may sync it afterwards).

### Notes
- App only; the bridge stays as in Update 12.

## 1.7.0 - 2026-11-18 (Update 12)

### New
- Support for the GrindlessMax campaign. Comparison of GrindlessMax with the base game: maxDevotionPoints 136 (base 55), every devotion shrine gives 2 points (68 shrines x 2); skill points per level 5 for every level (base 3/2/1, tapering); attribute points per level and level cap unchanged. The quest rewards of the mod live in resources/Quests.arc, which was not checked.
- Bridge: includes the Update 11 change (custom-campaign check off) plus the Respec check "devotion limit > 100" switched off (1 byte, file offset 0xB98B, 64 -> FF).
- App: the Respec plan accepts devotion above 100 (limit now 1000), so a respec can be prepared for a mod with more devotion points.

### Notes
- Close the app, copy all three files (GDCompanion.dll, GrimDawnBridge.dll, GrimDawnCompanion.Core.dll) into the app folder (keep the old bridge), restart the game, load the character, Connect.
- Back up first with Back Up Now.

### Known problems
- Not run in the game yet. Respec, level and resource changes only go through the game's own functions, and a backup is made before each.

## 1.6.2 - 2026-11-18 (Update 11)

### Changed
- Bridge only: like Update 10 plus one more byte patched. The check "ERROR RESOURCE_CUSTOM_CAMPAIGN_REWARDS_UNVERIFIED" is switched off (file offset 0xB48F, 74 0C -> EB 0C). Character Resources and Level Character no longer refuse when a mod or custom campaign (e.g. GrindlessMax) is active.
- The bridge still reads the loaded progression rules and refuses with its other errors (RESOURCE_LOADED_RULES_CHANGED_RELOAD_CHARACTER, RESOURCE_UNSUPPORTED_SKILL_AWARD, RESOURCE_INVALID_POINT_ACCOUNTING, LEVEL_REWARDS_EXCEED_POINT_BUDGET). Money is independent of the rules. Position bookmarks (CAMPAIGN_ONLY) and Mastery Respec (devotion budget check) keep their own guards.

### Notes
- Replace GrimDawnBridge.dll in the app folder (keep a copy of the old one), restart the game, load the character, Connect. To undo, put the Update 10 DLL back.
- Back up first (Settings > Character Backups > Back Up Now; a backup is also made automatically before each change).

### Known problems
- Points that a mod grants through quests are unknown to the bridge. Its permitted total follows the loaded level rules, so it may refuse or allow a different amount than the mod intends.

## 1.6.1 - 2026-11-18 (Update 10)

### Changed
- Bridge only: official GrimDawnBridge.dll v2.3.94 with the constants for the Grim Dawn build of 2026-11-13 (GPLv3 binary patch, 38 values changed). Updated: build identification (timestamp/size of Grim Dawn.exe, Engine.dll, Game.dll), the four Gameplay Assist hooks (new address/hash for IsInvincible and StartCooldown), and the Mastery UI and Minimap checks. This restores Gameplay Assists and item spawning with prefix/suffix on the new game build; the bottom-left CAPS list should then contain ITEM_AFFIXES and GAMEPLAY_ASSISTS.

### Notes
- Install by renaming the old GrimDawnBridge.dll to GrimDawnBridge.dll.orig and copying the new one into the app folder; restart the game if the old bridge was already loaded. Undo by restoring the .orig file.
- Back up first (Settings > Character Backups > Back Up Now).

### Known problems
- Nothing ran in the game yet. All 136 Game.dll/Engine.dll functions the bridge uses were checked as instruction-identical to the old build (addresses aside) and the exe-side function lengths and member offset 0x81308 match, but this is not a test in the game.

## 1.6.0 - 2026-11-18 (Update 9)

### New
- Settings > Character Backups: new button "Back Up Now". It backs up the most recently played character and works without the respec/level/resource functions, which at this point need an updated bridge for the 2026-11-13 game patch.

### Notes
- Connect first: the app learns the game's Wine prefix from the running game.

## 1.5.0 - 2026-11-18 (Update 8)

### New
- Automatic character backup. Before respec, level-up and resource changes, the character's save folder is copied to ~/.local/share/GrimDawnCompanion/character-backups/<name>/<time>-<reason> (the last 20 per character are kept).
- Settings > Character Backups lists the backups; "Restore Selected" puts one back (the game must be closed; the current folder is renamed to ...before-restore-..., never deleted).
- If a backup fails, the app asks whether to continue without one.

### Notes
- The game was patched on 2026-11-13; Gameplay Assists need an official bridge update for the new build (not in this package).

## 1.4.0 - 2026-11-16 (Update 7)

### Changed
- The PROPERTIES column now covers the whole equipment catalog: Damage (base, over time, retaliation), Defense (armor value and class, resistances, block), Bonus (Physique/Cunning/Spirit, health, energy, regeneration, offensive/defensive ability, attack/cast/movement speed, damage bonuses in %, crit, cooldown reduction), Skills (+N skill / mastery granted), Item skill, Use (consumables).
- Checked against all 30,898 records of one game database export: weapons 3375 of 3422, armor 2767 of 2917 and accessories 1557 of 1606 now have properties; the rest are base items without stats. Lore objects, quest items and blueprints stay empty on purpose.

### Notes
- The catalog is rebuilt once at the first start (1-2 minutes).

## 1.3.0 - 2026-11-16 (Update 6)

### Fixed
- Item properties now read the real weapon fields: base damage (offensiveBase<Type>), damage bonuses in % (e.g. "Bonus: +26% Fire, +26% Fire over time"), plus damage over time, resistances and granted skill. Example Ritual Wand: "Damage: Fire 29-53 | Bonus: +26% Fire, +26% Fire over time". The seven Ritual Wands now show different damage types in the PROPERTIES column.

### Notes
- The catalog is rebuilt once at the first start (1-2 minutes, wait for "Catalog ready").

## 1.2.0 - 2026-11-16 (Update 5)

### New
- uninstall-launcher.sh removes GDCompanion from the application menu again.
- Research tool: dump-dbr.sh shows raw game records. `bash dump-dbr.sh` lists wand records and writes dbr-dump.txt; `bash dump-dbr.sh records/items/....dbr` prints one record. It was added to find out why Ritual Wands show no properties.

### Notes
- Scripts only; no app change in this package.

## 1.1.3 - 2026-11-16 (Update 4)

### New
- Item catalog: new PROPERTIES column and a "Properties" line in the detail panel, showing what distinguishes items with the same name (damage types with values, damage over time, resistances, granted skill; e.g. "Damage: Fire 24-38, Lightning 10-60 | Skill: Fire Bolt").
- The search box also searches the properties.
- gdcompanion.sh starts the app; install-launcher.sh (run once) adds GDCompanion to the application menu.

### Notes
- The catalog is rebuilt once at the next start (one or two minutes, via Wine); wait for "Catalog ready".
- Copy all files into the app folder (overwrite GDCompanion.dll and GrimDawnCompanion.Core.dll), then run `bash install-launcher.sh`.

## 1.1.2 - 2026-11-16 (Update 3)

### New
- The app writes unhandled errors to ~/.local/share/GrimDawnCompanion/crash.log (diagnose.sh searches for it, as the path may differ).

### Fixed
- Confirm dialogs now grow with their text so the Yes/No buttons are visible (they were cut off for long texts).
- The blueprint message "Item delivery not completed / OK LUA" is fixed.

### Changed
- diagnose.sh is shorter and no longer prints permission noise.

### Notes
- For tracing a break on the Character Resources page, the release note describes starting the game with the Steam launch option `PROTON_LOG=1 %command%` (writes ~/steam-219990.log, which can be large; remove the option afterwards).

## 1.1.1 - 2026-11-16 (Update 2)

### Fixed
- Connect failed with "No such file .. steam-runtime-launch-client" because the app picked a Steam launcher process instead of the game.

### New
- diagnose.sh: collects diagnostic information through Proton's wine64 (GrimDawnWineHelper.exe is a Windows program and cannot be started directly in a Linux terminal).

### Notes
- App update only (GDCompanion.dll, GrimDawnCompanion.Core.dll); the helper stays as it is.

## 1.1.0 - 2026-11-16 (Update 1)

### New
- First package of GDCompanion Linux, a port of the official GDCompanion v2.3.94 (game build 1.3.1.1, GPL-3.0) for Grim Dawn running under Steam/Proton. The app uses Avalonia as its UI instead of WPF.
- The game bridge (GrimDawnBridge.dll) is the unmodified official file from the v2.3.94 release (SHA-256 of the release zip: 8cd74ccc89cbb068c4ee3539a6be848a22e151d5f1b8f1ddeb22b83c62ff9bac). It is built with the same compiler as the game, which avoids the std::string problems of the earlier MinGW build.
- GrimDawnWineHelper.exe is the only Windows-side piece (source in helper/). It loads the bridge into Grim Dawn and forwards the bridge's named pipe to 127.0.0.1:27631, where the app connects.
- Start script and build script for the helper (helper/build.sh, needs the MinGW compiler).

### Notes
- The helper must be built once and placed next to GrimDawnBridge.dll and GDCompanion. Then start Grim Dawn through Steam (x64, no launch option needed), load a character, start the app (`dotnet GDCompanion.dll` or `./GDCompanion`), check "Compatibility" (all symbols should be green) and press Connect.
- A zip loses the executable bit; use `dotnet GDCompanion.dll` or `chmod +x`.

### Known problems
- Nothing in this build was run against the real game.

## Version table (update number, version, kind)

| Update | Version | Kind | Date | What it was |
|---:|:---|:---:|:---|:---|
| 0 | 1.0.0 | | | Port base: GDCompanion 2.3.94 for Linux (Proton), before Update 1 |
| 1 | 1.1.0 | F | 2026-11-16 | GDCompanion for Linux (Proton), test 1 - based on the official GDCompanion v2.3.94 (game build 1.3.1.1, GPL-3.0) |
| 2 | 1.1.1 | P | 2026-11-16 | the app wrongly picked a Steam launcher process instead of the game |
| 3 | 1.1.2 | P | 2026-11-16 | ; also: the blueprint "Item delivery not completed / OK LUA" message is fixed): (1) the app now writes unhandled errors to ~/.local/share/GrimDawnComp… |
| 4 | 1.1.3 | P | 2026-11-16 | NEW 1. Item catalog shows what distinguishes items with the same name: a new PROPERTIES column and a "Properties" line in the detail panel |
| 5 | 1.2.0 | F | 2026-11-16 | - uninstall-launcher.sh: removes GDCompanion from the application menu again. - dump-dbr.sh: shows raw game records. Used to find out why th |
| 6 | 1.3.0 | F | 2026-11-16 | item properties now read the real weapon fields (found with your dump of the Ritual Wand record) |
| 7 | 1.4.0 | F | 2026-11-16 | the PROPERTIES column now covers the whole equipment catalog (checked against all 30,898 records of your export) |
| 8 | 1.5.0 | F | 2026-11-18 | automatic character backup |
| 9 | 1.6.0 | F | 2026-11-18 | Settings > Character Backups has a new button "Back Up Now" (backs up the most recently played character, works without the respec/level/resource func… |
| 10 | 1.6.1 | P | 2026-11-18 | OFFICIAL GrimDawnBridge.dll v2.3.94 with the constants for the Grim Dawn build of 2026-11-13 (GPLv3 binary patch, 38 values changed) |
| 11 | 1.6.2 | P | 2026-11-18 | like test10 (bridge patched for the 2026-11-13 game build) PLUS one more byte: the check "ERROR RESOURCE_CUSTOM_CAMPAIGN_REWARDS_UNVERIFIED" is switch… |
| 12 | 1.7.0 | F | 2026-11-18 | makes the Companion work with GrindlessMax. Findings from your campaign-export.tar.gz (GrindlessMax vs base game) |
| 13 | 1.7.1 | P | 2026-11-18 | character backup finds the saves in Steam Cloud's local folder |
| 14 | 1.8.0 | F | 2026-11-18 | Character Utilities > Character Resources shows a second line under the level cap |
| 15 | 1.9.0 | F | 2026-11-18 | Mastery Respec has a new checkbox "Also give me the game's own Attribute Reset potion" |
| 16 | 1.10.0 | F | 2026-11-18 | Character Resources shows the campaign by name above the rules line, e.g |
| 17 | 1.11.0 | F | 2026-11-18 | everything from test12 plus Position Bookmarks in mod campaigns |
| 18 | 1.11.1 | P | 2026-11-18 | the bookmark error text now ends with the bridge's real answer in brackets, e.g. "[bridge answer: ERROR BOOKMARK_CAMPAIGN_ONLY]" or "[... BOOKMARK_LOA… |
| 19 | 1.11.2 | P | 2026-11-18 | test17 plus the game-mode check for position bookmarks switched off |
| 20 | 1.12.0 | F | 2026-11-18 | quest goal 1: the Item Catalog gets columns and filters |
| 21 | 1.13.0 | F | 2026-11-18 | quest goal 3: blueprints show what they make |
| 22 | 1.14.0 | F | 2026-11-18 | quest goal 2: item sets |
| 23 | 1.15.0 | F | 2026-11-18 | quest goal 4: weapon comparison |
| 24 | 1.16.0 | F | 2026-11-18 | quest goals 6 and 7: Settings > "Automation (optional)". Both switches are OFF by default |
| 25 | 1.17.0 | F | 2026-11-18 | quest goals 11 and 10 |
| 26 | 1.18.0 | F | 2026-11-18 | Item Catalog "Where it drops", second stage: it now names the monsters |
| 27 | 1.18.1 | P | 2026-11-18 | the cosmetic and usability bundle |
| 28 | 1.18.2 | P | 2026-11-18 | small step for the next features |
| 29 | 1.19.0 | F | 2026-11-18 | pin bosses and monsters on the radar |
| 30 | 1.20.0 | F | 2026-11-18 | "Pets invincible (experimental)" |
| 31 | 1.21.0 | F | 2026-11-18 | the updater updates itself, and backups move. Contains the same app and GDCompanionExt.dll as test30 (pets invincible) |
| 32 | 1.21.1 | P | 2026-11-18 | the map probe (step 3 of the radar idea: pins on the big map M) |
| 33 | 1.22.0 | F | 2026-11-18 | pins on the big map (M), first experimental version. Contains everything before (updater installs GDCompanionExt.dll too) |
| 34 | 1.22.1 | P | 2026-11-18 | a test helper for the pins |
| 35 | 1.23.0 | F | 2026-11-18 | pins on the big map become a normal feature |
| 36 | 1.24.0 | F | 2026-11-18 | Perfect Rolls inside the Companion (experimental) |
| 37 | 1.24.1 | P | 2026-11-18 | Perfect Rolls with a counter, to find out why health and offensive ability were not at their maximum |
| 38 | 1.24.2 | P | 2026-11-18 | Perfect Rolls with a call log |
| 39 | 1.24.3 | P | 2026-11-19 | Perfect Rolls, second step |
| 40 | 1.24.4 | P | 2026-11-19 | Perfect Rolls, third step (conversion) |
| 41 | 1.25.0 | F | 2026-11-19 | Items page changes |
| 42 | 1.25.1 | P | 2026-11-19 | hardening |
| 43 | 1.25.2 | P | 2026-11-19 | audit leftovers |
| 44 | 1.26.0 | F | 2026-11-19 | new page "Mods (experimental)" |
| 45 | 1.27.0 | F | 2026-11-19 | Mods page management |
| 46 | 1.28.0 | F | 2026-11-19 | Mods page: Unload |
| 47 | 1.28.1 | P | 2026-11-19 | Audit fixes |
| 48 | 1.28.2 | P | 2026-11-19 | Fixes found by the review of test47 |
| 49 | 1.28.3 | P | 2026-11-19 | Hardened updater and texts |
| 50 | 1.28.4 | P | 2026-11-19 | Audit fixes (rounds 14, 16 and 17 of the code audit) |
| 51 | 1.28.5 | P | 2026-11-19 | Fixes test50 (test50 could not load any plugin on the Mods page: its link folder was moved out of /tmp and the Steam container does not see the new pl… |
| 52 | 1.29.0 | F | 2026-11-20 | NEW page "Quests (progress)": reads the quest file (quests.gdd) of a saved character and shows every quest as done, in progress or not started, with i… |
| 53 | 1.30.0 | F | 2026-11-20 | NEW page "Checklist (lore notes)": compares the lore notes of the game with those a saved character has found (read from player.gdc) |
| 54 | 1.31.0 | F | 2026-11-20 | new command line option ./GDCompanion --dump-levels levels.tsv : writes the level table of the game maps (level ids and shrine records, no window, cha… |
| 55 | 1.32.0 | F | 2026-11-20 | new command line option ./GDCompanion --dump-collectibles collectibles.tsv : writes the placements of devotion shrines, one-shot chests and lore notes… |
| 56 | 1.33.0 | F | 2026-11-20 | new command line option ./GDCompanion --find-ids <hex ids separated by commas> <file> : searches the compiled world maps of the game for 16-byte ids a… |
| 57 | 1.33.1 | P | 2026-11-20 | fixes ./GDCompanion --find-ids for the Fangs of Asterkarn map (larger than 2 GB, test56 stopped with "The file is too long"). The maps are now read in… |
| 58 | 1.34.0 | F | 2026-11-20 | new command line option ./GDCompanion --dump-map-index map-index : writes the raw index of the compiled world map of every Levels.arc into a folder (i… |
| 59 | 1.35.0 | F | 2026-11-20 | the Checklist page now also shows the DEVOTION SHRINES : choose "Devotion shrines" and the difficulty. The shrines come from the index of the game map… |
| 60 | 1.36.0 | F | 2026-11-20 | the Checklist page now also shows the ONE-SHOT CHESTS , and the shrine texts are final |
| 61 | 1.37.0 | F | 2026-11-20 | the Checklist page now also shows the BLUEPRINTS : learned formulas, read from formulas.gst (softcore) or formulas.gsh (hardcore) in the main save fol… |
| 62 | 1.38.0 | F | 2026-11-20 | the Checklist page now also shows the RIFT GATES : the 72 gates of the game (from the index of the game maps) against the rift gate list of a saved ch… |
| 63 | 1.38.1 | P | 2026-11-20 | fixes the RIFT GATES in the Checklist (test62 showed all 72 as found). The block has three lists; the first two hold all gates of the game, the third … |
| 64 | 1.39.0 | F | 2026-11-20 | Spawn Profiles can be IMPORTED and EXPORTED |
| 65 | 1.39.1 | P | 2026-11-20 | Mods page: warnings and a fix |
| 66 | 1.40.0 | F | 2026-11-21 | new pages Monsters and Pets |
| 67 | 1.41.0 | F | 2026-11-21 | new page Builds |
| 68 | 1.42.0 | F | 2026-11-21 | Builds can now be compared with a saved character |
| 69 | 1.42.1 | P | 2026-11-21 | two fixes found in the test68 game test |
| 70 | 1.42.2 | P | 2026-11-21 | hover probe for objects (research for the highlight idea) |
| 71 | 1.42.3 | P | 2026-11-21 | tooltip fix |
| 72 | 1.42.4 | P | 2026-11-22 | hover probe v2 (research for the outline idea) |
| 73 | 1.42.5 | P | 2026-11-22 | hover recorder (research for the outline idea) |
| 74 | 1.42.6 | P | 2026-11-22 | Mods page: pressing Unload several times in a row (while the confirm dialog or the first unload was still running) no longer runs a second unload, whi… |
| 75 | 1.42.7 | P | 2026-11-22 | outline experiment |
| 76 | 1.42.8 | P | 2026-11-22 | outline experiment, second try |
| 77 | 1.42.9 | P | 2026-11-22 | outline experiment, third try |
| 78 | 1.42.10 | P | 2026-11-22 | outline experiment, fourth try |
| 79 | 1.43.0 | F | 2026-11-22 | outline switch in the Companion |
| 80 | 1.43.1 | P | 2026-11-22 | fix for the outline switch (test79) |
| 81 | 1.43.2 | P | 2026-11-22 | outline switch writes a line into the module log (/tmp/gdcompanion-ext.log) if more than 40000 objects would need an outline and the rest get none |
| 82 | 1.43.3 | P | 2026-11-22 | tidy-up of the left menu |
| 83 | 1.44.0 | F | 2026-11-22 | place names in the Checklist |
| 84 | 1.44.1 | P | 2026-11-22 | fixes for test83 |
| 85 | 1.44.2 | P | 2026-11-22 | menu details |
| 86 | 1.44.3 | P | 2026-11-22 | looks (cosmetic) |
| 87 | 1.44.4 | P | 2026-11-22 | map opacity probe |
| 88 | 1.45.0 | F | 2026-11-22 | map opacity slider in the app |
| 89 | 1.46.0 | F | 2026-11-22 | big map opacity |
| 90 | 1.47.0 | F | 2026-11-22 | key N switches the minimap |
| 91 | 1.48.0 | F | 2026-11-22 | key N now also makes the minimap WINDOW bigger |
| 92 | 1.48.1 | P | 2026-11-22 | minimap mode 2 hides the silver ring; defaults 2.0 x area and 1.7 x window |
| 93 | 1.48.2 | P | 2026-11-22 | walkability probe |
| 94 | 1.48.3 | P | 2026-11-22 | walkability probe names the class of the level's terrain object |
| 95 | 1.48.4 | P | 2026-11-22 | walkability probe dumps the level's navigation mesh |
| 96 | 1.49.0 | F | 2026-11-22 | outline map as third minimap mode |
| 97 | 1.49.1 | P | 2026-11-22 | outline map follows the character and joins neighbouring levels |
| 98 | 1.49.2 | P | 2026-11-22 | outline map keeps working after a region change |
| 99 | 1.49.3 | P | 2026-11-22 | silver ring away in outline mode |
| 100 | 1.50.0 | F | 2026-11-22 | obstacles in the outline map |
| 101 | 1.50.1 | P | 2026-11-22 | list the objects around you |
| 102 | 1.50.2 | P | 2026-11-22 | fixes the crash of the object list |
| 103 | 1.50.3 | P | 2026-11-22 | the object list says why it found nothing |
| 104 | 1.50.4 | P | 2026-11-22 | obstacle boxes fixed, burning structures are decorations |
| 105 | 1.51.0 | F | 2026-11-22 | scripted objects as obstacles, selectable categories |
| 106 | 1.51.1 | P | 2026-11-22 | simpler categories for the outline of objects |
| 107 | 1.51.2 | P | 2026-11-22 | obstacle list of the outline map simplified |
| 108 | 1.51.3 | P | 2026-11-22 | large monsters as obstacles - candidate for the burning blocks |
| 109 | 1.51.4 | P | 2026-11-22 | large monsters removed, set piece areas as a research option |
| 110 | 1.51.5 | P | 2026-11-22 | pick single set pieces for the outline map |
| 111 | 1.51.6 | P | 2026-11-22 | set pieces by SIZE |
| 112 | 1.51.7 | P | 2026-11-22 | barricade set pieces drawn by default |
| 113 | 1.51.8 | P | 2026-11-22 | note on the set piece sizes |
| 114 | 1.51.9 | P | 2026-11-22 | wording of the set piece hint |
| 115 | 1.51.10 | P | 2026-11-23 | fog of war probe |
| 116 | 1.52.0 | F | 2026-11-23 | fog of war in the outline map |
| 117 | 1.53.0 | F | 2026-11-23 | look of the outline map |
| 118 | 1.54.0 | F | 2026-11-23 | the outline map keeps what you explored |
| 119 | 1.55.0 | F | 2026-11-23 | obstacle box colours on the outline map |
| 120 | 1.56.0 | F | 2026-11-23 | the outline map covers the whole screen |
| 121 | 1.56.1 | P | 2026-11-23 | FIX - the app closed itself right after starting since test119 (the new obstacle colour lists fired SelectionChanged while the window was being built) |
| 122 | 1.56.2 | P | 2026-11-23 | faster outline map |
| 123 | 1.56.3 | P | 2026-11-23 | outline map as a circle again, full screen on a tick box |
| 124 | 1.57.0 | F | 2026-11-23 | new tab "Transparent Map" in Navigation |
| 125 | 1.58.0 | F | 2026-11-23 | settings profiles |
| 126 | 1.58.1 | P | 2026-11-23 | new tab Settings > Tests |
| 127 | 1.59.0 | F | 2026-11-23 | names of the pins on the big map |
| 128 | 1.59.1 | P | 2026-11-23 | pin names follow-up |
| 129 | 1.59.2 | P | 2026-11-23 | FIX pins on the big map move when you cross into another region |
| 130 | 1.60.0 | F | 2026-11-23 | pins on the minimap and the outline map |
| 131 | 1.60.1 | P | 2026-11-23 | the game module built optimised (-O2) for more frames per second |
| 132 | 1.61.0 | F | 2026-11-23 | pin look, pin filter, collectible pins, edge arrows, character profiles, profile export and import |
| 133 | 1.61.1 | P | 2026-11-23 | pin look, pin filter, collectible pins, edge arrows, character profiles, profile export and import |
| 134 | 1.61.2 | P | 2026-11-23 | FIX for test133 - "What my character has not found yet" switched the assists off (ASSISTS_EXPIRED_OR_STOPPED): reading the game maps for the lore note… |
| 135 | 1.62.0 | F | 2026-11-23 | entrances on the minimap and the outline map |
| 136 | 1.63.0 | F | 2026-11-23 | In-Game Radar markers on the outline map, marks moved to Navigation > Transparent Map, Windows groundwork |
| 137 | 1.64.0 | F | 2026-11-24 | Radar markers on the enlarged minimap (N 2), fixes of six audit rounds, Linux/Windows groundwork |
| 138 | 1.65.0 | F | 2026-12-25 | fixes of audit round 7, signed packages, public name GDCompanion Linux |
