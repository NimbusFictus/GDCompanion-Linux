#!/bin/bash
# Starts GDCompanion (the bridge relay is started by the app itself when you press Connect).
# Start Grim Dawn through Steam first, load a character, then run this.
cd "$(dirname "$(readlink -f "$0")")" || exit 1
command -v dotnet >/dev/null || { echo "dotnet (.NET 8 runtime) not found: sudo pacman -S dotnet-runtime-8.0"; exit 1; }
[ -f GrimDawnWineHelper.exe ] || echo "Note: GrimDawnWineHelper.exe is missing in $(pwd); Connect will fail until you build it (helper/build.sh)."
[ -f GrimDawnBridge.dll ] || echo "Note: GrimDawnBridge.dll is missing in $(pwd)."
exec dotnet GDCompanion.dll "$@"
