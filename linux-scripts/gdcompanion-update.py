#!/usr/bin/env python3
"""GDCompanion update (the Linux fork). Needs only python3. Read-only unless --apply.

  python3 gdcompanion-update.py                  check: what you have, what is newer in your releases folder, what the game build needs
  python3 gdcompanion-update.py --apply          install the newer app files / bridge from your releases folder (old files are kept in backup-<id>-<date>/)
  python3 gdcompanion-update.py --releases DIR   where the downloaded packages and manifest.json are (default: searched next to this folder and in ~/Downloads)

How it works: download manifest.json and the new package(s) from the release page of the project into one folder.
The script recognises what is installed by the checksums of GDCompanion.dll, GrimDawnCompanion.Core.dll and GrimDawnBridge.dll, offers the newest app files and the newest bridge,
verifies each package against manifest.json, and installs it. A bridge is only installed if it knows your game build (time stamps of the three game files); --force overrides.

The official GDCompanion releases (github.com/BunniBranch/GDCompanion) are only reported: this fork's bridge carries Linux and mod-campaign changes that an official bridge does not have,
so an official bridge is never installed unless you pass --official (and then those changes are gone).
"""
import argparse, datetime, glob, hashlib, io, json, os, re, shutil, struct, sys, urllib.request, zipfile

REPO = "BunniBranch/GDCompanion"
HERE = os.path.dirname(os.path.abspath(__file__))
APP_FILES = ("GDCompanion.dll", "GrimDawnCompanion.Core.dll")
BRIDGE_FILE = "GrimDawnBridge.dll"

def sha256_file(path):
    return hashlib.sha256(open(path, "rb").read()).hexdigest() if os.path.exists(path) else None
def sha256(b): return hashlib.sha256(b).hexdigest()

def pe_info(path):
    d = open(path, "rb").read(4096)
    pe = struct.unpack_from("<I", d, 0x3C)[0]
    return struct.unpack_from("<I", d, pe + 8)[0], struct.unpack_from("<I", d, pe + 24 + 56)[0]

def find_game(arg):
    cands = [arg] if arg else []
    home = os.path.expanduser("~")
    for steam in (home + "/.local/share/Steam", home + "/.steam/steam", "/mnt/data/SteamLibrary"):
        cands.append(steam + "/steamapps/common/Grim Dawn")
    vdf = home + "/.local/share/Steam/steamapps/libraryfolders.vdf"
    if os.path.exists(vdf):
        for m in re.finditer(r'"path"\s+"([^"]+)"', open(vdf, errors="replace").read()):
            cands.append(m.group(1) + "/steamapps/common/Grim Dawn")
    return next((c for c in cands if c and os.path.exists(os.path.join(c, "x64", "Game.dll"))), None)

def game_build(game):
    out = {}
    for name, rel in (("Grim Dawn.exe", "x64/Grim Dawn.exe"), ("Engine.dll", "x64/Engine.dll"), ("Game.dll", "x64/Game.dll")):
        out[name] = pe_info(os.path.join(game, rel))
    return out

def bridge_knows(blob, build):
    return {n: struct.pack("<I", ts) in blob and struct.pack("<I", size) in blob for n, (ts, size) in build.items()}

def find_manifest(arg, appdir):
    home = os.path.expanduser("~")
    cands = [arg] if arg else []
    cands += [appdir, os.path.dirname(appdir), os.path.dirname(os.path.dirname(appdir)), home + "/Downloads/mods/Grim Dawn", home + "/Downloads"]
    cands += glob.glob(home + "/Downloads/**/releases", recursive=True)[:20]
    for c in cands:
        if c and os.path.exists(os.path.join(c, "manifest.json")):
            return c
    return None

def installed_level(entries, filenames):
    """Highest sequence number among the packages that contain exactly the installed files (matched by checksum)."""
    best = None
    for e in entries:
        for fn in filenames:
            h = e["files"].get(fn)
            if h and h == sha256_file(os.path.join(appdir_global, fn)):
                best = e if best is None or e["seq"] > best["seq"] else best
    return best

