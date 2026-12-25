#!/bin/bash
# Self-test for gdcompanion-update.py. Builds throw-away app/update folders in mktemp -d, touches nothing else.
#   linux-scripts/test-updater.sh [path to gdcompanion-update.py]
set -uo pipefail
UPD="$(cd "$(dirname "$0")" && pwd)/gdcompanion-update.py"; UPD="${1:-$UPD}"
T="$(mktemp -d)"; trap 'rm -rf "$T"' EXIT
mkdir -p "$T/bin"
PASS=0; FAIL=0
ok()  { echo "PASS  $1"; PASS=$((PASS+1)); }
bad() { echo "FAIL  $1"; FAIL=$((FAIL+1)); }
check() { if eval "$2"; then ok "$1"; else bad "$1"; echo "      output: $T/last.out"; sed 's/^/      | /' "$T/last.out" | tail -15; fi; }

# --- helper: fake packages (x64 PE stubs of 120 KB with a marker, zips, tars)
cat > "$T/bin/mk.py" <<'EOF'
import io, json, struct, sys, tarfile, zipfile
def pe(marker, machine=0x8664, size=120 * 1024):
    b = bytearray(size); b[0:2] = b"MZ"; struct.pack_into("<I", b, 0x3C, 0x80); b[0x80:0x84] = b"PE\0\0"
    struct.pack_into("<H", b, 0x84, machine); m = marker.encode(); b[0x400:0x400 + len(m)] = m; return bytes(b)
UPDATER = b"#!/usr/bin/env python3\nprint('updater %s')\n"
def app_files(marker, folder="pkg/", updater=True):
    f = {folder + "GDCompanion.dll": pe("app " + marker), folder + "GrimDawnCompanion.Core.dll": pe("core " + marker)}
    if updater: f[folder + "gdcompanion-update.py"] = UPDATER % marker.encode()
    return f
def zipbytes(files):
    bio = io.BytesIO()
    with zipfile.ZipFile(bio, "w") as z:
        for n, b in files.items(): z.writestr(n, b)
    return bio.getvalue()
def tarbytes(files):
    bio = io.BytesIO()
    with tarfile.open(fileobj=bio, mode="w:gz") as t:
        for n, b in files.items():
            i = tarfile.TarInfo(n); i.size = len(b); t.addfile(i, io.BytesIO(b))
    return bio.getvalue()
cmd, out = sys.argv[1], sys.argv[-1]; arg = sys.argv[2] if len(sys.argv) > 3 else ""
w = lambda b: open(out, "wb").write(b)
if cmd == "appdir":                      # out = folder: installed app at level 46
    import os; os.makedirs(out, exist_ok=True)
    for n, b in app_files("46", folder="").items(): open(os.path.join(out, n), "wb").write(b)
    open(os.path.join(out, "GrimDawnBridge.dll"), "wb").write(pe("bridge 19"))
    if arg != "norelease": open(os.path.join(out, "RELEASE"), "w").write(json.dumps({"id": "test46", "app": 46, "bridge": 19}))
elif cmd == "app":   w(zipbytes(app_files(arg)))
elif cmd == "app-noupdater": w(zipbytes(app_files(arg, updater=False)))
elif cmd == "evilid": w(zipbytes(dict(app_files("47"), **{"pkg/UPDATE.json": json.dumps({"id": "../../evil", "seq": 47})})))
elif cmd == "evilpath": w(zipbytes({"../../GDCompanion.dll": pe("evil"), "pkg/GrimDawnCompanion.Core.dll": pe("core evil")}))
elif cmd == "deep": w(zipbytes({"a/b/GDCompanion.dll": pe("deep"), "a/GrimDawnCompanion.Core.dll": pe("core deep")}))
elif cmd == "dup": w(zipbytes(dict(app_files("47"), **{"other/GDCompanion.dll": pe("dup")})))
elif cmd == "nonpe": w(zipbytes({"pkg/GDCompanion.dll": b"this is not a dll\n" * 8000, "pkg/GrimDawnCompanion.Core.dll": pe("core 47")}))
elif cmd == "x86": w(zipbytes({"pkg/GDCompanion.dll": pe("x86", machine=0x14C), "pkg/GrimDawnCompanion.Core.dll": pe("core 47")}))
elif cmd == "badpy": w(zipbytes(dict(app_files("47", updater=False), **{"pkg/gdcompanion-update.py": b"def broken(:\n"})))
elif cmd == "tar-list": w(tarbytes({"x/RELEASE": b"[1, 2]", "x/GDCompanion.dll": pe("app t"), "x/GrimDawnCompanion.Core.dll": pe("core t")}))
elif cmd == "appext": w(zipbytes(dict(app_files(arg), **{"pkg/GDCompanionExt.dll": pe("ext " + arg)})))
elif cmd == "apphelper": w(zipbytes(dict(app_files(arg), **{"pkg/GrimDawnWineHelper.exe": pe("helper " + arg, size=200 * 1024)})))
elif cmd == "bundle": w(zipbytes({"X-test47-update.zip": zipbytes(app_files("47")), "X-test48-update.zip": zipbytes(app_files("48"))}))
EOF
MK() { python3 -I "$T/bin/mk.py" "$@"; }
RUN() { python3 -I "$UPD" --no-official --allow-unsigned "$@" > "$T/last.out" 2>&1; echo $? > "$T/last.rc"; }
rc() { cat "$T/last.rc"; }
has() { grep -qF -- "$1" "$T/last.out"; }
snap() { (cd "$1" && find . -printf '%p %s %m\n' | sort; find . -type f -print0 | sort -z | xargs -0 -r sha256sum) ; }
fresh() { rm -rf "$T/w"; MK appdir "${1:-release}" "$T/w/app"; mkdir -p "$T/w/app/updates"; A="$T/w/app"; U="$A/updates"; }
same_app() { [ "$(sha256sum "$A/GDCompanion.dll" | cut -c1-64)" = "$1" ]; }

