#!/usr/bin/env python3
"""Self-test of scripts/gen-changelog.py and .githooks/commit-msg in a throw-away git repository.   python3 scripts/test-gen-changelog.py"""
import os, shutil, subprocess, sys, tempfile
HERE = os.path.dirname(os.path.abspath(__file__)); ROOT = os.path.dirname(HERE)
GEN = os.path.join(HERE, "gen-changelog.py"); HOOK = os.path.join(ROOT, ".githooks", "commit-msg")
PASS = FAIL = 0
def check(name, cond, info=""):
    global PASS, FAIL
    if cond: PASS += 1; print("PASS ", name)
    else: FAIL += 1; print("FAIL ", name, info)
CHANGELOG = """# Changelog

## Known problems (all versions)

- none

## 1.1.0 - 2026-01-01 (Update 1)

### New
- Something old.

## Version table (update number, version, kind)

| Update | Version | Kind | Date | What it was |
|---:|:---|:---:|:---|:---|
| 0 | 1.0.0 | | | base |
| 1 | 1.1.0 | F | 2026-01-01 | something old |
"""
def sh(d, *a, **k): return subprocess.run(a, cwd=d, capture_output=True, text=True, **k)
def commit(d, msg, body=""):
    open(os.path.join(d, "f.txt"), "a").write(msg + "\n"); sh(d, "git", "add", "-A")
    return sh(d, "git", "-c", "user.name=t", "-c", "user.email=t@example.invalid", "commit", "-q", "-m", msg + (("\n\n" + body) if body else ""))
def run(d, *args): return subprocess.run([sys.executable, GEN, "--root", d, *args], capture_output=True, text=True)
with tempfile.TemporaryDirectory() as t:
    d = os.path.join(t, "r"); os.makedirs(d); sh(d, "git", "init", "-q"); open(os.path.join(d, "CHANGELOG.md"), "w").write(CHANGELOG)
    commit(d, "chore: start"); sh(d, "git", "tag", "v1.1.0"); sh(d, "git", "tag", "v2.3.94")   # an upstream tag with a higher number must not count
    r = run(d, "--update", "2"); check("no commit since the tag: nothing to write", r.returncode != 0 and "no commit since" in r.stderr, r.stderr)
    commit(d, "docs: reword the guide"); commit(d, "test(core): more tests")
    r = run(d, "--update", "2"); check("docs and test commits alone are not an update", r.returncode != 0 and "no commit since" in r.stderr, r.stderr)
    commit(d, "fix(updater): refuse a package whose signature does not match", "- the check runs before anything is written\n- bundles are checked per package")
    commit(d, "feat(map): radar markers on the minimap"); commit(d, "refactor(core): split the catalog reader")
    commit(d, "Some old style message")
    r = run(d, "--update", "2"); check("a non Conventional Commit stops the run", r.returncode != 0 and "not a Conventional Commit" in r.stderr, r.stderr)
    r = run(d, "--update", "2", "--allow-other", "--dry-run", "--date", "2026-02-02")
    check("dry run prints New, Fixed, Changed and Other, a minor bump (a feat is in), and writes nothing",
          r.returncode == 0 and "## 1.2.0 - 2026-02-02 (Update 2)" in r.stdout and "### New\n- Map: radar markers on the minimap." in r.stdout and "### Fixed" in r.stdout
          and "  - The check runs before anything is written." in r.stdout and "### Changed\n- Core: split the catalog reader." in r.stdout and "### Other\n- Some old style message." in r.stdout
          and "| 2 | 1.2.0 | F | 2026-02-02 |" in r.stdout and "docs" not in r.stdout.lower().replace("update", "") and open(os.path.join(d, "CHANGELOG.md")).read() == CHANGELOG, r.stdout + r.stderr)
    r = run(d, "--update", "2", "--allow-other", "--date", "2026-02-02"); text = open(os.path.join(d, "CHANGELOG.md")).read()
    check("the entry goes above the older one, the row at the end of the table", r.returncode == 0 and text.index("## 1.2.0") < text.index("## 1.1.0") and text.index("## 1.2.0") > text.index("## Known problems") and text.rstrip().endswith("| 2 | 1.2.0 | F | 2026-02-02 | Map: radar markers on the minimap |"), text[-300:])
    r = run(d, "--update", "2", "--allow-other"); check("the same update twice is refused", r.returncode != 0 and "already in the version table" in r.stderr)
    r = run(d, "--update", "4", "--allow-other"); check("a gap in the update numbers is refused", r.returncode != 0 and "must follow each other" in r.stderr)
    sh(d, "git", "tag", "v1.2.0"); commit(d, "fix(app): the sidebar text wraps")
    r = run(d, "--update", "3", "--date", "2026-03-03", "--dry-run")
    check("only the commits after the newest tag count, a fix alone raises the patch number", r.returncode == 0 and "## 1.2.1 - 2026-03-03 (Update 3)" in r.stdout and "| 3 | 1.2.1 | P |" in r.stdout and "radar" not in r.stdout.lower(), r.stdout + r.stderr)
    commit(d, "feat(app)!: the settings file moves")
    r = run(d, "--update", "3", "--dry-run"); check("a breaking change is listed under Changed with a note", "(breaking change)" in r.stdout and "### Changed" in r.stdout, r.stdout)
    # the commit-msg hook
    def hook(msg):
        p = os.path.join(t, "msg"); open(p, "w").write(msg + "\n"); return subprocess.run(["bash", HOOK, p], capture_output=True, text=True).returncode
    check("hook accepts feat(scope): subject", hook("feat(map): radar markers") == 0)
    check("hook accepts a breaking change and a merge commit", hook("fix!: drop the old file") == 0 and hook("Merge branch 'x'") == 0)
    check("hook refuses a message without a type", hook("Some old style message") != 0)
    check("hook refuses an unknown type", hook("wip: stuff") != 0)
    check("hook refuses a first line over 100 characters", hook("fix: " + "x" * 100) != 0)
print(f"{PASS} passed, {FAIL} failed"); sys.exit(1 if FAIL else 0)
