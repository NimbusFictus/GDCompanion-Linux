#!/bin/bash
# One command: copies the quest and script archives of the game (base game and expansions) for the quest tracker. Small, no unpacking, no Wine.
#   bash export-quests.sh
# Creates in the current folder:  gd-quests.tar.gz  (Quests.arc, Scripts.arc, Levels.arc sizes listed; Levels.arc is NOT copied)
# This is game data of Crate Entertainment: keep it on your computer, do not attach it to a public bug report.
set -u
cd "$(dirname "$(readlink -f "$0")")"
HERE="$(pwd)"
STEAMS=("$HOME/.local/share/Steam" "$HOME/.steam/steam")
# further Steam libraries (other drives): read from Steam's own list, or name one yourself:  GDC_STEAM_LIBRARY=/path/to/library ./script
[ -n "${GDC_STEAM_LIBRARY:-}" ] && STEAMS+=("$GDC_STEAM_LIBRARY")
for vdf in "$HOME/.local/share/Steam/steamapps/libraryfolders.vdf" "$HOME/.steam/steam/steamapps/libraryfolders.vdf"; do
  [ -f "$vdf" ] && while IFS= read -r lib; do STEAMS+=("$lib"); done < <(sed -n 's/.*"path"[[:space:]]*"\([^"]*\)".*/\1/p' "$vdf")
done
GAME=""; PFX=""; WINE=""
for s in "${STEAMS[@]}"; do
  [ -z "$GAME" ] && [ -f "$s/steamapps/common/Grim Dawn/ArchiveTool.exe" ] && GAME="$s/steamapps/common/Grim Dawn"
  [ -z "$PFX" ] && [ -d "$s/steamapps/compatdata/219990/pfx" ] && PFX="$s/steamapps/compatdata/219990/pfx"
  if [ -z "$WINE" ]; then
    for w in "$s"/steamapps/common/Proton*/files/lib/wine/x86_64-unix/wine64 "$s"/steamapps/common/Proton*/files/bin/wine64; do [ -x "$w" ] && WINE="$w" && break; done
  fi
done
[ -n "$GAME" ] && [ -n "$PFX" ] && [ -n "$WINE" ] || { echo "Could not find Grim Dawn ($GAME), prefix ($PFX) or Proton ($WINE)."; exit 1; }
T=/tmp/gdc-export-quests; rm -rf "$T"; mkdir -p "$T"
( cd "$GAME" && find . \( -iname 'Quests.arc' -o -iname 'Scripts.arc' \) -not -ipath './mods/*' | while IFS= read -r f; do mkdir -p "$T/$(dirname "$f")"; cp "$f" "$T/$f"; echo "copied $f ($(du -h "$f" | cut -f1))"; done )
( cd "$GAME" && find . -iname '*.arc' -not -ipath './mods/*' -exec ls -l {} \; | awk '{print $5, $9}' ) > "$T/arc-list.txt"
tar -C "$T" -czf "$HERE/gd-quests.tar.gz" .
echo; echo "Done (keep this on your computer, it is game data): $HERE"; ls -la "$HERE/gd-quests.tar.gz"
