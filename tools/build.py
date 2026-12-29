"""Build one platform from verified Git objects. Nothing in a previous output is an input."""
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import stat
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[1]
sys.path.append(str(ROOT / "tools"))
from portable import ROOT as APP, EXECUTABLES, check_archive, check_folder, write_archive
from privacy import THEMES, approved_images, git, history, require, snapshot

MANUAL = ("LICENSE", "README.md", "THIRD-PARTY-NOTICES.txt", "docs/DEVELOPMENT.md",
          "docs/screenshots/workspace.png", "docs/screenshots/saved-edit.png",
          "docs/screenshots/quick-edit.png", "docs/screenshots/themes.png",
          "docs/screenshots/queue.png", "docs/screenshots/rotation.png")
LAUNCHER = "packaging/linux/launch.sh"
# Sorted, LF-separated DLL names in the reviewed .NET 10 ASP.NET Core runtime.
# An upgrade may add this complete set, never a subset or an unrelated file.
WEB_RUNTIME = "4aaa8b9d43ce36bc841ba31d3fb42ff05be84e50787e4e58809e1f629e9ce64c"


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


def support(platform, revision=None, *, themes=False):
    pins = approved_images(revision)
    files = {f"app/{name}": name for name in MANUAL if not name.endswith(".png") or name in pins}
    if themes:
        files["app/" + THEMES] = THEMES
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


def assemble(platform, source, publish, folder, revision=None):
    binaries = runtime(platform, source)
    # These two optional vendor symbols can be emitted beside the Windows executable.
    # They are never copied.
    symbols = {"libHarfBuzzSharp.pdb", "libSkiaSharp.pdb"} if platform == "windows" else set()
    plain(publish, directory=True)
    actual = {p.name for p in publish.iterdir()}
    if THEMES in source:
        require("assets" in actual, "missing default theme collection")
        check_folder(publish / "assets", {Path(THEMES).name: hashlib.sha256(source[THEMES]).hexdigest()})
        actual.remove("assets")
    require(actual - symbols == binaries.keys(), "unexpected publish contents")
    folder.mkdir()
    expected = {}
    for filename, relative in binaries.items():
        src, dest = publish / filename, folder / relative
        expected[relative] = digest(src)
        dest.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(src, dest)
    for relative, name in support(platform, revision, themes=THEMES in source).items():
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


def receipt_bytes(proof):
    return json.dumps(proof, sort_keys=True).encode()


def check_existing(paths):
    # A prior distribution may now contain user files. Never clean it or adopt its contents.
    folder, archive, receipt = paths
    if not any(os.path.lexists(p) for p in paths):
        return None
    plain(receipt)
    data = receipt.read_bytes()
    prior = json.loads(data)
    require(isinstance(prior, dict) and prior.keys() == {"revision", "archive", "files"}
            and re.fullmatch("[0-9a-f]{40}", prior["revision"]) and data == receipt_bytes(prior),
            "unexpected build receipt")
    require(digest(archive) == prior["archive"], "existing archive needs review")
    check_folder(folder, prior["files"])
    return prior


def check_proof(platform, source, paths, revision, proof):
    folder, archive, _ = paths
    require(proof and proof["revision"] == revision, "build was not made from this revision")
    files = proof["files"]
    help_files = support(platform, revision, themes=THEMES in source)
    require(set(files) == set(runtime(platform, source).values()) | set(help_files),
            "unapproved distribution members")
    for relative, name in help_files.items():
        require(files[relative] == hashlib.sha256(source[name]).hexdigest(), "modified support file or launcher")
    check_archive(platform, archive, files)
    if platform == "linux":
        require(all(os.access(folder / name, os.X_OK) for name in EXECUTABLES), "launcher is not executable")
    return proof["archive"]


def verify(platform, source, paths, revision):
    return check_proof(platform, source, paths, revision, check_existing(paths))


def move_new(source, target):
    # Linux rename replaces existing files, and WSL mounted drives may not
    # support RENAME_NOREPLACE. Link exclusively, then drop the original name.
    plain(source)
    if os.name == "nt":
        source.rename(target)
    else:
        os.link(source, target, follow_symlinks=False)
        require(os.path.samestat(source.lstat(), target.lstat()), "file changed during move")
        source.unlink()


