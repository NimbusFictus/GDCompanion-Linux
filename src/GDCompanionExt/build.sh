#!/bin/bash
# Builds GDCompanionExt.dll. On Arch: sudo pacman -S mingw-w64-gcc. Without a local compiler the package script uses a throw-away ubuntu container.
set -euo pipefail
cd "$(dirname "$0")"
# -O2 is the accepted build since Update 131 (full frame rate with the outline map). Keep the flags here and in linux-scripts/package-linux.sh the same.
x86_64-w64-mingw32-g++ -std=c++17 -fno-exceptions -shared -static -static-libgcc -static-libstdc++ -O2 -o GDCompanionExt.dll GDCompanionExt.cpp -lws2_32
ls -la GDCompanionExt.dll
