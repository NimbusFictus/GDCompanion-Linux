# GDCompanion developer guide

See the [README](../README.md) for build prerequisites and licensing, and the
[user guide](user-guide.md) for current feature boundaries and save precautions.

This repository is the Linux (Steam / Proton) fork of GDCompanion 2.3.94.
Sections marked **(Windows original)** describe the upstream Windows build and
are kept for reference.

## Project layout

- `GrimDawnCompanion.App`: Avalonia interface (the Windows original uses WPF),
  navigation controls, native-radar orchestration, Mods page, character backups.
- `GrimDawnCompanion.Core`: archive parsing (ArchiveTool runs through Proton's
  Wine), local catalogs, compatibility checks, character backups
  (`CharacterBackup.cs`), and the bridge client. On Linux the client talks TCP to
  the Wine helper's relay (`GameBridgeClient.Wine.cs`) and to the extension module
  (`GameBridgeClient.Ext.cs`, `GameBridgeClient.Mods.cs`). The Windows original
  injects the bridge itself and uses the named pipe directly.
- `GrimDawnWineHelper`: `GrimDawnWineHelper.exe`, the Windows-side helper of the
  Linux port (MinGW build). Runs inside the game's Proton prefix.
- `GDCompanionExt`: `GDCompanionExt.dll`, a small extension module of the Linux
  fork loaded into the game next to the bridge (Pets invincible, Perfect Rolls,
  big-map pins, plugin unloading). MinGW build; it uses no C++ type of the game.
- `GrimDawnBridge`: upstream source of the native x64 bridge plus a deliberately
  minimal x86 bridge. The Linux package does not build it: it ships the official
  `GrimDawnBridge.dll` with this fork's binary patches
  (`linux-scripts/patch-bridge-build-20261113.py`).
- `GrimDawnCompanion.CatalogBuilder`: optional local catalog inspection tool.
- `GrimDawnCompanion.ConnectProbe`: small console tool that locates the game and
  tries a bridge connection.
- `GrimDawnCompanion.Tests`: managed integration and regression checks. Native
  transaction/behavior tests are built from `GrimDawnBridge` (Windows original).
- `linux-scripts/`: packaging, launcher, updater, and data-export helpers of the
  Linux fork (see `README-LINUX-standalone.txt`).

## Linux connection layout

```
GDCompanion (Linux, .NET)
  |-- TCP 127.0.0.1:27631 --> GrimDawnWineHelper.exe relay --> \\.\pipe\GrimDawnCompanion.<pid> --> GrimDawnBridge.dll (in Grim Dawn.exe)
  `-- TCP 127.0.0.1:27632 --> GDCompanionExt.dll (in Grim Dawn.exe)
