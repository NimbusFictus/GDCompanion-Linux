#!/usr/bin/env python3
"""Writes the CHANGELOG entry of the next update from the commits since the last release tag (Conventional Commits), and adds its row to the version table.

  python3 scripts/gen-changelog.py --update 138 [--since v1.64.0] [--date YYYY-MM-DD] [--version X.Y.Z] [--dry-run] [--allow-other] [--root DIR]

feat -> New, fix -> Fixed, perf/refactor/style or a breaking change (!) -> Changed. docs, test, chore, build and ci commits are not listed (they change nothing a player sees).
A commit that is not a Conventional Commit stops the run; --allow-other lists those under "Other" for you to sort by hand.
The version follows Semantic Versioning: a feat raises the minor number, anything else the patch number (override with --version).
The entry is a draft for the release: read it, polish the wording, then run the generators, the tests, commit and tag (see docs/developer-guide.md).
Commit bodies: lines starting with "- " become sub-points of the entry."""
import argparse, datetime, os, re, subprocess, sys

HEAD_RE = re.compile(r"^## (\d+)\.(\d+)\.(\d+) - ")
ROW_RE = re.compile(r"\|\s*(\d+)\s*\|\s*(\d+)\.(\d+)\.(\d+)\s*\|")
CC_RE = re.compile(r"^(?P<type>[a-z]+)(?:\((?P<scope>[^)]+)\))?(?P<bang>!)?: (?P<subject>.+)$")
SECTION = {"feat": "New", "fix": "Fixed", "perf": "Changed", "refactor": "Changed", "style": "Changed"}
SKIPPED = {"docs", "test", "chore", "build", "ci", "revert"}

def git(root, *args):
    r = subprocess.run(["git", "-C", root, *args], capture_output=True, text=True)
    if r.returncode: sys.exit(f"git {' '.join(args)}: {r.stderr.strip()}")
    return r.stdout

def last_tag(root, rows):
    """The tag of the newest update in the version table (v<version>); the upstream tags v2.3.x of the original app are not releases of this fork."""
    n = max(rows); tag = "v%d.%d.%d" % rows[n]
    if tag not in git(root, "tag", "--merged", "HEAD").split(): sys.exit(f"the tag {tag} of Update {n} is missing: tag the release first, or pass --since")
    return tag

def sentence(text):
    text = text.strip(); text = text[:1].upper() + text[1:]
    return text if text.endswith((".", "!", "?")) else text + "."

def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--update", type=int, required=True); ap.add_argument("--since"); ap.add_argument("--date", default=datetime.date.today().isoformat())
    ap.add_argument("--version"); ap.add_argument("--dry-run", action="store_true"); ap.add_argument("--allow-other", action="store_true")
    ap.add_argument("--root", default=os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
    a = ap.parse_args(); path = os.path.join(a.root, "CHANGELOG.md")
    lines = open(path, encoding="utf-8").read().split("\n")
    rows = {int(m.group(1)): tuple(int(m.group(i)) for i in (2, 3, 4)) for m in (ROW_RE.match(l) for l in lines) if m}
    if a.update in rows: sys.exit(f"update {a.update} is already in the version table")
    if a.update - 1 not in rows: sys.exit(f"update {a.update - 1} is not in the version table: updates must follow each other")
    since = a.since or last_tag(a.root, rows)
    raw = git(a.root, "log", "--reverse", "--no-merges", "--format=%H%x1f%s%x1f%b%x1e", f"{since}..HEAD")
    groups = {"New": [], "Fixed": [], "Changed": [], "Other": []}; seen_feat = False; n = 0
    for rec in filter(None, (r.strip("\n") for r in raw.split("\x1e"))):
        _, subject, body = (rec.split("\x1f") + ["", ""])[:3]; subject = subject.strip(); n += 1
        m = CC_RE.match(subject); sub = [l.strip()[2:].strip() for l in body.split("\n") if l.strip().startswith("- ")]
        breaking = bool(m and m.group("bang")) or "BREAKING CHANGE:" in body
        if not m:
            if not a.allow_other: sys.exit(f"not a Conventional Commit: {subject!r}\n  use feat/fix/... (see docs/developer-guide.md), or --allow-other to list it under 'Other'")
            groups["Other"].append((sentence(subject), sub)); continue
        t = m.group("type")
        if t in SKIPPED and not breaking: continue
        if t not in SECTION and t not in SKIPPED: sys.exit(f"unknown commit type {t!r} in {subject!r}")
        scope = m.group("scope"); text = sentence((scope[:1].upper() + scope[1:] + ": " if scope else "") + m.group("subject"))
        if breaking: text = text.rstrip(".") + " (breaking change)."
        section = "Changed" if breaking else SECTION.get(t, "Changed")
        seen_feat = seen_feat or t == "feat"
        groups[section].append((text, sub))
    if not any(groups.values()): sys.exit(f"no commit since {since} changes anything a player sees ({n} commit(s) read)")
    major, minor, patch = rows[a.update - 1]
    version = a.version or (f"{major}.{minor + 1}.0" if seen_feat else f"{major}.{minor}.{patch + 1}")
    if not re.fullmatch(r"\d+\.\d+\.\d+", version): sys.exit("--version must look like 1.65.0")
    entry = [f"## {version} - {a.date} (Update {a.update})", ""]
    for name in ("New", "Fixed", "Changed", "Other"):
        if not groups[name]: continue
        entry += [f"### {name}"]
        for text, sub in groups[name]:
            entry.append("- " + text); entry += ["  - " + sentence(s) for s in sub]
        entry.append("")
    first = next((g[0][0] for g in (groups["New"], groups["Fixed"], groups["Changed"], groups["Other"]) if g), "")
    summary = first.rstrip(".").replace("|", "/"); summary = summary if len(summary) <= 140 else summary[:139].rstrip() + "…"
    row = f"| {a.update} | {version} | {'F' if seen_feat else 'P'} | {a.date} | {summary} |"
    out = list(lines)
    at = next((i for i, l in enumerate(out) if HEAD_RE.match(l)), None)
    last_row = max((i for i, l in enumerate(out) if ROW_RE.match(l)), default=None)
    if at is None or last_row is None: sys.exit("CHANGELOG.md has no entry or no version table to add to")
    out.insert(last_row + 1, row); out[at:at] = entry
    if a.dry_run: print("\n".join(entry)); print(row); return
    open(path, "w", encoding="utf-8").write("\n".join(out))
    gen = os.path.join(a.root, "scripts", "gen-update-versions.py")
    if os.path.exists(gen): subprocess.run([sys.executable, gen], check=True, cwd=a.root)
    print(f"wrote the entry of Update {a.update} (version {version}) and its table row from {n} commit(s) since {since}; read and polish it before the release")

if __name__ == "__main__": main()