def replace_verified(source, target, previous):
    if previous is None:
        move_new(source, target)
        return
    require(digest(target) == previous, "existing file changed")
    # Move the old file aside first, then inspect the bytes actually moved.
    # A racing writer cannot be overwritten. Preserve any disputed backup.
    backup = Path(tempfile.mkdtemp(dir=target.parent)) / "prior"
    try:
        move_new(target, backup)
        try:
            require(digest(backup) == previous, "existing file changed")
            move_new(source, target)
        except BaseException:
            move_new(backup, target)
            raise
        require(digest(backup) == previous, "backup changed")
        backup.unlink()
    finally:
        if not os.path.lexists(backup):
            backup.parent.rmdir()


def install(platform, paths, fresh, package, files, revision, source, prior):
    folder, archive, receipt = paths
    checksum = digest(package)
    proof = {"revision": revision, "archive": checksum, "files": files}
    check_folder(fresh, files)
    check_proof(platform, source, (fresh, package, None), revision, proof)
    if prior is not None:
        old = prior["revision"]
        # Verify the previous inventory before allowing any exclusive additions.
        additions = (support(platform, revision, themes=THEMES in source).keys()
                     - support(platform, old, themes="app/" + THEMES in prior["files"]).keys())
        if platform == "linux":
            wayland = {"app/Avalonia.Wayland.dll", "app/NWayland.dll"}
            if wayland <= files.keys() and wayland.isdisjoint(prior["files"]):
                additions |= wayland
            extra = files.keys() - prior["files"].keys() - additions
            inventory = "\n".join(sorted(name.removeprefix("app/") for name in extra))
            if all(name.startswith("app/") for name in extra) and hashlib.sha256(inventory.encode()).hexdigest() == WEB_RUNTIME:
                additions |= extra
        require(prior["files"].keys() | additions == files.keys(), "old layout must be preserved separately")
        check_proof(platform, snapshot(old), paths, old, prior)
    require(check_existing(paths) == prior, "destination changed during build")
    if prior is None:
        folder.mkdir()
        for name in ("app", "app/docs", "app/docs/screenshots"):
            (folder / name).mkdir()
        if THEMES in source:
            (folder / "app/assets").mkdir()
        for name in files:
            move_new(fresh / name, folder / name)
        check_folder(folder, files)
    else:
        claimed = []
        assets = folder / "app/assets"
        adding_assets = "app/" + THEMES in additions
        if adding_assets:
            assets.mkdir()
        try:
            for name in sorted(additions):
                move_new(fresh / name, folder / name)
                claimed.append(name)
            check_folder(folder, prior["files"] | {k: files[k] for k in additions})
        except BaseException:
            for name in reversed(claimed):
                if digest(folder / name) == files[name]:
                    move_new(folder / name, fresh / name)
            if adding_assets:
                # Remove only our new directory, and only while still empty.
                try:
                    assets.rmdir()
                except OSError:
                    pass
            raise
        # Replace only the exact approved files. Do not delete any directory.
        for name, previous in prior["files"].items():
            if files[name] != previous:
                replace_verified(fresh / name, folder / name, previous)
        check_folder(folder, files)
    replace_verified(package, archive, prior["archive"] if prior else None)
    with tempfile.NamedTemporaryFile(dir=receipt.parent, delete=False) as tmp:
        tmp.write(receipt_bytes(proof))
    previous = hashlib.sha256(receipt_bytes(prior)).hexdigest() if prior else None
    replace_verified(Path(tmp.name), receipt, previous)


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
        prior = check_existing(paths)
        with tempfile.TemporaryDirectory() as temp, tempfile.TemporaryDirectory(dir=ROOT / "dist") as stage:
            result = compile_app(platform, source, Path(temp))
            folder, package = Path(stage) / APP, Path(stage) / "package"
            files = assemble(platform, source, result, folder)
            write_archive(platform, folder, package, files)
            require(git("rev-parse", "HEAD").decode().strip() == revision, "revision changed")
            install(platform, paths, folder, package, files, revision, source, prior)
    print(f"Verified {platform} {revision} SHA-256 {verify(platform, source, paths, revision)}")


if __name__ == "__main__":
    try:
        main(sys.argv[1:])
    except (ValueError, KeyError, OSError, TypeError, subprocess.SubprocessError):
        sys.exit("Build stopped. Check the reviewed Git snapshot, SDK and inventory. Preserve existing output and check for unexpected files or missing receipts.")
