#!/bin/bash
# One command: collects the COMPLETE game data (items, affixes, skills, pets, monsters, loot tables, quests, text), to build databases and checklists in the companion.
#   bash export-full.sh              (game data only)
#   bash export-full.sh --with-save  (also the save folder of the most recently played character: only when the maintainers ask for one, it contains your character)
# Creates in the current folder:
#   gd-records.tar.gz       all game records (DBR) of the base game and every expansion, noise and zero values removed (tens of MB)
#   gd-text-and-save.tar.gz the text archives (Text_EN.arc of base game and expansions), and with --with-save the save folder of the most recently played character (a few MB)
#   catalog.json            the companion's catalog (if it exists)
# This is game data of Crate Entertainment: keep it on your computer, do not attach it to a public bug report. Takes 5-10 minutes (the game databases are unpacked through Wine). Needs python3.
set -u
WITH_SAVE=0; [ "${1:-}" = "--with-save" ] && WITH_SAVE=1
cd "$(dirname "$(readlink -f "$0")")"
HERE="$(pwd)"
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
CAT="$HOME/.local/share/GrimDawnCompanion/catalog.json"
[ -f "$CAT" ] && { cp "$CAT" "$HERE/catalog.json"; echo "Copied the catalog."; }
OUT=/tmp/gdc-export-full; rm -rf "$OUT"; mkdir -p "$OUT"
i=0
while IFS= read -r arz; do
  echo "Unpacking $arz ..."
  mkdir -p "$OUT/A$i"
  ( cd "$GAME" && WINEPREFIX="$PFX" WINEDEBUG=-all "$WINE" ArchiveTool.exe "$arz" -database "Z:\\tmp\\gdc-export-full\\A$i" >/dev/null 2>&1 )
  echo "   $(find "$OUT/A$i" -name '*.dbr' | wc -l) records"
  i=$((i+1))
done < <(cd "$GAME" && find . -iname '*.arz' -not -ipath './mods/*' | sed 's|^\./||' | sort)
N=$(find "$OUT" -name '*.dbr' | head -n 1 | wc -l); [ "$N" -gt 0 ] || { echo "ArchiveTool unpacked no records (Wine did not run?). Start Grim Dawn once through Steam, then try again."; exit 1; }
echo "Reducing records (python3) ..."
RED=/tmp/gdc-export-full-reduced; rm -rf "$RED"; mkdir -p "$RED"
NOISE='^(bitmap|mesh|dropSound|dropSound3D|dropSoundWater|hitSound|swipeSound|weaponTrail|outlineThickness|physics|actorHeight|actorRadius|allowTransparency|maxTransparency|castsShadows|scale|cannotPickUp|cannotPickUpMultiple|attributeScalePercent|itemCostName|hidePrefixName|hideSuffixName|quest|shader|fx|sound)' OUT="$OUT" RED="$RED" python3 - <<'PY'
import os, re
noise = re.compile(os.environ["NOISE"]); zero = re.compile(r",(0|0\.0+),$")
out, red = os.environ["OUT"], os.environ["RED"]
n = 0
for root, _, files in os.walk(out):
    rel = os.path.relpath(root, out)
    if not rel.split(os.sep)[1:2] == ["records"] and rel.split(os.sep)[0] != "records" and "records" not in rel.split(os.sep)[:2]: continue
    for f in files:
        if not f.endswith(".dbr"): continue
        src = os.path.join(root, f)
        dst_dir = os.path.join(red, rel); os.makedirs(dst_dir, exist_ok=True)
        with open(src, errors="replace") as a, open(os.path.join(dst_dir, f), "w") as b:
            for line in a:
                s = line.rstrip("\n")
                if zero.search(s) or noise.match(s): continue
                b.write(s + "\n")
        n += 1
print(f"{n} records kept")
PY
tar -C "$RED" -czf "$HERE/gd-records.tar.gz" .
echo "Collecting the text archives$([ "$WITH_SAVE" = 1 ] && echo " and the newest save") ..."
TXT=/tmp/gdc-export-full-text; rm -rf "$TXT"; mkdir -p "$TXT/text" "$TXT/save"
( cd "$GAME" && find . -iname 'Text_EN.arc' -not -ipath './mods/*' | while IFS= read -r t; do mkdir -p "$TXT/text/$(dirname "$t")"; cp "$t" "$TXT/text/$t"; done )
NEWEST=""; BEST=0
[ "$WITH_SAVE" = 1 ] && for root in "$HOME"/.local/share/Steam/userdata/*/219990/remote/save "$HOME"/.steam/steam/userdata/*/219990/remote/save "$PFX"/drive_c/users/*/Documents/"My Games"/"Grim Dawn"/save; do
  for p in "$root"/main/_* "$root"/user/_*; do
    [ -f "$p/player.gdc" ] || continue
    t=$(stat -c %Y "$p/player.gdc"); [ "$t" -gt "$BEST" ] && { BEST=$t; NEWEST="$p"; }
  done
done
if [ "$WITH_SAVE" != 1 ]; then echo "   no save included (add --with-save only if the maintainers ask for one)"; elif [ -n "$NEWEST" ]; then cp -a "$NEWEST" "$TXT/save/"; echo "   save folder: $(basename "$NEWEST")"; else echo "   no save folder found (fine, the records are the main part)"; fi
tar -C "$TXT" -czf "$HERE/gd-text-and-save.tar.gz" .
echo; echo "Done (keep this on your computer, it is game data): $HERE"; ls -la "$HERE/gd-records.tar.gz" "$HERE/gd-text-and-save.tar.gz" "$HERE/catalog.json" 2>/dev/null
