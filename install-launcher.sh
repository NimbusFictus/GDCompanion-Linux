#!/bin/bash
# Adds "GDCompanion" to your application menu (writes ~/.local/share/applications/gdcompanion.desktop). Run once in the app folder.
cd "$(dirname "$(readlink -f "$0")")" || exit 1
HERE="$(pwd)"
chmod +x "$HERE/gdcompanion.sh"
mkdir -p "$HOME/.local/share/applications"
cat > "$HOME/.local/share/applications/gdcompanion.desktop" <<DESK
[Desktop Entry]
Type=Application
Name=GDCompanion
Comment=Grim Dawn companion (Proton)
Exec="$HERE/gdcompanion.sh"
Path=$HERE
Terminal=false
Categories=Game;Utility;
DESK
echo "Done: GDCompanion is now in your application menu. Start Grim Dawn first, then GDCompanion, then Connect."
