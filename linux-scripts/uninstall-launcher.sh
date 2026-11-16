#!/bin/bash
# Removes "GDCompanion" from your application menu (deletes ~/.local/share/applications/gdcompanion.desktop). The app files stay untouched.
F="$HOME/.local/share/applications/gdcompanion.desktop"
if [ -f "$F" ]; then rm -f "$F" && echo "Removed: GDCompanion is no longer in your application menu."; else echo "Nothing to remove: no menu entry found."; fi
command -v update-desktop-database >/dev/null && update-desktop-database "$HOME/.local/share/applications" 2>/dev/null
exit 0
