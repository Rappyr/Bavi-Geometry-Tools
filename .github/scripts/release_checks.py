"""Release checks for Bavi-Geometry Tools: nothing sensitive ships, and the credits match what the package contains.

    python -I .github/scripts/release_checks.py [ROOT] [--private-term TEXT ...]

ROOT is the repository (default: two folders above this script). Run by the maintainer's export before every commit
(with the maintainer's own private terms, which never appear in this file) and by GitHub on every push and before
every release (.github/workflows/checks.yml, release.yml). Exit code 0: all checks passed.

| Check | Stops on |
|---|---|
| Secrets | Access tokens and keys (GitHub, OpenAI and Anthropic style, AWS, Google, Slack), private key blocks |
| Files that hold secrets | .env, *.pem, *.key, *.pfx, *.p12, id_rsa, credentials*.json, settings.local.json |
| This machine's folders | A Windows user folder or a home folder in a shipped text file (the export adds the working source's folder as a private term); any drive path inside a DLL (a build that names its build machine) |
| E-mail addresses | Any address outside the vendored third-party source, but GitHub's no-reply ones |
| Private terms | Each --private-term (or the BAVI_PRIVATE_TERMS environment variable, one per line), anywhere |
| Old addresses | The private repository of before the public release, its issue-upload videos, another tool's VCC listing |
| Credits | Every part the DLL contains (THIRD-PARTY-NOTICES.md) named in the README's credits with its version; the notices beside the DLL the same as the source's; the licence the same in package.json, LICENSE.md and the README; Blender and the AI assistance credited |
"""
import argparse
import fnmatch
import json
import os
import re
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
DEFAULT_ROOT = os.path.normpath(os.path.join(HERE, "..", ".."))

TEXT_EXT = {".cs", ".md", ".json", ".py", ".asmdef", ".txt", ".yml", ".yaml", ".shader", ".compute", ".hlsl", ".cginc",
            ".uss", ".uxml", ".cpp", ".h", ".hpp", ".ipp", ".cmake", ".ps1", ".cmd", ".toml", ".meta", ".html", ".js", ".css"}
SKIP_DIRS = {".git", "site", "__pycache__"}
VENDORED = os.path.join("NativePlugins~", "GeometrySolvers", "deps") + os.sep
SELF = os.path.join(".github", "scripts", "release_checks.py")

SECRETS = [
    ("a GitHub token", re.compile(r"\b(?:gh[pousr]_[A-Za-z0-9]{30,}|github_pat_[A-Za-z0-9_]{40,})")),
    ("an API key (sk-...)", re.compile(r"\bsk-(?:ant-|proj-)?[A-Za-z0-9_\-]{24,}")),
    ("an AWS access key", re.compile(r"\bAKIA[0-9A-Z]{16}\b")),
    ("a Google API key", re.compile(r"\bAIza[0-9A-Za-z_\-]{35}\b")),
    ("a Slack token", re.compile(r"\bxox[abprs]-[A-Za-z0-9\-]{10,}")),
    ("a private key", re.compile(r"-----BEGIN (?:RSA |EC |OPENSSH |DSA |PGP )?PRIVATE KEY")),
]
SECRET_FILES = re.compile(r"(?i)^(?:\.env(?:\..*)?|.*\.(?:pem|key|pfx|p12|keystore)|id_rsa.*|id_ed25519.*|credentials.*\.json|settings\.local\.json)$")
LOCAL_PATHS = re.compile(r"(?i)(?:\b[A-Z]:[\\/]+Users[\\/]|/(?:c|home|Users)/[A-Za-z0-9_.\-]+/)")
DLL_PATH = re.compile(rb"[A-Za-z]:\\[\x20-\x7e]{4,120}")
EMAIL = re.compile(r"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}")
EMAIL_OK = re.compile(r"(?i)(?:@users\.noreply\.github\.com$|^noreply@|^git@github\.com$|@example\.(?:com|org)$)")
OLD_ADDRESSES = [
    ("the private repository", re.compile(r"github\.com/Rappyr/Bavi-Geometry(?![-\w])")),
    ("a video uploaded to the private repository's issue", re.compile(r"github\.com/user-attachments/assets/")),
    ("the Motion Patcher's VCC listing", re.compile(r"rappyr\.github\.io/Bavi-VPM\b")),
]