# 1 malformed RELEASE (a list) in the app folder and inside a .tar.gz
fresh norelease; echo '[1, 2]' > "$A/RELEASE"; MK tar-list "$U/X-standalone.tar.gz"; RUN --dir "$A"
check "malformed RELEASE list (app folder + tar): no crash, package marked" '[ "$(rc)" = 1 ] && has "unknown package" && has "PROBLEM: RELEASE is not a JSON object" && ! has Traceback'

# 2 truncated zip
fresh; MK app 47 "$T/full.zip"; head -c 3000 "$T/full.zip" > "$U/X-test47-update.zip"; RUN --dir "$A"
check "truncated zip: marked PROBLEM, run continues" '[ "$(rc)" = 1 ] && has "PROBLEM: not readable" && has "nothing installed. Not usable" && ! has Traceback'

# 3 test99999 name: a jump above 1000 is refused, --force needed (the old limit of 50 refused real installs: a new user on the full package, a bridge after many app zips)
fresh; H0=$(sha256sum "$A/GDCompanion.dll" | cut -c1-64); MK app 99999 "$U/X-test99999-update.zip"; RUN --dir "$A" --apply
check "test99999: refused without --force, nothing installed" '[ "$(rc)" = 1 ] && has "more than 1000 above" && has "nothing installed" && same_app $H0'
fresh; MK app 150 "$U/X-test150-update.zip"; RUN --dir "$A" --apply
check "test150 (a new user's 100 above): installs without --force" '[ "$(rc)" = 0 ] && ! has "not installed"'
MK app 9999999 "$U/X-test9999999-update.zip"; RUN --dir "$A"
check "test9999999: number outside 0..100000 is a PROBLEM" 'has "implausible package number"'

# 4 id ../../evil: backup folder stays inside updates/backup
fresh; MK evilid "$U/X-evil.zip"; RUN --dir "$A" --apply
check "id ../../evil: sanitised, backup inside updates/backup, nothing outside" '[ "$(rc)" = 0 ] && ls "$U/backup" | grep -q "^evil-app-" && [ -z "$(find "$T" -maxdepth 3 -name "evil*" -not -path "$U/*")" ] && has "updated from X-evil.zip"'

# 5 zip member ../../GDCompanion.dll, deeper paths, duplicate basenames
fresh; H0=$(sha256sum "$A/GDCompanion.dll" | cut -c1-64); MK evilpath "$U/X-test47-update.zip"; RUN --dir "$A" --apply
check "member ../../GDCompanion.dll: refused, nothing written anywhere" 'has "unexpected place for GDCompanion.dll" && same_app $H0 && [ ! -e "$T/GDCompanion.dll" ] && [ ! -e "$T/w/GDCompanion.dll" ]'
fresh; MK deep "$U/X-test47-update.zip"; MK dup "$U/X-test48-update.zip"; RUN --dir "$A"
check "two-level path and duplicate basename refused" 'has "unexpected place for GDCompanion.dll" && has "GDCompanion.dll is in the package twice"'