def newest_with(entries, fn):
    cands = [e for e in entries if fn in e["files"] and e["kind"] in ("update", "bridge")]
    return max(cands, key=lambda e: e["seq"]) if cands else None

def http(url):
    return urllib.request.urlopen(urllib.request.Request(url, headers={"User-Agent": "gdcompanion-update"}), timeout=60).read()

def apply_entry(entry, folder, appdir, names, label):
    pkg = os.path.join(folder, entry["file"])
    if not os.path.exists(pkg):
        print(f"  {label}: package {entry['file']} is not in {folder}. Download it from the release page first."); return False
    data = open(pkg, "rb").read()
    if sha256(data) != entry["sha256"]:
        print(f"  {label}: CHECKSUM MISMATCH for {entry['file']} - not installed. Download it again."); return False
    z = zipfile.ZipFile(io.BytesIO(data))
    backup = os.path.join(appdir, f"backup-{entry['id']}-{datetime.datetime.now():%Y%m%d-%H%M%S}")
    for n in z.namelist():
        base = os.path.basename(n)
        if base in names:
            target = os.path.join(appdir, base)
            if os.path.exists(target):
                os.makedirs(backup, exist_ok=True); shutil.copy2(target, os.path.join(backup, base))
            open(target, "wb").write(z.read(n))
            print(f"  {label}: {base} updated")
    if os.path.isdir(backup): print(f"  old files kept in {os.path.basename(backup)}/")
    return True

