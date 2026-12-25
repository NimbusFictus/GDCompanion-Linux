# GDCompanion Linux

A companion for Grim Dawn on Linux (Steam and Proton), made for single-player tinkering: trying out
gear, rebuilding a character, and finding your way around Cairn.

It brings an item browser, quest and POI radar, maps with pins, position bookmarks, and character
tools into one desktop app. It builds its catalogs from your own installed game, so the available
items and data come from the content you have. No game files or extracted catalogs are included.

> **Based on [GDCompanion 2.3.94 (Windows)](https://github.com/BunniBranch/GDCompanion) by BunniBranch**, under the same GPL-3.0 license.
> See [What is different from the original](#what-is-different-from-the-original).
> The port was written by Claude (an AI model by Anthropic) with ideas, direction, and testing by Nimbus, see [AUTHORS.md](AUTHORS.md).

> **Tested on Linux only** (CachyOS, Steam with Proton). It does **not** run on Windows yet: the parts that find the game and
> connect to it are written for Linux, and nothing has been tested there. On Windows, please use the
> [original GDCompanion](https://github.com/BunniBranch/GDCompanion). Help with a Windows version is welcome, see
> [docs/windows-compatibility.md](docs/windows-compatibility.md).

This is an unofficial community project. It is not endorsed by BunniBranch and not affiliated with or
endorsed by Crate Entertainment.

## What is different from the original

**Changed to run on Linux**
- The user interface uses Avalonia instead of WPF.
- A small Wine helper loads the bridge into the game under Proton and passes the connection on to the app.
- The game, its Proton version, and the saves are found in the Linux Steam folders.
- The .NET runtime is included; nothing else has to be installed.
- The bridge is the official file with small patches: game version 1.3.1.2, resources and bookmarks in
  mod campaigns, respec with more than 100 devotion points.

**Added**
- **Items and builds:** more filters, weapon DPS, Drop Catalog, Monsters and Pets pages, spawn profiles,
  comparing a Grim Tools build with your character
- **Maps:** bigger minimap, outline map, map opacity, pins for monsters, entrances, and things not found yet
- **Character:** automatic backups before every change, checklists, quest progress
- **In the game (experimental):** Pets invincible, Perfect Rolls, outline of destroyable objects, Mods page
- **App:** settings profiles, automatic connection, updater with signed packages

**Not available here**
- Windows and the 32-bit game (x86 Legacy)
- hotkeys for position bookmarks

Item spawning, radar, bookmarks, respec, resources, the other assists, and the quest token inspector come
from the original. The full list is in [CHANGES-FROM-ORIGINAL.md](CHANGES-FROM-ORIGINAL.md).

## What you can do

- **Browse and spawn items.** Search by name, category, classification, source,
  or record path. Filter by slot, damage type (or pet bonus), resistance, level
  range, and whether an item can take a prefix or suffix. Compatible equipment
  supports prefix and suffix selection, with readable affix names and bonus summaries.
- **See where an item drops.** Database > Drop Catalog lists the monsters that
  can drop an item and can pin them on the radar.
- **Keep track of quests and places.** The radar shows active quest targets and
  points of interest around the minimap, with hover labels, POI filters, and
  directional markers for distant targets in the current connected map region.
  Supported game builds use an in-game renderer, including in Fullscreen.
- **Save places to return to.** Position bookmarks stay available across app
  restarts and characters, with location labels. Returns
  require a compatible campaign world and installed map data.
- **Rework a character.** Respec Character inspects your build before offering
  a confirmed reset of skills, masteries, and devotions. Character Utilities > Resources
  lets you set money and unspent point balances within checked limits, or raise
  your level up to the loaded campaign's cap.
- **Use optional gameplay assists.** Invincibility, unlimited available energy,
  faster movement, and instant player skill cooldowns can be toggled for your
  local session. They are not automatically restored on the next session.
  **Pets invincible** and **Perfect Rolls** are experimental.
- **Find blueprints and inspect quest tokens.** Browse installed blueprint
  records to spawn and learn them. The token inspector checks the loaded
  character and asks for confirmation before granting or removing a token.
- **Use the maps.** The N key switches between the minimap, a bigger minimap, and an
  outline map. Pins show monsters, entrances, and what your character has not found yet.
- **Check your progress.** Checklists for lore notes, shrines, chests, blueprints, and
  rift gates, and the quest progress of a saved character.
- **Character backups.** The app copies the character's save folder
  before every respec, level, resource, or quest-token change, and you can back
  up or restore by hand in Settings.
- **Mods page (experimental).** Load a mod plugin (`.asi`) into the
  running game without a separate plugin loader.

The [user guide](docs/user-guide.md) explains each feature step by step.

## Before you change a character

Keep a separate, restorable backup of your saves. Steam Cloud is not a backup.
Even though the app works through the running game rather than editing save
files directly, Grim Dawn can autosave changes. Level changes may also trigger
achievements. The automatic character backups help, but they live
on the same disk as your saves; keep your own copy as well.

GDCompanion is intended for **local, single-player play only**. Compatibility
checks and confirmations help catch unsupported situations, but they cannot
promise that every build, mod, or quest state is safe. Try character-changing
features on a disposable character first.

## Requirements

- A 64-bit Linux desktop with Steam, Proton, and Grim Dawn installed. The game
  must run with the normal 64-bit launch; the **x86 Legacy** launch option is not
  supported.
- Nothing else: the standalone package brings its own .NET runtime.
- The game's `ArchiveTool.exe` and readable game archives. The app runs
  `ArchiveTool.exe` through Proton's Wine to build the catalog, and writes to
  `~/.local/share/GrimDawnCompanion`.

Installed expansions are indexed along with the base game. Some features need
a verified game build and may be unavailable after a patch until compatibility
is confirmed. Do not assume every mod or custom campaign is supported.

Radar uses the verified in-game renderer and works in Fullscreen and windowed
modes. It remains unavailable when the installed build fails native checks.

## Getting started

Why these steps: the app has to find the game, build its item catalog once, and
then load the bridge into the running game through the Wine helper.

1. Unpack the package: `tar xzf GDCompanion-Linux-standalone-*.tar.gz`, and move
   the folder where you want it (for example `~/Games/GDCompanion`).
2. Optional: run `./install-launcher.sh` in that folder. It adds **GDCompanion**
   to your application menu.
3. Start Grim Dawn through Steam and load a single-player character.
4. Start the app from the menu or with `./gdcompanion.sh`. The first launch finds
   the game and builds the local catalog (a few minutes); later launches reuse it.
5. Wait until the status shows **Ready**, then press **Connect to Game**.

Optional: in **Settings > Automation (optional)** tick **Connect automatically
when Grim Dawn is running** and **Start GDCompanion together with Grim Dawn**
(the app shows the Steam launch option with a Copy button).

If something fails, read the red message in the app; `./gdcompanion.sh` started
from a terminal prints more detail.

If the game folder is not detected, select it in **Settings**. If indexing fails,
check the installation and file permissions, then use **Force Refresh Data**.
There is no bundled fallback catalog.

Releases of GDCompanion Linux are signed (minisign format, public key in `release.pub`); the updater refuses
packages without a valid signature. The Windows DLLs themselves carry no Authenticode signature. The app loads a local DLL bridge into the game
when you connect, which may prompt antivirus warnings. The source of the parts
of this project (Wine helper, game module, scripts, the recipe that patches the bridge)
ships with the package. Do not disable your security software just to run it.
The bridge has no network access or anti-cheat bypass behavior. The
bridge is the official `GrimDawnBridge.dll` with small binary patches of this
fork (game build adaptation, mod campaigns, respec with devotion above 100,
bookmarks in mod campaigns); it is not the unmodified official file. Its pipe is
relayed by `GrimDawnWineHelper.exe` to TCP `127.0.0.1:27631`. Pets invincible,
Perfect Rolls, and plugin unloading use a second small module,
`GDCompanionExt.dll`, which listens on `127.0.0.1:27632`. Both ports are local only.

Steam must be the native package. With Steam from Flatpak or Snap the game folder may be
found, but **Connect** is not supported: the sandbox hides the paths the bridge needs.

Choose **Disconnect** when you are finished. It stops active assists and radar
and requests that the bridge unload without closing the game. The
**Automatically Unload Bridge When Closing** setting is also enabled by default.

## Local data and privacy

Settings, compatibility information, generated catalogs, saved bookmarks, and
character backups are stored in `~/.local/share/GrimDawnCompanion` (or `$XDG_DATA_HOME/GrimDawnCompanion`
if you set `XDG_DATA_HOME`). Character backups are in its `character-backups` folder.

The folder keeps its original name even though the app is now called GDCompanion.
Bookmark data is local and is not synced by Steam Cloud; back it up separately
if you want to keep it.

Catalog generation reads the installed game archives without modifying them.
The app does not distribute or grant rights to the game's data, and generated
catalogs should not be shared with the repository or in release packages.

Do not delete the local data folder as a first troubleshooting step: it also
contains your settings, bookmarks, and character backups. Use **Force Refresh
Data** to rebuild catalog data instead.

## Current limits

- Bookmark returns support outdoor campaign areas, not dungeons or challenge maps.
  In mod campaigns they work (confirmed in the game in the
  GrindlessMax campaign); other custom campaigns are untested. Travel to unloaded
  numbered surface regions is implemented, but broader live validation is still pending. Once native travel starts, disconnecting or
  a timeout does not cancel it; check the game before trying again.
- Radar targets belong to the current connected map region. Possible spawn
  locations are not a guarantee that an enemy is there, and some scripted quest
  placements can only be resolved from live game data.
- Equipment-affix spawning (prefix and suffix) is confirmed in the game
  (GrindlessMax campaign); more testing in other campaigns is welcome. Above-cap resource
  save/reload behavior still needs live validation. Natural Cap Bypass is off by default; above-cap values
  may not survive saves or work with every mod.
- After a Grim Dawn update, the bridge features stop working until a bridge for
  the new game build is installed (`python3 gdcompanion-update.py` shows
  your game build and whether your bridge knows it).
- Perfect Rolls is confirmed in single player only. Whether it works in
  multiplayer is unknown, and it is not recommended there.
- The Mods page is experimental; not every plugin works when it is loaded into
  an already running game, and Automap (`gd_automap.asi`) does not run under Proton.

The [user guide](docs/user-guide.md) explains feature behavior, safeguards,
and troubleshooting in more detail.

## Building from source

You need the **.NET 8 SDK** and either `x86_64-w64-mingw32-g++` (Arch/CachyOS:
`sudo pacman -S mingw-w64-gcc`) or Docker for the two small Windows-side pieces.

From the project folder:

```bash
linux-scripts/package-linux.sh <version label> <path to GrimDawnBridge.dll> <app seq> <bridge seq> [out dir]
```

It publishes the app self-contained for `linux-x64`, builds `GrimDawnWineHelper.exe`
and `GDCompanionExt.dll` if they are missing (with mingw, or in a throw-away
Ubuntu container), copies the helper scripts, and writes
`GDCompanion-Linux-standalone-<label>.tar.gz` with a `SHA256SUMS` list inside.
The bridge DLL is not compiled here: it is the official file patched with
`linux-scripts/patch-bridge-build-20261113.py`. The test suite runs with
`dotnet run --project src/GrimDawnCompanion.Tests -c Release`; checks that need
an installed game stop with a message where Grim Dawn is not installed.

New source files must be added to `scripts/source-manifest.txt`.

Generated catalogs, extracted game data, and character saves should stay local
and must not be uploaded. See the [developer guide](docs/developer-guide.md)
for architecture, testing, and packaging details.

## Feedback

Bug reports and suggestions are welcome in this repository's **Issues** section.
Include the Companion version, game version, installed expansions or mods, what
you expected, and what happened instead. Remove personal paths or other private
details from logs, and do not attach saves or extracted game data.

For compatibility problems, include the status message and whether the issue
started after a game update. If connection is blocked, do not bypass the check
or copy bridge files from a different release. Use the complete matching package.
For a partial or unverified character change, do not repeatedly retry it; stop
using that feature and include the reported outcome in your bug report.

Contributions are welcome. Keep changes focused, describe how you tested them,
and retain the relevant license and copyright notices. Discuss larger changes
in an issue before spending a lot of time on an implementation.

## Licensing and redistribution

Copyright (C) 2026 BunniBranch and contributors. GDCompanion Linux is a modified version,
see [COPYRIGHT.md](COPYRIGHT.md).

Except where a file or component has its own notice, GDCompanion's original
source code, documentation, and artwork are offered under the
[GNU General Public License, version 3 only](LICENSE) (`GPL-3.0-only`), to the
extent copyright and licensable rights exist. This is version 3 only, not
"version 3 or any later version."

You may use, modify, and redistribute the software, including commercially,
under the license's conditions. When sharing copies or modified versions,
retain the required notices and license, identify your changes as required,
and meet the applicable GPLv3 source-availability obligations. Every
release comes with the matching source archive; the package also carries the source of its two
Windows-side pieces in `helper-source/` and `ext-source/`.

The software is provided **without warranty**, including warranties of
merchantability or fitness for a particular purpose. Read the [full license](LICENSE)
for the actual terms; this overview does not replace it. The GNU project's
[licensing FAQ](https://www.gnu.org/licenses/gpl-faq.en.html) provides additional
background.

Third-party components retain their own licenses: MinHook uses the 2-clause BSD
license, its bundled disassembler retains its upstream notices, and the
unmodified Pirata One font uses the SIL Open Font License 1.1. See
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) for credits and license locations.

Grim Dawn, its game content, and third-party mods are **not** relicensed by this
project. This license grants no rights to distribute their assets. The app's
original artwork/icon was generated using OpenAI tools at the maintainer's
direction; no exclusive copyright is asserted over purely AI-generated elements.
See [COPYRIGHT.md](COPYRIGHT.md) for the full project notice.