# 6 failure mid-install: everything put back (harness patches atomic_write to fail on the 2nd app file)
fresh; MK app 47 "$U/X-test47-update.zip"; before=$(snap "$A" | grep -v -e updates -e '^\. ')
cat > "$T/bin/fail.py" <<'EOF'
import importlib.util, os, sys
spec = importlib.util.spec_from_file_location("upd", sys.argv[1]); m = importlib.util.module_from_spec(spec); spec.loader.exec_module(m)
real = m.atomic_write
def flaky(path, blob):
    if os.path.basename(path) == "GrimDawnCompanion.Core.dll" and b"core 47" in blob: raise OSError(28, "No space left on device (test)")
    return real(path, blob)
m.atomic_write = flaky
sys.argv = ["gdcompanion-update.py"] + sys.argv[2:]
sys.exit(m.main())
EOF
python3 -I "$T/bin/fail.py" "$UPD" --no-official --allow-unsigned --dir "$A" --apply > "$T/last.out" 2>&1; echo $? > "$T/last.rc"
after=$(snap "$A" | grep -v -e updates -e '^\. ')
check "failure mid-install: exit 1, old files restored, no .new left" '[ "$(rc)" = 1 ] && has "GDCompanion.dll restored" && [ "$before" = "$after" ] && [ ! -e "$U/applied.json" ] && [ -z "$(find "$A" -name "*.new")" ]'

# 7 dry run changes nothing (bundle whose test47 is also loose in updates/ = taken once, normal package, old backup folder in the app folder)
fresh; MK bundle "$U/bundle.zip"; MK app 47 "$U/X-test47-update.zip"; mkdir "$A/backup-old"; before=$(snap "$T/w"); RUN --dir "$A"; after=$(snap "$T/w")
check "dry run changes nothing on disk, bundle read in memory" '[ "$(rc)" = 0 ] && [ "$before" = "$after" ] && has "1 package(s) inside" && has "X-test48-update.zip" && has "NEW"'
RUN --dir "$A" --apply
check "bundle with --apply: taken out, newest installed" '[ "$(rc)" = 0 ] && has "1 package(s) taken out" && grep -q "app 48" "$A/GDCompanion.dll" && [ -e "$U/applied/bundle.zip" ] && [ -d "$U/backup/old" ]'

# 8 non-PE / 32-bit DLL / broken updater refused
fresh; H0=$(sha256sum "$A/GDCompanion.dll" | cut -c1-64); MK nonpe "$U/X-test47-update.zip"; MK x86 "$U/X-test48-update.zip"; MK badpy "$U/X-test49-update.zip"; RUN --dir "$A" --apply
check "non-PE DLL, 32-bit DLL and non-compiling updater refused" 'has "not a Windows DLL (no MZ header)" && has "not a 64-bit Windows DLL (machine 0x14c)" && has "does not compile" && same_app $H0'

# 9 normal install, updater last, then --rollback restores and resets the level
fresh; H0=$(sha256sum "$A/GDCompanion.dll" | cut -c1-64); MK app 47 "$U/X-test47-update.zip"; RUN --dir "$A" --apply
check "normal install: updater written last, record 47, package moved" '[ "$(rc)" = 0 ] && [ "$(grep "updated from" "$T/last.out" | tail -1 | grep -c gdcompanion-update.py)" = 1 ] && grep -q "\"app\": 47" "$U/applied.json" && [ -e "$U/applied/X-test47-update.zip" ]'
B=$(ls "$U/backup" | grep '^test47-app-'); RUN --dir "$A" --rollback "$B"
check "rollback without --apply only shows" '[ "$(rc)" = 0 ] && has "would be restored" && grep -q "app 47" "$A/GDCompanion.dll"'
RUN --dir "$A" --rollback "$U/backup/$B" --apply
check "rollback --apply restores files and the level" '[ "$(rc)" = 0 ] && same_app $H0 && grep -q "\"app\": 46" "$U/applied.json" && ls "$U/backup" | grep -q "^before-rollback-app-"'

# 10 SHA256SUMS: mismatch refused, unlisted is a note, absent is a note
fresh; MK app 47 "$U/X-test47-update.zip"; MK app-noupdater 48 "$U/X-test48-update.zip"; echo "$(printf '0%.0s' {1..64})  X-test48-update.zip" > "$U/SHA256SUMS"; RUN --dir "$A"
check "SHA256SUMS: mismatch is a PROBLEM, unlisted package is a note" 'has "does not match SHA256SUMS" && has "note: not listed in SHA256SUMS"'
rm "$U/SHA256SUMS"; RUN --dir "$A"
check "no SHA256SUMS: note only" 'has "no SHA256SUMS next to the packages" && has "superseded"'

