#!/usr/bin/env python3
"""GDCompanion update (the Linux fork). Needs only python3. Changes nothing without --apply.

  1. Drop the update package(s) as downloaded (the .zip files from the release page; a zip that contains several update zips, or the standalone .tar.gz, also works) into the folder  updates/  next to this script.
  2. python3 gdcompanion-update.py            shows, for every package: NEW, already installed, or older than what you have
     python3 gdcompanion-update.py --apply    installs what is new (old files are kept in updates/backup/<id>-<date>/, installed packages move to updates/applied/)

Packages are cumulative per part: the newest app package replaces the app files (GDCompanion.dll, GrimDawnCompanion.Core.dll), the newest bridge package replaces GrimDawnBridge.dll.
A package counts as "already installed" when its files are identical to yours (checksum) or its number is not above the one recorded in updates/applied.json.
A bridge is only installed if it knows your game build (time stamps of Engine.dll, Game.dll, Grim Dawn.exe); --force overrides.
The official GDCompanion release (github.com/BunniBranch/GDCompanion) is only reported; its bridge lacks this fork's Linux and mod-campaign changes and is never installed unless you pass --official.
"""
import argparse, datetime, hashlib, io, json, os, re, shutil, struct, sys, tarfile, urllib.request, zipfile

REPO = "BunniBranch/GDCompanion"
HERE = os.path.dirname(os.path.abspath(__file__))
PARTS = {"app": ("GDCompanion.dll", "GrimDawnCompanion.Core.dll"), "bridge": ("GrimDawnBridge.dll",)}
OPTIONAL = {"app": ("GDCompanionExt.dll", "gdcompanion-update.py")}   # installed together with the app files when the package carries them (the updater updates itself)
# installs from before updates/applied.json existed: what the package labelled VERSION contained
BASELINES = {"2.3.94-build20261113": {"app": 24, "bridge": 19}}

def sha(b): return hashlib.sha256(b).hexdigest()
def sha_file(p): return sha(open(p, "rb").read()) if os.path.exists(p) else None

def pe_info(path):
    d = open(path, "rb").read(4096)
    pe = struct.unpack_from("<I", d, 0x3C)[0]
    return struct.unpack_from("<I", d, pe + 8)[0], struct.unpack_from("<I", d, pe + 24 + 56)[0]

def find_game(arg):
    home = os.path.expanduser("~")
    cands = [arg] if arg else []
    cands += [home + "/.local/share/Steam/steamapps/common/Grim Dawn", home + "/.steam/steam/steamapps/common/Grim Dawn", "/mnt/data/SteamLibrary/steamapps/common/Grim Dawn"]
    vdf = home + "/.local/share/Steam/steamapps/libraryfolders.vdf"
    if os.path.exists(vdf):
        cands += [m + "/steamapps/common/Grim Dawn" for m in re.findall(r'"path"\s+"([^"]+)"', open(vdf, errors="replace").read())]
    return next((c for c in cands if c and os.path.exists(os.path.join(c, "x64", "Game.dll"))), None)

def game_build(game):
    return {n: pe_info(os.path.join(game, "x64", n)) for n in ("Grim Dawn.exe", "Engine.dll", "Game.dll")}

def bridge_knows(blob, build):
    return {n: struct.pack("<I", ts) in blob and struct.pack("<I", size) in blob for n, (ts, size) in build.items()}

def load_json(p, default):
    try: return json.load(open(p))
    except (OSError, ValueError): return default

class Package:
    def __init__(self, path):
        self.path = path; self.name = os.path.basename(path); self.problem = None; self.files = {}; self.seqs = {}; self.id = self.name; self.inner = []
        try:
            data = open(path, "rb").read()
            if self.name.lower().endswith((".tar.gz", ".tgz")): self._read_tar(data)
            else: self._read_zip(data)
            side = path + ".sha256"
            if os.path.exists(side):
                want = open(side).read().split()[0].lower()
                if want != sha(data): self.problem = "checksum file does not match (download it again)"
        except (OSError, zipfile.BadZipFile, tarfile.TarError, ValueError) as e:
            self.problem = f"not readable ({e})"

    def _watch(self, base): return any(base in files for files in PARTS.values()) or any(base in files for files in OPTIONAL.values())

    def _read_zip(self, data):
        z = zipfile.ZipFile(io.BytesIO(data))
        if z.testzip() is not None: raise zipfile.BadZipFile("damaged zip")
        seq = 0
        for n in z.namelist():
            base = os.path.basename(n)
            if self._watch(base): self.files[base] = (n, z.read(n))
            elif base.lower().endswith((".zip", ".tar.gz", ".tgz", ".sha256")) and not n.endswith("/"): self.inner.append((base, z.read(n)))
            if base == "UPDATE.json":
                meta = json.loads(z.read(n)); seq = int(meta.get("seq", 0)); self.id = meta.get("id", self.id)
        m = re.search(r"test(\d+)", self.name)
        if m and not seq: seq = int(m.group(1)); self.id = f"test{m.group(1)}"
        for part in PARTS: self.seqs[part] = seq

    def _read_tar(self, data):
        t = tarfile.open(fileobj=io.BytesIO(data), mode="r:gz")
        release = None
        for member in t.getmembers():
            if not member.isfile(): continue
            base = os.path.basename(member.name)
            if self._watch(base): self.files[base] = (member.name, t.extractfile(member).read())
            if base == "RELEASE": release = json.loads(t.extractfile(member).read())
        if release is None: raise ValueError("no RELEASE file inside: cannot tell which version this is")
        self.id = release.get("id", self.id)
        for part in PARTS: self.seqs[part] = int(release.get(part, 0))

    @property
    def is_bundle(self): return bool(self.inner) and not self.files
    def seq_for(self, part): return self.seqs.get(part, 0)
    def has(self, part): return all(f in self.files for f in PARTS[part])
    def part_files(self, part): return PARTS[part] + tuple(f for f in OPTIONAL.get(part, ()) if f in self.files)
    def same_as_installed(self, appdir, part): return all(sha(self.files[f][1]) == sha_file(os.path.join(appdir, f)) for f in self.part_files(part))

