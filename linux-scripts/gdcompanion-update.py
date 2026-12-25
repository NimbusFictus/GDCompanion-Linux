#!/usr/bin/env python3
"""GDCompanion update (the Linux fork). Needs only python3. Changes nothing without --apply.

  1. Drop the update package(s) as downloaded, each with its .minisig file (the .zip files from the release page; a zip that contains several update zips, or the standalone .tar.gz, also works) into the folder  updates/  next to this script.
  2. python3 gdcompanion-update.py            shows, for every package: NEW, already installed, or older than what you have
     python3 gdcompanion-update.py --apply    installs what is new (old files are kept in updates/backup/<id>-<part>-<date>-<n>/, installed packages move to updates/applied/)
     python3 gdcompanion-update.py --rollback updates/backup/<folder> [--apply]   puts the files of a backup folder back

Packages are cumulative per part: the newest app package replaces the app files (GDCompanion.dll, GrimDawnCompanion.Core.dll), the newest bridge package replaces GrimDawnBridge.dll.
A package counts as "already installed" when its files are identical to yours (checksum) or its number is not above the one recorded in updates/applied.json.
A bridge is only installed if it knows your game build (time stamps of Engine.dll, Game.dll, Grim Dawn.exe); --force overrides.
Every file is checked before the first one is written (Windows x64 DLL, the updater must compile); if anything fails during the install, the old files are put back.
A package whose number jumps more than 1000 above what you have needs --force. Without a record of what is installed, --apply needs --force or --package <file name>.
If a file SHA256SUMS lies next to the packages, every package listed there must match it.
The official GDCompanion release (github.com/BunniBranch/GDCompanion) is only reported; its bridge lacks this fork's Linux and mod-campaign changes and is never installed unless you pass --official.
"""
import argparse, datetime, hashlib, io, json, os, re, shutil, struct, sys, tarfile, urllib.request, zipfile

REPO = "BunniBranch/GDCompanion"
HERE = os.path.dirname(os.path.abspath(__file__))
PARTS = {"app": ("GDCompanion.dll", "GrimDawnCompanion.Core.dll"), "bridge": ("GrimDawnBridge.dll",)}
OPTIONAL = {"app": ("GDCompanionExt.dll", "GrimDawnWineHelper.exe", "gdcompanion-update.py")}   # installed together with the app files when the package carries them (the updater updates itself)
UPDATER = "gdcompanion-update.py"
KNOWN = set(f for fs in PARTS.values() for f in fs) | set(f for fs in OPTIONAL.values() for f in fs)
# installs from before updates/applied.json existed: what the package labelled VERSION contained
BASELINES = {"2.3.94-build20261113": {"app": 24, "bridge": 19}}
SEQ_MAX = 100000          # package numbers outside 0..SEQ_MAX are not believed
MAX_JUMP = 1000           # a package more than this above the installed level needs --force (was 50: app and bridge packages share one testNN counter, so a bridge zip after many app zips, or a new user on the full package, is normally 100 to 200 above the installed level; a wrong number such as test99999 must still be refused, or it would set the level for good)
MEMBER_CAP = 64 << 20     # largest file inside a package
TOTAL_CAP = 256 << 20     # all files inside a package together (and the package itself)
DOWNLOAD_CAP = 100 << 20  # official release download
MIN_DLL = 100 << 10       # a real DLL of this app is never smaller

# --- release signatures (minisign format, Ed25519): every release zip has a .minisig next to it. Only this public key is believed; the private half never leaves the maintainer's machine.
# The same key is published as release.pub in the repository (linux-scripts/test-updater.sh checks both are the same).
PUBLIC_KEY = "RWQ9NAjcr8InjMM4pOmdJeWwF3BXck8UHWaeNdDkO8ENODpdrRzEwlBE"   # replaced by scripts/release-sign.py genkey --install
SIG_REQUIRED = True       # a package without a valid signature is refused; --allow-unsigned (old testNN packages, own builds) switches that off

