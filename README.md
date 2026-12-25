# GDCompanion Linux

> **GDCompanion Linux**, based on GDCompanion 2.3.94 (Windows) by BunniBranch, under the same GPL-3.0 license.
> The port was written by Claude (an AI model by Anthropic) with ideas, direction and testing by Nimbus; see [AUTHORS.md](AUTHORS.md) and [CHANGELOG.md](CHANGELOG.md).
> The package you install is described in `linux-scripts/README-LINUX-standalone.txt` (it ships inside every package as `README-LINUX.txt`).
> The app uses Avalonia instead of WPF, and a small Wine helper (`GrimDawnWineHelper.exe`) loads the bridge into the game and relays it to the app.
> Sections marked **(Windows original)** describe the upstream Windows app and are kept for reference; they do not apply to the Linux package.

A companion for Grim Dawn, made for single-player tinkering: trying out
gear, rebuilding a character, and finding your way around Cairn. The original
is a Windows app; this fork runs it on Linux next to Grim Dawn under Proton.

GDCompanion brings an item browser, quest and POI radar, saved position bookmarks,
and character tools into one desktop app. It builds its catalogs from your own
installed game, so the available items and data come from the content you have.
No game files or extracted catalogs are included in the download.

GDCompanion is an unofficial community project by BunniBranch; GDCompanion Linux is a separate
port of it and not endorsed by BunniBranch unless stated. Neither is affiliated with or endorsed by
Crate Entertainment.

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
  The Linux fork adds **Pets invincible** and **Perfect Rolls** (both experimental).
- **Find blueprints and inspect quest tokens.** Browse installed blueprint
  records to spawn and learn them. The token inspector checks the loaded
  character and asks for confirmation before granting or removing a token.
- **Character backups (Linux fork).** The app copies the character's save folder
  before every respec, level, resource, or quest-token change, and you can back
  up or restore by hand in Settings.
- **Mods page (Linux fork, experimental).** Load a mod plugin (`.asi`) into the
  running game without a separate plugin loader.

The [user guide](docs/user-guide.md) explains each feature step by step.

## Before you change a character

Keep a separate, restorable backup of your saves. Steam Cloud is not a backup.
Even though the app works through the running game rather than editing save
files directly, Grim Dawn can autosave changes. Level changes may also trigger
achievements. The Linux fork's automatic character backups help, but they live
on the same disk as your saves; keep your own copy as well.

GDCompanion is intended for **local, single-player play only**. Compatibility
checks and confirmations help catch unsupported situations, but they cannot
promise that every build, mod, or quest state is safe. Try character-changing
features on a disposable character first.

## Requirements

### Linux fork

- A 64-bit Linux desktop with Steam, Proton, and Grim Dawn installed. The game
  must run with the normal 64-bit launch; the **x86 Legacy** launch option is not
  supported by the Linux package.
- Nothing else: the standalone package brings its own .NET runtime.
- The game's `ArchiveTool.exe` and readable game archives. The app runs
  `ArchiveTool.exe` through Proton's Wine to build the catalog, and writes to
  `~/.local/share/GrimDawnCompanion`.

### Windows original

- A Windows PC. Download the package matching the game process you use:
  `win-x64` for the normal 64-bit launch or `win-x86` for Steam's **x86 Legacy**
  launch option. Other editions are not currently supported.
- The matching **.NET 8 Desktop Runtime** (x64 or x86) to run the app. The SDK
  is only needed if you want to build it yourself.
- The game's `ArchiveTool.exe`, readable game archives, and permission to write
  to your local application-data folder for catalog generation.

Installed expansions are indexed along with the base game. Some features need
a verified game build and may be unavailable after a patch until compatibility
is confirmed. Do not assume every mod or custom campaign is supported.

Radar uses the verified in-game renderer and works in Fullscreen and windowed
modes. It remains unavailable when the installed build fails native checks.

## Getting started

### Linux fork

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

### Windows original

1. Download the Windows ZIP from this repository's **Releases** section, when
   available, and extract the whole archive into a folder. Keep the supplied
   files together.
2. Install the .NET 8 Desktop Runtime matching that package if it is not already
   installed.
3. Start Grim Dawn with the matching Steam launch option and load a single-player
   character.
4. Run `GDCompanion.exe`. The first launch builds a local catalog and can take
   several minutes. Later launches reuse and check the cache.
5. Wait for compatibility and catalog status to show **Ready**, then choose
   **Connect to Game**. Use Database, Navigation, or Character Utilities
   depending on what you want to do.

### Both versions

