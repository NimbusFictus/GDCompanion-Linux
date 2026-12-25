#!/bin/bash
# Builds the standalone Linux package (own .NET runtime inside, nothing to install except Steam/Proton/Grim Dawn).
#   linux-scripts/package-linux.sh <version label> <path to GrimDawnBridge.dll to include> <app seq> <bridge seq> [out dir]
# e.g.  linux-scripts/package-linux.sh 2.3.94-build20261113-r26 /path/to/GrimDawnBridge.dll 26 19 /tmp/out   (seq = the testNN numbers of the update packages the app/bridge correspond to)
# Update zips: after copying new zips into releases/patches/, refresh the optional checksum list the updater checks:  (cd .../releases/patches && sha256sum *.zip > SHA256SUMS)
# Needs: dotnet SDK 8, and either x86_64-w64-mingw32-g++ or docker (the helper .exe is compiled in a throw-away ubuntu container).
set -euo pipefail
LABEL="${1:?version label}"; BRIDGE="${2:?bridge dll}"; APPSEQ="${3:?app seq}"; BRIDGESEQ="${4:?bridge seq}"; OUT="${5:-$PWD}"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
mkdir -p "$OUT"; OUT="$(cd "$OUT" && pwd)"   # absolute: tar runs in another folder
# the source archive is made from HEAD, so the binaries must be built from exactly that state (GPLv3 section 6)
if [ "${GDC_DIRTY:-}" != 1 ] && [ -n "$(git -C "$ROOT" status --porcelain 2>/dev/null)" ]; then echo "uncommitted changes: the package would not match its source archive (GDC_DIRTY=1 for a test build)" >&2; exit 1; fi
# the bridge must be the one the published recipe makes (patch-bridge-build-20261113.py)
WANT="$(sed -n 's/^Result: sha256 \([0-9a-f]\{64\}\).*/\1/p' "$ROOT/linux-scripts/patch-bridge-build-20261113.py")"
[ "$(sha256sum < "$BRIDGE" | cut -c1-64)" = "$WANT" ] || [ "${GDC_DIRTY:-}" = 1 ] || { echo "$BRIDGE is not the bridge that patch-bridge-build-20261113.py makes (sha256 $WANT)" >&2; exit 1; }
SIGN_KEY="${GDC_SIGNING_KEY:-$HOME/.gdc-signing/release.key}"
[ -f "$SIGN_KEY" ] || [ "${GDC_UNSIGNED:-}" = 1 ] || { echo "no signing key at $SIGN_KEY: a release must be signed (GDC_UNSIGNED=1 for a test build)" >&2; exit 1; }
NAME="GDCompanion-Linux-standalone-$LABEL"
WORK="$(mktemp -d)"; trap 'rm -rf "$WORK"' EXIT; STAGE="$WORK/$NAME"; mkdir -p "$STAGE"
dotnet publish "$ROOT/src/GrimDawnCompanion.App" -c Release -r linux-x64 --self-contained true -o "$STAGE" >/dev/null
HELPER_SRC="$ROOT/src/GrimDawnWineHelper"
if [ ! -f "$HELPER_SRC/GrimDawnWineHelper.exe" ]; then
  if command -v x86_64-w64-mingw32-g++ >/dev/null; then (cd "$HELPER_SRC" && ./build.sh >/dev/null)
  else docker run --rm -v "$HELPER_SRC":/w -w /w ubuntu:24.04 bash -c "apt-get update -qq >/dev/null 2>&1 && DEBIAN_FRONTEND=noninteractive apt-get install -y -qq g++-mingw-w64-x86-64-posix >/dev/null 2>&1 && x86_64-w64-mingw32-g++-posix -std=c++17 -O2 -static -static-libgcc -static-libstdc++ -o GrimDawnWineHelper.exe GrimDawnWineHelper.cpp -lws2_32"; fi