def files(root):
    for base, dirs, names in os.walk(root):
        dirs[:] = [d for d in dirs if d not in SKIP_DIRS]
        for n in names:
            full = os.path.join(base, n)
            yield os.path.relpath(full, root), full


def read_text(full):
    try:
        with open(full, "r", encoding="utf-8") as f:
            return f.read()
    except (UnicodeDecodeError, OSError):
        return None


def check_files(root, private_terms):
    problems = []
    terms = [t for t in private_terms if t.strip()]
    for rel, full in files(root):
        name = os.path.basename(rel)
        ext = os.path.splitext(name)[1].lower()
        vendored = rel.startswith(VENDORED)
        if SECRET_FILES.match(name):
            problems.append(f"{rel}: a file of a kind that holds secrets")
        if ext == ".dll":
            with open(full, "rb") as f:
                data = f.read()
            m = DLL_PATH.search(data)
            if m:
                problems.append(f"{rel}: names a folder of the machine that built it ({m.group(0).decode('ascii')[:80]})")
            low = data.lower()
            for t in terms:
                if t.lower().encode("utf-8") in low:
                    problems.append(f"{rel}: contains a private term")
            continue
        if ext not in TEXT_EXT and name not in {"LICENSE", "README", ".gitattributes", ".gitignore"}:
            continue
        text = read_text(full)
        if text is None:
            continue
        lowered = text.lower()
        for t in terms:
            if t.lower() in lowered:
                problems.append(f"{rel}: contains a private term")
        for what, rx in SECRETS:
            m = rx.search(text)
            if m:
                problems.append(f"{rel}:{text.count(chr(10), 0, m.start()) + 1}: {what}")
        if vendored or rel == SELF:
            continue
        m = LOCAL_PATHS.search(text)
        if m:
            problems.append(f"{rel}:{text.count(chr(10), 0, m.start()) + 1}: names a folder on the maintainer's machine ({m.group(0)})")
        # The third-party notices quote licence texts, whose copyright lines name their authors' addresses.
        for m in ([] if name.endswith("THIRD-PARTY-NOTICES.md") else EMAIL.finditer(text)):
            addr = m.group(0).rstrip(".")
            if not EMAIL_OK.search(addr) and not re.match(r"^\d", addr):
                problems.append(f"{rel}:{text.count(chr(10), 0, m.start()) + 1}: an e-mail address ({addr})")
        for what, rx in OLD_ADDRESSES:
            m = rx.search(text)
            if m:
                problems.append(f"{rel}:{text.count(chr(10), 0, m.start()) + 1}: links {what}")
    return problems


def section(text, heading):
    m = re.search(r"(?m)^##\s+" + re.escape(heading) + r"\s*$", text)
    if not m:
        return None
    rest = text[m.end():]
    n = re.search(r"(?m)^##\s", rest)
    return rest[: n.start()] if n else rest


