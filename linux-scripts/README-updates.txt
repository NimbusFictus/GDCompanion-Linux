UPDATES - drop the update packages here
1. Download the new file(s) from the release page of the project and put them into this folder exactly as downloaded, without unpacking:
   a single update .zip, several of them, a .zip that contains several update zips (what a multi-file download from the file browser gives you), or the standalone .tar.gz.
2. In the app folder:   python3 gdcompanion-update.py          shows for every package: NEW, already installed, or older than what you have
                        python3 gdcompanion-update.py --apply   installs what is new (the old files are kept in updates/backup/<package>-<part>-<date>-<n>/)
Installed packages move to updates/applied/. updates/applied.json remembers what is installed. A package that is already in (or older than what you have) is not installed again (only --force or --package repeats the version you have),
so it does not matter if you drop old and new ones together: only the newest of each part (app / bridge) is installed.
The bridge is only installed if it knows your Grim Dawn build; the script tells you. Close the app and restart Grim Dawn after an update.
Safety: every file is checked before the first one is written (64-bit Windows DLL, the updater must compile); the files are swapped in one by one and, if anything fails, the old ones are put back.
The update also carries GrimDawnWineHelper.exe when the package has it (it is the part that loads the game module; fixes in it reach you only this way).
A package whose number is more than 1000 above what you have needs --force. If the script cannot tell what is installed (no applied.json, no RELEASE), --apply needs --force or --package <file name>.
If a file SHA256SUMS lies next to the packages, every package listed in it must match (a package that is not listed only gets a note).
Undo an update:         python3 gdcompanion-update.py --rollback <folder in updates/backup/>           shows what would be put back
                        python3 gdcompanion-update.py --rollback <folder in updates/backup/> --apply   puts it back (the replaced files go into a new backup folder)

Signatures: official release packages come with a file of the same name plus .minisig. Put both into updates/. The updater then
checks that the package is exactly what the maintainer signed (stdlib only, no extra software). A changed or wrongly signed package
is refused. A package without a .minisig is refused too; --allow-unsigned accepts one you built yourself. The signature
of a package is only checked against the key built into the updater you run, so install the first signed update by hand once.
