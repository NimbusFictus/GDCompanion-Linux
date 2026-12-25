#!/usr/bin/env python3
"""Writes latest.json, the machine-readable description of the newest release (read by the updater and by people).
   python3 scripts/gen-latest-json.py --update 137 --zip GDCompanion-Linux-1.64.0-update137.zip [--out latest.json] [--released YYYY-MM-DD]
The version comes from the table in CHANGELOG.md, the checksum from the zip itself. The git tag of a release is v<version>."""
import argparse, datetime, hashlib, json, os, re, sys
root = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))

def version_of(update):
    for line in open(os.path.join(root, "CHANGELOG.md"), encoding="utf-8"):
        m = re.match(r"\|\s*(\d+)\s*\|\s*(\d+\.\d+\.\d+)\s*\|", line)
        if m and int(m.group(1)) == update: return m.group(2)
    sys.exit(f"update {update} is not in the version table of CHANGELOG.md")

def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--update", type=int, required=True); ap.add_argument("--zip", required=True)
    ap.add_argument("--signature", help="the .minisig of the zip (see scripts/release-sign.py)"); ap.add_argument("--out", default="latest.json"); ap.add_argument("--released", default=datetime.date.today().isoformat())
    a = ap.parse_args()
    data = open(a.zip, "rb").read()
    version = version_of(a.update)
    doc = {
        "name": "GDCompanion Linux",
        "based_on": "GDCompanion 2.3.94 (Windows) by BunniBranch",
        "version": version, "update": a.update, "released": a.released,
        "tag": "v" + version,
        "package": {"file": os.path.basename(a.zip), "sha256": hashlib.sha256(data).hexdigest(), "size": len(data)},
    }
    if a.signature:
        doc["package"]["signature"] = {"file": os.path.basename(a.signature), "format": "minisign (Ed25519, prehashed)", "public_key": "release.pub in the repository"}
    json.dump(doc, open(a.out, "w", encoding="utf-8"), indent=2); open(a.out, "a").write("\n")
    print("wrote", a.out, "->", version, "(update", a.update, ")")

if __name__ == "__main__": main()
