#!/usr/bin/env python3
"""Signs and checks GDCompanion Linux release packages (minisign format, Ed25519), so that the updater can tell a real release from a changed one.

  python3 scripts/release-sign.py genkey [--key PATH] [--pub-out FILE] [--install]    makes the release key: private half to PATH (default ~/.gdc-signing/release.key,
                                                                  mode 600, never published), public half to release.pub; --install also writes it into the updater
  python3 scripts/release-sign.py sign FILE [--key PATH] [--comment TEXT]   writes FILE.minisig
  python3 scripts/release-sign.py verify FILE [--pub release.pub]       checks FILE against FILE.minisig with the updater's own code (the same check the updater makes)

Signing needs the `cryptography` package (maintainer machine only); verifying needs only python3.
The .minisig files are real minisign signatures: `minisign -V -p release.pub -m FILE` accepts them too.
"""
import argparse, base64, hashlib, importlib.util, os, re, stat, sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
UPDATER = os.path.join(ROOT, "linux-scripts", "gdcompanion-update.py")
PUB = os.path.join(ROOT, "release.pub")
DEFAULT_KEY = os.path.join(os.path.expanduser("~"), ".gdc-signing", "release.key")
KEY_HEADER = "GDCompanion Linux release signing key: private, never publish, never commit"

def load_updater():
    spec = importlib.util.spec_from_file_location("companion_updater", UPDATER); m = importlib.util.module_from_spec(spec); spec.loader.exec_module(m); return m

def read_key(path):
    lines = open(path, encoding="utf-8").read().split("\n")
    if not lines or not lines[0].strip().endswith("release signing key: private, never publish, never commit"): sys.exit(f"{path} is not a GDCompanion Linux signing key file")
    raw = base64.b64decode(lines[1].strip(), validate=True)
    if len(raw) != 40: sys.exit(f"{path} is damaged")
    return raw[:8], raw[8:]          # key id, 32-byte seed

def priv_from_seed(seed):
    from cryptography.hazmat.primitives.asymmetric.ed25519 import Ed25519PrivateKey
    return Ed25519PrivateKey.from_private_bytes(seed)

def pub_bytes(priv):
    from cryptography.hazmat.primitives import serialization as s
    return priv.public_key().public_bytes(s.Encoding.Raw, s.PublicFormat.Raw)

def pub_line(keyid, pk): return base64.b64encode(b"Ed" + keyid + pk).decode()

def cmd_genkey(a):
    key = a.key or DEFAULT_KEY; pubfile = a.pub_out or PUB
    if os.path.exists(key): sys.exit(f"{key} already exists: refusing to replace a release key (move it away first if you really want a new one)")
    from cryptography.hazmat.primitives.asymmetric.ed25519 import Ed25519PrivateKey
    priv = Ed25519PrivateKey.generate()
    from cryptography.hazmat.primitives import serialization as s
    seed = priv.private_bytes(s.Encoding.Raw, s.PrivateFormat.Raw, s.NoEncryption())
    keyid = os.urandom(8); pk = pub_bytes(priv)
    os.makedirs(os.path.dirname(key), mode=0o700, exist_ok=True)
    fd = os.open(key, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600)
    with os.fdopen(fd, "w", encoding="utf-8") as f: f.write(KEY_HEADER + "\n" + base64.b64encode(keyid + seed).decode() + "\n")
    line = pub_line(keyid, pk)
    open(pubfile, "w", encoding="utf-8").write(f"untrusted comment: GDCompanion Linux release public key {keyid[::-1].hex().upper()}\n{line}\n")
    print(f"private key: {key} (mode 600; keep a copy in your password manager or backup, never in the repository)\npublic key:  {pubfile}")
    if a.install:
        t = open(UPDATER, encoding="utf-8").read()
        t2, n = re.subn(r'^PUBLIC_KEY = "[^"]*"', f'PUBLIC_KEY = "{line}"', t, count=1, flags=re.M)
        if n != 1: sys.exit("PUBLIC_KEY line not found in the updater")
        open(UPDATER, "w", encoding="utf-8").write(t2); print("installed into", UPDATER)

def cmd_sign(a):
    keyid, seed = read_key(a.key or DEFAULT_KEY); priv = priv_from_seed(seed)
    data = open(a.file, "rb").read()
    sig = priv.sign(hashlib.blake2b(data, digest_size=64).digest())
    comment = a.comment or f"file:{os.path.basename(a.file)}"
    glob = priv.sign(sig + comment.encode("utf-8"))
    out = ("untrusted comment: signature from GDCompanion Linux release key\n" + base64.b64encode(b"ED" + keyid + sig).decode() + "\n"
           + "trusted comment: " + comment + "\n" + base64.b64encode(glob).decode() + "\n")
    open(a.file + ".minisig", "w", encoding="utf-8").write(out); print("wrote", a.file + ".minisig")

def cmd_verify(a):
    u = load_updater(); pub = open(a.pub, encoding="utf-8").read() if a.pub else None
    try: c = u.minisign_check(open(a.file + ".minisig", encoding="utf-8").read(), open(a.file, "rb").read(), pub)
    except (ValueError, OSError) as e: sys.exit(f"NOT VALID: {e}")
    print("valid.", "signed comment:", c)

def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter); sub = ap.add_subparsers(dest="cmd", required=True)
    g = sub.add_parser("genkey"); g.add_argument("--key"); g.add_argument("--pub-out"); g.add_argument("--install", action="store_true"); g.set_defaults(f=cmd_genkey)
    s = sub.add_parser("sign"); s.add_argument("file"); s.add_argument("--key"); s.add_argument("--comment"); s.set_defaults(f=cmd_sign)
    v = sub.add_parser("verify"); v.add_argument("file"); v.add_argument("--pub"); v.set_defaults(f=cmd_verify)
    a = ap.parse_args(); a.f(a)

if __name__ == "__main__": main()
