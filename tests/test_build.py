"""Exercise both packaging paths with dummy executables and invented local data."""
import hashlib
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "tools"))
import build
from portable import write_archive
from privacy import BATCH_REVISION, LEGACY_REVISIONS, QUEUE_REVISION, QUICK_EDIT_REVISION

REVIEWED = "e" * 40
BEFORE_THEMES = "d" * 40
QUICK_EDIT = "app/docs/screenshots/quick-edit.png"
THEMES = "app/docs/screenshots/themes.png"
QUEUE = "app/docs/screenshots/queue.png"
ROTATION = "app/docs/screenshots/rotation.png"
ADDED_IMAGES = (QUICK_EDIT, THEMES, QUEUE, ROTATION)


class BuildPrivacyTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name)
        self.source = {name: b"approved example" for name in build.MANUAL}
        self.source.update({
            build.THEMES: b"synthetic default collection",
            build.LAUNCHER: b"#!/bin/sh\n",
            "packaging/linux/runtime-files.txt": b"JAM APImagen\nJAM APImagen.dll\ncreatedump\n",
            "src/Program.cs": b"// fixture", "assets/APImagen.png": b"demo",
            "tests/test_build.py": b"not for distribution",
        })

    @staticmethod
    def private(path):
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(b"synthetic private data")

    def publish(self, platform, *, themes=True):
        publish = self.root / platform / "new"
        publish.mkdir(parents=True)
        for name in build.runtime(platform, self.source):
            (publish / name).write_bytes(b"offline binary fixture")
        if themes:
            (publish / "assets").mkdir()
            (publish / build.THEMES).write_bytes(self.source[build.THEMES])
        return publish

    def test_export_is_closed_to_ambient_resources(self):
        for name in ("src/local.resx", "src/secret.cs", "src/Personal.axaml", "assets/source.png",
                     "src/appearance.dat", "assets/themes.json",
                     "docs/screenshots/local.png", "Directory.Build.targets", "build/old/image.jpg"):
            self.private(self.root / name)
        isolated = self.root / "isolated"
        build.export(self.source, isolated)
        written = {p.relative_to(isolated).as_posix() for p in isolated.rglob("*") if p.is_file()}
        self.assertEqual(written, {"src/Program.cs", "assets/APImagen.png", build.THEMES, "LICENSE"})

    def test_published_collection_must_match_and_be_alone(self):
        for platform in ("windows", "linux"):
            publish = self.publish(platform)
            target = publish / build.THEMES
            dest = publish.parent / "output"
            extra = target.parent / "synthetic-private"
            extra.mkdir()
            with self.assertRaises(ValueError):
                build.assemble(platform, self.source, publish, dest)
            extra.rmdir()
            self.private(target)
            with self.assertRaises(ValueError):
                build.assemble(platform, self.source, publish, dest)
            self.assertEqual(target.read_bytes(), b"synthetic private data")
            target.unlink()
            with self.assertRaises(ValueError):
                build.assemble(platform, self.source, publish, dest)
            self.assertFalse(dest.exists())

    def test_unexpected_publish_files_never_enter_packages(self):
        for platform in ("windows", "linux"):
            publish = self.publish(platform)
            for name in ("settings.dat", "source.png", "private.dll", "user.resx", "secret.cs", "stale.jpg",
                         "appearance.dat", "themes.json", "rotation.dat"):
                extra = publish / name
                self.private(extra)
                dest = self.root / "output"
                with self.assertRaises(ValueError):
                    build.assemble(platform, self.source, publish, dest)
                self.assertFalse(dest.exists())
                self.assertTrue(extra.exists())
                extra.unlink()

    def test_distributions_preserve_unexpected_data_and_reject_mutations(self):
        for platform in ("windows", "linux"):
            publish = self.publish(platform)
            paths = build.destinations(self.root, platform)
            output, archive, receipt = paths
            fresh = publish.parent / "clean"
            package = publish.parent / "archive"
            files = build.assemble(platform, self.source, publish, fresh)
            write_archive(platform, fresh, package, files)
            build.install(platform, paths, fresh, package, files, REVIEWED, self.source, None)
            expected = hashlib.sha256(archive.read_bytes()).hexdigest()
            self.assertEqual(build.verify(platform, self.source, paths, REVIEWED), expected)
            seed = output / "app" / build.THEMES
            self.assertEqual(seed.read_bytes(), self.source[build.THEMES])
            self.private(seed)
            with self.assertRaises(ValueError):
                build.verify(platform, self.source, paths, REVIEWED)
            seed.write_bytes(self.source[build.THEMES])
            with self.assertRaises(ValueError):
                build.verify(platform, self.source, paths, "other-commit")
            # Even an empty subfolder can reveal the chosen destination.
            empty = output / "app" / "synthetic-private-destination"
            empty.mkdir()
            with self.assertRaises(ValueError) as error:
                build.check_existing(paths)
            self.assertNotIn(empty.name, str(error.exception))
            self.assertTrue(empty.is_dir())
            empty.rmdir()
            manual = output / "app/README.md"
            manual.write_bytes(self.source["README.md"] + empty.name.encode())
            with self.assertRaises(ValueError):
                build.verify(platform, self.source, paths, REVIEWED)
            manual.write_bytes(self.source["README.md"])
            for name in ("app/credential.dat", "app/preferences.dat", "app/docs/screenshots/extra.png",
                         "app/appearance.dat", "app/themes.json", "app/rotation.json",
                         "app/input.jpeg", "app/private-edit.png", "prompt.txt"):
                extra = output / name
                self.private(extra)
                with self.assertRaises(ValueError):
                    build.check_existing(paths)
                self.assertEqual(extra.read_bytes(), b"synthetic private data")
                extra.unlink()
            image = output / "app/docs/screenshots/workspace.png"
            self.private(image)
            with self.assertRaises(ValueError):
                build.verify(platform, self.source, paths, REVIEWED)
            self.assertEqual(image.read_bytes(), b"synthetic private data")
            self.assertEqual(hashlib.sha256(archive.read_bytes()).hexdigest(), expected)
            receipt.unlink()
            with self.assertRaises(OSError):
                build.check_existing(paths)

    def prepare_upgrade(self, platform, old):
        publish = self.publish(platform, themes=False)
        paths = build.destinations(self.root, platform)
        fresh = publish.parent / "clean"
        package = publish.parent / "archive"
        legacy = dict(self.source)
        del legacy[build.THEMES]
        for name in ADDED_IMAGES:
            if name not in build.support(platform, old):
                del legacy[name.removeprefix("app/")]
            else:
                legacy[name.removeprefix("app/")] = b"legacy screenshot"
        legacy["README.md"] = b"legacy offline manual"
        legacy["docs/screenshots/workspace.png"] = b"legacy workspace"
        files = build.assemble(platform, legacy, publish, fresh, old)
        write_archive(platform, fresh, package, files)
        build.install(platform, paths, fresh, package, files, old, legacy, None)
        build.verify(platform, legacy, paths, old)
        prior = build.check_existing(paths)
        expected = set() if old in LEGACY_REVISIONS else {QUICK_EDIT}
        if old in (BATCH_REVISION, QUEUE_REVISION):
            expected.add(THEMES)
        if old == QUEUE_REVISION:
            expected.add(QUEUE)
        if old == BEFORE_THEMES:
            expected = set(ADDED_IMAGES)
        self.assertEqual(prior["files"].keys() & set(ADDED_IMAGES), expected)
        fresh = publish.parent / "upgrade"
        (publish / "assets").mkdir()
        (publish / build.THEMES).write_bytes(self.source[build.THEMES])
        files = build.assemble(platform, self.source, publish, fresh)
        write_archive(platform, fresh, package, files)
        return legacy, (platform, paths, fresh, package, files, REVIEWED, self.source, prior)

    def test_upgrade_two_screenshot_distributions(self):
        for platform, old in zip(("windows", "linux"), sorted(LEGACY_REVISIONS), strict=True):
            self.check_upgrade(platform, old)

    def test_upgrade_adds_only_default_collection_and_preserves_collisions(self):
        for platform in ("windows", "linux"):
            legacy, args = self.prepare_upgrade(platform, BEFORE_THEMES)
            _, paths, _, _, _, revision, source, _ = args
            target = paths[0] / "app" / build.THEMES
            with patch.object(build, "snapshot", return_value=legacy):
                self.private(target)
                with self.assertRaises(ValueError):
                    build.install(*args)
                self.assertEqual(target.read_bytes(), b"synthetic private data")
                target.unlink()
                with self.assertRaises(ValueError):
                    build.install(*args)
                target.parent.rmdir()
                build.install(*args)
                build.verify(platform, source, paths, revision)
                self.assertEqual(target.read_bytes(), source[build.THEMES])

    def test_upgrade_three_screenshot_distributions(self):
        for platform in ("windows", "linux"):
            self.check_upgrade(platform, QUICK_EDIT_REVISION)

    def test_upgrade_four_screenshot_distributions(self):
        for platform in ("windows", "linux"):
            self.check_upgrade(platform, BATCH_REVISION)

    def test_upgrade_five_screenshot_distributions(self):
        for platform in ("windows", "linux"):
            self.check_upgrade(platform, QUEUE_REVISION)

    def test_linux_wayland_upgrade(self):
        legacy, args = self.prepare_upgrade("linux", QUEUE_REVISION)
        platform, paths, _, _, _, revision, source, prior = args
        publish = self.root / platform / "new"
        fresh = publish.parent / "wayland"
        inventory = "packaging/linux/runtime-files.txt"
        names = legacy[inventory].splitlines()
        with patch.object(build, "snapshot", return_value=legacy):
            for name in ("Avalonia.Wayland.dll", "NWayland.dll"):
                names.append(name.encode())
                source[inventory] = b"\n".join(sorted(names)) + b"\n"
                (publish / name).write_bytes(b"vendor fixture")
                candidate = fresh / name
                package = fresh / (name + ".tar.gz")
                candidate.parent.mkdir(exist_ok=True)
                files = build.assemble(platform, source, publish, candidate)
                write_archive(platform, candidate, package, files)
                upgrade = (platform, paths, candidate, package, files, revision, source, prior)
                if name == "Avalonia.Wayland.dll":
                    with self.assertRaises(ValueError):
                        build.install(*upgrade)
                    build.verify(platform, legacy, paths, QUEUE_REVISION)
            collision = paths[0] / "app/NWayland.dll"
            self.private(collision)
            with self.assertRaises(ValueError):
                build.install(*upgrade)
            self.assertEqual(collision.read_bytes(), b"synthetic private data")
            collision.unlink()
            build.install(*upgrade)
            build.verify(platform, source, paths, revision)

    def test_browser_runtime_upgrade_is_exact_and_preserves_collisions(self):
        legacy, args = self.prepare_upgrade("linux", QUEUE_REVISION)
        platform, paths, _, _, _, revision, source, prior = args
        publish = self.root / platform / "new"
        inventory = "packaging/linux/runtime-files.txt"
        names = legacy[inventory].splitlines()
        required = ["WebA.dll", "WebB.dll"]
        fingerprint = hashlib.sha256("\n".join(required).encode()).hexdigest()
        with patch.object(build, "snapshot", return_value=legacy), patch.object(build, "WEB_RUNTIME", fingerprint):
            for name in required:
                names.append(name.encode())
                source[inventory] = b"\n".join(sorted(names)) + b"\n"
                (publish / name).write_bytes(b"vendor fixture")
                candidate = publish.parent / name
                package = publish.parent / (name + ".tar.gz")
                files = build.assemble(platform, source, publish, candidate)
                write_archive(platform, candidate, package, files)
                upgrade = (platform, paths, candidate, package, files, revision, source, prior)
                if name == required[0]:
                    with self.assertRaises(ValueError):
                        build.install(*upgrade)
                    build.verify(platform, legacy, paths, QUEUE_REVISION)
            collision = paths[0] / "app" / required[1]
            self.private(collision)
            with self.assertRaises(ValueError):
                build.install(*upgrade)
            self.assertEqual(collision.read_bytes(), b"synthetic private data")
            collision.unlink()
            build.install(*upgrade)
            build.verify(platform, source, paths, revision)

    def check_upgrade(self, platform, old):
        with self.subTest(platform=platform, old=old):
            legacy, args = self.prepare_upgrade(platform, old)
            _, paths, fresh, package, files, revision, source, prior = args
            output, archive, receipt = paths
            addition = output / {QUEUE_REVISION: ROTATION, BATCH_REVISION: QUEUE}.get(old, THEMES)
            backup = receipt.read_bytes(), build.digest(archive)
            with patch.object(build, "snapshot", return_value=legacy):
                empty = output / "app" / "synthetic-private-destination"
                empty.mkdir()
                with self.assertRaises(ValueError):
                    build.install(*args)
                self.assertTrue(empty.is_dir())
                empty.rmdir()
                receipt.write_bytes(backup[0] + b" ")
                with self.assertRaises(ValueError):
                    build.install(*args)
                self.assertEqual(receipt.read_bytes(), backup[0] + b" ")
                receipt.write_bytes(backup[0])
                link = self.root / (platform + "-other")
                link.hardlink_to(output / "app/README.md")
                with self.assertRaises(ValueError):
                    build.install(*args)
                self.assertEqual(link.read_bytes(), legacy["README.md"])
                link.unlink()
            with patch.object(build, "snapshot", return_value=legacy) as read:
                for bad in (files | {"app/extra.png": "0" * 64},
                            {k: v for k, v in files.items() if k != "app/LICENSE"}):
                    with self.assertRaises(ValueError):
                        build.install(platform, paths, fresh, package, bad, revision, source, prior)
                read.assert_not_called()
            # A receipt alone cannot approve an unrelated manual.
            with patch.object(build, "snapshot", return_value=self.source), self.assertRaises(ValueError):
                build.install(*args)
            self.assertFalse(addition.exists())

            move = build.move_new

            def concurrent_write(src, dest):
                if dest == addition:
                    self.private(addition)
                move(src, dest)

            with patch.object(build, "snapshot", return_value=legacy), \
                    patch.object(build, "move_new", side_effect=concurrent_write), self.assertRaises(FileExistsError):
                build.install(*args)
            self.assertEqual(addition.read_bytes(), b"synthetic private data")
            self.assertEqual(backup, (receipt.read_bytes(), build.digest(archive)))
            addition.unlink()
            build.verify(platform, legacy, paths, old)
            with patch.object(build, "snapshot", return_value=legacy) as read:
                build.install(*args)
                read.assert_called_once_with(old)
            for name in ADDED_IMAGES:
                self.assertEqual((output / name).read_bytes(), source[name.removeprefix("app/")])
            build.verify(platform, self.source, paths, revision)

    def test_unrecognized_receipt_cannot_gain_a_screenshot(self):
        self.check_unrecognized_receipt(QUICK_EDIT_REVISION)

    def test_unrecognized_receipt_cannot_gain_queue_screenshot(self):
        self.check_unrecognized_receipt(BATCH_REVISION)

    def test_unrecognized_receipt_cannot_gain_rotation_screenshot(self):
        self.check_unrecognized_receipt(QUEUE_REVISION)

    def check_unrecognized_receipt(self, old):
        for platform in ("windows", "linux"):
            legacy, args = self.prepare_upgrade(platform, old)
            _, paths, *_ = args
            receipt = paths[2]
            receipt.write_bytes(receipt.read_bytes().replace(old.encode(), b"0" * 40))
            forged = build.check_existing(paths)
            with self.assertRaises(ValueError):
                build.install(*args[:-1], forged)
            for name in ADDED_IMAGES:
                self.assertEqual((paths[0] / name).exists(), name in forged["files"])

    def test_competing_write_during_existing_file_swap_survives(self):
        old, fresh = self.root / "old", self.root / "fresh"
        old.write_bytes(b"reviewed prior")
        fresh.write_bytes(b"reviewed replacement")
        expected = build.digest(old)
        move = build.move_new

        def race(src, dest):
            if src == old:
                self.private(old)
            move(src, dest)

        with patch.object(build, "move_new", side_effect=race), self.assertRaises(ValueError):
            build.replace_verified(fresh, old, expected)
        self.assertEqual(old.read_bytes(), b"synthetic private data")
        self.assertTrue(fresh.is_file())


if __name__ == "__main__":
    unittest.main()