# 11 unknown baseline: --apply refused unless --package or --force; two backups in one second never collide
fresh norelease; MK app 47 "$U/X-test47-update.zip"; RUN --dir "$A" --apply
check "unknown baseline: --apply refused without --force/--package" '[ "$(rc)" = 1 ] && has "--package <file name>" && ! grep -q "app 47" "$A/GDCompanion.dll"'
RUN --dir "$A" --apply --package X-test47-update.zip
check "unknown baseline: --package installs the named package" '[ "$(rc)" = 0 ] && grep -q "app 47" "$A/GDCompanion.dll"'
python3 -I -c "
import importlib.util,sys; s=importlib.util.spec_from_file_location('u',sys.argv[1]); m=importlib.util.module_from_spec(s); s.loader.exec_module(m)
a=m.new_backup_dir(sys.argv[2],'x-app-20261119-000000'); b=m.new_backup_dir(sys.argv[2],'x-app-20261119-000000'); sys.exit(a==b)" "$UPD" "$U" > "$T/last.out" 2>&1
check "two backups with the same second get different folders" '[ $? = 0 ] && [ -d "$U/backup/x-app-20261119-000000-1" ] && [ -d "$U/backup/x-app-20261119-000000-2" ]'

# 12 Ctrl-C (KeyboardInterrupt) in the middle of an install: everything put back, the interrupt still goes on
fresh; MK app 47 "$U/X-test47-update.zip"; before=$(snap "$A" | grep -v -e updates -e '^\. ')
sed 's/raise OSError(28, "No space left on device (test)")/raise KeyboardInterrupt()/' "$T/bin/fail.py" > "$T/bin/intr.py"
python3 -I "$T/bin/intr.py" "$UPD" --no-official --allow-unsigned --dir "$A" --apply > "$T/last.out" 2>&1; echo $? > "$T/last.rc"
after=$(snap "$A" | grep -v -e updates -e '^\. ')
check "Ctrl-C mid-install: old files restored, no .new left, interrupt not swallowed" '[ "$(rc)" != 0 ] && has "KeyboardInterrupt" && has "GDCompanion.dll restored" && [ "$before" = "$after" ] && [ -z "$(find "$A" -name "*.new")" ]'

# 12b the Wine helper travels with the app files (round 3: an update could not deliver a helper fix; the old helper stayed)
fresh; MK apphelper 47 "$U/X-test47-update.zip"; RUN --dir "$A" --apply
check "update with GrimDawnWineHelper.exe installs it next to the app" '[ "$(rc)" = 0 ] && [ -e "$A/GrimDawnWineHelper.exe" ] && grep -aq "helper 47" "$A/GrimDawnWineHelper.exe"'

# 13 rollback keeps the CURRENT updater (the one in the backup may be older and have no --rollback) and takes out files the update added
fresh; echo 'print("old updater")' > "$A/gdcompanion-update.py"; MK appext 47 "$U/X-test47-update.zip"; RUN --dir "$A" --apply
B=$(ls "$U/backup" | grep '^test47-app-')
check "install with an added GDCompanionExt.dll" '[ "$(rc)" = 0 ] && [ -e "$A/GDCompanionExt.dll" ] && grep -q "updater 47" "$A/gdcompanion-update.py"'
RUN --dir "$A" --rollback "$B" --apply
check "rollback: current updater kept, added GDCompanionExt.dll removed (copy in the safety folder)" '[ "$(rc)" = 0 ] && has "NOT put back" && grep -q "updater 47" "$A/gdcompanion-update.py" && [ ! -e "$A/GDCompanionExt.dll" ] && find "$U/backup" -path "*before-rollback*" -name GDCompanionExt.dll | grep -q .'
RUN --dir "$A" --rollback "$B" --apply --with-updater
check "rollback --with-updater puts the old updater back" '[ "$(rc)" = 0 ] && grep -q "old updater" "$A/gdcompanion-update.py"'

# 13b a damaged file of the installed version can be repaired with the same package
fresh; MK app 47 "$U/X-test47-update.zip"; RUN --dir "$A" --apply; mv "$U/applied/X-test47-update.zip" "$U/"; GOOD=$(sha256sum < "$A/GrimDawnCompanion.Core.dll"); echo damaged > "$A/GrimDawnCompanion.Core.dll"; RUN --dir "$A" --apply
check "same version, damaged file: named, nothing done without --force" '[ "$(rc)" = 0 ] && has "but your files differ" && grep -q damaged "$A/GrimDawnCompanion.Core.dll"'
RUN --dir "$A" --apply --force
check "same version, damaged file: --force installs it again" '[ "$(rc)" = 0 ] && [ "$(sha256sum < "$A/GrimDawnCompanion.Core.dll")" = "$GOOD" ]'

