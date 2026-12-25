#!/bin/bash
# One command: collects the spawn-group records (proxies) so the app can tell where bosses and heroes stand on the map.
#   bash export-proxies.sh
# Creates proxies-export.tar.gz in the current folder (small): for every record under records/proxies only the lines that name monsters or other proxies.
# This is game data of Crate Entertainment: keep it on your computer, do not attach it to a public bug report. Takes 3-6 minutes (the databases are unpacked through Wine). Read-only for the game.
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
OWN=""
for s in "${STEAMS[@]}"; do
  [ -d "$s/steamapps" ] && ROOTS+=("$s")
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
command -v python3 >/dev/null || { echo "python3 is needed"; exit 1; }

OUT=/tmp/gdc-proxies; rm -rf "$OUT"; mkdir -p "$OUT/base" "$OUT/mods"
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
N=$(find "$OUT" -name '*.dbr' | head -n 1 | wc -l); [ "$N" -gt 0 ] || { echo "ArchiveTool unpacked no records (Wine did not run?). Start Grim Dawn once through Steam, then try again."; exit 1; }
python3 - "$OUT" <<'PY'
import os, re, sys
out = sys.argv[1]
dest = os.path.join(out, 'pack'); os.makedirs(dest, exist_ok=True)
REF = re.compile(r'records[/\\]+(creatures|proxies)[/\\]', re.I)
n = 0; kept = 0
def layers():
    for sub in sorted(os.listdir(os.path.join(out, 'base'))): yield 'base', os.path.join(out, 'base', sub)
    for sub in sorted(os.listdir(os.path.join(out, 'mods'))):
        d = os.path.join(out, 'mods', sub)
        try: name = open(os.path.join(d, '.name')).read().strip()
        except OSError: name = sub
        yield 'mod-' + re.sub(r'[^A-Za-z0-9_.-]', '_', name), d
for tag, root in layers():
    for dp, _, fns in os.walk(os.path.join(root, 'records', 'proxies')):
        for f in fns:
            if not f.endswith('.dbr'): continue
            p = os.path.join(dp, f); n += 1
            lines = [l for l in open(p, errors='replace').read().splitlines(True) if l.startswith(('Class,', 'templateName,')) or REF.search(l)]
            if not any(REF.search(l) for l in lines): continue
            rel = os.path.relpath(p, root); o = os.path.join(dest, tag, rel)
            os.makedirs(os.path.dirname(o), exist_ok=True); open(o, 'w').write(''.join(lines)); kept += 1
msg = 'proxy records seen: %d, with monster or proxy references kept: %d' % (n, kept)
open(os.path.join(dest, 'summary.txt'), 'w').write(msg + '\n'); print(msg)
PY
cd "$OUT/pack" && tar -czf "$HERE/proxies-export.tar.gz" . && echo && echo "Done (keep this on your computer, it is game data): $HERE" && ls -la "$HERE/proxies-export.tar.gz"