def http(url):
    return urllib.request.urlopen(urllib.request.Request(url, headers={"User-Agent": "gdcompanion-update"}), timeout=60).read()

def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--apply", action="store_true"); ap.add_argument("--force", action="store_true"); ap.add_argument("--official", action="store_true")
    ap.add_argument("--game"); ap.add_argument("--dir", default=HERE, help="app folder (default: where this script is)")
    ap.add_argument("--updates", help="update folder (default: <app folder>/updates)")
    ap.add_argument("--no-official", action="store_true", help="skip the look at the official release")
    a = ap.parse_args()
    appdir = a.dir; updates = a.updates or os.path.join(appdir, "updates"); applied_dir = os.path.join(updates, "applied")
    os.makedirs(updates, exist_ok=True)
    # backups used to be written into the app folder: tidy them into updates/backup/
    old = [d for d in sorted(os.listdir(appdir)) if d.startswith("backup-") and os.path.isdir(os.path.join(appdir, d))]
    if old:
        os.makedirs(os.path.join(updates, "backup"), exist_ok=True)
        for d in old: shutil.move(os.path.join(appdir, d), os.path.join(updates, "backup", d[len("backup-"):]))
        print(f"(moved {len(old)} older backup folder(s) from the app folder into updates/backup/)")
    record_path = os.path.join(updates, "applied.json")
    record = load_json(record_path, None)
    if record is None:
        release = load_json(os.path.join(appdir, "RELEASE"), None)
        version = open(os.path.join(appdir, "VERSION")).read().strip() if os.path.exists(os.path.join(appdir, "VERSION")) else ""
        record = {"app": 0, "bridge": 0, "history": []}
        base = release if isinstance(release, dict) else BASELINES.get(version)
        if base: record.update({"app": int(base.get("app", 0)), "bridge": int(base.get("bridge", 0))}); print(f"(no record yet: starting from the level of this package: app {record['app']}, bridge {record['bridge']})")
        else: print("(no record of installed updates and an unknown package: only checksums can tell what is installed; older packages are never installed over newer ones, only the newest of each part)")
    print(f"GDCompanion folder: {appdir}\nupdate folder:      {updates}")

    game = find_game(a.game); build = None
    if game:
        build = game_build(game)
        print(f"game: {game}")
        for n, (ts, size) in build.items(): print(f"  {n:14} built {datetime.datetime.fromtimestamp(ts, datetime.timezone.utc):%Y-%m-%d}")
    bridge_path = os.path.join(appdir, "GrimDawnBridge.dll")
    cur_bridge = open(bridge_path, "rb").read() if os.path.exists(bridge_path) else None
    if cur_bridge and build:
        k = bridge_knows(cur_bridge, build)
        print("your bridge knows your game build: " + ("YES" if all(k.values()) else "NO -> Assists, Resources, Respec, Level and affixed spawning are off until a bridge for this build is installed"))

    def list_packages(): return [Package(os.path.join(updates, n)) for n in sorted(os.listdir(updates)) if n.lower().endswith((".zip", ".tar.gz", ".tgz"))]
    pkgs = list_packages()
    bundles = [p for p in pkgs if p.is_bundle and not p.problem]
    if bundles:
        print("\n== unpacking bundles (zips that contain several packages)")
        os.makedirs(applied_dir, exist_ok=True)
        for b in bundles:
            n = 0
            for base, blob in b.inner:
                target = os.path.join(updates, base)
                if not os.path.exists(target) and not os.path.exists(os.path.join(applied_dir, base)):
                    open(target, "wb").write(blob); n += 1
            print(f"  {b.name}: {n} package(s) taken out")
            shutil.move(b.path, os.path.join(applied_dir, b.name))
        pkgs = list_packages()
    print(f"\n== packages in {os.path.basename(updates)}/ ({len(pkgs)})")
    todo = []
    if not pkgs: print("nothing there. Put the update .zip files from the release page into this folder.")
    for part in PARTS:
        cands = [p for p in pkgs if not p.problem and p.has(part)]
        newest = max(cands, key=lambda p: p.seq_for(part)) if cands else None
        for p in sorted([p for p in pkgs if p.problem or p.has(part)], key=lambda p: p.seq_for(part)):
            if p.problem: state = "PROBLEM: " + p.problem
            elif p.same_as_installed(appdir, part): state = "already installed (files are identical)"
            elif p.seq_for(part) and p.seq_for(part) <= record[part]: state = f"older than what you have ({part} level {record[part]})"
            elif p is not newest: state = f"superseded by {newest.name}"
            else: state = "NEW"
            if p.problem and part != "app": continue   # list a damaged package once
            print(f"  [{part:6}] {p.name:58} {state}")
            if state == "NEW":
                if part == "bridge" and build:
                    knows = all(bridge_knows(p.files["GrimDawnBridge.dll"][1], build).values())
                    print(f"           this bridge knows your game build: {'YES' if knows else 'NO'}")
                    if not knows and not a.force: print("           -> not installed (use --force to override)"); continue
                todo.append((part, p))

    if not a.no_official:
        print("\n== official GDCompanion (information only)")
        try:
            rel = json.loads(http(f"https://api.github.com/repos/{REPO}/releases/latest"))
            asset = next((x for x in rel.get("assets", []) if x["name"].endswith("win-x64.zip")), None)
            print(f"newest official release: {rel['tag_name']} ({rel.get('published_at','')[:10]})")
            if asset:
                data = http(asset["browser_download_url"]); got = sha(data)
                m = re.search(r"([0-9a-fA-F]{64})", rel.get("body") or ""); expected = m.group(1).lower() if m else None
                ok = expected is None or got == expected
                zf = zipfile.ZipFile(io.BytesIO(data))
                new = zf.read(next(n for n in zf.namelist() if n.endswith("GrimDawnBridge.dll") and "x86" not in n.lower()))
                knows = all(bridge_knows(new, build).values()) if build else None
                print(f"  checksum {'matches the release text' if expected and ok else 'MISMATCH' if not ok else 'not published'}; its bridge " + ("knows your game build" if knows else "does NOT know your game build" if knows is False else "was not compared"))
                print("  not installed automatically: it lacks this fork's Linux and mod-campaign changes.")
                if a.apply and a.official and ok and (knows or a.force or not build):
                    os.makedirs(os.path.join(updates, "backup", "official"), exist_ok=True)
                    if cur_bridge: shutil.copy2(bridge_path, os.path.join(updates, "backup", "official", "GrimDawnBridge.dll" + datetime.datetime.now().strftime(".%Y%m%d-%H%M%S")))
                    open(bridge_path, "wb").write(new); print("  official bridge installed (old one in updates/backup/official/).")
        except Exception as e:
            print(f"  could not be read ({e}).")

    if not todo: print("\nresult: nothing new to install."); return 0
    if not a.apply: print("\nresult: new: " + ", ".join(f"{p.name} ({part})" for part, p in todo) + "\nrun with --apply to install."); return 0
    print("\n== installing")
    for part, p in todo:
        backup = os.path.join(updates, "backup", f"{p.id}-{datetime.datetime.now():%Y%m%d-%H%M%S}")
        for fn in p.part_files(part):
            target = os.path.join(appdir, fn)
            if os.path.exists(target): os.makedirs(backup, exist_ok=True); shutil.copy2(target, os.path.join(backup, fn))
            open(target, "wb").write(p.files[fn][1]); print(f"  {fn} updated from {p.name}")
        if os.path.isdir(backup): print(f"  old files kept in updates/backup/{os.path.basename(backup)}/")
        record[part] = max(record[part], p.seq_for(part)); record.setdefault("history", []).append({"id": p.id, "part": part, "file": p.name, "at": datetime.datetime.now().isoformat(timespec="seconds")})
    json.dump(record, open(record_path, "w"), indent=1)
    # packages that are installed (or older/superseded) move to updates/applied
    os.makedirs(applied_dir, exist_ok=True)
    for p in pkgs:
        if p.problem or p.is_bundle: continue
        parts = [pt for pt in PARTS if p.has(pt)]
        if parts and all(p.same_as_installed(appdir, pt) or (p.seq_for(pt) and p.seq_for(pt) <= record[pt]) for pt in parts):
            shutil.move(p.path, os.path.join(applied_dir, p.name))
            if os.path.exists(p.path + ".sha256"): shutil.move(p.path + ".sha256", os.path.join(applied_dir, p.name + ".sha256"))
    print("done. Close the app and restart Grim Dawn before connecting."); return 0

if __name__ == "__main__":
    sys.exit(main())
