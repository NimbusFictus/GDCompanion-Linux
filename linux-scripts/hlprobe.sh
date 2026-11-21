#!/bin/bash
# Hover probe for the game module (read-only). Usage:
#   ./hlprobe.sh scan <Class>     keeps a copy of all objects of the class (Destructible, FixedItemContainer, FixedItemBlastContainer, FixedItem)
#   ./hlprobe.sh diff             shows which bytes changed since the last scan/diff (put the mouse over ONE object first, then run it)
# The game must be running with the companion connected (the module listens on 127.0.0.1:27632).
set -euo pipefail
cmd="${1:-}"
case "$cmd" in
  scan) [ $# -eq 2 ] || { echo "usage: $0 scan <Class>"; exit 2; }; line="HLSCAN $2" ;;
  diff) line="HLDIFF" ;;
  *) echo "usage: $0 scan <Class> | diff"; exit 2 ;;
esac
exec 3<>/dev/tcp/127.0.0.1/27632
printf '%s\n' "$line" >&3
while IFS= read -r -t 40 reply <&3; do printf '%s\n' "$reply"; [ "$reply" = "END" ] && break; done
exec 3>&-