```

`GrimDawnWineHelper.exe` commands (run with the game's Proton `wine64` and `WINEPREFIX`):

- `status`: prints `PID <n>` of `Grim Dawn.exe` and whether the bridge is loaded;
  exit 0 = game found, 2 = game not found.
- `inject <dll path>`: loads a DLL into `Grim Dawn.exe` (CreateRemoteThread +
  LoadLibraryW). Used for the bridge, the extension module, and Mods page plugins.
  Paths with spaces break LoadLibraryW over the command line, so the app copies
  the bridge and module to `/tmp/GrimDawnBridge_<pid>.dll` and
  `/tmp/GDCompanionExt_<pid>.dll`, and reaches a plugin folder with spaces through a
  `/tmp/gdc-plugins-<hash>` directory symlink.
- `relay <port>`: listens on `127.0.0.1:<port>` and forwards bytes between one
  client and the bridge's named pipe. Ends when the game is gone.

Exit codes: 0 ok, 1 usage, 2 game not found, 3 OpenProcess, 4 VirtualAllocEx,
5 WriteProcessMemory, 6 LoadLibraryW address, 7 CreateRemoteThread,
8 LoadLibraryW failed, 9 socket error, 10 bridge already loaded (not loaded again),
11 LoadLibraryW did not finish in 15 s, 12 the game's module list could not be read
(the app then checks /proc/<pid>/maps itself and may retry with `inject <dll> nocheck`).
`status` prints `BRIDGE loaded`, `not loaded` or `unknown`.

### Extension module protocol (127.0.0.1:27632)

One text line per command, one connection at a time, no login (local only).
The module is loaded on first use (`EnsureExtensionAsync`). Everything is looked
up by exported name in `Game.dll`; if a name, byte pattern, or table layout does
not match the known build, nothing is patched and the answer says why.

| Command | Reply |
|---|---|
| `PING` / `STATUS` | `PONG EXT 1 slot=<n> pets=0\|1 rolls=0\|1`, or `PONG EXT 0 <init error>` |
| `PETS 1` / `PETS 0` | `OK PETS 1\|0`, or `ERROR <init error>` / `ERROR PATCH_FAILED` |
| `ROLLS 1` / `ROLLS 0` | `OK ROLLS 1\|0 n=<targets>`, or `ERROR <code> <detail>` (`EXPORT_MISSING`, `BUILD_DIFFERS`, `OUT_OF_RANGE`) |
| `ROLLS ?` | `ROLLS 0\|1 n=<targets>` |
| `ROLLSTATS` | `ROLLSTATS on=0\|1`, one `<label> <calls>` line per patched function, a `LOG` block (last 24 rolls), `END` |
| `MAPWATCH <table rva> <render rva>` (hex) / `MAPWATCH 0` | `OK MAPWATCH`, or `ERROR <reason>` (`bad numbers`, ...) |
| `MAPSTATS` | `MAPSTATS watch=.. drawPins=.. drawCross=.. drawn=.. maps=..`, one `MAP ...` line per map object, `END` |
| `MAPDRAW <pins 0/1> <cross 0/1>` | `OK MAPDRAW <pins> <cross>`, or `ERROR MAPWATCH_FIRST` |
| `MAPPINS <n> x,z,k;x,z,k;...` | `OK MAPPINS <count>` (at most 800) |
| `PROBE <vtable rva hex>` | read-only memory scan: `PROBE exe=.. table=..`, result lines, `END`; `ERROR BAD_RVA` |
| `FREEPLUGIN <name>.asi` | `OK FREEPLUGIN unloaded`, `OK FREEPLUGIN still-loaded` (another reference or a self-pinned plugin keeps it), `ERROR NOT_LOADED`, `ERROR BAD_NAME` (plain `*.asi` names only, no path) |
| `SHUTDOWN` | `OK SHUTDOWN`; puts every switch back first, else `ERROR PETS_RESTORE_FAILED` / `ROLLS_RESTORE_FAILED` / `MAPWATCH_RESTORE_FAILED (module stays loaded)` |
| anything else | `ERROR UNKNOWN_COMMAND` |

The module only frees itself after no game thread is executing inside it. It
writes a log to `/tmp/gdcompanion-ext.log` (`Z:\tmp\` inside Wine).

The bridge loads only when the user connects. It has no network access, stealth,
persistence, multiplayer support, or anti-cheat bypass. Export verification and
feature-specific executable guards must remain intact; an unresolved or unsupported
operation must not guess addresses or blindly retry writes.

## Building and testing

### Linux fork

- App: `dotnet build src/GrimDawnCompanion.App -c Release` (.NET 8 SDK).
- Wine helper: `src/GrimDawnWineHelper/build.sh`; extension module:
  `src/GDCompanionExt/build.sh`. Both need `x86_64-w64-mingw32-g++`
  (Arch/CachyOS: `sudo pacman -S mingw-w64-gcc`).
- Package: `linux-scripts/package-linux.sh <version label> <GrimDawnBridge.dll> <app seq> <bridge seq> [out dir]`.
  It publishes the app self-contained for `linux-x64`, builds the helper and the
  module if their binaries are missing (locally or in a throw-away Ubuntu Docker
  container), and writes `GDCompanion-Linux-standalone-<label>.tar.gz` containing
  the app, `GrimDawnBridge.dll`, `GrimDawnWineHelper.exe`, `GDCompanionExt.dll`,
  `helper-source/`, `ext-source/`, the launcher/updater/export scripts,
  `README-LINUX.txt`, `VERSION`, `RELEASE`, `updates/README.txt`, and `SHA256SUMS`.
- Bridge: `python3 linux-scripts/patch-bridge-build-20261113.py <input GrimDawnBridge.dll> [output]`
  rebuilds the shipped bridge from the official file (`GrimDawnBridge.dll` in
  `GDCompanion-v2.3.94-win-x64.zip` of the
  [official release](https://github.com/BunniBranch/GDCompanion/releases/tag/v2.3.94), sha256
  `ebcc0f3d6b3db7c6a7faf035291c6286c0961e9ff8bdeff617e9ed1fb0485ead`);
  every patch checks the bytes
  it replaces and writes nothing if one differs. `linux-scripts/dump-exe.py` dumps
  the running game's executable image, which is needed to adapt a bridge to a new
  game build.
- Tests: `dotnet run --project src/GrimDawnCompanion.Tests -c Release` from the
  repository root. Checks that read the old WPF source are reported as skipped;
  installed-game checks stop with a clear message where Grim Dawn is not installed.

### Windows original

From the source root in PowerShell:

```powershell
.\scripts\build.ps1
.\scripts\build.ps1 -Architecture x86
```

The script uses Visual Studio's matching C++ environment, CMake/Ninja, and the
.NET 8 SDK to build the bridge and app, run native/managed checks, and package
releases. Native transaction tests are x64-only; the managed suite verifies the
x86 export surface, PE architecture, and fail-closed capability boundary.
It prefers the local `.tools/dotnet-sdk` if present, otherwise the installed SDK.
The full suite requires a local Steam installation with the tested expansions;
installed-data checks generate their own isolated catalog under ignored `tmp/`.

`-SkipTests` compiles/packages without those checks and is not a validated release.
Automated fake-runtime tests are not equivalent to live mutation/save/reload tests.
Do not use a real character for mutation testing without explicit authorization
and a separate restorable backup.

The `--smoke-test-window` app argument tests cold app startup with an isolated
temporary profile, without connecting to the game. It produces `startup-result.json`
and leaves the temporary profile local; it is not manual visual validation.

Menu description expectations live in
`src/GrimDawnCompanion.Tests/Fixtures/approved-menu-wording.md`. Keep this fixture
in source distributions. The tests do not depend on historical wording proposals
or private development notes.

The app icon/title assets are supplied. Regeneration with `scripts/build_icon.py`
additionally requires Python 3 and Pillow, not needed for an ordinary build.

## Local data

`CompanionDataPaths` uses .NET's local application-data folder plus
`GrimDawnCompanion`: on Linux `~/.local/share/GrimDawnCompanion` (or
`$XDG_DATA_HOME/GrimDawnCompanion`), on Windows `%LOCALAPPDATA%\GrimDawnCompanion`.
Character backups go to its `character-backups/<character>/<yyyyMMdd-HHmmss>-<reason>/`
folders (`data/` plus `origin.txt`), 20 kept per character.

## Catalogs and patches

No generated game catalog belongs in the repository or release. First launch
uses the installed game's ArchiveTool and readable archives to build a local
catalog; later launches verify/reuse the cache. Force Refresh Data rebuilds it.
Installed archives are read-only. Unknown builds or unavailable exports disable
connection or the affected capability rather than weakening compatibility guards.

Keep extracted archives, DBR records, generated catalogs, saves, test profiles,
research, logs, signing credentials, and toolchains local. Ignore rules are not
a complete privacy audit: inspect the files before publishing.

## Release packaging (Windows original)

The Linux package is built with `linux-scripts/package-linux.sh` (see above);
update packages are applied by `gdcompanion-update.py` (`linux-scripts/README-updates.txt`).
The rest of this section describes the upstream Windows release workflow.

`scripts/source-manifest.txt` is an explicit list of source-release files. Add
new source, test fixtures, build inputs, dependencies, and required notices there.
`scripts/package-source.ps1` validates the manifest and rejects generated game data,
saves, binaries, symbols, credentials, and linked source paths requiring review.

The only public `docs/` files are this guide and `user-guide.md`. Both are included
in the source ZIP and Windows ZIP so the README's local links work in either.
Historical validation records, drafts, and maintainer setup notes may remain in a
developer's local `docs/` folder, but are ignored by Git and excluded from packaging
and Git source exports. They are not build inputs.

The builds create `GDCompanion-v<version>-win-x64.zip`,
`GDCompanion-v<version>-win-x86.zip`, and the matching source ZIP under `build/`.
Publish all three together with equally accessible download links. Packaging-only
documentation changes must also reach the regenerated archives; old ZIPs do not
update automatically.

Release checks require the GPL license, copyright notice, third-party notices,
MinHook license, and font license. Managed build paths are normalized and debug
symbols omitted. Keep all dependency notices and corresponding build inputs.
Code-signing credentials must never enter the source or ZIPs; the Windows DLLs
carry no Authenticode signature, and author/company metadata is not a trusted digital signature.

## Funding links

Optional donations go to [BunniBranch on Ko-fi](https://ko-fi.com/bunnibranch).
The README and user guide contain the support link, and `.github/FUNDING.yml`
configures the repository's funding option with `ko_fi: bunnibranch`.
Donations do not change the license or unlock app features.

## Releases and updates (GDCompanion Linux)

- **Numbering.** Every update has a number N (the old `testN` counter, kept as `seq` in `UPDATE.json`) and a
  Semantic Version (`1.x.y`, a new function raises x, a fix raises y). The table is in `CHANGELOG.md`; the
  C# lookup `src/GrimDawnCompanion.Core/UpdateVersions.cs` is generated from it:
  `python3 scripts/gen-update-versions.py` (`--check` verifies it, the package script refuses a stale file).
- **Git.** Each release is a commit with the tag `v<version>` (for example `v1.64.0`); the binaries are built from that tag and the
  source archive of the tag is published next to them.
- **Update package.** `linux-scripts/package-update.sh <N> [out dir]` builds `GDCompanion-Linux-<version>-update<N>.zip`
  (app, game module, Wine helper, updater, `UPDATE.json`), its `.sha256` and `latest.json`
  (`scripts/gen-latest-json.py`: version, update number, tag, checksum, size). The updater installs the zip
  from its `updates/` folder; the sidebar shows `GDCompanion Linux <version> · Update <N>` from what the updater recorded.
- **Signatures.** Every release file has a `.minisig` next to it (minisign format, Ed25519). The public key is `release.pub` in the
  repository and is built into `gdcompanion-update.py`; the private key is only on the maintainer's machine
  (`~/.gdc-signing/release.key`, mode 600, never committed, keep a copy in the password manager). `scripts/release-sign.py`
  makes the key (`genkey`), signs (`sign FILE`) and checks (`verify FILE`); `package-update.sh` signs the zip and refuses to build
  without the key (`GDC_UNSIGNED=1` for a test build). The updater checks a `.minisig` next to a package: a wrong or changed
  signature is refused, a missing one too, unless `--allow-unsigned` is given.
  `minisign -V -p release.pub -m FILE` accepts the same files. Losing the private key means a new key and one manual update; changing
  it never happens silently, because the updater only trusts the key built into the copy you already run.
- **Full package.** `linux-scripts/package-linux.sh` builds the standalone tar (own runtime inside) and a source zip of the commit.
- **Commit messages and the CHANGELOG.** Commits follow [Conventional Commits](https://www.conventionalcommits.org): `feat(map): ...`
  for something new for the player, `fix(updater): ...` for something repaired, also `perf`, `refactor`, `style`, `docs`, `test`,
  `chore`, `build`, `ci`; a `!` after the type marks a breaking change. Enable the check once per clone:
  `git config core.hooksPath .githooks`. `python3 scripts/gen-changelog.py --update N` writes the CHANGELOG entry of the next update
  from the commits since the last release tag (feat = New and a minor version, fix = Fixed and a patch version, perf/refactor/style =
  Changed; docs, test, chore, build and ci are left out) and adds its row to the version table; `--dry-run` only prints it. Read the
  entry and polish the wording before the release. Updates 1 to 137 were written by hand from the release notes; the generator is for
  updates after them. `scripts/test-gen-changelog.py` tests it.
- **Order of a release.** Generate the CHANGELOG entry and the table row (`gen-changelog.py`) and polish them, run the other generators, run the tests,
  commit, tag, build the packages, publish the files together with `latest.json`.

