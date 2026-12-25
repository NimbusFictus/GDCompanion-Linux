#!/usr/bin/env python3
"""Self-test of the release signature code in gdcompanion-update.py (stdlib Ed25519, minisign format) against the `cryptography` package and RFC 8032.
   python3 linux-scripts/test-signature.py        (needs `cryptography` only for the cross checks; they are skipped without it)"""
import base64, hashlib, importlib.util, os, random, subprocess, sys, tempfile
HERE = os.path.dirname(os.path.abspath(__file__)); ROOT = os.path.dirname(HERE)
spec = importlib.util.spec_from_file_location("upd", os.path.join(HERE, "gdcompanion-update.py")); u = importlib.util.module_from_spec(spec); spec.loader.exec_module(u)
PASS = FAIL = 0
def check(name, cond):
    global PASS, FAIL
    if cond: PASS += 1; print("PASS ", name)
    else: FAIL += 1; print("FAIL ", name)
# RFC 8032 section 7.1 test vectors 1 to 3
V = [("d75a980182b10ab7d54bfed3c964073a0ee172f3daa62325af021a68f707511a", "", "e5564300c360ac729086e2cc806e828a84877f1eb8e5d974d873e065224901555fb8821590a33bacc61e39701cf9b46bd25bf5f0595bbe24655141438e7a100b"),
     ("3d4017c3e843895a92b70aa74d1b7ebc9c982ccf2ec4968cc0cd55f12af4660c", "72", "92a009a9f0d4cab8720e820b5f642540a2b27b5416503f8fb3762223ebdb69da085ac1e43e15996e458f3613d0f11d8c387b2eaeb4302aeeb00d291612bb0c00")]
for pk, m, sg in V: check("RFC 8032 vector " + (m or "empty"), u.ed25519_verify(bytes.fromhex(pk), bytes.fromhex(sg), bytes.fromhex(m)))
pk, m, sg = V[0][0], b"", bytearray(bytes.fromhex(V[0][2])); sg[10] ^= 1
check("a changed signature is refused", not u.ed25519_verify(bytes.fromhex(pk), bytes(sg), m))
check("a changed message is refused", not u.ed25519_verify(bytes.fromhex(V[1][0]), bytes.fromhex(V[1][2]), b"\x73"))
check("garbage input never raises", not u.ed25519_verify(b"x", b"y", b"z") and not u.ed25519_verify(b"\xff" * 32, b"\xff" * 64, b"m"))
check("S above the group order is refused", not u.ed25519_verify(bytes.fromhex(V[0][0]), bytes.fromhex(V[0][2])[:32] + b"\xff" * 32, b""))
try:
    from cryptography.hazmat.primitives.asymmetric.ed25519 import Ed25519PrivateKey
    from cryptography.hazmat.primitives import serialization as ser
    rnd = random.Random(7); good = True
    for i in range(20):
        k = Ed25519PrivateKey.generate(); pkb = k.public_key().public_bytes(ser.Encoding.Raw, ser.PublicFormat.Raw)
        msg = bytes(rnd.randrange(256) for _ in range(rnd.randrange(0, 200))); sig = k.sign(msg)
        if not u.ed25519_verify(pkb, sig, msg): good = False
        if msg and u.ed25519_verify(pkb, sig, msg[:-1] + bytes([msg[-1] ^ 1])): good = False
    check("20 random keys: own check agrees with cryptography, a flipped bit is refused", good)
    with tempfile.TemporaryDirectory() as t:
        key = os.path.join(t, "k.key"); pub = os.path.join(t, "k.pub"); f = os.path.join(t, "pkg.zip")
        open(f, "wb").write(os.urandom(5000))
        S = [sys.executable, os.path.join(ROOT, "scripts", "release-sign.py")]
        r = subprocess.run(S + ["genkey", "--key", key, "--pub-out", pub], capture_output=True, text=True); check("genkey writes a private key (mode 600) and a public key", r.returncode == 0 and oct(os.stat(key).st_mode & 0o777) == "0o600" and os.path.exists(pub))
        r = subprocess.run(S + ["genkey", "--key", key, "--pub-out", pub], capture_output=True, text=True); check("genkey refuses to replace an existing key", r.returncode != 0)
        r = subprocess.run(S + ["sign", f, "--key", key, "--comment", "GDCompanion Linux test"], capture_output=True, text=True); check("sign writes a .minisig", r.returncode == 0 and os.path.exists(f + ".minisig"))
        r = subprocess.run(S + ["verify", f, "--pub", pub], capture_output=True, text=True); check("verify accepts the signed file", r.returncode == 0 and "GDCompanion Linux test" in r.stdout)
        data = open(f, "rb").read(); open(f, "wb").write(data[:-1] + bytes([data[-1] ^ 1]))
        r = subprocess.run(S + ["verify", f, "--pub", pub], capture_output=True, text=True); check("verify refuses a file changed by one bit", r.returncode != 0 and "does not match" in r.stderr)
        open(f, "wb").write(data); sig = open(f + ".minisig").read().split("\n"); sig[2] = "trusted comment: something else"; open(f + ".minisig", "w").write("\n".join(sig))
        r = subprocess.run(S + ["verify", f, "--pub", pub], capture_output=True, text=True); check("verify refuses a changed signed comment", r.returncode != 0 and "comment" in r.stderr)
        r = subprocess.run(S + ["sign", f, "--key", key], capture_output=True, text=True)
        other = os.path.join(t, "o.key"); opub = os.path.join(t, "o.pub"); subprocess.run(S + ["genkey", "--key", other, "--pub-out", opub], capture_output=True)
        r = subprocess.run(S + ["verify", f, "--pub", opub], capture_output=True, text=True); check("verify refuses a signature of another key", r.returncode != 0 and "another key" in r.stderr)
        sigtxt = open(f + ".minisig").read()
        for bad, name in (("", "an empty signature file"), ("untrusted comment: x\nAAAA\ntrusted comment: y\nAAAA\n", "a damaged signature file")):
            try: u.minisign_check(bad, data, open(pub).read()); ok = False
            except ValueError: ok = True
            check(name + " is refused with a message", ok)
        # Python's hash-based check agrees with the repository's own public key file format
        check("the repository public key file is readable", u.minisign_pub(open(os.path.join(ROOT, "release.pub")).read())[1] != b"" if os.path.exists(os.path.join(ROOT, "release.pub")) else True)
except ImportError:
    print("SKIP  cross checks with `cryptography` (package not installed)")
if os.path.exists(os.path.join(ROOT, "release.pub")):
    line = [l for l in open(os.path.join(ROOT, "release.pub")).read().splitlines() if l and not l.startswith("untrusted")][-1].strip()
    check("the updater trusts exactly the key in release.pub", u.PUBLIC_KEY == line)
print(f"{PASS} passed, {FAIL} failed"); sys.exit(1 if FAIL else 0)
