#!/bin/bash
# One command: collects everything needed to check the item catalog completely.
#   bash export-catalog.sh
# Creates in the current folder:   catalog.json (the app's catalog)   items-dbr.tar.gz (all item and skill records, zero values removed, a few MB)
# Attach both files to a bug report on the project's issue tracker. Takes 2-5 minutes (the game databases are unpacked through Wine).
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
CAT="$HOME/.local/share/GrimDawnCompanion/catalog.json"
if [ -f "$CAT" ]; then cp "$CAT" "$HERE/catalog.json"; echo "Copied the catalog: $(du -h "$HERE/catalog.json" | cut -f1)"; else echo "catalog.json not found at $CAT (start the app once so it builds the catalog)"; fi
OUT=/tmp/gdc-export; rm -rf "$OUT"; mkdir -p "$OUT"
i=0
while IFS= read -r arz; do
  echo "Unpacking $arz ..."
  mkdir -p "$OUT/A$i"
  ( cd "$GAME" && WINEPREFIX="$PFX" WINEDEBUG=-all "$WINE" ArchiveTool.exe "$arz" -database "Z:\\tmp\\gdc-export\\A$i" >/dev/null 2>&1 )
  echo "   $(find "$OUT/A$i" -name '*.dbr' | wc -l) records"
  i=$((i+1))
done < <(cd "$GAME" && find . -iname '*.arz' -not -ipath './mods/*' | sed 's|^\./||' | sort)
echo "Reducing records ..."
NOISE='^(bitmap|mesh|dropSound|dropSound3D|dropSoundWater|hitSound|swipeSound|weaponTrail|outlineThickness|physics|actorHeight|actorRadius|allowTransparency|maxTransparency|castsShadows|scale|cannotPickUp|cannotPickUpMultiple|attributeScalePercent|itemCostName|hidePrefixName|hideSuffixName|quest|shader|fx|sound)'
RED=/tmp/gdc-export-reduced; rm -rf "$RED"; mkdir -p "$RED"
for d in "$OUT"/A*; do
  n=$(basename "$d")
  ( cd "$d" && find records/items records/skills records/storyelements records/endlessdungeon records/sandbox -name '*.dbr' 2>/dev/null ) | while IFS= read -r f; do
    mkdir -p "$RED/$n/$(dirname "$f")"
    grep -v -E ',(0|0\.0+),$' "$d/$f" | grep -v -E "$NOISE" > "$RED/$n/$f"
  done
done
tar -C "$RED" -czf "$HERE/items-dbr.tar.gz" .
echo; echo "Done. Attach these two files to a bug report; they are in $HERE:"; ls -la "$HERE/catalog.json" "$HERE/items-dbr.tar.gz" 2>/dev/null
