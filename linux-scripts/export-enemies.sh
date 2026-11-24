#!/bin/bash
# One command: collects the monster records (which loot tables each monster uses) so the app can say WHICH enemies drop an item.
#   bash export-enemies.sh
# Creates enemies-export.tar.gz in the current folder (a few MB): the monster records of the base game, expansions and installed mods, reduced to the relevant lines.
# Attach it to a bug report on the project's issue tracker. Takes 3-6 minutes (the databases are unpacked through Wine). Read-only for the game.
set -u
cd "$(dirname "$(readlink -f "$0")")"
HERE="$(pwd)"; FILTER="${1:-}"   # optional: only mods whose name contains this
STEAMS=("$HOME/.local/share/Steam" "$HOME/.steam/steam")
# further Steam libraries (other drives): read from Steam's own list, or name one yourself:  GDC_STEAM_LIBRARY=/path/to/library ./script
[ -n "${GDC_STEAM_LIBRARY:-}" ] && STEAMS+=("$GDC_STEAM_LIBRARY")
for vdf in "$HOME/.local/share/Steam/steamapps/libraryfolders.vdf" "$HOME/.steam/steam/steamapps/libraryfolders.vdf"; do
  [ -f "$vdf" ] && while IFS= read -r lib; do STEAMS+=("$lib"); done < <(sed -n 's/.*"path"[[:space:]]*"\([^"]*\)".*/\1/p' "$vdf")
done
GAME=""; PFX=""; WINE=""; ROOTS=()
for s in "${STEAMS[@]}"; do
  [ -d "$s/steamapps" ] && ROOTS+=("$s")
  [ -z "$GAME" ] && [ -f "$s/steamapps/common/Grim Dawn/ArchiveTool.exe" ] && GAME="$s/steamapps/common/Grim Dawn"
  [ -z "$PFX" ] && [ -d "$s/steamapps/compatdata/219990/pfx" ] && PFX="$s/steamapps/compatdata/219990/pfx"
  if [ -z "$WINE" ]; then
    for w in "$s"/steamapps/common/Proton*/files/lib/wine/x86_64-unix/wine64 "$s"/steamapps/common/Proton*/files/bin/wine64; do [ -x "$w" ] && WINE="$w" && break; done
  fi
done
[ -n "$GAME" ] && [ -n "$PFX" ] && [ -n "$WINE" ] || { echo "Could not find Grim Dawn ($GAME), prefix ($PFX) or Proton ($WINE)."; exit 1; }
command -v python3 >/dev/null || { echo "python3 is needed"; exit 1; }

OUT=/tmp/gdc-enemies; rm -rf "$OUT"; mkdir -p "$OUT/base" "$OUT/mods"
unpack() {  # unpack <arz> <target dir>
  mkdir -p "$2"
  local w; w="Z:$(printf '%s' "$2" | sed 's|/|\\|g')"
  ( cd "$GAME" && WINEPREFIX="$PFX" WINEDEBUG=-all "$WINE" ArchiveTool.exe "$1" -database "$w" >/dev/null 2>&1 </dev/null )
  echo "   $(find "$2" -name '*.dbr' | wc -l) records"
}
echo "== base game databases"
i=0
while IFS= read -r arz; do
  echo "Unpacking $arz ..."; unpack "$GAME/$arz" "$OUT/base/A$i"; i=$((i+1))
done < <(cd "$GAME" && find . -iname '*.arz' -not -ipath './mods/*' | sed 's|^\./||' | sort)

echo "== mod databases"
LIST="$OUT/mods.txt"; : > "$LIST"
{ find "$GAME/mods" -maxdepth 3 -iname '*.arz' 2>/dev/null
  for r in "${ROOTS[@]}"; do find "$r/steamapps/workshop/content/219990" -maxdepth 4 -iname '*.arz' 2>/dev/null; done; } | sort -u | while IFS= read -r arz; do
  name="$(basename "$(dirname "$(dirname "$arz")")")"
  [ -n "$FILTER" ] && ! printf '%s' "$name" | grep -qi -- "$FILTER" && continue
  printf '%s\t%s\n' "$name" "$arz" >> "$LIST"
done
j=0
while IFS=$'\t' read -r name arz; do
  echo "Unpacking mod '$name' ($arz) ..."; unpack "$arz" "$OUT/mods/M$j"; echo "$name" > "$OUT/mods/M$j/.name"; echo "$arz" > "$OUT/mods/M$j/.path"; j=$((j+1))
done < "$LIST"
[ "$j" -eq 0 ] && echo "No mod databases found (filter: '${FILTER:-none}'). Only the base game will be exported."

echo "== reducing"
python3 - "$OUT" <<'PY'
import os, re, sys, tarfile
out = sys.argv[1]
KEEP = re.compile(r'^(Class|templateName|FileDescription|description|monsterClassification|charLevel|race\w*|[^,]*[Ll]oot[^,]*|[^,]*[Dd]rop[^,]*|[^,]*[Rr]eward[^,]*|[^,]*[Tt]reasure[^,]*),')
dest = os.path.join(out, 'pack'); os.makedirs(dest, exist_ok=True)
n = 0; kept = 0
def layers():
    for sub in sorted(os.listdir(os.path.join(out, 'base'))): yield 'base', os.path.join(out, 'base', sub)
    for sub in sorted(os.listdir(os.path.join(out, 'mods'))):
        d = os.path.join(out, 'mods', sub)
        try: name = open(os.path.join(d, '.name')).read().strip()
        except OSError: name = sub
        yield 'mod-' + re.sub(r'[^A-Za-z0-9_.-]', '_', name), d
for tag, root in layers():
    for dp, _, fns in os.walk(os.path.join(root, 'records', 'creatures')):
        if os.sep + 'pc' in dp[len(root):]: continue
        for f in fns:
            if not f.endswith('.dbr'): continue
            p = os.path.join(dp, f); n += 1
            lines = [l for l in open(p, errors='replace').read().splitlines(True) if KEEP.match(l)]
            if not any(re.match(r'^[^,]*([Ll]oot|[Dd]rop|[Tt]reasure)[^,]*,', l) for l in lines): continue
            rel = os.path.relpath(p, root); o = os.path.join(dest, tag, rel)
            os.makedirs(os.path.dirname(o), exist_ok=True); open(o, 'w').write(''.join(lines)); kept += 1
open(os.path.join(dest, 'summary.txt'), 'w').write('monster records seen: %d, with loot references kept: %d\n' % (n, kept))
print('monster records seen: %d, with loot references kept: %d' % (n, kept))
PY
cd "$OUT/pack" && tar -czf "$HERE/enemies-export.tar.gz" . && echo && echo "Done. Attach this file to a bug report; it is in $HERE:" && ls -la "$HERE/enemies-export.tar.gz"
