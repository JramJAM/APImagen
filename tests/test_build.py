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


class BuildPrivacyTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name)
        self.source = {name: b"approved example" for name in build.MANUAL}
        self.source.update({
            build.LAUNCHER: b"#!/bin/sh\n",
            "packaging/linux/runtime-files.txt": b"JAM APImagen\nJAM APImagen.dll\ncreatedump\n",
            "src/Program.cs": b"// fixture", "assets/APImagen.png": b"demo",
            "tests/test_build.py": b"not for distribution",
        })

    @staticmethod
    def private(path):
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(b"synthetic private data")

    def publish(self, platform):
        publish = self.root / platform / "new"
        publish.mkdir(parents=True)
        for name in build.runtime(platform, self.source):
            (publish / name).write_bytes(b"offline binary fixture")
        return publish

    def test_export_is_closed_to_ambient_resources(self):
        for name in ("src/local.resx", "src/secret.cs", "src/Personal.axaml", "assets/source.png",
                     "docs/screenshots/local.png", "Directory.Build.targets", "build/old/image.jpg"):
            self.private(self.root / name)
        isolated = self.root / "isolated"
        build.export(self.source, isolated)
        written = {p.relative_to(isolated).as_posix() for p in isolated.rglob("*") if p.is_file()}
        self.assertEqual(written, {"src/Program.cs", "assets/APImagen.png", "LICENSE"})

    def test_unexpected_publish_files_never_enter_packages(self):
        for platform in ("windows", "linux"):
            publish = self.publish(platform)
            for name in ("settings.dat", "source.png", "private.dll", "user.resx", "secret.cs", "stale.jpg"):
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
            build.install(platform, paths, fresh, package, files, "reviewed")
            expected = hashlib.sha256(archive.read_bytes()).hexdigest()
            self.assertEqual(build.verify(platform, self.source, paths, "reviewed"), expected)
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
                build.verify(platform, self.source, paths, "reviewed")
            manual.write_bytes(self.source["README.md"])
            for name in ("app/credential.dat", "app/preferences.dat", "app/docs/screenshots/extra.png",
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
                build.verify(platform, self.source, paths, "reviewed")
            self.assertEqual(image.read_bytes(), b"synthetic private data")
            self.assertEqual(hashlib.sha256(archive.read_bytes()).hexdigest(), expected)
            receipt.unlink()
            with self.assertRaises(OSError):
                build.check_existing(paths)

    def prepare_upgrade(self, platform, old):
        publish = self.publish(platform)
        paths = build.destinations(self.root, platform)
        fresh = publish.parent / "clean"
        package = publish.parent / "archive"
        legacy = dict(self.source)
        del legacy[build.QUICK_EDIT]
        legacy["README.md"] = b"legacy offline manual"
        with patch.object(build, "MANUAL", tuple(k for k in build.MANUAL if k != build.QUICK_EDIT)):
            files = build.assemble(platform, legacy, publish, fresh)
        write_archive(platform, fresh, package, files)
        build.install(platform, paths, fresh, package, files, old)
        build.verify(platform, legacy, paths, old)
        files = build.assemble(platform, self.source, publish, fresh)
        write_archive(platform, fresh, package, files)
        return legacy, (platform, paths, fresh, package, files, "reviewed")

    def test_only_the_reviewed_manual_addition_can_upgrade_a_legacy_layout(self):
        for platform, old in zip(("windows", "linux"), sorted(build.LEGACY_REVISIONS), strict=True):
            legacy, args = self.prepare_upgrade(platform, old)
            _, paths, fresh, package, files, revision = args
            output, archive, receipt = paths
            addition = output / "app" / build.QUICK_EDIT
            backup = receipt.read_bytes(), build.digest(archive)
            # Existing private files and empty destination directories block the upgrade.
            empty = output / "app" / "synthetic-private-destination"
            empty.mkdir()
            with self.assertRaises(ValueError):
                build.install(*args)
            self.assertTrue(empty.is_dir())
            empty.rmdir()
            with patch.object(build, "snapshot", return_value=legacy) as read:
                for bad in (files | {"app/extra.png": "0" * 64},
                            {k: v for k, v in files.items() if k != "app/LICENSE"}):
                    with self.assertRaises(ValueError):
                        build.install(platform, paths, fresh, package, bad, revision)
                read.assert_not_called()
            # A receipt alone cannot approve an unrelated manual.
            with patch.object(build, "snapshot", return_value=self.source), self.assertRaises(ValueError):
                build.install(*args)
            self.assertFalse(addition.exists())

            def concurrent_write(revision):
                self.assertEqual(revision, old)
                self.private(addition)
                return legacy

            with patch.object(build, "snapshot", side_effect=concurrent_write), self.assertRaises(FileExistsError):
                build.install(*args)
            self.assertEqual(addition.read_bytes(), b"synthetic private data")
            self.assertEqual(backup, (receipt.read_bytes(), build.digest(archive)))
            addition.unlink()
            build.verify(platform, legacy, paths, old)
            with patch.object(build, "snapshot", return_value=legacy) as read:
                build.install(*args)
                read.assert_called_once_with(old)
            self.assertEqual(addition.read_bytes(), self.source[build.QUICK_EDIT])
            build.verify(platform, self.source, paths, revision)

    def test_unrecognized_receipt_cannot_gain_a_screenshot(self):
        for platform in ("windows", "linux"):
            old = next(iter(build.LEGACY_REVISIONS))
            legacy, args = self.prepare_upgrade(platform, old)
            _, paths, *_ = args
            receipt = paths[2]
            receipt.write_bytes(receipt.read_bytes().replace(old.encode(), b"0" * 40))
            with self.assertRaises(ValueError):
                build.install(*args)
            self.assertFalse((paths[0] / "app" / build.QUICK_EDIT).exists())


if __name__ == "__main__":
    unittest.main()
