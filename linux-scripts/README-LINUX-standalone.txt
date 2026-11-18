GDCompanion for Linux (Proton) - standalone package
Based on the official GDCompanion v2.3.94 (GPL-3.0). Runs Grim Dawn's companion tool on Linux through Proton. Nothing to install except Steam, Proton and Grim Dawn:
the .NET runtime is inside this folder. The bridge (GrimDawnBridge.dll) is the official file, adapted by binary patch for the game build named in VERSION (see "Game patches").

INSTALL (once)
  1. tar xzf GDCompanion-Linux-standalone-*.tar.gz, put the folder anywhere (e.g. ~/Games/GDCompanion).
  2. ./install-launcher.sh      adds "GDCompanion" to your application menu (optional).
  3. Start the app (menu or ./gdcompanion.sh). First start: it finds the game, builds the item catalog (1-2 minutes).

EVERY TIME
  Start Grim Dawn through Steam, load a character, press Connect in the app. Or switch on Settings > Automation:
  "Connect automatically" and "Start GDCompanion together with Grim Dawn" (one Steam launch option, the app shows it with a Copy button).

BACKUPS
  Before respec, level-up and resource changes the app copies the character's save folder to ~/.local/share/GrimDawnCompanion/character-backups (last 20 per character). Settings > Character Backups restores one (close the game first).

GAME PATCHES (important)
  The official bridge only works with the exact game build it knows. After a Steam update of Grim Dawn, Assists, Resources, Respec, Level and affixed spawning stop working
  ("Unavailable: reconnect with the new bridge and a supported game build"). Run
      python3 gdcompanion-update.py
  It shows your game build, whether your bridge knows it, and whether the newest official release does (checksum verified). With --apply it installs the official
  bridge if it is newer and knows your build; your old one is kept as GrimDawnBridge.dll.bak-<date>. If no official release knows your build yet, wait for one or ask for a patched bridge
  (dump-exe.py makes the memory image of the running game that is needed for that).

FILES
  GDCompanion (+ .dll, libs)   the app, own .NET runtime        GrimDawnBridge.dll        loaded into the game by the helper
  GrimDawnWineHelper.exe       runs in Proton, loads the bridge and relays it to 127.0.0.1:27631 (source in helper-source/)
  gdcompanion.sh, install-launcher.sh, uninstall-launcher.sh, gdcompanion-update.py, dump-exe.py, export-*.sh   helpers   SHA256SUMS  checksums of everything

If something fails: the red message in the app, and ./gdcompanion.sh from a terminal shows more. A libicu warning is handled by the launcher automatically.
