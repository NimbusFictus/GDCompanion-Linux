#!/bin/bash
# Builds the update package (a zip the updater installs) of ONE update from the current source tree, plus latest.json and the checksum.
#   linux-scripts/package-update.sh <update number> [out dir]
# The update number is the row of the version table in CHANGELOG.md (Update N = version 1.x.y); it becomes `seq` in UPDATE.json, which is what the updater compares.
# The zip carries the app files, the game module, the Wine helper (so helper fixes reach existing installs) and the updater itself.
# Needs: python3, dotnet SDK 8. The module and the helper are the committed binaries (build them first when their source changed: see build.sh in their folders).
set -euo pipefail
N="${1:?update number}"; OUT="${2:-$PWD}"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
VERSION="$(python3 - "$ROOT" "$N" <<'PY'
import re, sys
for line in open(sys.argv[1] + "/CHANGELOG.md", encoding="utf-8"):
    m = re.match(r"\|\s*(\d+)\s*\|\s*(\d+\.\d+\.\d+)\s*\|", line)
    if m and m.group(1) == sys.argv[2]: print(m.group(2)); sys.exit(0)
sys.exit("update " + sys.argv[2] + " is not in the version table of CHANGELOG.md")
PY
)"
python3 "$ROOT/scripts/gen-update-versions.py" --check || { echo "UpdateVersions.cs does not match CHANGELOG.md: run scripts/gen-update-versions.py and commit" >&2; exit 1; }
if [ "${GDC_DIRTY:-}" != 1 ]; then   # GPLv3 section 6: the binaries must match the published source of the tag
  [ -z "$(git -C "$ROOT" status --porcelain)" ] || { echo "uncommitted changes: the package would not match its source (GDC_DIRTY=1 for a test build)" >&2; exit 1; }
  git -C "$ROOT" tag --points-at HEAD | grep -qx "v$VERSION" || { echo "HEAD does not carry the tag v$VERSION (GDC_DIRTY=1 for a test build)" >&2; exit 1; }
fi
mkdir -p "$OUT"; OUT="$(cd "$OUT" && pwd)"   # absolute: git archive runs in the repository
NAME="GDCompanion-Linux-$VERSION-update$N"
WORK="$(mktemp -d)"; trap 'rm -rf "$WORK"' EXIT; STAGE="$WORK/$NAME"; PUB="$WORK/publish"; mkdir -p "$STAGE" "$PUB" "$OUT"
dotnet publish "$ROOT/src/GrimDawnCompanion.App" -c Release -r linux-x64 --self-contained true -o "$PUB" >/dev/null
cp "$PUB/GDCompanion.dll" "$PUB/GrimDawnCompanion.Core.dll" "$STAGE/"
cp "$ROOT/src/GDCompanionExt/GDCompanionExt.dll" "$ROOT/src/GrimDawnWineHelper/GrimDawnWineHelper.exe" "$ROOT/linux-scripts/gdcompanion-update.py" "$STAGE/"
# GPLv3 section 4: every recipient gets the license and the notices along with the program
cp "$ROOT/LICENSE" "$ROOT/COPYRIGHT.md" "$ROOT/THIRD-PARTY-NOTICES.md" "$STAGE/"; cp "$ROOT/src/ThirdParty/minhook/LICENSE.txt" "$STAGE/MINHOOK-LICENSE.txt"; cp "$ROOT/licenses/mingw-w64-runtime.txt" "$STAGE/"
printf '{"id": "update%s", "seq": %s, "version": "%s"}\n' "$N" "$N" "$VERSION" > "$STAGE/UPDATE.json"
{ echo "GDCompanion Linux $VERSION (Update $N), based on GDCompanion 2.3.94 (Windows) by BunniBranch."; echo; echo "What changed: see CHANGELOG.md (entry for version $VERSION)."; echo "INSTALL  Put this zip and its .minisig file into the updates/ folder next to the app and run: python3 gdcompanion-update.py --apply"; echo "         Restart the game and the app afterwards."; echo; echo "License: GPL-3.0-only (LICENSE, COPYRIGHT.md). Source: the archive GDCompanion-Linux-$VERSION-source.zip next to this package."; } > "$STAGE/README-UPDATE.txt"
python3 - "$WORK" "$NAME" "$OUT" <<'PY'
import os, sys, zipfile
work, name, out = sys.argv[1:4]
with zipfile.ZipFile(os.path.join(out, name + ".zip"), "w", zipfile.ZIP_DEFLATED) as z:
    for f in sorted(os.listdir(os.path.join(work, name))): z.write(os.path.join(work, name, f), name + "/" + f)
PY
git -C "$ROOT" archive --format=zip --prefix="GDCompanion-Linux-$VERSION-source/" -o "$OUT/GDCompanion-Linux-$VERSION-source.zip" HEAD
rm -f "$OUT/$NAME.zip.minisig"   # one of an earlier build would not match
(cd "$OUT" && sha256sum "$NAME.zip" > "$NAME.zip.sha256"; rm -f "GDCompanion-Linux-$VERSION-source.zip.minisig"; sha256sum "GDCompanion-Linux-$VERSION-source.zip" > "GDCompanion-Linux-$VERSION-source.zip.sha256")
# release signature (minisign format, key kept outside the repository): the updater checks it and refuses a package without one
SIGN_KEY="${GDC_SIGNING_KEY:-$HOME/.gdc-signing/release.key}"
if [ -f "$SIGN_KEY" ]; then
  python3 "$ROOT/scripts/release-sign.py" sign "$OUT/$NAME.zip" --key "$SIGN_KEY" --comment "GDCompanion Linux $VERSION update $N file:$NAME.zip"
  python3 "$ROOT/scripts/release-sign.py" verify "$OUT/$NAME.zip" --pub "$ROOT/release.pub"
  python3 "$ROOT/scripts/release-sign.py" sign "$OUT/GDCompanion-Linux-$VERSION-source.zip" --key "$SIGN_KEY" --comment "GDCompanion Linux $VERSION file:GDCompanion-Linux-$VERSION-source.zip"
  SIGARG=(--signature "$OUT/$NAME.zip.minisig")
elif [ "${GDC_UNSIGNED:-}" = 1 ]; then echo "WARNING: building WITHOUT a signature (GDC_UNSIGNED=1)" >&2; SIGARG=()
else echo "no signing key at $SIGN_KEY: a release must be signed (set GDC_SIGNING_KEY, or GDC_UNSIGNED=1 for a test build)" >&2; exit 1; fi
python3 "$ROOT/scripts/gen-latest-json.py" --update "$N" --zip "$OUT/$NAME.zip" --out "$OUT/latest.json" "${SIGARG[@]}"
rm -rf "$WORK"
ls -l "$OUT/$NAME.zip" "$OUT/latest.json" "$OUT/$NAME.zip.minisig" 2>/dev/null || true
