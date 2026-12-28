"""Run only in the disposable Actions workspace. Never upload a directory."""
from datetime import date
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile

sys.path.insert(0, str(Path(__file__).resolve().parent))
import build
from privacy import git, history, require, snapshot

REPO = "JramJAM/APImagen"
API = "repos/" + REPO + "/"
PLATFORM = "windows" if sys.platform == "win32" else "linux"


def gh(*args):
    return subprocess.check_output(["gh", *args], stderr=subprocess.DEVNULL)


def api(endpoint):
    return json.loads(gh("api", endpoint))


def updates():
    for path in (".github/workflows/verify.yml", ".github/check/action.yml"):
        pins = re.findall(r"uses: (actions/[a-z-]+)@([0-9a-f]{40})", Path(path).read_text())
        for action, pin in sorted(set(pins)):
            repo = "repos/" + action + "/"
            latest = api(repo + "releases/latest")["tag_name"]
            require(re.fullmatch(r"v[0-9.]+", latest), "unexpected version")
            status = "current" if api(repo + "commits/" + latest)["sha"] == pin else "review update"
            print(action, latest, status)


def verified():
    revision = git("rev-parse", "HEAD").decode().strip()
    paths = build.destinations(build.ROOT, PLATFORM)
    checksum = build.verify(PLATFORM, snapshot(revision), paths, revision)
    return paths[1], checksum, build.check_existing(paths)["files"]


def smoke():
    archive, _, files = verified()
    with tempfile.TemporaryDirectory() as temp:
        if PLATFORM == "windows":
            shutil.unpack_archive(archive, temp)
        else:
            shutil.unpack_archive(archive, temp, filter="data")
        root = Path(temp) / build.APP
        build.check_folder(root, files)
        command = ([root / (build.APP + ".exe")] if PLATFORM == "windows"
                   else ["xvfb-run", "-a", root / build.APP])
        subprocess.run([*command, "--check-install"], cwd=temp, timeout=90, check=True)


def check_tag(tag, revision):
    require(re.fullmatch(r"[0-9]{8}", tag) and date.fromisoformat(tag), "invalid date")
    repo = api(API.rstrip("/"))
    require(repo["id"] == 1511033840 and repo["visibility"] == "public" and
            repo["private"] is False, "unverified repository")
    ref = "refs/tags/" + tag
    require(os.environ["GITHUB_REF"] == ref and os.environ["GITHUB_EVENT_NAME"] == "push"
            and git("rev-parse", ref + "^{commit}").decode().strip() == revision
            and api(API + "git/ref/tags/" + tag)["object"]["sha"] ==
            git("rev-parse", ref).decode().strip(), "tag changed")
    git("merge-base", "--is-ancestor", revision, "origin/main")
    history(ref)


def find_release(tag):
    pages = json.loads(gh("api", "--paginate", "--slurp", API + "releases?per_page=100"))
    matches = [r for page in pages for r in page if r["tag_name"] == tag]
    require(len(matches) <= 1, "ambiguous release")
    return matches[0] if matches else None


def verify_downloads(release, expected):
    assets = release["assets"]
    require(len(assets) == len(expected) and {a["name"] for a in assets} == expected.keys(),
            "unexpected release inventory")
    for asset in assets:
        checksum = expected[asset["name"]]
        require(asset["state"] == "uploaded" and asset["digest"] == "sha256:" + checksum,
                "asset mismatch")
        with tempfile.TemporaryFile() as stream:
            subprocess.run(["gh", "api", "-H", "Accept: application/octet-stream",
                            API + "releases/assets/" + str(int(asset["id"]))],
                           stdout=stream, stderr=subprocess.DEVNULL, check=True)
            stream.seek(0)
            require(hashlib.file_digest(stream, "sha256").hexdigest() == checksum, "download mismatch")


def release(stage):
    require(stage == (PLATFORM == "linux"), "wrong platform")
    tag = os.environ["GITHUB_REF_NAME"]
    revision = git("rev-parse", "HEAD").decode().strip()
    check_tag(tag, revision)
    archive, checksum, _ = verified()
    linux = f"JAM.APImagen-Linux-{tag}.tar.gz"
    windows = f"JAM.APImagen-Windows-{tag}.zip"
    name = linux if stage else windows
    marker = "Verified build from " + revision
    draft = find_release(tag)
    if stage and draft is None:
        gh("release", "create", tag, "--verify-tag", "--draft", "--title", tag, "--notes", marker)
        draft = find_release(tag)
    require(draft and draft["draft"] and draft["name"] == tag and draft["body"] == marker
            and not draft["prerelease"], "review existing release")
    expected = {} if stage else {linux: os.environ["LINUX_SHA"]}
    verify_downloads(draft, expected)
    with tempfile.TemporaryDirectory() as temp:
        copy = Path(temp) / name
        shutil.copyfile(archive, copy)
        require(build.digest(copy) == checksum, "transfer mismatch")
        gh("release", "upload", tag, str(copy))
    expected[name] = checksum
    endpoint = API + "releases/" + str(int(draft["id"]))
    uploaded = api(endpoint)
    require(uploaded["draft"] and uploaded["tag_name"] == tag, "draft changed")
    verify_downloads(uploaded, expected)
    if stage:
        with open(os.environ["GITHUB_OUTPUT"], "a", encoding="ascii") as output:
            print("checksum=" + checksum, file=output)
        return
    check_tag(tag, revision)
    notes = marker + "\n\nSHA-256\n\n" + "\n".join(f"    {v}  {k}" for k, v in expected.items())
    gh("api", "--method", "PATCH", endpoint, "-F", "draft=false", "-f", "body=" + notes)
    public = api(API + "releases/tags/" + tag)
    require(public["id"] == draft["id"] and not public["draft"], "publication mismatch")
    verify_downloads(public, expected)


if __name__ == "__main__":
    try:
        require(os.getenv("GITHUB_ACTIONS") == "true" and os.getenv("GITHUB_REPOSITORY") == REPO,
                "use Actions")
        {"updates": updates, "smoke": smoke, "stage": lambda: release(True),
         "publish": lambda: release(False)}[sys.argv[1]]()
    except Exception:
        sys.exit("Automation stopped. Review the verified inputs and any existing draft before retrying.")