def check_credits(root):
    problems = []
    notices_path = os.path.join(root, "NativePlugins~", "GeometrySolvers", "THIRD-PARTY-NOTICES.md")
    beside_dll = os.path.join(root, "Plugins", "x86_64", "GeometrySolvers.THIRD-PARTY-NOTICES.md")
    readme = read_text(os.path.join(root, "README.md")) or ""
    credits = section(readme, "License and credits")
    if credits is None:
        return ["README.md: no '## License and credits' section"]
    notices = read_text(notices_path)
    if notices is None:
        return [f"{os.path.relpath(notices_path, root)}: missing"]
    if read_text(beside_dll) != notices:
        problems.append("Plugins/x86_64/GeometrySolvers.THIRD-PARTY-NOTICES.md differs from NativePlugins~/GeometrySolvers/THIRD-PARTY-NOTICES.md")
    contains = section(notices, "What the DLL contains")
    rows = [r for r in (contains or "").splitlines() if r.startswith("|") and not r.startswith("|---") and "Component" not in r]
    if not rows:
        problems.append("THIRD-PARTY-NOTICES.md: no table under '## What the DLL contains'")
    low = credits.lower()
    for r in rows:
        cells = [c.strip() for c in r.strip("|").split("|")]
        name = re.split(r"\s+code\b|'s\b|,", cells[0])[0].strip()
        if name.lower() not in low:
            problems.append(f"README.md credits: '{name}' is in the DLL (THIRD-PARTY-NOTICES.md) but not credited")
        version = re.search(r"\b\d+\.\d+(?:\.\d+)?\b", cells[1]) if len(cells) > 1 else None
        if version and version.group(0) not in credits:
            problems.append(f"README.md credits: {name} {version.group(0)} (the notices' version) is not the version credited")
    try:
        with open(os.path.join(root, "package.json"), encoding="utf-8") as f:
            license_id = json.load(f).get("license", "")
    except (OSError, ValueError):
        license_id = ""
        problems.append("package.json: unreadable")
    if license_id and license_id not in credits:
        problems.append(f"README.md credits: the licence '{license_id}' of package.json is not named")
    lic = read_text(os.path.join(root, "LICENSE.md")) or ""
    if "GNU GENERAL PUBLIC LICENSE" not in lic.upper() or "Version 3" not in lic:
        problems.append("LICENSE.md: not the GPL version 3 that package.json names")
    if "blender" not in low:
        problems.append("README.md credits: Blender is not credited (parts of the Mesh Editor follow Blender's source)")
    if "ai" not in re.findall(r"\b[a-z]+\b", low):
        problems.append("README.md credits: the AI assistance is not disclosed")
    return problems


DLL = os.path.join("Plugins", "x86_64", "GeometrySolvers.dll")
NATIVE = os.path.join("NativePlugins~", "GeometrySolvers")
RECORD = os.path.join("NativePlugins~", "DLL-BUILD.txt")


def sha256_file(path):
    import hashlib
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def native_source_hash(root):
    """One hash of what the DLL is built from: CMakeLists.txt, src/ and deps/ (file hashes and paths, sorted by path)."""
    import hashlib
    base = os.path.join(root, NATIVE)
    paths = []
    for top in ("CMakeLists.txt", "src", "deps"):
        full = os.path.join(base, top)
        if os.path.isfile(full):
            paths.append(top)
        for d, dirs, names in os.walk(full):
            # A ".git" (a vendored library's leftover submodule pointer) is never in the repository: a checkout lacks it.
            dirs[:] = [x for x in dirs if x != ".git"]
            for n in names:
                if n == ".git":
                    continue
                paths.append(os.path.relpath(os.path.join(d, n), base).replace(os.sep, "/"))
    lines = "".join(f"{sha256_file(os.path.join(base, p))}  {p}\n" for p in sorted(paths))
    return hashlib.sha256(lines.encode("utf-8")).hexdigest()


def read_record(root):
    record = {}
    text = read_text(os.path.join(root, RECORD)) or ""
    for line in text.splitlines():
        if line.strip() and not line.startswith("#") and "=" in line:
            k, v = line.split("=", 1)
            record[k.strip()] = v.strip()
    return record


def check_dll_record(root):
    """The DLL that ships is the recorded one: built once from this source, never rebuilt by a release (the owner,
    2026-11-28: "Keep the DLL the same consistent and reliable ... unless we make changes to it")."""
    if not os.path.isfile(os.path.join(root, RECORD)):
        return [f"{RECORD}: missing (which DLL ships, and the source it was built from)"]
    record = read_record(root)
    problems = []
    dll = os.path.join(root, DLL)
    if not os.path.isfile(dll):
        return [f"{DLL}: missing"]
    if sha256_file(dll) != record.get("dll_sha256"):
        problems.append(f"{DLL} is not the recorded DLL ({RECORD}): a DLL built anywhere but the Build DLL workflow, "
                        "or a new one not yet recorded (RELEASING.md, 'A new DLL')")
    if os.path.isdir(os.path.join(root, NATIVE)) and native_source_hash(root) != record.get("source_sha256"):
        problems.append(f"{NATIVE}: the source changed since the recorded DLL was built; run Build DLL and record the new DLL")
    return problems


