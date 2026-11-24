#!/bin/bash
# Builds GDCompanionExt.dll. On Arch: sudo pacman -S mingw-w64-gcc. Without a local compiler the package script uses a throw-away ubuntu container.
set -euo pipefail
cd "$(dirname "$0")"
# NOTE: the DLLs of the tested releases were built with -O0 (x86_64-w64-mingw32-g++-posix in the gdc-mingw container); -O2 is untested in the game.
x86_64-w64-mingw32-g++ -std=c++17 -fno-exceptions -shared -static -static-libgcc -static-libstdc++ -O2 -o GDCompanionExt.dll GDCompanionExt.cpp -lws2_32
ls -la GDCompanionExt.dll
