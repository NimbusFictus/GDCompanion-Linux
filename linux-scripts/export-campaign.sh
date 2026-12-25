#!/bin/bash
# One command: collects what is needed to see how a mod/custom campaign (e.g. GrindlessMax) differs from the base game.
#   bash export-campaign.sh              all installed mods (game folder "mods" and Steam workshop)
#   bash export-campaign.sh Grindless    only mods whose name contains "Grindless"
# Creates campaign-export.tar.gz in the current folder (a few MB): summary.txt plus the progression, game-rule and point-reward records.
# This is game data of Crate Entertainment: keep it on your computer, do not attach it to a public bug report. Takes 3-6 minutes (the databases are unpacked through Wine). Read-only for the game.
set -u
cd "$(dirname "$(readlink -f "$0")")"
HERE="$(pwd)"; FILTER="${1:-}"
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

OUT=/tmp/gdc-campaign; rm -rf "$OUT"; mkdir -p "$OUT/base" "$OUT/mods"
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
python3 - "$OUT" "$GAME" <<'PY'
import os, re, sys, hashlib, shutil, tarfile
out, game = sys.argv[1], sys.argv[2]
KEYS = re.compile(r'(?i)(devotionPoints|skillPoints|attributePoints|modifierPoints|rewardDevotion|rewardSkill|rewardAttribute|maxDevotion|maxPlayerLevel|skillModifierPoints|characterModifierPoints|initialSkillPoints|experienceLevels|rewardExperience|xpPercent)')
WANT_DIRS = ('records/creatures/pc/', 'records/game/')
CHANGED_DIRS = ('records/creatures/pc/', 'records/game/', 'records/quests/', 'records/storyelements/', 'records/sandbox/', 'records/endlessdungeon/', 'records/controllers/')
NOISE = re.compile(r'^(bitmap|mesh|dropSound|hitSound|weaponTrail|shader|fx|sound)')
def reduce_text(t):
    return ''.join(l for l in t.splitlines(True) if not re.search(r',(0|0\.0+),$', l) and not NOISE.match(l))
def walk(root):
    for dp, _, fns in os.walk(root):
        for f in fns:
            if f.endswith('.dbr'):
                p = os.path.join(dp, f); yield os.path.relpath(p, root).replace(os.sep, '/'), p
def layer(dirs):  # later databases override earlier ones
    d = {}
    for dd in dirs:
        for rel, p in walk(dd): d[rel.lower()] = p
    return d
base_dirs = sorted(os.path.join(out, 'base', x) for x in os.listdir(os.path.join(out, 'base')))
base = layer(base_dirs)
dest = os.path.join(out, 'pack'); shutil.rmtree(dest, ignore_errors=True); os.makedirs(dest)
summary = ['campaign export', 'game folder: ' + game, 'base records: %d' % len(base), '']
def save(src, rel, tag):
    t = open(src, errors='replace').read()
    o = os.path.join(dest, tag, rel); os.makedirs(os.path.dirname(o), exist_ok=True)
    open(o, 'w').write(reduce_text(t))
def keyfiles(layerd):
    res = []
    for rel, p in layerd.items():
        if rel.startswith(WANT_DIRS): res.append(rel); continue
        if rel.startswith(('records/skills/', 'records/items/', 'records/creatures/enemies', 'records/creatures/npcs', 'records/ui/')): continue
        try:
            if os.path.getsize(p) < 200000 and KEYS.search(open(p, errors='replace').read()): res.append(rel)
        except OSError: pass
    return res
kb = keyfiles(base)
for rel in kb: save(base[rel], rel, 'base')
summary.append('base: %d key records saved (progression, game rules, point/reward records)' % len(kb))
mdirs = sorted(x for x in os.listdir(os.path.join(out, 'mods')))
for m in mdirs:
    root = os.path.join(out, 'mods', m)
    name = open(os.path.join(root, '.name')).read().strip(); path = open(os.path.join(root, '.path')).read().strip()
    ml = layer([root]); added = []; changed = []
    for rel, p in ml.items():
        if rel not in base: added.append(rel)
        else:
            if hashlib.md5(open(p, 'rb').read()).hexdigest() != hashlib.md5(open(base[rel], 'rb').read()).hexdigest(): changed.append(rel)
    summary += ['', '== mod: %s' % name, 'database: ' + path, 'records: %d, new: %d, changed vs base: %d' % (len(ml), len(added), len(changed))]
    def bydir(lst):
        c = {}
        for r in lst:
            k = '/'.join(r.split('/')[:3]); c[k] = c.get(k, 0) + 1
        return sorted(c.items(), key=lambda x: -x[1])[:25]
    summary.append('new records by folder: ' + ', '.join('%s=%d' % x for x in bydir(added)))
    summary.append('changed records by folder: ' + ', '.join('%s=%d' % x for x in bydir(changed)))
    tag = 'mod-' + re.sub(r'[^A-Za-z0-9_.-]', '_', name)
    n = 0
    for rel in keyfiles(ml):
        save(ml[rel], rel, tag); n += 1
    for rel in changed + added:
        if rel.startswith(CHANGED_DIRS) and not os.path.exists(os.path.join(dest, tag, rel)) and n < 6000:
            if os.path.getsize(ml[rel]) < 64000: save(ml[rel], rel, tag); n += 1
    summary.append('saved %d records of this mod' % n)
    fl = []
    mdir = os.path.dirname(os.path.dirname(path))
    for dp, dn, fns in os.walk(mdir):
        if dp[len(mdir):].count(os.sep) > 2: continue
        for f in fns: fl.append(os.path.relpath(os.path.join(dp, f), mdir))
    summary.append('files in the mod folder (depth 2): ' + ', '.join(sorted(fl)[:60]))
open(os.path.join(dest, 'summary.txt'), 'w').write('\n'.join(summary) + '\n')
print('\n'.join(summary))
PY
cd "$OUT/pack" && tar -czf "$HERE/campaign-export.tar.gz" . && echo && echo "Done (keep this on your computer, it is game data): $HERE" && ls -la "$HERE/campaign-export.tar.gz"