PACKAGE_FILES = os.path.normpath(os.path.join(HERE, "..", "package-files.txt"))
# A backstop under the patterns: these never ship, whatever a pattern says (pictures and videos belong to the website).
NEVER_SHIP_EXT = {".png", ".jpg", ".jpeg", ".gif", ".webp", ".mp4", ".webm", ".mov", ".zip", ".7z", ".unitypackage",
                  ".pdb", ".lib", ".exp", ".ilk", ".ps1", ".bat", ".cmd", ".sh", ".yml", ".yaml"}
LINK = re.compile(r"\]\(([^)\s]+)")


def read_package_files(path=PACKAGE_FILES):
    """The ship list: {top-level name: [patterns]} and the set of names kept in the repository only."""
    ship, keep = {}, set()
    with open(path, encoding="utf-8") as f:
        for number, line in enumerate(f, 1):
            parts = line.split("#", 1)[0].split()
            if not parts:
                continue
            if parts[0] not in ("ship", "keep") or len(parts) < 2:
                raise SystemExit(f"package-files.txt:{number}: expected 'ship <path> [patterns]' or 'keep <path>'")
            name = parts[1].rstrip("/")
            if parts[0] == "ship":
                ship[name] = parts[2:]
            else:
                keep.add(name)
    return ship, keep


def shipped(rel, is_dir, ship):
    """True when the ship list ships rel ('/' separators; not a .meta)."""
    top, _, inner = rel.partition("/")
    if top not in ship:
        return False
    if not inner:
        return True
    patterns = ship[top]
    if not patterns:
        return False
    if is_dir:
        return True  # a folder inside a shipped folder; its files are checked one by one
    name = inner.rsplit("/", 1)[-1]
    return any(fnmatch.fnmatchcase(inner if "/" in p else name, p) for p in patterns)


def check_package(names, ship):
    """names: every path of the package as it ships, '/' separators, folders ending in '/'."""
    problems = []
    for n in sorted(names):
        rel = n.rstrip("/")
        is_dir = n.endswith("/")
        ext = os.path.splitext(rel[:-5] if rel.endswith(".meta") else rel)[1].lower()
        if ext in NEVER_SHIP_EXT and not is_dir:
            problems.append(f"{rel}: a {ext} file never ships (package-files.txt)")
        if rel.endswith(".meta"):
            base = rel[:-5]
            if base not in names and base + "/" not in names:
                problems.append(f"{rel}: a .meta without its file or folder")
                continue
            rel, is_dir = base, base + "/" in names
        elif rel + ".meta" not in names:
            problems.append(f"{rel}: no .meta (Unity would give it a new GUID on every install)")
        if not shipped(rel, is_dir, ship):
            problems.append(f"{n}: not on the ship list (.github/package-files.txt)")
    return problems


def check_links(root, names):
    """A relative link in a shipped page must point to a file that ships (README's NativePlugins~ links did not)."""
    problems = []
    for n in sorted(names):
        if not n.lower().endswith(".md"):
            continue
        text = read_text(os.path.join(root, n)) or ""
        for m in LINK.finditer(text):
            target = m.group(1).split("#", 1)[0]
            if not target or re.match(r"(?i)^[a-z][a-z0-9+.\-]*:", target):
                continue  # an anchor on the same page, or an address (https:, mailto:)
            resolved = os.path.normpath(os.path.join(os.path.dirname(n), target)).replace(os.sep, "/")
            if resolved not in names and resolved + "/" not in names:
                line = text.count("\n", 0, m.start()) + 1
                problems.append(f"{n}:{line}: links {target}, which is not in the package (link to GitHub instead)")
    return problems