fi
EXT_SRC="$ROOT/src/GDCompanionExt"
if [ ! -f "$EXT_SRC/GDCompanionExt.dll" ]; then
  if command -v x86_64-w64-mingw32-g++ >/dev/null; then (cd "$EXT_SRC" && ./build.sh >/dev/null)
  else docker run --rm -v "$EXT_SRC":/w -w /w ubuntu:24.04 bash -c "apt-get update -qq >/dev/null 2>&1 && DEBIAN_FRONTEND=noninteractive apt-get install -y -qq g++-mingw-w64-x86-64-posix >/dev/null 2>&1 && x86_64-w64-mingw32-g++-posix -std=c++17 -fno-exceptions -shared -static -static-libgcc -static-libstdc++ -O2 -o GDCompanionExt.dll GDCompanionExt.cpp -lws2_32"; fi
fi
cp "$HELPER_SRC/GrimDawnWineHelper.exe" "$STAGE/"; cp "$BRIDGE" "$STAGE/GrimDawnBridge.dll"; cp "$EXT_SRC/GDCompanionExt.dll" "$STAGE/"; mkdir -p "$STAGE/ext-source"; cp "$EXT_SRC/GDCompanionExt.cpp" "$EXT_SRC/build.sh" "$STAGE/ext-source/"
for f in gdcompanion.sh install-launcher.sh uninstall-launcher.sh gdcompanion-update.py dump-exe.py export-catalog.sh export-campaign.sh dump-dbr.sh; do cp "$ROOT/linux-scripts/$f" "$STAGE/"; done
cp "$ROOT/CHANGELOG.md" "$ROOT/CHANGES-FROM-ORIGINAL.md" "$ROOT/AUTHORS.md" "$STAGE/"; cp "$ROOT/linux-scripts/README-LINUX-standalone.txt" "$STAGE/README-LINUX.txt"; cp "$ROOT/docs/user-guide.md" "$STAGE/user-guide.md"; cp "$ROOT/linux-scripts/patch-bridge-build-20261113.py" "$STAGE/"
chmod +x "$STAGE"/*.sh "$STAGE"/*.py "$STAGE/GDCompanion"
mkdir -p "$STAGE/helper-source"; cp "$HELPER_SRC/GrimDawnWineHelper.cpp" "$HELPER_SRC/build.sh" "$STAGE/helper-source/"
"$ROOT/linux-scripts/collect-licenses.sh" "$STAGE"
echo "$LABEL" > "$STAGE/VERSION"
echo "{\"id\": \"test$APPSEQ\", \"app\": $APPSEQ, \"bridge\": $BRIDGESEQ}" > "$STAGE/RELEASE"
mkdir -p "$STAGE/updates"; cp "$ROOT/linux-scripts/README-updates.txt" "$STAGE/updates/README.txt"
(cd "$STAGE" && find . -type f ! -name SHA256SUMS -print0 | sort -z | xargs -0 sha256sum > SHA256SUMS)
(cd "$(dirname "$STAGE")" && tar -czf "$OUT/$NAME.tar.gz" "$NAME")
# corresponding source (GPLv3 section 6): the sources of THIS commit next to the binaries
if git -C "$ROOT" rev-parse --git-dir >/dev/null 2>&1; then git -C "$ROOT" archive --format=zip --prefix="$NAME-source/" -o "$OUT/$NAME-source.zip" HEAD; ls -l "$OUT/$NAME-source.zip"; fi
ls -l "$OUT/$NAME.tar.gz"
for f in "$NAME.tar.gz" "$NAME-source.zip"; do
  [ -f "$OUT/$f" ] || continue
  rm -f "$OUT/$f.minisig"; (cd "$OUT" && sha256sum "$f" | tee "$f.sha256")
  if [ "${GDC_UNSIGNED:-}" = 1 ]; then echo "WARNING: $f is NOT signed (GDC_UNSIGNED=1)" >&2; continue; fi
  python3 "$ROOT/scripts/release-sign.py" sign "$OUT/$f" --key "$SIGN_KEY" --comment "GDCompanion Linux $LABEL file:$f"
  python3 "$ROOT/scripts/release-sign.py" verify "$OUT/$f" --pub "$ROOT/release.pub"
done
