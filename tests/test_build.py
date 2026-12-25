"""Exercise both packaging paths with dummy executables and invented local data."""
import hashlib
from pathlib import Path
import sys
import tempfile
import unittest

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
            build.install(paths, fresh, package, files, "reviewed")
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


if __name__ == "__main__":
    unittest.main()
