GDCompanion for Linux (Proton) - standalone package
Based on the official GDCompanion v2.3.94 (GPL-3.0). Runs Grim Dawn's companion tool on Linux through Proton. Nothing to install except Steam, Proton and Grim Dawn:
the .NET runtime is inside this folder. Only the normal 64-bit game is supported (not Steam's "x86 Legacy" launch option).
The bridge (GrimDawnBridge.dll) is the official file with small binary patches of this fork (adapted to the game build named in VERSION, mod campaigns, respec with devotion above 100,
bookmarks in mod campaigns); it is NOT the unmodified official file (see "Game patches").
More detail on every feature: user-guide.md in this folder.

INSTALL (once)
  1. tar xzf GDCompanion-Linux-standalone-*.tar.gz, put the folder anywhere (e.g. ~/Games/GDCompanion).
  2. ./install-launcher.sh      adds "GDCompanion" to your application menu (optional; ./uninstall-launcher.sh removes it).
  3. Start the app (menu or ./gdcompanion.sh). First start: it finds the game, builds the item catalog (1-2 minutes).

EVERY TIME
  Start Grim Dawn through Steam, load a character, press Connect in the app. Or switch on Settings > General > Automation:
  "Connect automatically" and "Start GDCompanion together with Grim Dawn" (one Steam launch option, the app shows it with a Copy button).

HOW IT CONNECTS
  GrimDawnWineHelper.exe runs inside the game's Proton prefix. It loads GrimDawnBridge.dll into the game and relays the bridge to 127.0.0.1:27631.
  Pets invincible, Perfect Rolls, the object outline, the minimap modes and the outline map (N key), pins, entrances, radar markers on the maps and plugin unloading use a second small module, GDCompanionExt.dll, which the app loads into the game the first time
  you use one of them; it answers on 127.0.0.1:27632. Both ports are local only. Disconnect (or closing the app) switches everything back off.

DATA
  Settings, catalog, bookmarks and backups: ~/.local/share/GrimDawnCompanion   (do not delete it to fix problems; use Settings > General > Force Refresh Data for the catalog)

CHARACTER BACKUPS
  Why: respec, level, resource and quest-token changes go through the running game, and the game may save them at any time.
  Automatic: before every respec, level change, resource change and quest-token change the app copies the character's save folder to
  ~/.local/share/GrimDawnCompanion/character-backups (last 20 per character). Each copy is staged and verified (compared with the save) before it counts as a backup.
  By hand: Settings > General > Character backups > Back Up Now (backs up the most recently played character).
  Restore:
    1. Close Grim Dawn completely (the main menu is not enough: the game can still write the character; the app refuses while the game runs).
    2. Settings > General > Character backups > Refresh, select the backup, press Restore Selected, confirm.
    3. The backup is copied next to the save and checked first. Only then the current folder is RENAMED to the hidden folder ._<Name>.before-restore-<date>-... (never deleted)
       and the copy takes its place. If a step fails, the previous state is put back.

PERFECT ROLLS (experimental)
  Every random item stat takes its highest possible value (the game's own "maximum" function is used instead of the random one; nothing is written to your save by the app).
  Confirmed in single player: damage, defense, health, offensive ability, skill cooldown reduction, item conversion.
  Multiplayer: unknown, not recommended. Do not use it there.
    1. Connect, open Character Utilities > Assists, tick "Perfect Rolls".
    2. In the game: Exit to Main Menu and load the character again. Items you already hold keep their values until you do this.
    3. To switch it off: untick, then re-load the character the same way.
  After a game update it reports "build differs" and changes nothing until a new package comes.

CHECKLIST (lore notes, devotion shrines, one-shot chests, blueprints, rift gates)
  Compares the lore notes of the game with those a saved character has found (read from the character file, nothing is written). Open Database > Item Catalog once first.
  Shrines: choose the difficulty; the two shrine lists of the save are restored and found (confirmed on one character). Blueprints and chests follow later. Only compared with one save so far.

QUESTS (Checklist > Quests tab)
  Shows what is done, in progress or not started for every quest, read from the quest file of a saved character (nothing is written, the game need not run).
  Choose the character and the difficulty, filter by kind or state, select a quest for its tasks. Press Refresh after playing (the game saves while it runs).
  New and only compared with one save so far: report it if a state looks wrong.

MODS PAGE (experimental)
  Loads a mod plugin (.asi) into the running game without a plugin loader (no dinput8.dll / winmm.dll, no launch option).
    1. Copy the .asi file (plus its own files) into the game's x64 or compat folder. File name without spaces or special characters.
    2. Start the game, open Mods (experimental) in the app, press Refresh.
    3. Select the plugin, press Load now. Optional: tick Auto to load it every time the app connects
       (if the game ends during an automatic load, Auto is switched off for that plugin at the next connect).
    4. Unload: only from the MAIN MENU (Exit to Main Menu, do not quit). Select, press Unload, confirm. If the game crashes afterwards, that plugin
       does not support unloading: restart the game instead.
  Status: tested in the game: Load now (GrimCompare, Unique Tab after vcrun2022). Unload tested once (GrimCompare: stays loaded). NOT yet tested in the game:
  Auto (automatic loading), unloading Unique Tab, the crash guard. Treat them as experimental.
  Notes:
    - Use the Mods page OR a plugin loader, never both (every plugin would load twice). The page warns when it finds a loader.
    - GrimCompare cannot be unloaded: it pins itself in the game. Restart the game to remove it.
    - Unique Tab needs the VC++ 2022 runtime once:  protontricks 219990 vcrun2022   (game closed)
    - Automap (gd_automap.asi) does not run under Proton: it needs vertdll.dll, which Proton does not have.
    - A plugin that expects to start together with the game may not work when loaded late.

UPDATES
  Put the update .zip files and their .minisig files into the folder updates/ and run  python3 gdcompanion-update.py  (check) or  python3 gdcompanion-update.py --apply  (install). It tells you for each package whether it is new,
  already installed or older. Details in updates/README.txt.

GAME PATCHES (important)
  The official bridge only works with the exact game build it knows. After a Steam update of Grim Dawn, Assists, Resources, Respec, Level and affixed spawning stop working
  ("Unavailable: reconnect with the new bridge and a supported game build"). Run
      python3 gdcompanion-update.py
  It shows your game build and whether your bridge knows it. If not, a bridge for the new build has to come as an update package (or from the official project:
  the script reports the newest official release, but this fork's bridge has Linux and mod-campaign changes that an official one lacks, so it is only installed with --official).
  dump-exe.py makes the memory image of the running game that is needed to adapt a bridge.

FILES
  GDCompanion (+ .dll, libs)   the app, own .NET runtime
  GrimDawnBridge.dll           loaded into the game by the helper (patched official file)
  GrimDawnWineHelper.exe       runs in Proton, loads the bridge and relays it to 127.0.0.1:27631 (source in helper-source/)
  GDCompanionExt.dll           extension module in the game, 127.0.0.1:27632 (source in ext-source/)
  user-guide.md                the full user guide (every page and function)
  patch-bridge-build-20261113.py   the recipe that turns the official bridge into this fork's bridge (for game updates)
  gdcompanion.sh, install-launcher.sh, uninstall-launcher.sh   start / menu entry
  gdcompanion-update.py, dump-exe.py                            updates / bridge adaptation
  export-catalog.sh, export-campaign.sh, dump-dbr.sh            game data exports for your own use
  VERSION, RELEASE, updates/   version label, package ids, update drop folder        SHA256SUMS  checksums of everything

Only one copy of the app runs at a time (a second one would overwrite the settings of the first and could load the game module twice). A second start shows a short desktop notice and exits; for a deliberate second copy set GDC_ALLOW_SECOND_INSTANCE=1.

If something fails: the red message in the app, and ./gdcompanion.sh from a terminal shows more. A libicu warning is handled by the launcher automatically.