If the game folder is not detected, select it in **Settings**. If indexing fails,
check the installation and file permissions, then use **Force Refresh Data**.
There is no bundled fallback catalog.

Releases of GDCompanion Linux are signed (minisign format, public key in `release.pub`); the updater refuses
packages without a valid signature. The Windows DLLs themselves carry no Authenticode signature. The app loads a local DLL bridge into the game
when you connect, which may prompt antivirus warnings. The source of the parts
added for Linux (Wine helper, game module, scripts, the recipe that patches the bridge)
ships with the package. Do not disable your security software just to run it.
The bridge has no network access or anti-cheat bypass behavior. On Linux the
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

**(Windows original)** The x86 Legacy package currently supports catalog browsing,
ordinary item and blueprint spawning, compatibility verification, and clean
disconnect. Equipment affix spawning, Navigation, and Character Utilities remain
x64-only because they depend on architecture-specific game layouts that have not
been verified on x86. Unsupported pages stay capability-gated rather than reusing
x64 addresses.

## Local data and privacy

Settings, compatibility information, generated catalogs, saved bookmarks, and
(Linux fork) character backups are stored in:

- Linux fork: `~/.local/share/GrimDawnCompanion` (or `$XDG_DATA_HOME/GrimDawnCompanion`
  if you set `XDG_DATA_HOME`). Character backups are in its `character-backups` folder.
- Windows original: `%LOCALAPPDATA%\GrimDawnCompanion`.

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
  In mod campaigns they work with this fork's bridge (confirmed in the game in the
  GrindlessMax campaign); other custom campaigns are untested. Travel to unloaded
  numbered surface regions is implemented, but broader live validation is still pending. Once native travel starts, disconnecting or
  a timeout does not cancel it; check the game before trying again.
- Radar targets belong to the current connected map region. Possible spawn
  locations are not a guarantee that an enemy is there, and some scripted quest
  placements can only be resolved from live game data.
- Equipment-affix spawning (prefix and suffix) is confirmed in the game on this Linux fork
  (GrindlessMax campaign); more testing in other campaigns is welcome. Above-cap resource
  save/reload behavior still needs live validation. Natural Cap Bypass is off by default; above-cap values
  may not survive saves or work with every mod.
- After a Grim Dawn update, the bridge features stop working until a bridge for
  the new game build is installed (Linux: `python3 gdcompanion-update.py` shows
  your game build and whether your bridge knows it).
- Perfect Rolls is confirmed in single player only. Whether it works in
  multiplayer is unknown, and it is not recommended there.
- The Mods page is experimental; not every plugin works when it is loaded into
  an already running game, and Automap (`gd_automap.asi`) does not run under Proton.

The [user guide](docs/user-guide.md) explains feature behavior, safeguards,
and troubleshooting in more detail.

## Building from source

### Linux fork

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

### Windows original

You will need the **.NET 8 SDK**, Visual Studio with **Desktop development with
C++**, MSVC x64 and x86 tools, the Windows SDK, CMake, and Ninja.

From the project folder, run:

```powershell
.\scripts\build.ps1
.\scripts\build.ps1 -Architecture x86
```

The full test suite requires a local Steam game installation with the tested
expansions. To compile and package without those installed-game checks, run:

```powershell
.\scripts\build.ps1 -Architecture x64 -SkipTests
```

Skipping tests does not make a build a validated release. The build produces
both a Windows ZIP and its matching source ZIP; publish them together with
equally accessible downloads. New source files must be added to
`scripts/source-manifest.txt`.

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

## Support the project

GDCompanion is free to use. If it has been useful to you and you would like to
support its development, you can [buy me a coffee on Ko-fi](https://ko-fi.com/bunnibranch).

No pressure—donations are optional and no features are locked behind them.
Reporting bugs, sharing feedback, and contributing improvements are helpful too.

## Licensing and redistribution

Copyright (C) 2026 BunniBranch and contributors.

Except where a file or component has its own notice, GDCompanion's original
source code, documentation, and artwork are offered under the
[GNU General Public License, version 3 only](LICENSE) (`GPL-3.0-only`), to the
extent copyright and licensable rights exist. This is version 3 only, not
"version 3 or any later version."

You may use, modify, and redistribute the software, including commercially,
under the license's conditions. When sharing copies or modified versions,
retain the required notices and license, identify your changes as required,
and meet the applicable GPLv3 source-availability obligations. The upstream
release workflow **(Windows original)** is to publish the matching source ZIP
alongside each Windows ZIP with equally accessible download links, not a
binary-only release. The Linux package carries the source of its two Windows-side
pieces in `helper-source/` and `ext-source/`.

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
