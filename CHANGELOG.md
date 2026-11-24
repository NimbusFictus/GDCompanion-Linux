# Changelog (draft: version table first, per-version details follow)

GDCompanion Linux (GDCL) is based on GDCompanion 2.3.94 (Windows) by BunniBranch. Versions follow [Semantic Versioning 2.0.0](https://semver.org/spec/v2.0.0.html).

- **1.0.0** is the state before Update 1 (the port base).
- Every update gets its number from its content: a **new function** raises the MINOR number (patch back to 0), a **fix, hardening, research probe or cosmetic change** raises the PATCH number.
- The old counter stays in the package files (`UPDATE.json` field `seq` = the Update number, and the `testN` in older file names), so the updater keeps working across both schemes.
- Kind: **F** = new function (minor), **P** = fix, hardening, probe or cosmetic (patch).

## Known problems (all versions)

- Rare game crash with the object outline or the outline map (mode 3): the game module calls game functions from its own thread, so a freed object or an unloaded region can be read at the wrong moment. Never observed so far; the fix is prepared and follows when it is reported.
- Some parts are Linux-only (see `docs/windows-compatibility.md`).
- The game module and the relay accept connections from the same computer without a password (127.0.0.1 only).

## Version table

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
| 8 | 1.5.0 | F | 2026-11-19 | automatic character backup |
| 9 | 1.6.0 | F | 2026-11-18 | Settings > Character Backups has a new button "Back Up Now" (backs up the most recently played character, works without the respec/level/resource func… |
| 10 | 1.6.1 | P | 2026-11-18 | OFFICIAL GrimDawnBridge.dll v2.3.94 with the constants for the Grim Dawn build of 2026-11-13 (GPLv3 binary patch, 38 values changed) |
| 11 | 1.6.2 | P | 2026-11-18 | like test10 (bridge patched for the 2026-11-13 game build) PLUS one more byte: the check "ERROR RESOURCE_CUSTOM_CAMPAIGN_REWARDS_UNVERIFIED" is switch… |
| 12 | 1.7.0 | F | 2026-11-18 | makes the Companion work with GrindlessMax. Findings from your campaign-export.tar.gz (GrindlessMax vs base game) |
| 13 | 1.7.1 | P | 2026-11-18 | character backup finds the saves in Steam Cloud's local folder |
| 14 | 1.8.0 | F | 2026-11-18 | Character Utilities > Character Resources shows a second line under the level cap |
| 15 | 1.9.0 | F | 2026-11-18 | Mastery Respec has a new checkbox "Also give me the game's own Attribute Reset potion" |
| 16 | 1.10.0 | F | 2026-11-19 | Character Resources shows the campaign by name above the rules line, e.g |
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
| 137 | 1.64.0 | F | (not released yet) | Collected: radar markers on the enlarged minimap (N 2), fixes of six audit rounds, Linux/Windows groundwork (provisional) |
