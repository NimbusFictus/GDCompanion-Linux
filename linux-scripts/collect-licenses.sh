#!/bin/bash
# Copies the license texts of the libraries that ship inside a full package into <folder>/licenses (used by package-linux.sh).
#   linux-scripts/collect-licenses.sh <publish folder>
# The versions come from what was really published, the texts from the NuGet packages of exactly these versions. A missing text is an error: the package must not go out without it.
set -euo pipefail
DIR="${1:?publish folder}"; ROOT="$(cd "$(dirname "$0")/.." && pwd)"
python3 - "$DIR" "${NUGET_PACKAGES:-$HOME/.nuget/packages}" "$ROOT" <<'PY'
import json, os, shutil, sys
folder, nuget, root = sys.argv[1:4]
out = os.path.join(folder, "licenses"); os.makedirs(out, exist_ok=True)
libraries = json.load(open(os.path.join(folder, "GDCompanion.deps.json"), encoding="utf-8"))["libraries"]
versions = {name.split("/")[0].lower(): name.split("/")[1] for name in libraries}
config = json.load(open(os.path.join(folder, "GDCompanion.runtimeconfig.json"), encoding="utf-8"))["runtimeOptions"]
for framework in config.get("includedFrameworks", []): versions[framework["name"].lower() + ".runtime.linux-x64"] = framework["version"]
for package, label in (("skiasharp.nativeassets.linux", "SkiaSharp-Skia"), ("harfbuzzsharp.nativeassets.linux", "HarfBuzzSharp-HarfBuzz"), ("microsoft.netcore.app.runtime.linux-x64", "dotnet-runtime")):
    if package not in versions: sys.exit(f"collect-licenses: {package} is not among the published libraries")
    source = os.path.join(nuget, package, versions[package])
    found = {n.lower(): n for n in os.listdir(source)} if os.path.isdir(source) else {}
    for want, suffix in (("license.txt", "LICENSE"), ("third-party-notices.txt", "THIRD-PARTY-NOTICES")):
        if want not in found: sys.exit(f"collect-licenses: {want} not found in {source}")
        shutil.copyfile(os.path.join(source, found[want]), os.path.join(out, f"{label}-{suffix}.txt"))
shutil.copyfile(os.path.join(root, "licenses", "mingw-w64-runtime.txt"), os.path.join(out, "mingw-w64-runtime.txt"))
print("licenses:", ", ".join(sorted(os.listdir(out))))
PY
