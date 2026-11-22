#!/bin/bash
# Map opacity probe for the game module (test87). Usage:
#   ./mapalpha.sh ?          shows what the module found (HUD object, configured and in-use opacity)
#   ./mapalpha.sh 0.3        sets the opacity of the floating map (0.05 to 1.0; the game's own value is 0.65), then open or re-open the big map (M)
# The game must be running with a character loaded and the companion connected (the module listens on 127.0.0.1:27632).
set -euo pipefail
[ $# -eq 1 ] || { echo "usage: $0 '?' | <0.05..1.0>"; exit 2; }
exec 3<>/dev/tcp/127.0.0.1/27632
printf 'MAPALPHA %s\n' "$1" >&3
IFS= read -r -t 60 reply <&3 && printf '%s\n' "$reply"
exec 3>&-