def main():
    global appdir_global
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--apply", action="store_true"); ap.add_argument("--force", action="store_true"); ap.add_argument("--official", action="store_true")
    ap.add_argument("--game"); ap.add_argument("--releases"); ap.add_argument("--dir", default=HERE, help="app folder (default: where this script is)")
    a = ap.parse_args()
    appdir = appdir_global = a.dir
    print(f"GDCompanion folder: {appdir}")
    release_file = os.path.join(appdir, "RELEASE")
    if os.path.exists(release_file): print("recorded release: " + open(release_file).read().strip())

    game = find_game(a.game); build = None
    if game:
        build = game_build(game)
        print(f"game: {game}")
        for n, (ts, size) in build.items():
            print(f"  {n:14} built {datetime.datetime.fromtimestamp(ts, datetime.timezone.utc):%Y-%m-%d} (stamp {ts:#x}, size {size:#x})")
    else:
        print("game: not found (use --game \"<Grim Dawn folder>\"); the build checks are skipped")
    bridge_path = os.path.join(appdir, BRIDGE_FILE)
    cur_bridge = open(bridge_path, "rb").read() if os.path.exists(bridge_path) else None
    if cur_bridge and build:
        k = bridge_knows(cur_bridge, build)
        print("your bridge knows your game build: " + ("YES" if all(k.values()) else "NO (" + ", ".join(n for n, v in k.items() if not v) + " not recognised) -> Assists, Resources, Respec, Level and affixed spawning are off until a bridge for this build is installed"))

    # ---- our releases
    folder = find_manifest(a.releases, appdir)
    todo = []
    print("\n== releases of this fork (downloaded packages)")
    if not folder:
        print("no manifest.json found (looked next to this folder and in ~/Downloads). Download manifest.json and the new package(s) from the release page (…/tools/GDCompanion/releases) into one folder, or use --releases DIR.")
    else:
        entries = json.load(open(os.path.join(folder, "manifest.json")))["entries"]
        print(f"manifest: {folder} ({len(entries)} packages)")
        app_now = installed_level(entries, APP_FILES); bridge_now = installed_level(entries, [BRIDGE_FILE])
        print("installed app files:    " + (f"{app_now['id']} (matched by checksum)" if app_now else "not found in the manifest (older, own build, or changed)"))
        print("installed bridge:       " + (f"{bridge_now['id']} (matched by checksum)" if bridge_now else "not found in the manifest"))
        for label, fn_list, now in (("app", APP_FILES, app_now), ("bridge", [BRIDGE_FILE], bridge_now)):
            newest = newest_with(entries, fn_list[0])
            if newest and (now is None or newest["seq"] > now["seq"]):
                print(f"newer {label} available: {newest['id']} ({newest['file']}) - {newest['note'][:100]}")
                have = os.path.exists(os.path.join(folder, newest["file"]))
                print("  package in the folder: " + ("yes" if have else "NO, download it"))
                if label == "bridge" and build and have:
                    z = zipfile.ZipFile(os.path.join(folder, newest["file"]))
                    blob = z.read(next(n for n in z.namelist() if os.path.basename(n) == BRIDGE_FILE))
                    knows = all(bridge_knows(blob, build).values())
                    print("  this bridge knows your game build: " + ("YES" if knows else "NO"))
                    if not knows and not a.force: continue
                todo.append((label, newest, fn_list))
            else:
                print(f"{label}: up to date" + (f" ({now['id']})" if now else ""))
        later = [e for e in entries if e["kind"] == "standalone" and (app_now is None or e["seq"] > app_now["seq"])]
        if later: print(f"newer standalone package: {later[-1]['file']} (a fresh folder, not applied in place)")

    # ---- the official project (information)
    print("\n== official GDCompanion (information only)")
    try:
        rel = json.loads(http(f"https://api.github.com/repos/{REPO}/releases/latest"))
        asset = next((x for x in rel.get("assets", []) if x["name"].endswith("win-x64.zip")), None)
        print(f"newest official release: {rel['tag_name']} ({rel.get('published_at','')[:10]})")
        if asset and (a.official or True):
            data = http(asset["browser_download_url"]); got = sha256(data)
            m = re.search(r"([0-9a-fA-F]{64})", rel.get("body") or ""); expected = m.group(1).lower() if m else None
            ok = expected is None or got == expected
            zf = zipfile.ZipFile(io.BytesIO(data))
            new = zf.read(next(n for n in zf.namelist() if n.endswith(BRIDGE_FILE) and "x86" not in n.lower()))
            knows = all(bridge_knows(new, build).values()) if build else None
            print(f"  checksum {'matches the release text' if expected and ok else 'MISMATCH' if not ok else 'not published'}; its bridge " + ("knows your game build" if knows else "does NOT know your game build" if knows is False else "was not compared"))
            print("  it is not installed automatically: it lacks this fork's Linux and mod-campaign changes (resources/respec/bookmarks in mod campaigns).")
            if a.apply and a.official:
                if not ok: print("  not installing: checksum mismatch")
                elif build and not knows and not a.force: print("  not installing: it does not know your game build (use --force)")
                else:
                    if cur_bridge:
                        os.makedirs(os.path.join(appdir, "backup-official"), exist_ok=True); shutil.copy2(bridge_path, os.path.join(appdir, "backup-official", BRIDGE_FILE + datetime.datetime.now().strftime(".%Y%m%d-%H%M%S")))
                    open(bridge_path, "wb").write(new); print("  official bridge installed (old one in backup-official/).")
    except Exception as e:
        print(f"  could not be read ({e}).")

    if not todo:
        print("\nresult: nothing to install."); return 0
    if not a.apply:
        print("\nresult: run again with --apply to install: " + ", ".join(f"{l} {e['id']}" for l, e, _ in todo)); return 0
    print("\n== installing")
    for label, entry, names in todo:
        if apply_entry(entry, folder, appdir, names, label):
            if label == "app": open(release_file, "w").write(f"{entry['id']}\n")
    print("done. Close the app and restart Grim Dawn before connecting."); return 0

if __name__ == "__main__":
    sys.exit(main())
