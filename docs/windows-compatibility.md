# Windows and Linux: one code base

**State: tested on Linux only. The app does not run on Windows yet; the parts listed below are missing and nothing has been tested there.**

The fork is built for Linux (Steam, Proton), but it is meant to stay usable on Windows as well. The rule for every new function: **write it so it works on both**,
and keep what is system specific in one place. This file is the audit of what is still Linux only (2026-11-23) and what that needs.

## Already neutral
- The game module `GDCompanionExt.dll` is a Windows DLL that runs inside the game on both systems. Its log and probe files go to `/tmp` under Wine and to the user's temp folder under Windows
  (`TempPath()`); the app names the folder in its messages.
- The app is Avalonia (runs on Windows, macOS and Linux). Settings, profiles and caches live in the local application data folder (`CompanionDataPaths`).
- The catalog builder has Windows branches (`CatalogService`). Pins, maps, outline map, profiles, collectibles and entrances only use game data, the module and the app's own files.
- Character saves are looked up in `Documents/My Games/Grim Dawn/save` (inside the Wine prefix on Linux).

## Linux only today (needs a Windows counterpart)
1. **Connection to the game** (`GameBridgeClient.Wine.cs`): the helper `GrimDawnWineHelper.exe` loads the bridge and forwards its pipe to a TCP port, the running game is found through `/proc`.
   Windows: find the process with `Process.GetProcessesByName`, load the DLL with `LoadLibrary` from a remote thread (the upstream `Injector` did that), talk to the bridge directly.
2. **Loading the module** (`GameBridgeClient.Ext.cs`, `GameBridgeClient.Mods.cs`): copies to `/tmp/...` with a Wine path (`Z:\tmp\...`). Windows: load from the app folder (no spaces problem there).
3. **Finding the game** (`GameLocator.cs`): Steam library folders of Linux and Flatpak. Windows: Steam registry key and the default `Program Files (x86)\Steam`, GOG.
4. **Wine prefix for the saves** (`CharacterBackup.cs`, uses `WinePrefix`): Windows has the saves in the user's Documents folder.
5. **Autostart with the game** (`AutoStart.cs`): a Steam launch option on Linux; Windows needs another way (or none).
6. **Packaging** (`linux-scripts/package-linux.sh`): a Windows package (the upstream `scripts/build.ps1` exists) with the app, the bridge and the module.
7. **Updater** (`gdcompanion-update.py`) and the release layout are written for the Linux package.

## What is needed to test it
A Windows machine (or a VM) with Grim Dawn to test the connection, the module and the saves. Until then the Windows parts are written by reading, not run.
