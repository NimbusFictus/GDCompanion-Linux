## Transparent Map: minimap modes and the outline map (new, Linux fork)

**Navigation > Transparent Map** holds everything for the see-through maps. Connect to the game and load a character first.

- **Map opacity:** how see-through the big map (M) and the minimap are.
- **Switch the minimap with key N:** N cycles three modes in the game: 1 the game's minimap, 2 the same minimap with more area in a bigger window (zoom and window size are sliders), 3 the **outline map**.
- **Outline map:** the walkable areas of the area you are in, drawn as lines over the game, not clickable, like the automap of Path of Exile. Opacity, scale, line width, colour and a soft glow can be set. It draws a circle of the chosen radius around you, or the whole screen with the tick box "Fill the whole screen instead of a circle" (costs frames per second). Parts you have not explored yet are left out (tick box), and what you explored stays drawn after the game unloads it, until the game restarts ("Forget remembered outline" clears it, use it after switching to another character).
- **Obstacle boxes:** boxes for decorations, breakable objects and containers, scripted objects and set pieces (the game's prepared scenes: 10 x 10 mostly burning barricades or junk piles, 6 x 6 mostly barricades or bushes). Each kind has its own colour.

## Pins on the maps (new, Linux fork)

The pins from **Database > Drop Catalog** can be shown on the big map (M), on the minimap and the outline map (the N modes) and have names:

- **Names:** the list "Names of the pins on the big map" shows a name next to the mouse pointer (default) or next to every pin.
- **Look:** Navigation > Transparent Map > Pins on the maps sets the marker size, which kinds are shown (spawn areas, regular monsters, heroes, champions, bosses, shrines, entrances, lore notes, rift gates, radar quest objectives and points of interest) and their colours. Arrows at the edge of the outline map point to the nearest pins that are off the map, with the distance.
- **Filter:** "Show only pins whose name contains" in the Drop Catalog keeps only the matching pins on the maps.
- **Marks on the maps** (Navigation > Transparent Map): "Mark the entrances of dungeons and caves" puts a pin on every door, cave mouth, trapdoor, ladder and boat that loads another level (the first time the app reads the game maps once, about a minute). "What my character has not found yet" pins the devotion shrines, rift gates and lore notes that the loaded character does not have (from its save file; one-shot chests are not included). "Also show the In-Game Radar's markers" draws the radar's quest objectives and points of interest on the outline map and the bigger minimap.
- Settings profiles (Settings > Profiles) can be applied automatically for a given character, and exported to or imported from a file.

# GDCompanion user guide

See the [README](../README.md) for requirements, first launch, licensing, and
downloads. Use the complete matching app package, and keep separate, restorable
character backups before changing anything. Steam Cloud is not a backup.

This guide covers the Linux fork (Steam / Proton). The Linux package supports
only the normal 64-bit game; Steam's **x86 Legacy** launch option is not supported.
Installation and updates are described in `README-LINUX.txt` inside the package.

**(Windows original)** Use the `win-x64` package with the normal 64-bit Steam
launch or the `win-x86` package with **x86 Legacy**. The x86 package supports
catalog browsing, ordinary item and blueprint spawning, and clean disconnect.
Affixes, Navigation, and Character Utilities currently require the x64 package
and x64 game process.

## Items and blueprints

Search **Database > Item Catalog**, select a record, and connect to a loaded single-player
character before spawning (filters: see the next section). Quantity is limited to 1–1000. The game handles delivery;
if inventory space is insufficient, an item may drop nearby.

Compatible equipment exposes prefix and suffix choices from your installed
loot tables. Some special crafted items support affixes too; quest and
non-equipment records do not. Changing the base item clears your selections.
Choose None to leave that affix unchanged from the base item. Affix tiers can
raise equipment requirements. Displayed bonus summaries do not guarantee the
final randomized roll or that your character can equip it.

Items labelled **Internal** may be default appearance pieces or NPC gear, not
ordinary loot. Being listed does not mean they are safe or useful to equip.
**Name unavailable** means localization was missing, not necessarily that the
item is internal. Record paths remain available for identifying variants.

**Database > Blueprint Catalog** has a separate searchable recipe list. Spawn a blueprint, then use
it in the character's inventory to learn it. Equipment stays in Item Catalog.
Affix spawning (prefix and suffix) is confirmed in the game on the Linux fork (GrindlessMax campaign); other campaigns are untested.
After an uncertain delivery, do not retry blindly: check the game first.

## Item filters

Why: the catalog holds thousands of records. The filter row above the item list
narrows it down so you find the piece you want without scrolling. All filters
work together, and each drop-down only offers values that still match the
other filters you set.

1. **Search**: type part of an item name, record (DBR) path, classification,
   property text, or set name.
2. **Category**: choose a category, or **All Categories**.
3. **Slot**: the equipment slot or item type, or **All Types**.
4. **Damage / Pets**: items that deal or boost a damage type; choose **Pets** for
   items with a pet bonus. **Any Damage** turns it off.
5. **Resistance**: items that grant a resistance, or **Any Resistance**.
6. **Source**: base game, an expansion or other installed content, or **All Content**.
7. **Lvl from** / **Lvl to**: lowest and highest level required to equip. Leave
   a box empty (or 0) for no limit.
8. **Can take: Prefix / Suffix**: tick Prefix, Suffix, or both to see only items
   that can take that affix. Both unticked shows all items.

The count to the right shows how many items match.

The item details show **Dropped by**: the monsters that can drop the item (bosses first, up to eight names, then "and N more"; no chests or loot pools, which are only ids).
Click a name to open **Database > Drop Catalog** on that monster. **Full list: Drop Catalog** opens the same tab with every monster,
hero, champion, and (optionally) chest and loot pool that can drop the item;
from there you can pin monsters on the radar and, optionally, on the big map (M).

## Radar

Enable In-Game Radar in Navigation or use the title-bar radar indicator.
The native renderer follows the minimap's position, size, zoom, and rotation
and works in Fullscreen and windowed modes. Radar remains unavailable when the
installed game build does not pass the native projection and canvas checks.

Quest stars represent supported active tracked objectives. Distant bearings
cover the current connected map region, not unrelated maps or dungeons.
Possible spawn areas are not proof that an enemy is present; some custom-script
placements require live game data. Missing or stale information can hide markers.

POI Type Filter controls which Companion markers appear. Preferences persist;
turning off the master POI switch retains your category selections. Filtering
does not hide the game's own icons or change quest tracking. Hover over a marker
to identify it. Radar itself does not complete quests, unlock rifts, or write
quest tokens. Disabling radar or disconnecting clears its markers.

## Position bookmarks

Save a named outdoor campaign location, select it later, and choose Return to
Selected Position. Bookmarks persist across sessions and are shared across
characters. Saved character, difficulty, and hardcore mode are informational;
returns still require compatible installed map data and the same campaign world.
A game/map update may invalidate a destination; revisit it and save a new one.
Dungeons and challenge maps are not supported. In mod campaigns bookmarks work with the Linux fork's bridge (confirmed in GrindlessMax); other custom campaigns are untested.

Loaded destinations use precise saved coordinates. Unloaded numbered surface
regions use the game's own loading/travel activity and rounded coordinates.
A distant Homestead/Devil's Crossing round trip was live-tested on one
installation; this is not exhaustive coverage of every destination or failure mode.
Normal arrival can trigger exploration, proximity logic, and autosaving.

Travel requires fresh readiness checks and an eligible character outside combat.
Only one return can run at a time, and buttons and hotkeys share a two-second
cooldown. Once native travel starts, a timeout or disconnect does not cancel it.
Check the game before trying again; there is no automatic movement retry.

Assign Ctrl+Alt, optionally Shift, with a letter, digit, or F1–F12 to a selected
bookmark. Duplicate assignments are rejected. Hotkeys work only while connected
Grim Dawn is foreground and the player is ready. Choose shortcuts unused by the
game: Companion does not suppress the game's own key handling. Blocked presses
are discarded rather than queued.

Bookmarks live in `~/.local/share/GrimDawnCompanion/position-bookmarks.json`
(Windows original: `%LOCALAPPDATA%\GrimDawnCompanion\position-bookmarks.json`),
with a `.bak` copy of the previous file. This is not a character-save backup or
a Steam Cloud-synced file. Back up bookmarks separately if you want to keep them.

## Resources and levels

Set changes money or an **unspent** point balance, including zero and reductions.
It does not remove allocated skills, attributes, masteries, or devotion stars.
Allocated points count toward the permitted total. Standard campaign budgets are:

| Highest loaded expansion | Level cap | Total skills | Total attributes | Devotion cap |
|---|---:|---:|---:|---:|
| Base game | 85 | 223 | 90 | 50 |
| Ashes of Malmouth | 100 | 244 | 105 | 55 |
| Forgotten Gods | 100 | 248 | 107 | 55 |
| Fangs of Asterkarn | 100 | 250 | 109 | 55 |

Money is capped at 2,000,000,000 iron bits. Active loaded mod progression takes
priority when supported; merely installed mods are not selected. Custom campaigns
and mods replacing campaign quest-point rewards are not universally supported.
Follow the live limits shown in the app, not the standard table, for modded play.
If devotion accounting disagrees, open Skills/Devotion and refresh; the app does
not silently repair the mismatch.

Natural Cap Bypass is off by default and resets on reconnect. It permits a total
point budget of 10,000 per pool, or a supported active mod's higher normal budget.
It does not change money, level, or individual skill-rank caps. Disabling it does
not remove previously granted points. Above-cap save/mod compatibility is not
guaranteed and save/reload testing remains pending.

Level Character raises levels only, through normal XP/level-up processing, up to
the loaded cap. Remove bonus-XP equipment and buffs first to avoid overshoot.
Achievements may trigger. Filling a point budget does not complete quests or
stop future rewards; normal gameplay may subsequently grant additional points.
Review each confirmation. Partial or unverified changes block further writes;
never treat reconnecting as permission to repeat an uncertain change.

## Respec Character

Before using it, back up the character, remove equipped items granting skills,
and open the game's Skills and Devotion pages once. The character must be alive,
outside combat, in single-player, with the supported skill set and consistent totals.

Respec Character inspects the current build and asks for confirmation. It refunds
devotions, clears their bindings, refunds regular skills and mastery bars, then
clears both masteries. Celestial-power experience is retained. After verified
success, choose new masteries in the game's skill window. Another respec is
allowed after fully verified success, but partial or unknown outcomes block it.
Class-dependent gear, pets, buffs, and hotbar references are not exhaustively tested.

## Gameplay assists and quest tokens

Assist checkboxes toggle invincibility, unlimited available energy, instant player
skill cooldowns, and 100–200% movement speed. Speed changes apply automatically;
attack/casting speeds are unchanged. Reserved energy, casting animations, and other
skill requirements still apply. Some scripted deaths may bypass invincibility.
Assists start off, are not restored automatically across sessions/characters,
and need no activation confirmation. Uncheck them or disconnect to stop them.
If the app reports stopping or an uncertain result, do not assume cleanup finished.
Broader assist edge cases remain unverified.

**Pets invincible (experimental, Linux fork).** Your pets take no damage, also
from damage over time. The first time you tick it, the app loads a small
extension module (`GDCompanionExt.dll`) into the game. It replaces one entry of
the pet's function table and puts it back when you untick it, disconnect, or
close the app. If the game build does not match, it says why and changes nothing.

Quest-Token Inspector can check, grant, or remove a selected token. Changes require
confirmation, but tokens depend on each other: editing one can permanently break
quests or progression. Change only states you understand, with a restorable backup.
The Linux fork backs up the character automatically before a token change.

## Perfect Rolls (experimental, Linux fork)

Why: every random stat of an item normally rolls somewhere between a low and a
high value. Perfect Rolls makes the game use its own "maximum" function instead
of the random one, so every rolled stat takes its highest possible value. Nothing
is written to your save by the app; items get their values when they are created
or loaded.

Confirmed in single player for damage, defense, health, offensive ability, skill
cooldown reduction, and item conversion. Whether it works in multiplayer is
**unknown, and it is not recommended there**. Do not use it in multiplayer.

1. Start Grim Dawn and press **Connect to Game** in the app.
2. Open **Character Utilities > Assists**.
3. Tick **Perfect Rolls: maximum item stat rolls (experimental)**.
4. Re-load your character: in Grim Dawn choose **Exit to Main Menu**, then load
   the character again. Items you already held keep their old values until you
   do this; items created from now on (drops, spawns) roll at maximum.
5. Optional: **Show how often each part was used** (Settings > Tests) lists how often each patched
   game function was called. Spawn or load an item, then press it again.

To switch it off, untick the box and re-load the character the same way: loaded
items return to their normal values. If the game build differs from the one
Perfect Rolls was made for, it reports that and changes nothing; a new Companion
package is needed after a game update.

## Character backups (Linux fork)

Why: respec, level, resource, and token changes go through the running game, and
Grim Dawn may save them at any time. A copy of the character's save folder lets
you go back.

**Automatic backups.** Before every respec, level change, resource change, and
quest-token change, the app copies the character's save folder (Steam Cloud's
local copy under `userdata/<id>/219990/remote/save`, or `My Games/Grim Dawn/save`
inside the game's Wine prefix) to `~/.local/share/GrimDawnCompanion/character-backups`.
The last **20** backups per character are kept; older ones are removed.

Each backup is first copied into a hidden staging folder, compared with the
source (file names and sizes, and the source must not change during the copy;
one retry), and only then given its final name. A half-finished copy never counts
as a backup and never pushes a good one out. If the backup fails, nothing is
changed (when the save folder cannot be found at all, the app asks whether to
continue without a backup).

**Back up by hand:**

1. Open **Settings > General > Character backups**.
2. Press **Back Up Now**. It backs up the most recently played character (the one
   whose `player.gdc` was written last).

**Restore:**

1. Close Grim Dawn completely. The main menu is not enough: a running game can
   still write the character and would overwrite the restored files. The app
   refuses to restore while the game runs.
2. Open **Settings > General > Character backups** and press **Refresh**.
3. Select the backup (date, character, reason, size) and press **Restore Selected**.
4. Confirm. The backup is copied next to the save and checked first. Only then is
   the current character folder **renamed** to the hidden folder `._<Name>.before-restore-<date>-…` (it starts with a dot, so Grim Dawn does not list it as a character)
   (never deleted) and the copy put in its place. If a step fails, the previous
   state is put back.
5. Start Grim Dawn and load the character.

The `._<Name>.before-restore-…` folder stays next to your save until you remove it yourself.

To remove a backup you no longer need, select it on **Settings > General > Character Backups** and press **Delete Selected**. After a confirmation the backup folder is deleted for good; the character itself is not touched. Only folders that the list shows can be deleted.

## Mods page (experimental, Linux fork)

Why: Grim Dawn plugins (`.asi` files) normally need a plugin loader
(`dinput8.dll` or `winmm.dll`) in the game folder and sometimes a Steam launch
option. The Mods page loads a plugin into the already running game through the
Wine helper instead, so no loader is needed.

Rules before you start:

- Use the Mods page **instead of** a plugin loader, not together with it: two
  loaders load every plugin twice. The page warns when it finds `dinput8.dll` or
  `winmm.dll` in a plugin folder.
- Plugin file names must not contain spaces or special characters. Rename them to
  plain letters, digits, `-` or `_`.
- A plugin that expects to start together with the game may not work when it is
  loaded late.
- **Automap** (`gd_automap.asi`) is not supported under Proton: it needs
  `vertdll.dll`, which Proton does not have. The page marks it and will not load it.
- **Unique Tab** needs the Visual C++ 2022 runtime in the game's prefix. Install
  it once with `protontricks 219990 vcrun2022` (Grim Dawn closed).

Load a plugin:

1. Copy the `.asi` file (and any files that belong to it) into the game's `x64`
   or `compat` folder (`x64/scripts` and `compat/scripts` are found as well).
2. Start Grim Dawn and open **Mods (experimental)** in the app.
3. Press **Refresh**. The plugin appears with its folder and size.
4. Select it and press **Load now**. The status shows the result and, if the
   plugin writes a log file next to itself, its last lines. A loaded plugin is
   marked **● loaded in the running game**.
5. Optional: tick **Auto** to load the plugin every time the app connects to the
   game. If the game ends while an automatic load runs, that plugin's Auto is
   switched off at the next connect, so a crashing plugin cannot crash every start.

Unload a plugin:

1. In Grim Dawn choose **Exit to Main Menu** (do not quit the game). Unloading
   is refused while a character is loaded.
2. Select the plugin and press **Unload**, then confirm the warning.
3. The plugin has to remove its own hooks when it is unloaded; not every plugin
   does that cleanly. If the game crashes afterwards, that plugin does not
   support unloading: restart the game instead.

Status of this page (what was tried in the game):

- Tested: **Load now** with GrimCompare and with Unique Tab (after vcrun2022).
- Tested once: **Unload** with GrimCompare: it stays loaded (see below).
- Not yet tested in the game: automatic loading (**Auto**), unloading Unique Tab, and the
  crash guard. Treat them as experimental and keep a backup of your characters.

**GrimCompare cannot be unloaded**: it pins itself in the game, so the app
reports it as still loaded. Restart the game to remove it. If Auto is ticked, an
unloaded plugin is loaded again at the next connect; untick Auto to keep it out.

## Spawn profiles: import and export (new, Linux fork)

On **Builds > Spawn Profiles**, **Export…** writes the selected profile to a file (`*.gdc-profile.json`) that you can keep or give to
someone else, and **Import…** reads such a file. Imported profiles are added next to your own (a profile with the same name gets a number).
The file is checked before it is used (size, record paths, quantities). Entries whose items are not in your catalog (another game version
or a mod) are reported before the import. A file made by the app has affix proofs for your game build; after a game update, check the
affixed entries before you spawn them.

## Settings profiles (new, Linux fork)

**Settings > Profiles** saves the settings you usually switch on after starting the game and sets them again with one click.

1. Connect to the game, load a character and set everything up: gameplay assists, Perfect Rolls, pets, object outline, minimap and outline map (Navigation > Transparent Map), radar on or off.
2. Open Settings > Profiles, type a name and press **Save current settings**. Several profiles can exist; saving under an existing name replaces it.
3. Later, connect, load a character, choose the profile and press **Load profile**. It sets the values and then switches each feature on or off the way a click on it does. A profile loaded before a character exists waits and is applied when one is loaded.
4. Tick **Use the selected profile as startup profile** and **Apply the startup profile automatically when a character is loaded** to have it applied for every character you load. The assists then switch on by themselves: leave the second box off if you do not want that.

Profiles are stored in settings.json in the app's data folder. The radar's quest and point-of-interest filters are remembered by the app anyway.

## Pins on the maps (new, Linux fork)

The pins from **Database > Drop Catalog** can be shown on the big map (M), on the minimap and the outline map (the N modes) and have names:

- **Names:** the list "Names of the pins on the big map" shows a name next to the mouse pointer (default) or next to every pin.
- **Look:** Navigation > Transparent Map > Pins on the maps sets the marker size, which kinds are shown (spawn areas, regular monsters, heroes, champions, bosses, shrines, lore notes, rift gates) and their colours. Arrows at the edge of the outline map point to the nearest pins that are off the map, with the distance.
- **Filter:** "Show only pins whose name contains" in the Drop Catalog keeps only the matching pins on the maps.
- **What my character has not found yet** (Navigation > Transparent Map > Marks on the maps): the button pins the devotion shrines, rift gates and lore notes that the loaded character does not have (from its save file). One-shot chests are not included.
- Settings profiles (Settings > Profiles) can be applied automatically for a given character, and exported to or imported from a file.

## Collection checklist (new, Linux fork)

The **Checklist** (tabs: Blueprints, Devotion Shrines, Lore Notes, One-Shot Chests, Quests, Rift Gates) compares the lore notes of the game (from the item catalog) with the lore notes a saved
character has found (read from `player.gdc`). It shows "found X of Y", and a list you can filter by Found or Missing and search.
Nothing is written to the save; press **Refresh** after playing. Open **Database > Item Catalog** once first so that the catalog is loaded.
Rift gates and devotion shrines are listed by their place names (the zone of the gate; the shrine name with its zone in brackets when it differs). The names come from the catalog: a catalog from an older version is rebuilt by the app at the next start (or press **Force Refresh Data** in Settings > General).

- **Lore notes**, **Devotion shrines**, **One-shot chests** **Rift gates** (72 in the game; activated = the id is in the third list of the rift gate block of the character file, 5 for a character that has activated 5 gates) and **Blueprints** (learned formulas, from `formulas.gst` / `formulas.gsh` in the main save folder next to `main` and `user`; hardcore characters use `.gsh`, and the formulas are shared by all characters of that kind) (choose the type; for shrines and chests also the difficulty). A one-shot chest counts as opened when its quest token `DUNGEONCHEST…` is set in the quest file of the difficulty; the chest names are made from the token names (the game has no readable names for them), so they differ from the names on other sites and the list may contain chests that other lists do not count. Shrines come from the index of the game
  maps (67 in the game) and are compared with the shrine lists of the character file.
- Status: lore notes were checked against one real save (the 7 notes of that character matched). Shrines: the ids in the save were found
  in the game data; the first of the two lists in the save is the shrines that are done (a ruined shrine is restored, a desecrated one is cleansed) and the
  second the shrines that were found (confirmed on one character: the desecrated shrine in Wightmire is cleansed, the ruined one in the Burial Cave only found). Blueprints and one-shot chests follow when their place in the save file is understood.
- The game has about 315 lore note records; a few may not be collectible in a normal playthrough, so 100 % may not be reachable.

## Quest progress (new, Linux fork)

The **Checklist > Quests** tab reads the quest file of a saved character (`quests.gdd`) and shows every quest
as done, in progress or not started, with its tasks. Nothing is written to the save and the game does not have to
run; press **Refresh** after playing, because the game saves while it runs.

- Choose the character and the difficulty (Normal, Elite, Ultimate; custom campaigns are listed too).
- Filter by kind (main, side, bounty), by state, or search for a quest, region or task.
- Select a quest to see its tasks. The text of a task is shown while it is in progress.
- Quests of expansions you do not own show as not started.
- Status of this page: it reproduces the states of a real save (tasks done and in progress were checked against the
  tokens of that save), but it has not been compared quest by quest with the game yet. After a game update the file
  format may change; the page then says so instead of showing wrong data.

## More pages and functions

- **Set items:** the details of an item that belongs to a set show the set.
- **Blueprints:** the blueprint list shows what a blueprint needs and costs.
- **Weapon DPS:** weapons show a DPS value in the list and its breakdown in the details.
- **Builds > Spawn Profiles**: save a combination of items as a profile and spawn it at once.
- **Settings > General > Automation:** *Connect automatically* when Grim Dawn runs, and *Start together with Grim Dawn*
  (needs one Steam launch option, shown and copyable on that page).

## Settings > Tests (for development)

Research probes (map probe, walkability and fog of war probes, object list) and the Perfect Rolls statistics. They only read the game and write text files to the temp folder (/tmp on Linux); nothing here changes your character. You normally do not need this page.

## Troubleshooting

On Linux, start the app from a terminal with `./gdcompanion.sh` to see more
detail than the red message in the app. After a Grim Dawn update, run
`python3 gdcompanion-update.py` in the app folder: it shows your game build and
whether your bridge knows it.

If the game is not detected, choose its folder in Settings. Missing ArchiveTool,
unreadable archives, or an unwritable cache folder can prevent first-launch indexing.
Correct the cause and use Force Refresh Data; no fallback catalog is bundled.
Do not delete the whole local data folder: it also contains settings, bookmarks,
and character backups.

After a patch, unavailable functions may disable connection or specific features.
Do not bypass compatibility checks or mix bridge files from different releases.
For partial or unknown character changes, stop using that feature and report the
outcome instead of repeatedly retrying. Include app/game versions, expansions,
mods, status messages, and reproduction steps in an issue. Remove private details
from logs; do not upload character saves or extracted game data.

## Optional support

If you would like to support development, you can
[buy me a coffee on Ko-fi](https://ko-fi.com/bunnibranch). Donations are entirely
optional; every feature is available without donating. Bug reports, feedback,
and contributions are welcome too.
