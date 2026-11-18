UPDATES - drop the update packages here
1. Download the new .zip file(s) from the release page of the project and put them into this folder, as they are (do not unpack).
2. In the app folder:   python3 gdcompanion-update.py          shows for every package: NEW, already installed, or older than what you have
                        python3 gdcompanion-update.py --apply   installs what is new (the old files are kept in backup-<package>-<date>/ in the app folder)
Installed packages move to updates/applied/. updates/applied.json remembers what is installed. A package that is already in (or older than what you have) is never installed again,
so it does not matter if you drop old and new ones together: only the newest of each part (app / bridge) is installed.
The bridge is only installed if it knows your Grim Dawn build; the script tells you. Close the app and restart Grim Dawn after an update.
