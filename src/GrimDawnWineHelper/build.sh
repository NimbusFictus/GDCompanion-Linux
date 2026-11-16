#!/bin/bash
# Builds GrimDawnWineHelper.exe on CachyOS/Arch:  sudo pacman -S mingw-w64-gcc   (once)
set -euo pipefail
cd "$(dirname "$0")"
x86_64-w64-mingw32-g++ -std=c++17 -O2 -static -static-libgcc -static-libstdc++ -o GrimDawnWineHelper.exe GrimDawnWineHelper.cpp -lws2_32
ls -la GrimDawnWineHelper.exe