# 14 a look at a wrong folder creates nothing and is refused
mkdir -p "$T/empty"; RUN --dir "$T/empty"
check "--dir without GDCompanion files: refused, nothing created" '[ "$(rc)" = 2 ] && has "does not look like a GDCompanion folder" && [ ! -e "$T/empty/updates" ]'
fresh; rm -rf "$U"; RUN --dir "$A"
check "dry run does not create updates/" '[ "$(rc)" = 0 ] && [ ! -e "$A/updates" ]'

# 15 release signatures (minisign format): the updater trusts one public key; a test copy of the updater trusts a throw-away key made here
SIGN="$(cd "$(dirname "$UPD")/.." && pwd)/scripts/release-sign.py"
if python3 -c "import cryptography" 2>/dev/null && [ -f "$SIGN" ]; then
  python3 "$SIGN" genkey --key "$T/sig.key" --pub-out "$T/sig.pub" >/dev/null; python3 "$SIGN" genkey --key "$T/other.key" --pub-out "$T/other.pub" >/dev/null
  PUBLINE=$(grep -v '^untrusted' "$T/sig.pub" | tail -1); sed "s|^PUBLIC_KEY = \"[^\"]*\"|PUBLIC_KEY = \"$PUBLINE\"|" "$UPD" > "$T/upd-sig.py"
  RUNS() { python3 -I "$T/upd-sig.py" --no-official "$@" > "$T/last.out" 2>&1; echo $? > "$T/last.rc"; }
  fresh; H0=$(sha256sum "$A/GDCompanion.dll" | cut -c1-64); MK app 47 "$U/X-test47-update.zip"; python3 "$SIGN" sign "$U/X-test47-update.zip" --key "$T/sig.key" >/dev/null; RUNS --dir "$A" --apply --require-signature
  check "signed package installs even with --require-signature (the signed comment is shown)" '[ "$(rc)" = 0 ] && has "signed: file:X-test47-update.zip" && ! same_app $H0 && [ -e "$U/applied/X-test47-update.zip.minisig" ]'
  fresh; H0=$(sha256sum "$A/GDCompanion.dll" | cut -c1-64); MK app 47 "$U/X-test47-update.zip"; python3 "$SIGN" sign "$U/X-test47-update.zip" --key "$T/sig.key" >/dev/null; MK app 48 "$U/X-test47-update.zip"; RUNS --dir "$A" --apply
  check "a package changed after signing is refused, nothing installed" '[ "$(rc)" = 1 ] && has "signature check failed" && has "does not match the package" && same_app $H0'
  fresh; H0=$(sha256sum "$A/GDCompanion.dll" | cut -c1-64); MK app 47 "$U/X-test47-update.zip"; python3 "$SIGN" sign "$U/X-test47-update.zip" --key "$T/other.key" >/dev/null; RUNS --dir "$A" --apply
  check "a signature of another key is refused" '[ "$(rc)" = 1 ] && has "another key" && same_app $H0'
  fresh; MK app 47 "$U/X-test47-update.zip"; RUNS --dir "$A" --allow-unsigned
  check "unsigned package with --allow-unsigned: allowed, with the note that it is not signed" '[ "$(rc)" = 0 ] && has "not signed" && has "NEW"'
  fresh; H0=$(sha256sum "$A/GDCompanion.dll" | cut -c1-64); MK app 47 "$U/X-test47-update.zip"; RUNS --dir "$A" --apply
  check "unsigned package: refused by default, nothing installed" '[ "$(rc)" = 1 ] && has "not signed: put the .minisig" && same_app $H0'
  fresh; MK app 47 "$T/inner.zip"; python3 "$SIGN" sign "$T/inner.zip" --key "$T/sig.key" --comment "file:X-test47-update.zip" >/dev/null; MK app 48 "$T/inner48.zip"
  python3 -I -c "
import zipfile,sys
with zipfile.ZipFile('$U/bundle.zip','w') as z:
    z.write('$T/inner.zip','X-test47-update.zip'); z.write('$T/inner.zip.minisig','X-test47-update.zip.minisig')"
  RUNS --dir "$A" --apply --require-signature
  check "a signed package inside a bundle keeps its signature (--require-signature passes)" '[ "$(rc)" = 0 ] && has "signed: file:X-test47-update.zip"'
else
  echo "SKIP  release signature tests (needs the cryptography package and scripts/release-sign.py)"
fi
python3 "$(dirname "$UPD")/test-signature.py" > "$T/last.out" 2>&1; echo $? > "$T/last.rc"
check "signature code self-test (RFC 8032 vectors, cross checks)" '[ "$(rc)" = 0 ]'

echo; echo "passed $PASS, failed $FAIL"
[ "$FAIL" = 0 ]
