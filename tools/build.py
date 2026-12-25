"""Build one platform from verified Git objects. Nothing in a previous output is an input."""
import hashlib
import json
import os
from pathlib import Path
import shutil
import stat
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[1]
sys.path.append(str(ROOT / "tools"))
from portable import ROOT as APP, EXECUTABLES, check_archive, check_folder, write_archive
from privacy import LEGACY_REVISIONS, git, history, require, snapshot

QUICK_EDIT = "docs/screenshots/quick-edit.png"
MANUAL = ("LICENSE", "README.md", "THIRD-PARTY-NOTICES.txt", "docs/DEVELOPMENT.md",
          "docs/screenshots/workspace.png", "docs/screenshots/saved-edit.png", QUICK_EDIT)
LAUNCHER = "packaging/linux/launch.sh"


def plain(path, directory=False):
    info = path.lstat()
    require(not getattr(info, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT,
            "unexpected junction")
    require(stat.S_ISDIR(info.st_mode) if directory else stat.S_ISREG(info.st_mode) and info.st_nlink == 1,
            "unexpected file type or link")


def digest(path):
    plain(path)
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def runtime(platform, source):
    if platform == "windows":
        return {APP + ".exe": APP + ".exe"}
    require(platform == "linux", "unsupported platform")
    names = source["packaging/linux/runtime-files.txt"].decode("ascii").splitlines()
    require(names == sorted(set(names)) and APP in names and APP + ".dll" in names,
            "invalid runtime inventory")
    for name in names:
        require(name in {APP, "createdump", APP + ".deps.json", APP + ".runtimeconfig.json"} or
                (name.endswith((".dll", ".so")) and "/" not in name and "\\" not in name and ":" not in name),
                "unexpected runtime entry")
    return {name: "app/" + name for name in names}


def support(platform, revision=None):
    files = {f"app/{name}": name for name in MANUAL}
    if revision in LEGACY_REVISIONS:
        del files[f"app/{QUICK_EDIT}"]
    if platform == "linux":
        files[APP] = LAUNCHER
    return files


def export(source, directory):
    # Do not glob the worktree. Untracked sources, implicit resources and old obj
    # contents cannot reach MSBuild. Tests and packaging tools are not runtime inputs.
    for name, data in source.items():
        if name.startswith(("src/", "assets/")) or name in {"Directory.Build.props", "LICENSE"}:
            path = directory / name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(data)


def compile_app(platform, source, work):
    export(source, work)
    publish = work / "publish"
    env = os.environ.copy()
    for name in list(env):
        if name.upper().startswith(("OPENAI_", "GIT_")):
            del env[name]
    env.update(DOTNET_CLI_TELEMETRY_OPTOUT="1", AVALONIA_TELEMETRY_OPTOUT="1")
    subprocess.run(["dotnet", "restore", "src/APImagen.csproj", "--locked-mode"],
                   cwd=work, env=env, check=True)
    rid = "win-x64" if platform == "windows" else "linux-x64"
    args = ["dotnet", "publish", "src/APImagen.csproj", "-c", "Release", "-r", rid,
            "--self-contained", "true", "-o", str(publish), "-p:DebugType=None", "-p:DebugSymbols=false",
            f"-p:NuGetLockFilePath={work / 'publish.lock.json'}"]
    if platform == "windows":
        args += ["-p:PublishSingleFile=true", "-p:IncludeNativeLibrariesForSelfExtract=true"]
    subprocess.run(args, cwd=work, env=env, check=True)
    return publish


def assemble(platform, source, publish, folder):
    binaries = runtime(platform, source)
    # These two optional vendor symbols can be emitted beside the Windows executable.
    # They are never copied.
    symbols = {"libHarfBuzzSharp.pdb", "libSkiaSharp.pdb"} if platform == "windows" else set()
    plain(publish, directory=True)
    actual = {p.name for p in publish.iterdir()}
    require(actual - symbols == binaries.keys(), "unexpected publish contents")
    folder.mkdir()
    expected = {}
    for filename, relative in binaries.items():
        src, dest = publish / filename, folder / relative
        expected[relative] = digest(src)
        dest.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(src, dest)
    for relative, name in support(platform).items():
        dest = folder / relative
        dest.parent.mkdir(parents=True, exist_ok=True)
        dest.write_bytes(source[name])
        expected[relative] = hashlib.sha256(source[name]).hexdigest()
    if platform == "linux":
        for name in EXECUTABLES:
            (folder / name).chmod(0o755)
    check_folder(folder, expected)
    return expected


def destinations(root, platform):
    archive = APP + ("-Windows.zip" if platform == "windows" else "-Linux.tar.gz")
    dist = root / "dist"
    for directory in (dist, dist / platform, dist / "packages", root / "build", root / "build/privacy"):
        directory.mkdir(exist_ok=True)
        plain(directory, directory=True)
    return dist / platform / APP, dist / "packages" / archive, root / "build/privacy" / (platform + ".json")


def check_existing(paths):
    # A prior distribution may now contain user files. Never clean it or adopt its contents.
    folder, archive, receipt = paths
    if not any(os.path.lexists(p) for p in paths):
        return None
    plain(receipt)
    prior = json.loads(receipt.read_bytes())
    require(digest(archive) == prior["archive"], "existing archive needs review")
    check_folder(folder, prior["files"])
    return prior


def check_proof(platform, source, paths, revision, proof):
    folder, archive, _ = paths
    require(proof and proof["revision"] == revision, "build was not made from this revision")
    files = proof["files"]
    help_files = support(platform, revision)
    require(set(files) == set(runtime(platform, source).values()) | set(help_files),
            "unapproved distribution members")
    for relative, name in help_files.items():
        require(files[relative] == hashlib.sha256(source[name]).hexdigest(), "modified help or launcher")
    check_archive(platform, archive, files)
    if platform == "linux":
        require(all(os.access(folder / name, os.X_OK) for name in EXECUTABLES), "launcher is not executable")
    return proof["archive"]


def verify(platform, source, paths, revision):
    return check_proof(platform, source, paths, revision, check_existing(paths))


def install(platform, paths, fresh, package, files, revision):
    folder, archive, receipt = paths
    prior = check_existing(paths)
    checksum = digest(package)
    proof = {"revision": revision, "archive": checksum, "files": files}
    if prior is None:
        require(not any(os.path.lexists(p) for p in paths), "destination changed")
        fresh.rename(folder)
    else:
        if prior["revision"] in LEGACY_REVISIONS and revision not in LEGACY_REVISIONS:
            # Only a verified two-screenshot distribution can gain this one file.
            # Claim it exclusively before updating any existing file. A new local
            # file or link created since inspection must survive untouched.
            addition = f"app/{QUICK_EDIT}"
            old = prior["revision"]
            require(addition not in prior["files"] and prior["files"].keys() | {addition} == files.keys(),
                    "old layout must be preserved separately")
            check_proof(platform, snapshot(old), paths, old, prior)
            require(digest(fresh / addition) == files[addition], "new screenshot changed")
            with (fresh / addition).open("rb") as source, (folder / addition).open("xb") as target:
                shutil.copyfileobj(source, target)
            require(digest(folder / addition) == files[addition], "screenshot changed during installation")
        else:
            require(prior["files"].keys() == files.keys(), "old layout must be preserved separately")
        # Replace only the exact approved files. Do not delete any directory.
        for name, previous in prior["files"].items():
            target = folder / name
            require(digest(target) == previous, "existing file changed")
            if files[name] != previous:
                (fresh / name).replace(target)
        require(digest(archive) == prior["archive"], "archive changed")
    package.replace(archive)
    with tempfile.NamedTemporaryFile(dir=receipt.parent, delete=False) as tmp:
        tmp.write(json.dumps(proof, sort_keys=True).encode())
    Path(tmp.name).replace(receipt)


def main(args):
    require(len(args) == 2 and args[0] in ("build", "verify", "test-index"), "invalid command")
    command, platform = args
    require((platform == "windows" and sys.platform == "win32") or
            (platform == "linux" and sys.platform == "linux"), "use the native platform")
    os.chdir(ROOT)
    revision = git("rev-parse", "--verify", "HEAD").decode().strip()
    history(revision)
    source = snapshot(None if command == "test-index" else revision)
    if command == "test-index":
        # Validate candidate changes before committing. No deliverable leaves the sandbox.
        with tempfile.TemporaryDirectory() as temp:
            work = Path(temp)
            result = compile_app(platform, source, work)
            files = assemble(platform, source, result, work / APP)
            write_archive(platform, work / APP, work / "candidate", files)
        print("Verified disposable candidate.")
        return
    paths = destinations(ROOT, platform)
    if command == "build":
        check_existing(paths)
        with tempfile.TemporaryDirectory() as temp, tempfile.TemporaryDirectory(dir=ROOT / "dist") as stage:
            result = compile_app(platform, source, Path(temp))
            folder, package = Path(stage) / APP, Path(stage) / "package"
            files = assemble(platform, source, result, folder)
            write_archive(platform, folder, package, files)
            require(git("rev-parse", "HEAD").decode().strip() == revision, "revision changed")
            install(platform, paths, folder, package, files, revision)
    print(f"Verified {platform} {revision} SHA-256 {verify(platform, source, paths, revision)}")


if __name__ == "__main__":
    try:
        main(sys.argv[1:])
    except (ValueError, KeyError, OSError, TypeError, subprocess.SubprocessError):
        sys.exit("Build stopped. Check the reviewed Git snapshot, SDK and inventory. Preserve existing output and check for unexpected files or missing receipts.")
