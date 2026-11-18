#!/bin/bash
# Starts GDCompanion (the bridge relay is started by the app itself when you press Connect).
# Start Grim Dawn through Steam first, load a character, then run this (or switch on Settings > Automation).
cd "$(dirname "$(readlink -f "$0")")" || exit 1
[ -f GrimDawnWineHelper.exe ] || echo "Note: GrimDawnWineHelper.exe is missing in $(pwd); Connect will fail until it is there."
[ -f GrimDawnBridge.dll ] || echo "Note: GrimDawnBridge.dll is missing in $(pwd)."
# the standalone package brings its own .NET runtime; without ICU libraries .NET needs invariant mode
if ! ldconfig -p 2>/dev/null | grep -q 'libicu'; then export DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1; fi
if [ -x ./GDCompanion ]; then exec ./GDCompanion "$@"; fi
command -v dotnet >/dev/null || { echo "dotnet (.NET 8 runtime) not found: sudo pacman -S dotnet-runtime-8.0"; exit 1; }
exec dotnet GDCompanion.dll "$@"