_P = 2**255 - 19
_L = 2**252 + 27742317777372353535851937790883648493
_D = -121665 * pow(121666, -1, _P) % _P
_I = pow(2, (_P - 1) // 4, _P)

def _ed_decode(s):
    if len(s) != 32: raise ValueError("bad point length")
    y = int.from_bytes(s, "little"); sign = y >> 255; y &= (1 << 255) - 1
    if y >= _P: raise ValueError("bad point")
    xx = (y * y - 1) * pow(_D * y * y + 1, _P - 2, _P) % _P
    x = pow(xx, (_P + 3) // 8, _P)
    if (x * x - xx) % _P: x = x * _I % _P
    if (x * x - xx) % _P: raise ValueError("point is not on the curve")
    if x == 0 and sign: raise ValueError("bad point")
    if (x & 1) != sign: x = _P - x
    return (x, y, 1, x * y % _P)

def _ed_add(p, q):
    A = (p[1] - p[0]) * (q[1] - q[0]) % _P; B = (p[1] + p[0]) * (q[1] + q[0]) % _P
    C = 2 * p[3] * q[3] * _D % _P; D = 2 * p[2] * q[2] % _P
    E, F, G, H = B - A, D - C, D + C, B + A
    return (E * F % _P, G * H % _P, F * G % _P, E * H % _P)

def _ed_mul(k, p):
    r = (0, 1, 1, 0)
    while k:
        if k & 1: r = _ed_add(r, p)
        p = _ed_add(p, p); k >>= 1
    return r

_ED_B = _ed_decode((4 * pow(5, _P - 2, _P) % _P).to_bytes(32, "little"))

def ed25519_verify(pk, sig, msg):
    """RFC 8032 Ed25519 signature check, stdlib only. True or False, never raises on bad input."""
    try:
        if len(pk) != 32 or len(sig) != 64: return False
        A = _ed_decode(pk); R = _ed_decode(sig[:32]); S = int.from_bytes(sig[32:], "little")
        if S >= _L: return False
        k = int.from_bytes(hashlib.sha512(sig[:32] + pk + msg).digest(), "little") % _L
        left = _ed_mul(8 * S, _ED_B); right = _ed_mul(8, _ed_add(R, _ed_mul(k, A)))
        return left[0] * right[2] % _P == right[0] * left[2] % _P and left[1] * right[2] % _P == right[1] * left[2] % _P
    except Exception:
        return False

def minisign_pub(text):
    """('Ed' + key id + 32-byte key) of a minisign public key file or its base64 line -> (key id, key)."""
    import base64
    line = [l for l in text.strip().splitlines() if l.strip() and not l.startswith("untrusted comment:")][-1].strip()
    raw = base64.b64decode(line, validate=True)
    if len(raw) != 42 or raw[:2] != b"Ed": raise ValueError("not a minisign public key")
    return raw[2:10], raw[10:]

def minisign_check(sig_text, data, pub=None):
    """Checks a .minisig against the data: the file signature (Blake2b prehash, 'ED') and the signature over the trusted comment. Returns the trusted comment. Raises ValueError with the reason."""
    import base64
    keyid, pk = minisign_pub(pub or PUBLIC_KEY)
    lines = [l.rstrip("\r") for l in sig_text.strip().split("\n")]
    if len(lines) < 4 or not lines[0].startswith("untrusted comment:") or not lines[2].startswith("trusted comment:"):
        raise ValueError("signature file is not in minisign format")
    raw = base64.b64decode(lines[1], validate=True); glob = base64.b64decode(lines[3], validate=True)
    if len(raw) != 74 or len(glob) != 64: raise ValueError("signature file is damaged")
    if raw[:2] != b"ED": raise ValueError("signature type is not supported (only the prehashed minisign signature)")
    if raw[2:10] != keyid: raise ValueError("signed by another key than this updater trusts")
    sig = raw[10:]; comment = lines[2][len("trusted comment:"):].lstrip(" ")
    if not ed25519_verify(pk, sig, hashlib.blake2b(data, digest_size=64).digest()): raise ValueError("signature does not match the package (download it again, or it was changed)")
    if not ed25519_verify(pk, glob, sig + comment.encode("utf-8")): raise ValueError("the signed comment was changed")
    return comment

def sha(b): return hashlib.sha256(b).hexdigest()
def sha_file(p): return sha(open(p, "rb").read()) if os.path.exists(p) else None
def safe_id(s, fallback="package"):
    clean = lambda v: re.sub(r"\.{2,}", "_", re.sub(r"[^A-Za-z0-9._-]", "_", str(v))[:64]).strip("._-")
    return clean(s) or clean(fallback) or "package"

def atomic_write(path, blob):
    """Write next to the target, flush to disk, then swap it in: the target is always either the old or the new file."""
    path = os.path.realpath(path)   # an app file that is a symbolic link stays a link: the real file behind it is replaced
    tmp = path + ".new"
    try:
        with open(tmp, "wb") as f:
            f.write(blob); f.flush(); os.fsync(f.fileno())
        if os.path.exists(path): shutil.copymode(path, tmp)
        os.replace(tmp, path)
    except BaseException:
        try: os.remove(tmp)
        except OSError: pass
        raise
    try:
        fd = os.open(os.path.dirname(os.path.abspath(path)), os.O_RDONLY)
        try: os.fsync(fd)
        finally: os.close(fd)
    except OSError: pass

def check_pe(blob, min_size=MIN_DLL):
    """None if blob looks like a Windows x64 DLL (or an AnyCPU .NET assembly), else the reason."""
    if len(blob) < min_size: return f"too small for a DLL ({len(blob)} bytes)"
    if blob[:2] != b"MZ": return "not a Windows DLL (no MZ header)"
    pe = struct.unpack_from("<I", blob, 0x3C)[0]
    if pe + 24 > len(blob) or blob[pe:pe + 4] != b"PE\0\0": return "not a Windows DLL (no PE signature)"
    machine = struct.unpack_from("<H", blob, pe + 4)[0]
    if machine == 0x8664: return None
    if machine == 0x14C:   # AnyCPU .NET assemblies (GrimDawnCompanion.Core.dll) carry the i386 machine value plus a CLR header
        opt = pe + 24
        magic = struct.unpack_from("<H", blob, opt)[0] if opt + 2 <= len(blob) else 0
        dd = opt + (112 if magic == 0x20B else 96) + 14 * 8
        if dd + 8 <= len(blob) and any(struct.unpack_from("<II", blob, dd)): return None
    return f"not a 64-bit Windows DLL (machine 0x{machine:x})"

def check_blob(fn, blob):
    if fn.lower().endswith((".dll", ".exe")): return check_pe(blob)
    if fn.endswith(".py"):
        try: compile(blob, fn, "exec", dont_inherit=True)
        except (SyntaxError, ValueError) as e: return f"does not compile ({e.__class__.__name__}: line {getattr(e, 'lineno', '?')})"
    return None

def ok_path(n):
    """Package files may sit at the top of the package or in one package folder, nothing else."""
    if n.startswith("/") or "\\" in n: return False
    parts = n.split("/")
    if parts[-1] in ("", ".", ".."): return False
    return len(parts) == 1 or (len(parts) == 2 and parts[0] not in ("", ".", ".."))

def pe_info(path):
    d = open(path, "rb").read(4096)
    pe = struct.unpack_from("<I", d, 0x3C)[0]
    return struct.unpack_from("<I", d, pe + 8)[0], struct.unpack_from("<I", d, pe + 24 + 56)[0]

def find_game(arg):
    home = os.path.expanduser("~")
    cands = [arg] if arg else []
    cands += [home + "/.local/share/Steam/steamapps/common/Grim Dawn", home + "/.steam/steam/steamapps/common/Grim Dawn"]
    if os.environ.get("GDC_STEAM_LIBRARY"): cands.append(os.environ["GDC_STEAM_LIBRARY"] + "/steamapps/common/Grim Dawn")
    for vdf in (home + "/.local/share/Steam/steamapps/libraryfolders.vdf", home + "/.steam/steam/steamapps/libraryfolders.vdf"):   # other drives: Steam's own list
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

def parse_sums(text):
    sums = {}
    for line in text.splitlines():
        m = re.match(r"\s*([0-9a-fA-F]{64})\s+\*?(.+?)\s*$", line)
        if m: sums[os.path.basename(m.group(2))] = m.group(1).lower()
    return sums

def load_sums(folder):
    p = os.path.join(folder, "SHA256SUMS")
    if not os.path.exists(p): return None
    try: return parse_sums(open(p, errors="replace").read())
    except OSError: return {}

def clamp_seq(v):
    v = int(v)
    if not 0 <= v <= SEQ_MAX: raise ValueError(f"implausible package number {v}")
    return v

class Package:
    def __init__(self, path, data=None, sidecar=None, sums=None, minisig=None):
        self.path = path; self.name = os.path.basename(path); self.problem = None; self.notes = []; self.files = {}; self.seqs = {}; self.id = safe_id(self.name); self.inner = []; self.unpacked = 0; self.virtual = data is not None
        try:
            if data is None:
                if os.path.getsize(path) > TOTAL_CAP: raise ValueError("file larger than 256 MB")
                data = open(path, "rb").read()
            self.digest = sha(data)
            if self.name.lower().endswith((".tar.gz", ".tgz")): self._read_tar(data)
            else: self._read_zip(data)
            if sidecar is None and not self.virtual and os.path.exists(path + ".sha256"): sidecar = open(path + ".sha256", errors="replace").read()
            if sidecar is not None:
                want = sidecar.split()[0].lower() if sidecar.split() else ""
                if want != self.digest: raise ValueError("checksum file does not match (download it again)")
            if minisig is None and not self.virtual and os.path.exists(path + ".minisig"): minisig = open(path + ".minisig", errors="replace").read()
            self.signed = None
            if minisig is not None:
                try: self.signed = minisign_check(minisig, data)
                except ValueError as e: raise ValueError(f"signature check failed: {e}")
                except Exception as e: raise ValueError(f"signature file not readable ({e.__class__.__name__})")
                self.notes.append("signed: " + self.signed)
            elif self.inner and not self.files: pass   # a bundle only carries packages: each one inside is checked on its own
            elif SIG_REQUIRED: raise ValueError("not signed: put the .minisig file of the release next to the package (--allow-unsigned accepts it without, for a package you built yourself)")
            else: self.notes.append("not signed (no .minisig next to it); official releases are signed")
            if sums is not None:
                if self.name not in sums: self.notes.append("not listed in SHA256SUMS")
                elif sums[self.name] != self.digest: raise ValueError("does not match SHA256SUMS (download it again)")
            for fn, (_, blob) in self.files.items():
                err = check_blob(fn, blob)
                if err: raise ValueError(f"{fn}: {err}")
        except Exception as e:
            msg = str(e) if isinstance(e, ValueError) and not isinstance(e, json.JSONDecodeError) else f"not readable ({e.__class__.__name__}: {e})"
            self.problem = msg; self.files = {}

    def _watch(self, base): return base in KNOWN

    def _take(self, n, base, blob):
        if not ok_path(n): raise ValueError(f"unexpected place for {base} inside the package: {n!r}")
        if base in self.files: raise ValueError(f"{base} is in the package twice")
        self.files[base] = (n, blob)

    def _read_zip(self, data):
        z = zipfile.ZipFile(io.BytesIO(data))
        infos = z.infolist(); total = 0
        for i in infos:
            if i.file_size > MEMBER_CAP: raise ValueError(f"a file inside is larger than 64 MB ({i.filename!r})")
            total += i.file_size
            if total > TOTAL_CAP: raise ValueError("unpacked contents larger than 256 MB")
        self.unpacked = total
        if z.testzip() is not None: raise zipfile.BadZipFile("damaged zip")
        seq = 0; meta_seen = False
        for i in infos:
            n = i.filename
            if n.endswith("/"): continue
            base = n.rsplit("/", 1)[-1]
            if self._watch(base): self._take(n, base, z.read(i))
            elif base.lower().endswith((".zip", ".tar.gz", ".tgz", ".sha256", ".minisig")) or base == "SHA256SUMS": self.inner.append((base, z.read(i)))
            if base == "UPDATE.json" and ok_path(n):
                if meta_seen: raise ValueError("UPDATE.json is in the package twice")
                meta_seen = True
                meta = json.loads(z.read(i))
                if not isinstance(meta, dict): raise ValueError("UPDATE.json is not a JSON object")
                seq = clamp_seq(meta.get("seq", 0)); self.id = safe_id(meta.get("id") or self.id, self.name)
        m = re.search(r"test(\d+)", self.name)
        if m and not seq: seq = clamp_seq(m.group(1)); self.id = safe_id(f"test{m.group(1)}", self.name)
        for part in PARTS: self.seqs[part] = seq

    def _read_tar(self, data):
        t = tarfile.open(fileobj=io.BytesIO(data), mode="r:gz")
        release = None; total = 0
        for member in t.getmembers():
            if not member.isfile(): continue
            if member.size > MEMBER_CAP: raise ValueError(f"a file inside is larger than 64 MB ({member.name!r})")
            total += member.size
            if total > TOTAL_CAP: raise ValueError("unpacked contents larger than 256 MB")
            self.unpacked = total
            base = os.path.basename(member.name)
            if self._watch(base): self._take(member.name, base, t.extractfile(member).read())
            if base == "RELEASE" and ok_path(member.name):
                if release is not None: raise ValueError("RELEASE is in the package twice")
                release = json.loads(t.extractfile(member).read())
                if not isinstance(release, dict): raise ValueError("RELEASE is not a JSON object: cannot tell which version this is")
        if release is None: raise ValueError("no RELEASE file inside: cannot tell which version this is")
        self.id = safe_id(release.get("id") or self.id, self.name)
        for part in PARTS: self.seqs[part] = clamp_seq(release.get(part, 0))

    @property
    def is_bundle(self): return bool(self.inner) and not self.files
    def seq_for(self, part): return self.seqs.get(part, 0)
    def has(self, part): return all(f in self.files for f in PARTS[part])
    def part_files(self, part): return PARTS[part] + tuple(f for f in OPTIONAL.get(part, ()) if f in self.files)
    def same_as_installed(self, appdir, part): return all(sha(self.files[f][1]) == sha_file(os.path.join(appdir, f)) for f in self.part_files(part))

def http(url, cap=DOWNLOAD_CAP):
    with urllib.request.urlopen(urllib.request.Request(url, headers={"User-Agent": "gdcompanion-update"}), timeout=60) as r:
        data = r.read(cap + 1)
    if len(data) > cap: raise ValueError(f"download larger than {cap >> 20} MB, refused")
    return data

def new_backup_dir(updates, stem):
    """updates/backup/<stem>-<n>: a fresh folder, never one that exists (two backups in one second get different numbers)."""
    root = os.path.join(updates, "backup"); os.makedirs(root, exist_ok=True)
    n = 1
    while True:
        d = os.path.join(root, f"{stem}-{n}")
        try: os.makedirs(d); return d
        except FileExistsError: n += 1

def write_files(writes):
    """writes: [(target, blob, backup copy or None, label)]. All or nothing: on any error the files written so far are put back. True on success."""
    done = []
    try:
        for target, blob, old, label in writes:
            atomic_write(target, blob); done.append((target, old)); print(f"  {label}")
        return True
    except BaseException as e:   # also Ctrl-C: a half-installed app (new GDCompanion.dll next to an old Core.dll) must never stay
        print(f"  FAILED while writing {os.path.basename(writes[len(done)][0])}: {e.__class__.__name__}: {e}")
        print("  putting the old files back:")
        for target, old in reversed(done):
            try:
                if old: atomic_write(target, open(old, "rb").read()); print(f"    {os.path.basename(target)} restored")
                else: os.remove(target); print(f"    {os.path.basename(target)} removed (it was not there before)")
            except Exception as e2:
                print(f"    COULD NOT RESTORE {os.path.basename(target)} ({e2}); copy it by hand from {os.path.dirname(old) if old else 'a backup folder'}")
        if not isinstance(e, Exception): raise   # Ctrl-C and the like go on after the files are back
        return False

def backup_files(appdir, backup, names, meta):
    """Copy the current files into the backup folder; returns {name: backup copy or None}."""
    olds = {}
    for fn in names:
        target = os.path.join(appdir, fn)
        if os.path.exists(target):
            shutil.copy2(target, os.path.join(backup, fn)); olds[fn] = os.path.join(backup, fn)
        else: olds[fn] = None
    meta = dict(meta, files=[f for f in names if olds[f]], new_files=[f for f in names if not olds[f]], at=datetime.datetime.now().isoformat(timespec="seconds"))
    atomic_write(os.path.join(backup, "BACKUP.json"), json.dumps(meta, indent=1).encode())
    return olds

def updater_last(writes): return sorted(writes, key=lambda w: os.path.basename(w[0]) == UPDATER)

def do_rollback(a, appdir, updates, record, record_path):
    d = a.rollback
    if not os.path.isdir(d): d = os.path.join(updates, "backup", a.rollback)
    if not os.path.isdir(d): print(f"no backup folder {a.rollback!r} (give the path, or the folder name inside updates/backup/)"); return 2
    names = sorted(f for f in os.listdir(d) if f in KNOWN and os.path.isfile(os.path.join(d, f)))
    if UPDATER in names and not a.with_updater:
        names.remove(UPDATER); print(f"  ({UPDATER} in the backup is NOT put back: that may be an older updater without --rollback. Use --with-updater to restore it too.)")
    print(f"== rollback from {d}")
    if not names: print("nothing in there that this updater installs."); return 1
    meta = load_json(os.path.join(d, "BACKUP.json"), {})
    meta = meta if isinstance(meta, dict) else {}
    blobs = {}
    for fn in names:
        blobs[fn] = open(os.path.join(d, fn), "rb").read()
        err = check_blob(fn, blobs[fn])
        state = "same as installed" if sha(blobs[fn]) == sha_file(os.path.join(appdir, fn)) else "would be restored"
        print(f"  {fn:28} {state}" + (f"  (PROBLEM: {err})" if err else ""))
        if err and not a.force: print("  -> refused (use --force to override)"); return 1
    part = meta.get("part") if meta.get("part") in PARTS else None
    level = meta.get("level_before")
    if not a.apply: print("\nrun with --rollback ... --apply to restore."); return 0
    stem = safe_id(f"before-rollback-{part or 'files'}-{datetime.datetime.now():%Y%m%d-%H%M%S}")
    try:
        safety = new_backup_dir(updates, stem)
        olds = backup_files(appdir, safety, names, {"id": "rollback", "part": part, "level_before": record.get(part) if part else None})
    except Exception as e:
        print(f"  could not make a backup of the current files ({e}); nothing changed."); return 1
    ok = write_files(updater_last([(os.path.join(appdir, fn), blobs[fn], olds[fn], f"{fn} restored from {os.path.basename(d)}") for fn in names]))
    if not ok: print("rollback failed; your files are as they were."); return 1
    for fn in meta.get("new_files", []) if isinstance(meta.get("new_files"), list) else []:
        # files that update ADDED (not there before it): a full revert takes them out again, a copy stays in the safety folder
        tp = os.path.join(appdir, fn) if isinstance(fn, str) and fn in KNOWN and fn != UPDATER and fn not in names else None
        if tp and os.path.isfile(tp):
            try: shutil.copy2(tp, os.path.join(safety, fn)); os.remove(tp); print(f"  {fn} removed (the update had added it; a copy is in the safety folder)")
            except OSError as e3: print(f"  could not remove {fn}: {e3}")
    print(f"  the files replaced by the rollback are kept in updates/backup/{os.path.basename(safety)}/")
    if part and isinstance(level, int) and 0 <= level <= SEQ_MAX:
        record[part] = level; print(f"  {part} level set back to {level}")
    record.setdefault("history", []).append({"id": "rollback", "part": part, "file": os.path.basename(d), "at": datetime.datetime.now().isoformat(timespec="seconds")})
    atomic_write(record_path, json.dumps(record, indent=1).encode())
    print("done. Close the app and restart Grim Dawn before connecting."); return 0

def valid_record(r):
    return isinstance(r, dict) and all(isinstance(r.get(k), int) and not isinstance(r.get(k), bool) and 0 <= r[k] <= SEQ_MAX for k in PARTS)

def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--apply", action="store_true"); ap.add_argument("--force", action="store_true"); ap.add_argument("--official", action="store_true")
    ap.add_argument("--game"); ap.add_argument("--dir", default=HERE, help="app folder (default: where this script is)")
    ap.add_argument("--updates", help="update folder (default: <app folder>/updates)")
    ap.add_argument("--no-official", action="store_true", help="skip the look at the official release")
    ap.add_argument("--package", action="append", metavar="NAME", help="only consider this package (file name or id); can be repeated")
    ap.add_argument("--rollback", metavar="BACKUP_DIR", help="put back the files of a backup folder (with --apply)")
    ap.add_argument("--with-updater", action="store_true", help="with --rollback: also put back the updater that is in the backup (default: keep the current one)")
    ap.add_argument("--require-signature", action="store_true", help="the default since Update 138: refuse every package that has no valid .minisig signature of the release key")
    ap.add_argument("--allow-unsigned", action="store_true", help="accept packages without a .minisig (your own builds, old test packages); a WRONG signature is always refused")
    a = ap.parse_args()
    global SIG_REQUIRED
    SIG_REQUIRED = a.require_signature or not a.allow_unsigned
    appdir = a.dir; updates = a.updates or os.path.join(appdir, "updates"); applied_dir = os.path.join(updates, "applied")
    if not any(os.path.exists(os.path.join(appdir, f)) for f in KNOWN) and not a.force:
        print(f"{appdir} does not look like a GDCompanion folder (none of its files is there). Check --dir, or use --force."); return 2
    if a.apply: os.makedirs(updates, exist_ok=True)   # a look at the folder creates nothing
    # backups used to be written into the app folder: tidy them into updates/backup/ (only with --apply: a look changes nothing)
    old = [d for d in sorted(os.listdir(appdir)) if d.startswith("backup-") and os.path.isdir(os.path.join(appdir, d))]
    if old and a.apply:
        os.makedirs(os.path.join(updates, "backup"), exist_ok=True)
        for d in old: shutil.move(os.path.join(appdir, d), os.path.join(updates, "backup", d[len("backup-"):]))
        print(f"(moved {len(old)} older backup folder(s) from the app folder into updates/backup/)")
    elif old: print(f"({len(old)} older backup folder(s) in the app folder; --apply moves them into updates/backup/)")
    record_path = os.path.join(updates, "applied.json")
    record = load_json(record_path, None); baseline_unknown = False
    if record is not None and not valid_record(record):
        print("(updates/applied.json is damaged: ignored)"); record = None
    if record is None:
        release = load_json(os.path.join(appdir, "RELEASE"), None)
        try: version = open(os.path.join(appdir, "VERSION")).read().strip()
        except (OSError, ValueError): version = ""
        record = {"app": 0, "bridge": 0, "history": []}
        base = release if isinstance(release, dict) else BASELINES.get(version)
        try: levels = {p: clamp_seq(base.get(p, 0)) for p in PARTS} if base else None
        except (TypeError, ValueError): levels = None
        if levels: record.update(levels); print(f"(no record yet: starting from the level of this package: app {record['app']}, bridge {record['bridge']})")
        else:
            baseline_unknown = True
            print("(no record of installed updates and an unknown package: only checksums can tell what is installed; older packages are never installed over newer ones, only the newest of each part; --apply needs --force or --package)")
    if not isinstance(record.get("history"), list): record["history"] = []
    print(f"GDCompanion folder: {appdir}\nupdate folder:      {updates}")
    lock = None
    if a.apply:
        try:
            import fcntl
            lock = open(os.path.join(updates, ".lock"), "w"); fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)   # held until the process ends
        except ImportError: lock = None
        except OSError: print("another run of the updater is installing right now; try again when it is done."); return 2
    if a.rollback: return do_rollback(a, appdir, updates, record, record_path)

    build = None
    try:
        game = find_game(a.game)
        if game:
            build = game_build(game)
            print(f"game: {game}")
            for n, (ts, size) in build.items(): print(f"  {n:14} built {datetime.datetime.fromtimestamp(ts, datetime.timezone.utc):%Y-%m-%d}")
    except Exception as e:
        build = None; print(f"(could not read the game files: {e})")
    bridge_path = os.path.join(appdir, "GrimDawnBridge.dll")
    cur_bridge = open(bridge_path, "rb").read() if os.path.exists(bridge_path) else None
    if cur_bridge and build:
        k = bridge_knows(cur_bridge, build)
        print("your bridge knows your game build: " + ("YES" if all(k.values()) else "NO -> Assists, Resources, Respec, Level and affixed spawning are off until a bridge for this build is installed"))

    sums = load_sums(updates)
    if sums is None: print("(no SHA256SUMS next to the packages: only the .sha256 files, if any, are checked)")
    def list_packages():
        try: names = sorted(os.listdir(updates))
        except OSError as e: print(f"(cannot read {updates}: {e})"); return []
        out = []
        for n in names:
            if not n.lower().endswith((".zip", ".tar.gz", ".tgz")): continue
            try: out.append(Package(os.path.join(updates, n), sums=sums))
            except Exception as e:
                p = Package.__new__(Package); p.__dict__.update(path=os.path.join(updates, n), name=n, problem=f"not readable ({e})", notes=[], files={}, seqs={}, id=safe_id(n), inner=[], virtual=False); out.append(p)
        return out
    pkgs = list_packages()
    bundles = [p for p in pkgs if p.is_bundle and not p.problem]
    if bundles:
        print("\n== bundles (zips that contain several packages)" + ("" if a.apply else ": read in memory, --apply takes them out"))
        for b in bundles:
            inner = dict(b.inner)
            merged = parse_sums(inner["SHA256SUMS"].decode("utf-8", "replace")) if "SHA256SUMS" in inner else {}
            merged.update(sums or {})   # the list next to the bundle wins: a bundle must not vouch for itself
            use_sums = merged if (sums is not None or "SHA256SUMS" in inner) else None
            found = []; raw = {}; budget = 0; skipped = False   # one memory budget for the whole bundle: counts what is really held in memory (the package blob plus the files it keeps)
            for orig, blob in b.inner:
                if not orig.lower().endswith((".zip", ".tar.gz", ".tgz")): continue
                if budget + len(blob) > TOTAL_CAP: print(f"  PROBLEM: {orig}: the bundle holds more than {TOTAL_CAP >> 20} MB of packages, this one is not read"); skipped = True; continue
                base = re.sub(r"[^A-Za-z0-9._+-]", "_", orig)[:128]
                if os.path.exists(os.path.join(updates, base)) or os.path.exists(os.path.join(applied_dir, base)) or base in raw: continue
                side = inner.get(orig + ".sha256"); msig = inner.get(orig + ".minisig")
                raw[base] = (blob, side, msig)
                found.append(Package(os.path.join(updates, base), data=blob, sidecar=side.decode("utf-8", "replace") if side is not None else None, sums=use_sums, minisig=msig.decode("utf-8", "replace") if msig is not None else None))
                budget += len(blob) + sum(len(x[1]) for x in found[-1].files.values()) + sum(len(x[1]) for x in found[-1].inner)
            if a.apply:
                os.makedirs(applied_dir, exist_ok=True)
                for p in found:
                    blob, side, msig = raw[p.name]
                    atomic_write(p.path, blob)
                    if side is not None: atomic_write(p.path + ".sha256", side)
                    if msig is not None: atomic_write(p.path + ".minisig", msig)
                    p.virtual = False
                if skipped: print(f"  {b.name}: {len(found)} package(s) taken out; the bundle stays where it is because some of it was not read")
                else:
                    shutil.move(b.path, os.path.join(applied_dir, b.name))
                    print(f"  {b.name}: {len(found)} package(s) taken out")
            else: print(f"  {b.name}: {len(found)} package(s) inside")
            pkgs = [p for p in pkgs if p is not b] + found
    selected = None
    if a.package:
        want = set(a.package)
        selected = [p for p in pkgs if p.name in want or p.id in want]
        missing = want - {p.name for p in selected} - {p.id for p in selected}
        if missing: print(f"\nno package named {', '.join(sorted(missing))} in {os.path.basename(updates)}/"); return 2
    print(f"\n== packages in {os.path.basename(updates)}/ ({len(pkgs)})")
    todo = []; refused = []; differs = False
    if not pkgs: print("nothing there. Put the update .zip files from the release page into this folder.")
    for part in PARTS:
        cands = [p for p in pkgs if not p.problem and p.has(part) and (selected is None or p in selected)]
        newest = max(cands, key=lambda p: p.seq_for(part)) if cands else None
        for p in sorted([p for p in pkgs if p.problem or p.has(part)], key=lambda p: p.seq_for(part)):
            if p.problem: state = "PROBLEM: " + p.problem
            elif p.same_as_installed(appdir, part): state = "already installed (files are identical)"
            elif p.seq_for(part) and p.seq_for(part) == record[part] and p is newest:
                # the same version, but the files on disk are different ones: damaged, or replaced by hand. This is the way to repair them
                state = "NEW" if selected is not None or (a.force and part != "bridge") else f"same version as yours ({part} level {record[part]}), but your files differ: " + ("--package " + p.name if part == "bridge" else "--force") + " installs it again"
            elif p.seq_for(part) and p.seq_for(part) <= record[part]: state = f"older than what you have ({part} level {record[part]})"
            elif selected is not None and p not in selected: state = "not selected (--package)"
            elif p is not newest: state = f"superseded by {newest.name}"
            else: state = "NEW"
            if p.problem and part != "app": continue   # list a damaged package once
            print(f"  [{part:6}] {p.name:58} {state}")
            for note in p.notes: print(f"           note: {note}")
            if "your files differ" in state: differs = True
            if state == "NEW":
                if not baseline_unknown and p.seq_for(part) - record[part] > MAX_JUMP:
                    print(f"           its number ({p.seq_for(part)}) is more than {MAX_JUMP} above what you have ({record[part]})")
                    if not a.force: print("           -> not installed (use --force to override)"); refused.append(p.name); continue
                if part == "bridge" and not build:
                    print("           your game build could not be read, so it cannot be checked that this bridge knows it")
                    if not a.force: print("           -> not installed (use --game <folder> so the game can be found, or --force to override)"); refused.append(p.name); continue
                if part == "bridge" and build:
                    knows = all(bridge_knows(p.files["GrimDawnBridge.dll"][1], build).values())
                    print(f"           this bridge knows your game build: {'YES' if knows else 'NO'}")
                    if not knows and not a.force: print("           -> not installed (use --force to override)"); refused.append(p.name); continue
                todo.append((part, p))

    if not a.no_official:
        print("\n== official GDCompanion (information only)")
        try:
            rel = json.loads(http(f"https://api.github.com/repos/{REPO}/releases/latest", cap=5 << 20))
            asset = next((x for x in rel.get("assets", []) if str(x.get("name", "")).endswith("win-x64.zip")), None)
            print(f"newest official release: {rel['tag_name']} ({(rel.get('published_at') or '')[:10]})")
            if asset:
                data = http(asset["browser_download_url"]); got = sha(data)
                m = re.search(r"([0-9a-fA-F]{64})", rel.get("body") or ""); expected = m.group(1).lower() if m else None
                ok = expected is None or got == expected
                zf = zipfile.ZipFile(io.BytesIO(data))
                members = [i for i in zf.infolist() if i.filename.rsplit("/", 1)[-1] == "GrimDawnBridge.dll" and "x86" not in i.filename.lower()]
                if len(members) != 1: raise ValueError(f"expected exactly one x64 GrimDawnBridge.dll in the release zip, found {len(members)}")
                if members[0].file_size > MEMBER_CAP: raise ValueError("its GrimDawnBridge.dll is larger than 64 MB")
                new = zf.read(members[0]); pe_err = check_pe(new)
                knows = all(bridge_knows(new, build).values()) if build else None
                print(f"  checksum {'matches the release text' if expected and ok else 'MISMATCH' if not ok else 'not published'}; its bridge " + ("knows your game build" if knows else "does NOT know your game build" if knows is False else "was not compared") + (f"; PROBLEM: {pe_err}" if pe_err else ""))
                print("  not installed automatically: it lacks this fork's Linux and mod-campaign changes.")
                if a.apply and a.official:
                    why = ("its checksum does not match" if not ok else "no checksum published in the release text (use --force to override)" if expected is None and not a.force
                           else f"its bridge is {pe_err}" if pe_err else "its bridge does not know your game build (use --force to override)" if knows is False and not a.force else None)
                    if why: print(f"  official bridge NOT installed: {why}.")
                    else:
                        backup = new_backup_dir(updates, f"official-bridge-{datetime.datetime.now():%Y%m%d-%H%M%S}")
                        olds = backup_files(appdir, backup, ["GrimDawnBridge.dll"], {"id": "official", "part": "bridge", "level_before": record["bridge"]})
                        if write_files([(bridge_path, new, olds["GrimDawnBridge.dll"], f"official bridge installed (old one in updates/backup/{os.path.basename(backup)}/).")]): cur_bridge = new
                        else: return 1
        except Exception as e:
            print(f"  could not be read ({e}).")

    broken = [p.name for p in pkgs if p.problem and (selected is None or p in selected)]
    if not todo and broken and not refused:
        print("\nresult: nothing installed. Not usable: " + ", ".join(broken) + " (see PROBLEM above)."); return 1
    if not todo and differs and not refused: print("\nresult: nothing installed. Your files differ from the installed version (see above)."); return 0
    if not todo:
        print("\nresult: nothing installed. Refused: " + ", ".join(refused) + " (see above; --force overrides)." if refused else "\nresult: nothing new to install.")
        return 1 if refused else 0
    if not a.apply: print("\nresult: new: " + ", ".join(f"{p.name} ({part})" for part, p in todo) + "\nrun with --apply to install."); return 0
    if baseline_unknown and not (a.force or a.package):
        print("\nresult: not installed: it is unknown what is installed now, so the package numbers cannot be compared.\n  run with --package <file name> to install a package you chose, or --force to install the newest one."); return 1
    print("\n== installing")
    # every file is checked before the first one is written
    for part, p in todo:
        for fn in p.part_files(part):
            err = check_blob(fn, p.files[fn][1])
            if err: print(f"  {fn} from {p.name}: {err}; nothing installed."); return 1
    writes = []; backups = []
    try:
        for part, p in todo:
            backup = new_backup_dir(updates, safe_id(f"{p.id}-{part}-{datetime.datetime.now():%Y%m%d-%H%M%S}"))
            olds = backup_files(appdir, backup, list(p.part_files(part)), {"id": p.id, "part": part, "package": p.name, "level_before": record[part]})
            backups.append(backup)
            writes += [(os.path.join(appdir, fn), p.files[fn][1], olds[fn], f"{fn} updated from {p.name}") for fn in p.part_files(part)]
    except Exception as e:
        print(f"  could not make the backup ({e}); nothing installed."); return 1
    if not write_files(updater_last(writes)):
        print("install failed; your files are as they were (backups: " + ", ".join(f"updates/backup/{os.path.basename(b)}/" for b in backups) + ")."); return 1
    for b in backups: print(f"  old files kept in updates/backup/{os.path.basename(b)}/")
    for part, p in todo:
        record[part] = max(record[part], p.seq_for(part)); record["history"].append({"id": p.id, "part": part, "file": p.name, "at": datetime.datetime.now().isoformat(timespec="seconds")})
    atomic_write(record_path, json.dumps(record, indent=1).encode())
    # packages that are installed (or older/superseded) move to updates/applied
    os.makedirs(applied_dir, exist_ok=True)
    for p in pkgs:
        if p.problem or p.is_bundle or p.virtual: continue
        parts = [pt for pt in PARTS if p.has(pt)]
        if parts and all(p.same_as_installed(appdir, pt) or (p.seq_for(pt) and p.seq_for(pt) <= record[pt]) for pt in parts):
            shutil.move(p.path, os.path.join(applied_dir, p.name))
            if os.path.exists(p.path + ".sha256"): shutil.move(p.path + ".sha256", os.path.join(applied_dir, p.name + ".sha256"))
            if os.path.exists(p.path + ".minisig"): shutil.move(p.path + ".minisig", os.path.join(applied_dir, p.name + ".minisig"))
    print("done. Close the app and restart Grim Dawn before connecting."); return 0

if __name__ == "__main__":
    sys.exit(main())
