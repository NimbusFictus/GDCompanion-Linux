# What is different from the original

GDCompanion Linux is a modified version of **GDCompanion 2.3.94 (Windows)** by BunniBranch
([original repository](https://github.com/BunniBranch/GDCompanion)). This page lists what was
changed, added, or is missing compared with that version. What changed from update to update is in
the [CHANGELOG](CHANGELOG.md).

## From the original

These parts come from GDCompanion and work the same way here:

- item and blueprint catalog, spawning items with prefix and suffix
- in-game radar for quest targets and points of interest
- position bookmarks
- respec, level, money, skill, attribute, and devotion points
- gameplay assists: invincibility, unlimited energy, movement speed, instant cooldowns
- quest token inspector, compatibility check
- the bridge that runs inside the game (`GrimDawnBridge.dll`), the name, icon, and look of the app

## Changed to run on Linux

| Part | Original | GDCompanion Linux |
|:---|:---|:---|
| User interface | WPF | Avalonia |
| Connection to the game | named pipe | small Wine helper (`GrimDawnWineHelper.exe`) that loads the bridge and passes its pipe on to a local TCP port |
| Finding the game | Windows Steam folders | Steam libraries and Proton prefix on Linux |
| Building the catalog | `ArchiveTool.exe` directly | `ArchiveTool.exe` through Proton's Wine |
| Runtime | .NET 8 Desktop Runtime to install | included in the package |
| Bridge | official file | official file with small binary patches, see below |

**Patches to the bridge:** support for game version 1.3.1.2, resources and bookmarks in mod campaigns,
respec with more than 100 devotion points. The recipe with every changed byte is
`linux-scripts/patch-bridge-build-20261113.py`.

## Added

**Items and builds**
- filters for slot, damage type, resistance, level, and possible prefix or suffix
- search in the prefix and suffix lists, weapon DPS, set details
- Drop Catalog: which monsters drop an item
- Monsters and Pets pages
- spawn profiles, with export and import
- Builds: load a Grim Tools build and compare it with your character

**Maps**
- bigger minimap and an outline map, switched with the N key
- opacity of the minimap and the big map
- pins for monsters, entrances, and things your character has not found yet

**Character**
- automatic backup before every change, backup and restore by hand
- checklist for lore notes, devotion shrines, one-shot chests, blueprints, and rift gates
- quest progress of a saved character

**In the game (experimental)**
- Pets invincible, Perfect Rolls, outline of destroyable and openable objects
- Mods page: load plugins (`.asi`) into the running game

**App**
- settings profiles, also per character
- connect automatically, start together with the game
- updater with signed packages

The experimental functions and the maps use a second game module, `GDCompanionExt.dll`. It was
written for this project and is not part of the original.

## Not available here

- **Windows:** this project is tested on Linux only. The packages are for Linux, and the connection to
  the game does not exist for Windows yet. It would have to be added and tested there first. What is
  missing is listed in [docs/windows-compatibility.md](docs/windows-compatibility.md). On Windows, use the original.
- **32-bit game (x86 Legacy):** the original has a package for it, this project does not.
- **Hotkeys for position bookmarks:** they do not work on Linux and are hidden. Use the button.

## Bugs and questions

Please report problems with GDCompanion Linux in **this** repository, not to BunniBranch.
