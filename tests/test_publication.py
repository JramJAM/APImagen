"""Exercise the publication guard offline in disposable repositories."""

import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from urllib.parse import quote

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "tools"))
from privacy import (BATCH_IMAGES, BATCH_REVISION, DECEMBER_26_IMAGES, DECEMBER_26_REVISIONS,
                     FIRST_MANUAL_IMAGES, FIRST_MANUAL_REVISIONS,
                     IMAGES, LEGACY_IMAGES, LEGACY_REVISIONS,
                     QUEUE_IMAGES, QUEUE_REVISION, QUICK_EDIT_IMAGES, QUICK_EDIT_REVISION,
                     ROTATION_IMAGES, ROTATION_REVISION, THEMES, THEMES_SHA256, approved_images, manifest_paths)

MANIFEST = "packaging/publication.sha256"
PRIVATE_NAME = "synthetic-private-filename"
PRIVATE_DATA = b"synthetic-private-contents"
QUEUE_FILES = ("queue.json", "JAM APImagen/locks.dat", "src/jobs.json",
               "rotation.json", "JAM APImagen/rotation.dat", "docs/screenshots/rotation.json",
               f".cache/{PRIVATE_NAME}.png", "docs/screenshots/selection.json",
               "assets/unsaved-response.bin")


class ImageApprovalTests(unittest.TestCase):
    def test_default_themes_are_pinned_separately_from_user_collections(self):
        data = (ROOT / THEMES).read_bytes()
        self.assertEqual(hashlib.sha256(data).hexdigest(), THEMES_SHA256)
        collection = json.loads(data)
        self.assertEqual(collection["Source"], "https://github.com/JramJAM")
        themes = {item["id"]: item for item in collection["themes"]}
        self.assertEqual(len(themes), 26)
        self.assertEqual(len(collection["themes"]), len(themes))
        for theme in themes.values():
            other = themes[theme["pairedThemeId"]]
            self.assertEqual(other["pairedThemeId"], theme["id"])
            self.assertEqual({theme["appearance"], other["appearance"]}, {"light", "dark"})
        manifest_paths(self.manifest(IMAGES | {THEMES: THEMES_SHA256}))
        for name, digest in ((THEMES, hashlib.sha256(PRIVATE_DATA).hexdigest()),
                             ("assets/JAM themes.json", THEMES_SHA256),
                             ("assets/themes.json", THEMES_SHA256)):
            with self.assertRaises(ValueError):
                manifest_paths(self.manifest(IMAGES | {name: digest}))

    def test_browser_resources_have_exact_names(self):
        for name in ("src/index.html", "src/editor.css", "src/editor.js"):
            manifest_paths(self.manifest(IMAGES | {name: "0" * 64}))
        for name in ("src/local.html", "src/themes.css", "src/jobs.js", "src/editor.js.map",
                     "src/session.json", "src/cache/editor.js", "src/editor.JS"):
            with self.assertRaises(ValueError):
                manifest_paths(self.manifest(IMAGES | {name: "0" * 64}))

    @staticmethod
    def manifest(images):
        return "".join(f"{digest}  {name}\n" for name, digest in sorted(images.items())).encode()

    def test_historical_approvals_are_bound_to_exact_commits(self):
        self.assertEqual(len(LEGACY_REVISIONS), 2)
        self.assertEqual(QUICK_EDIT_REVISION, "a1aa9e3e7f3f11eb9dad0c3555671ea17bf1ebd4")
        self.assertEqual(BATCH_REVISION, "dcbeee496878471143986270dbf16b12dd94feb8")
        self.assertEqual(QUEUE_REVISION, "36a1c78e69dffd3931a423c158a7a2e7e52d0a03")
        self.assertEqual(ROTATION_REVISION, "a207037e316b27532f52f968deb285e3ab96c5db")
        self.assertEqual(len(BATCH_IMAGES), 6)
        self.assertEqual(BATCH_IMAGES.keys() | {"docs/screenshots/queue.png"}, QUEUE_IMAGES.keys())
        self.assertEqual(QUEUE_IMAGES.keys() | {"docs/screenshots/rotation.png"}, ROTATION_IMAGES.keys())
        self.assertEqual(len(FIRST_MANUAL_REVISIONS), 7)
        self.assertIn("ce4245071ff9a99d5e39e20fea3618c8defdddaf", FIRST_MANUAL_REVISIONS)
        self.assertEqual(ROTATION_IMAGES.keys(), FIRST_MANUAL_IMAGES.keys())
        self.assertNotEqual(ROTATION_IMAGES, FIRST_MANUAL_IMAGES)
        self.assertEqual(FIRST_MANUAL_IMAGES.keys(), IMAGES.keys())
        self.assertNotEqual(FIRST_MANUAL_IMAGES, IMAGES)
        self.assertEqual(len(DECEMBER_26_REVISIONS), 10)
        self.assertEqual(DECEMBER_26_IMAGES.keys(), IMAGES.keys())
        self.assertNotEqual(DECEMBER_26_IMAGES, IMAGES)
        self.assertEqual(len(IMAGES), 8)
        self.assertIn("docs/screenshots/themes.png", IMAGES)
        current = (None, "f" * 40, "HEAD", QUICK_EDIT_REVISION[:7], BATCH_REVISION[:7],
                   QUEUE_REVISION[:7], ROTATION_REVISION[:7], "20261225", "ce42450")
        for revisions, images in ((LEGACY_REVISIONS, LEGACY_IMAGES),
                                  ((QUICK_EDIT_REVISION,), QUICK_EDIT_IMAGES),
                                  ((BATCH_REVISION,), BATCH_IMAGES),
                                  ((QUEUE_REVISION,), QUEUE_IMAGES),
                                  ((ROTATION_REVISION,), ROTATION_IMAGES),
                                  (FIRST_MANUAL_REVISIONS, FIRST_MANUAL_IMAGES),
                                  (DECEMBER_26_REVISIONS, DECEMBER_26_IMAGES),
                                  (current, IMAGES)):
            for revision in revisions:
                self.assertIs(approved_images(revision), images)
                self.assertEqual(manifest_paths(self.manifest(images), revision=revision), images)
                for other in (LEGACY_IMAGES, QUICK_EDIT_IMAGES, BATCH_IMAGES, QUEUE_IMAGES, ROTATION_IMAGES,
                              FIRST_MANUAL_IMAGES, DECEMBER_26_IMAGES, IMAGES):
                    if images == other:
                        continue
                    with self.assertRaises(ValueError):
                        manifest_paths(self.manifest(other), revision=revision)
                    for name, digest in other.items():
                        if images.get(name) != digest:
                            with self.assertRaises(ValueError):
                                manifest_paths(self.manifest(images | {name: digest}), revision=revision)
                for name in images:
                    altered = images | {name: hashlib.sha256(PRIVATE_DATA).hexdigest()}
                    with self.assertRaises(ValueError):
                        manifest_paths(self.manifest(altered), revision=revision)

    def test_manifest_cannot_approve_private_queue_or_cache_files(self):
        for name in QUEUE_FILES:
            with self.subTest(name=name), self.assertRaises(ValueError):
                manifest_paths(self.manifest(IMAGES | {name: hashlib.sha256(PRIVATE_DATA).hexdigest()}))


class PublicationTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.repo = Path(temporary.name)
        # Never inherit a caller's Git index, repository, hooks or signing config.
        self.env = {k: v for k, v in os.environ.items()
                    if k.upper() in {"PATH", "SYSTEMROOT", "TEMP", "TMP", "PATHEXT", "LANG"}}
        self.env.update(HOME=str(self.repo), GIT_CONFIG_NOSYSTEM="1",
                        GIT_CONFIG_GLOBAL=os.devnull, GIT_TERMINAL_PROMPT="0")
        self.git("init", "--quiet", "--template=", "--initial-branch=main")
        self.git("config", "user.name", "Offline Test")
        self.git("config", "user.email", "test@example.invalid")

        # Also works in a source export with no .git directory. Never walk the
        # checkout or copy additional files that may be next to approved ones.
        manifest_path = ROOT / MANIFEST
        self.assertEqual(manifest_path.resolve(strict=True), manifest_path)
        manifest = manifest_path.read_bytes().replace(b"\r\n", b"\n")
        self.write(MANIFEST, manifest)
        for name, digest in manifest_paths(manifest).items():
            path = ROOT / name
            self.assertTrue(path.is_relative_to(ROOT))
            self.assertEqual(path.resolve(strict=True), path)
            data = path.read_bytes()
            if path.suffix not in (".png", ".ico"):
                data = data.replace(b"\r\n", b"\n")
            self.assertEqual(hashlib.sha256(data).hexdigest(), digest)
            self.write(name, data)
        self.git("add", "--force", "--all")
        self.git("commit", "--quiet", "-m", "Reviewed fixture")

    def write(self, name, data):
        path = self.repo / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(data)

    def git(self, *args):
        return subprocess.run(["git", *args], cwd=self.repo, env=self.env,
                              capture_output=True, check=True).stdout

    def guard(self, *args, allowed, payload=None):
        result = subprocess.run(
            [sys.executable, "-I", "-B", "tools/privacy.py", *args],
            cwd=self.repo, env=self.env, capture_output=True, input=payload)
        output = result.stdout + result.stderr
        self.assertNotIn(PRIVATE_NAME.encode(), output)
        self.assertNotIn(PRIVATE_DATA, output)
        self.assertNotIn(b"Traceback", output)
        self.assertEqual(result.returncode == 0, allowed, output)

    def test_ordinary_add_ignores_private_files_and_stale_builds(self):
        for name in (
            f"docs/screenshots/{PRIVATE_NAME}.png", "Pictures/JAM APImagen/edit.png",
            "assets/source.jpeg", "prompt.txt", "profile.json", ".env.local",
            "JAM APImagen/credential.dat", "JAM APImagen/preferences.dat",
            "JAM APImagen/appearance.dat", "appearance.dat", "assets/themes.json",
            "src/theme.json", f"docs/screenshots/{PRIVATE_NAME}.json",
            "src/extra.cs", ".hidden", "dist/windows/JAM APImagen/app/stale.txt",
            "dist/linux/JAM APImagen/app/stale.png", "build/extra.cs",
            *QUEUE_FILES,
        ):
            self.write(name, PRIVATE_DATA)
        self.git("add", "--all")
        self.assertEqual(self.git("diff", "--cached", "--name-only"), b"")
        self.guard("index", allowed=True)
        self.guard("history", "HEAD", allowed=True)

    def test_guard_blocks_force_added_theme_files_even_with_a_manifest_entry(self):
        original = (self.repo / MANIFEST).read_bytes()
        for name in ("appearance.dat", "JAM APImagen/appearance.dat", f"{PRIVATE_NAME}.json",
                     "assets/themes.json", "src/theme.json", "docs/screenshots/themes.json", THEMES):
            with self.subTest(name=name):
                data = (bytes(range(256)) if name.endswith(".dat") else
                        json.dumps({"name": PRIVATE_NAME, "version": 2}).encode())
                self.write(name, data)
                self.git("add", "--force", "--", name)
                self.guard("index", allowed=False)
                records = manifest_paths(original) | {name: hashlib.sha256(data).hexdigest()}
                self.write(MANIFEST, ImageApprovalTests.manifest(records))
                self.git("add", "--", MANIFEST)
                self.guard("index", allowed=False)
                self.git("restore", "--staged", "--", name, MANIFEST)
                self.write(MANIFEST, original)
        self.guard("index", allowed=True)

    def test_force_added_file_remains_in_history_after_deletion(self):
        name = f"docs/screenshots/{PRIVATE_NAME}.png"
        self.write(name, b"\x89PNG\r\n\x1a\n" + PRIVATE_DATA)
        self.git("add", "--force", "--", name)
        self.guard("index", allowed=False)
        self.git("commit", "--quiet", "-m", "Synthetic unsafe commit")
        self.git("rm", "--quiet", "--", name)
        self.git("commit", "--quiet", "-m", "Remove synthetic file")
        self.guard("index", allowed=True)
        self.guard("history", "HEAD", allowed=False)
        head = self.git("rev-parse", "HEAD").strip()
        self.guard("push", allowed=False, payload=b"refs/heads/main " + head + b" refs/heads/main " + b"0" * 40 + b"\n")

    def test_secret_like_message_and_opaque_profile_are_blocked(self):
        self.write("message.txt", b"Bearer " + PRIVATE_DATA * 2)
        self.guard("message", "message.txt", allowed=False)
        self.write("credential.dat", bytes(range(256)))
        self.git("add", "--force", "--", "credential.dat")
        self.guard("index", allowed=False)

    def test_destination_forms_in_messages_never_echo_folder_names(self):
        slash = chr(92)
        drive = "Z:" + slash + PRIVATE_NAME
        settings = json.dumps({"Folder": PRIVATE_NAME})
        for value in (
            drive, drive.replace(slash, "/"), quote(drive, safe=""),
            slash * 2 + "fixture" + slash + PRIVATE_NAME,
            slash * 2 + "?" + slash + drive, "%USERPROFILE%" + slash + PRIVATE_NAME,
            "file:" + "///" + PRIVATE_NAME, "~" + "/" + PRIVATE_NAME, "$HOME" + "/" + PRIVATE_NAME,
            *("/" + prefix + "/" + PRIVATE_NAME for prefix in ("home", "mnt/z", "media", "run/media", "srv", "example")),
            "…" + slash + PRIVATE_NAME, "..." + "/" + PRIVATE_NAME,
            settings, json.dumps(settings), "Save to" + ": " + PRIVATE_NAME,
            "output_folder" + "=" + PRIVATE_NAME, "Folder" + ": " + PRIVATE_NAME,
        ):
            self.write("message.txt", value.encode())
            self.guard("message", "message.txt", allowed=False)
        self.write("message.txt", b"Keep the chosen save folder private")
        self.guard("message", "message.txt", allowed=True)

    def test_folder_only_leaks_are_blocked_even_after_reverting(self):
        # A bare name requires exact reviewed bytes. A labelled preference must
        # also fail the content check if someone mistakenly updates its pin.
        name = "README.md"
        original = (self.repo / name).read_bytes()
        self.write(name, original + PRIVATE_NAME.encode())
        self.git("add", "--", name)
        self.guard("index", allowed=False)
        data = original + json.dumps({"Folder": PRIVATE_NAME}).encode() + b"\n"
        self.write(name, data)
        pins = (self.repo / MANIFEST).read_bytes()
        self.write(MANIFEST, pins.replace(hashlib.sha256(original).hexdigest().encode(),
                                          hashlib.sha256(data).hexdigest().encode()))
        self.git("add", "--", name, MANIFEST)
        self.guard("index", allowed=False)
        self.git("commit", "--quiet", "-m", "Synthetic folder-only fixture")
        self.git("restore", "--source=HEAD^", "--staged", "--worktree", "--", name, MANIFEST)
        self.git("commit", "--quiet", "-m", "Restore reviewed files")
        self.guard("index", allowed=True)
        self.guard("history", "HEAD", allowed=False)

    def test_guard_reads_staged_blobs_even_after_worktree_is_restored(self):
        for name in ("docs/screenshots/workspace.png", "docs/screenshots/saved-edit.png",
                     "docs/screenshots/quick-edit.png", "docs/screenshots/themes.png",
                     "docs/screenshots/queue.png", "docs/screenshots/rotation.png",
                     "src/Program.cs", "README.md"):
            with self.subTest(name=name):
                path = self.repo / name
                original = path.read_bytes()
                path.write_bytes(original + PRIVATE_DATA)
                self.git("add", "--", name)
                path.write_bytes(original)
                self.guard("index", allowed=False)
                self.git("restore", "--staged", "--", name)
        self.guard("index", allowed=True)


if __name__ == "__main__":
    unittest.main()
