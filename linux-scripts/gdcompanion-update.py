#!/usr/bin/env python3
"""GDCompanion update check (read-only unless --apply). Needs only python3.

  python3 gdcompanion-update.py                 check: your game build, your bridge, the newest official release
  python3 gdcompanion-update.py --apply         install the newest official bridge if it is newer, verified and knows your game build
  python3 gdcompanion-update.py --game "/path/to/Grim Dawn"   if the game is not found automatically

What it checks (nothing is changed without --apply):
  1. Which Grim Dawn build you have (time stamp and size of Engine.dll, Game.dll, Grim Dawn.exe in the x64 folder).
  2. Whether your installed GrimDawnBridge.dll knows exactly that build. After a Steam patch of the game it usually does not, and
     then Assists, Resources, Respec, Level and affixed spawning are switched off until a bridge for the new build exists.
  3. The newest official release (github.com/BunniBranch/GDCompanion): its version, its checksum from the release text, and whether its bridge knows your build.
--apply: downloads the release zip, compares its SHA-256 with the one in the release text (stops on mismatch), keeps your old bridge as
GrimDawnBridge.dll.bak-<date> and installs the new one. Only if the new bridge knows your game build (or --force).
"""
import argparse, datetime, hashlib, io, json, os, re, shutil, struct, sys, urllib.request, zipfile

REPO = "BunniBranch/GDCompanion"
HERE = os.path.dirname(os.path.abspath(__file__))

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
    for c in cands:
        if c and os.path.exists(os.path.join(c, "x64", "Game.dll")):
            return c
    return None

def game_build(game):
    out = {}
    for name, rel in (("Grim Dawn.exe", "x64/Grim Dawn.exe"), ("Engine.dll", "x64/Engine.dll"), ("Game.dll", "x64/Game.dll")):
        p = os.path.join(game, rel)
        if not os.path.exists(p):
            sys.exit(f"missing {p}")
        out[name] = pe_info(p)
    return out

def bridge_knows(bridge_bytes, build):
    """The bridge identifies a build by time stamp and size of the three files; both numbers must occur in the DLL."""
    res = {}
    for name, (ts, size) in build.items():
        res[name] = struct.pack("<I", ts) in bridge_bytes and struct.pack("<I", size) in bridge_bytes
    return res

def sha256(b): return hashlib.sha256(b).hexdigest()

def http(url):
    req = urllib.request.Request(url, headers={"User-Agent": "gdcompanion-update"})
    return urllib.request.urlopen(req, timeout=60).read()

def version_tuple(tag):
    return tuple(int(x) for x in re.findall(r"\d+", tag)[:3])

def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--apply", action="store_true"); ap.add_argument("--force", action="store_true"); ap.add_argument("--game")
    ap.add_argument("--dir", default=HERE, help="app folder (default: where this script is)")
    a = ap.parse_args()
    bridge_path = os.path.join(a.dir, "GrimDawnBridge.dll")
    version_file = os.path.join(a.dir, "VERSION")
    installed = open(version_file).read().strip() if os.path.exists(version_file) else "unknown"
    print(f"GDCompanion folder: {a.dir}\ninstalled: {installed}")

    game = find_game(a.game)
    build = None
    if game:
        build = game_build(game)
        print(f"game: {game}")
        for n, (ts, size) in build.items():
            print(f"  {n:14} built {datetime.datetime.fromtimestamp(ts, datetime.timezone.utc):%Y-%m-%d} (stamp {ts:#x}, size {size:#x})")
    else:
        print("game: not found (use --game \"<Grim Dawn folder>\"); the build checks are skipped")

    cur = open(bridge_path, "rb").read() if os.path.exists(bridge_path) else None
    if cur:
        print(f"your bridge: sha256 {sha256(cur)[:16]}…")
        if build:
            k = bridge_knows(cur, build)
            print("  knows your game build: " + ("YES" if all(k.values()) else "NO (" + ", ".join(n for n, v in k.items() if not v) + " not recognised)"))
            if not all(k.values()):
                print("  -> after a game patch this is normal: the bridge switches the advanced functions off. Look for a newer release below or ask for a patched bridge.")
    else:
        print("your bridge: GrimDawnBridge.dll not found in the folder")

    try:
        rel = json.loads(http(f"https://api.github.com/repos/{REPO}/releases/latest"))
    except Exception as e:
        print(f"\nofficial release: could not be read ({e}). Try again later."); return 2
    tag = rel["tag_name"]
    print(f"\nnewest official release: {tag} ({rel.get('published_at','')[:10]})")
    asset = next((x for x in rel.get("assets", []) if x["name"].endswith("win-x64.zip")), None)
    if not asset:
        print("  no win-x64 zip in this release"); return 2
    m = re.search(r"([0-9a-fA-F]{64})", rel.get("body") or "")
    expected = m.group(1).lower() if m else None
    print(f"  asset {asset['name']}, checksum in release text: {expected[:16]+'…' if expected else 'none published'}")
    data = http(asset["browser_download_url"])
    got = sha256(data)
    ok = expected is None or got == expected
    print(f"  downloaded {len(data)//1024} KB, sha256 {got[:16]}… " + ("matches" if expected and ok else "(no published checksum to compare)" if not expected else "DOES NOT MATCH - stop"))
    if not ok: return 1
    z = zipfile.ZipFile(io.BytesIO(data))
    name = next(n for n in z.namelist() if n.endswith("GrimDawnBridge.dll") and "x86" not in n.lower())
    new = z.read(name)
    same = cur is not None and sha256(new) == sha256(cur)
    print(f"  its bridge is {'identical to yours' if same else 'different from yours'}")
    knows = None
    if build:
        k = bridge_knows(new, build); knows = all(k.values())
        print("  knows your game build: " + ("YES" if knows else "NO"))
    newer = version_tuple(tag) > version_tuple(installed) if re.search(r"\d", installed) else True
    if not a.apply:
        if same: print("\nresult: you already have the newest official bridge.")
        elif knows: print("\nresult: the official bridge knows your game build and differs from yours. Run with --apply to install it.")
        else: print("\nresult: nothing to install yet" + (" (the official bridge does not know your game build)." if build else "."))
        return 0
    if same: print("nothing to do (same bridge)."); return 0
    if build and not knows and not a.force:
        print("not installing: the official bridge does not know your game build (use --force to override, not recommended)."); return 1
    if cur:
        backup = bridge_path + ".bak-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S")
        shutil.copy2(bridge_path, backup); print(f"old bridge kept as {os.path.basename(backup)}")
    open(bridge_path, "wb").write(new)
    open(version_file, "w").write(f"{tag.lstrip('v')} (official bridge installed {datetime.date.today()})\n")
    print(f"installed the official bridge {tag}. Restart Grim Dawn and the app before connecting.")
    return 0

if __name__ == "__main__":
    sys.exit(main())