def stage(root, dest=None):
    """Checks what ships from root against the ship list; copies it to dest when given (Build Release's staging)."""
    ship, keep = read_package_files()
    problems, names = [], set()
    for entry in sorted(os.listdir(root)):
        base = entry[:-5] if entry.endswith(".meta") else entry
        if base not in ship and base not in keep:
            problems.append(f"{entry}: at the repository's root, but neither 'ship' nor 'keep' in .github/package-files.txt")
    for top in ship:
        full = os.path.join(root, top)
        if not os.path.exists(full):
            problems.append(f"{top}: on the ship list, but not in the repository")
            continue
        found = [top + ("/" if os.path.isdir(full) else "")]
        if os.path.exists(full + ".meta"):
            found.append(top + ".meta")
        for d, dirs, files_ in os.walk(full):
            for x in dirs:
                found.append(os.path.relpath(os.path.join(d, x), root).replace(os.sep, "/") + "/")
            for x in files_:
                found.append(os.path.relpath(os.path.join(d, x), root).replace(os.sep, "/"))
        names.update(found)
    problems += check_package(names, ship) + check_links(root, names)
    if problems or dest is None:
        return problems, names
    import shutil
    if os.path.exists(dest) and os.listdir(dest):
        return [f"{dest}: not empty"], names
    for n in sorted(names):
        target = os.path.join(dest, n.rstrip("/"))
        if n.endswith("/"):
            os.makedirs(target, exist_ok=True)
        else:
            os.makedirs(os.path.dirname(target), exist_ok=True)
            shutil.copy2(os.path.join(root, n), target)
    return [], names


def archive_names(path, prefix="Packages/com.bavi.geometry/"):
    """The paths inside a built VPM zip or .unitypackage, in check_package's form."""
    if path.endswith(".unitypackage"):
        import tarfile
        names = set()
        with tarfile.open(path, "r:gz") as tar:
            members = {m.name for m in tar.getmembers()}
            for m in tar.getmembers():
                if m.name.endswith("/pathname"):
                    guid = m.name.rsplit("/", 1)[0]
                    p = tar.extractfile(m).read().decode("utf-8").splitlines()[0]
                    p = p[len(prefix):] if p.startswith(prefix) else "(outside the package) " + p
                    names.add(p if guid + "/asset" in members else p + "/")
                    names.add(p + ".meta")
        return names
    import zipfile
    with zipfile.ZipFile(path) as z:
        return {n[2:] if n.startswith("./") else n for n in z.namelist()}


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("root", nargs="?", default=DEFAULT_ROOT)
    ap.add_argument("--stage", metavar="DEST", help="copy what ships (package-files.txt) to DEST, after checking it, and stop")
    ap.add_argument("--check-archive", metavar="FILE", action="append", default=[],
                    help="check a built VPM zip or .unitypackage against package-files.txt, and stop")
    ap.add_argument("--private-term", action="append", default=[])
    ap.add_argument("--source-hash", action="store_true", help="print the native source hash and the DLL's sha256, and stop")
    ap.add_argument("--new-dll", action="store_true", help="a DLL just built by Build DLL: not yet in the record, so not compared with it")
    a = ap.parse_args()
    if a.source_hash:
        print("source_sha256=" + native_source_hash(a.root))
        print("dll_sha256=" + sha256_file(os.path.join(a.root, DLL)))
        return 0
    if a.stage or a.check_archive:
        problems = []
        if a.stage:
            problems += stage(a.root, a.stage)[0]
        ship, _ = read_package_files()
        for f in a.check_archive:
            problems += [f"{os.path.basename(f)}: {p}" for p in check_package(archive_names(f), ship)]
        for p in problems:
            print("  " + p)
        print(f"Package: {len(problems)} problem(s)" if problems else "Package: only the files on the ship list.")
        return 1 if problems else 0
    terms = list(a.private_term) + [t for t in os.environ.get("BAVI_PRIVATE_TERMS", "").splitlines()]
    problems = (check_files(a.root, terms) + check_credits(a.root) + ([] if a.new_dll else check_dll_record(a.root))
                + stage(a.root)[0])
    if problems:
        print(f"Release checks: {len(problems)} problem(s)")
        for p in problems:
            print("  " + p)
        return 1
    print("Release checks: nothing sensitive found; the credits match the notices.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
