#!/usr/bin/env python3
"""Writes manifest.json for the releases folder: one entry per package with its checksum, its sequence number and the checksums of the app/bridge files inside.
Used by gdcompanion-update.py to recognise what is installed and what is newer. Run after adding a package:
    python3 make-manifest.py "<releases folder>"
"""
import hashlib, io, json, os, re, sys, tarfile, zipfile, datetime

WATCH = ("GDCompanion.dll", "GrimDawnCompanion.Core.dll", "GrimDawnBridge.dll")
STANDALONE_SEQ = {"build20261113": 24}   # standalone packages built before they carried a RELEASE file

def sha(b): return hashlib.sha256(b).hexdigest()

def main(folder):
    entries = []
    for name in sorted(os.listdir(folder)):
        path = os.path.join(folder, name)
        if not name.startswith("GDCompanion-Linux-"): continue
        data = None; members = {}
        if name.endswith(".zip"):
            m = re.search(r"test(\d+)", name)
            if not m: continue
            seq, ident, kind = int(m.group(1)), f"test{m.group(1)}", "update"
            data = open(path, "rb").read()
            z = zipfile.ZipFile(io.BytesIO(data))
            for n in z.namelist():
                base = os.path.basename(n)
                if base in WATCH: members[base] = sha(z.read(n))
            note = next((z.read(n).decode(errors="replace").splitlines()[0] for n in z.namelist() if n.endswith("README-UPDATE.txt") or n.endswith("README-BRIDGE.txt")), "")
        elif name.endswith(".tar.gz") and "standalone" in name:
            data = open(path, "rb").read()
            t = tarfile.open(fileobj=io.BytesIO(data), mode="r:gz")
            seq = None; ident = None
            for member in t.getmembers():
                base = os.path.basename(member.name)
                if base in WATCH and member.isfile(): members[base] = sha(t.extractfile(member).read())
                if base == "RELEASE" and member.isfile():
                    parts = t.extractfile(member).read().decode().split()
                    ident, seq = parts[0], int(parts[1])
            if seq is None:
                label = re.search(r"(build\d+)", name).group(1); seq = STANDALONE_SEQ.get(label, 0); ident = "standalone-" + label
            kind, note = "standalone", "Standalone package (own .NET runtime): extract it into a new folder."
        else:
            continue
        entries.append({"id": ident, "seq": seq, "kind": kind, "file": name, "sha256": sha(data), "bytes": len(data), "files": members, "note": note})
    entries.sort(key=lambda e: (e["seq"], e["file"]))
    doc = {"generated": datetime.datetime.now(datetime.timezone.utc).isoformat(timespec="seconds"), "entries": entries}
    json.dump(doc, open(os.path.join(folder, "manifest.json"), "w"), indent=1)
    print(f"{len(entries)} entries -> {os.path.join(folder, 'manifest.json')}")

if __name__ == "__main__":
    main(sys.argv[1])
