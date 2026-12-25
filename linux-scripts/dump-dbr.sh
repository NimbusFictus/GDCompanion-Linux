#!/bin/bash
# Shows the raw game records (DBR) of items, e.g. to see why a property is missing in the catalog. Run with the game CLOSED or open, any time.
#   bash dump-dbr.sh                       lists all record paths that contain "wand" (written to dbr-dump.txt)
#   bash dump-dbr.sh records/items/xyz.dbr prints that record (path as shown under "DBR Record" in the item catalog)
# Writes everything to ./dbr-dump.txt as well; quote only the lines a bug report needs.
set -u
cd "$(dirname "$(readlink -f "$0")")"
WANT="${1:-}"
STEAMS=("$HOME/.local/share/Steam" "$HOME/.steam/steam")
# further Steam libraries (other drives): read from Steam's own list, or name one yourself:  GDC_STEAM_LIBRARY=/path/to/library ./script
[ -n "${GDC_STEAM_LIBRARY:-}" ] && STEAMS+=("$GDC_STEAM_LIBRARY")
for vdf in "$HOME/.local/share/Steam/steamapps/libraryfolders.vdf" "$HOME/.steam/steam/steamapps/libraryfolders.vdf"; do
  [ -f "$vdf" ] && while IFS= read -r lib; do STEAMS+=("$lib"); done < <(sed -n 's/.*"path"[[:space:]]*"\([^"]*\)".*/\1/p' "$vdf")
done
GAME=""; PFX=""; WINE=""; OWN=""
for s in "${STEAMS[@]}"; do
  [ -z "$GAME" ] && [ -f "$s/steamapps/common/Grim Dawn/ArchiveTool.exe" ] && GAME="$s/steamapps/common/Grim Dawn"
  [ -z "$PFX" ] && [ -d "$s/steamapps/compatdata/219990/pfx" ] && PFX="$s/steamapps/compatdata/219990/pfx"
  # the Proton the game really uses (recorded by Steam): another version would upgrade the game's prefix
  if [ -z "$WINE" ] && [ -f "$s/steamapps/compatdata/219990/config_info" ]; then
    P="$(sed -n 's#^\(/.*\)/\(files\|dist\)/.*#\1#p' "$s/steamapps/compatdata/219990/config_info" | head -n 1)"
    for w in "$P/files/bin/wine64" "$P/files/lib/wine/x86_64-unix/wine64" "$P/dist/bin/wine64"; do [ -n "$P" ] && [ -x "$w" ] && WINE="$w" && OWN="" && break; done
  fi
done
for s in "${STEAMS[@]}"; do   # only when no library has a record
  if [ -z "$WINE" ]; then
    for w in "$s"/steamapps/common/Proton*/files/lib/wine/x86_64-unix/wine64 "$s"/steamapps/common/Proton*/files/bin/wine64; do [ -x "$w" ] && WINE="$w" && OWN=1 && break; done
  fi
done
[ -n "$GAME" ] && [ -n "$PFX" ] && [ -n "$WINE" ] || { echo "Could not find Grim Dawn ($GAME), prefix ($PFX) or Proton ($WINE)."; exit 1; }
# a Proton that was only guessed gets a prefix of its own
if [ -n "$OWN" ]; then PFX="$HOME/.local/share/GrimDawnCompanion/wine-archivetool"; mkdir -p "$PFX"; export WINEDLLOVERRIDES="mscoree,mshtml="; fi
OUT=/tmp/gdc-dbr-dump; rm -rf "$OUT"; mkdir -p "$OUT"
echo "Extracting the base game database (1-2 minutes)..."
( cd "$GAME" && WINEPREFIX="$PFX" WINEDEBUG=-all "$WINE" ArchiveTool.exe "database/database.arz" -database "Z:\\tmp\\gdc-dbr-dump" >/dev/null 2>&1 )
N=$(find "$OUT" -name '*.dbr' | wc -l); echo "Extracted $N records."
[ "$N" -gt 0 ] || { echo "ArchiveTool unpacked no records (Wine did not run?). Start Grim Dawn once through Steam, then try again."; exit 1; }
{
  if [ -n "$WANT" ]; then
    F=$(find "$OUT" -ipath "*${WANT#records/}" | head -1)
    echo "== $WANT"; if [ -n "$F" ]; then cat "$F"; else echo "(not found)"; fi
  else
    echo "== records with 'wand' in the path"; find "$OUT" -ipath '*wand*' -name '*.dbr' | sed "s|$OUT/||" | sort
  fi
} | tee dbr-dump.txt
echo; echo "Saved to $(pwd)/dbr-dump.txt"
