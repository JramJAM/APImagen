"""Offline package checks. Fixtures here contain synthetic data only."""

import gzip
import hashlib
from pathlib import Path
import stat
import sys
import tarfile
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch
import zipfile

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "tools"))
import portable


class PortableTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.base = Path(temporary.name)
        self.folder = self.base / "JAM APImagen"
        self.dest = self.base / "package"
        self.expected = {}
        for name in ("JAM APImagen", "app/JAM APImagen", "app/createdump",
                     "app/LICENSE", "app/docs/screenshots/demo.png", "app/a.dll", "app/lib.dll"):
            path = self.folder / name
            path.parent.mkdir(parents=True, exist_ok=True)
            data = (name.encode() * 100_000 if name.endswith(".dll") else name.encode())
            path.write_bytes(data)
            self.expected[name] = hashlib.sha256(data).hexdigest()

    def reject(self, operation, *args):
        with self.assertRaises(ValueError) as error:
            operation(*args)
        self.assertNotIn("PRIVATE", str(error.exception))

    def test_reproducible_and_portable(self):
        for platform in ("windows", "linux"):
            with self.subTest(platform=platform):
                first = self.base / platform
                second = self.base / (platform + "-2")
                portable.write_archive(platform, self.folder, first, self.expected)
                portable.write_archive(platform, self.folder, second, dict(reversed(self.expected.items())))
                self.assertEqual(first.read_bytes(), second.read_bytes())
                portable.check_archive(platform, first, self.expected)
                self.reject(portable.check_archive, platform, first,
                            {**self.expected, "app/LICENSE": "0" * 64})
                names = ["JAM APImagen/" + name for name in sorted(self.expected)]
                if platform == "windows":
                    with zipfile.ZipFile(first) as archive:
                        self.assertEqual(archive.namelist(), names)
                        self.assertIsNone(archive.testzip())
                        for info in archive.infolist():
                            self.assertEqual(info.external_attr >> 16, stat.S_IFREG | 0o644)
                else:
                    with tarfile.open(first) as archive:
                        self.assertEqual(archive.getnames(), names)
                        for info in archive.getmembers():
                            self.assertTrue(info.isfile())
                            self.assertEqual((info.uid, info.gid, info.uname, info.gname, info.mtime),
                                             (0, 0, "", "", 0))
                            executable = info.name.endswith(("/JAM APImagen", "/createdump"))
                            self.assertEqual(info.mode, 0o755 if executable else 0o644)

    def test_reject_stale_or_changed_tree_before_writing(self):
        for name in ("PRIVATE.png", "app/PRIVATE-key.dat", "app/docs/PRIVATE.json",
                     "app/docs/screenshots/PRIVATE.png", "app/.env"):
            extra = self.folder / name
            extra.write_bytes(b"PRIVATE")
            for platform in ("windows", "linux"):
                self.reject(portable.write_archive, platform, self.folder, self.dest, self.expected)
                self.assertFalse(self.dest.exists())
                self.assertEqual(extra.read_bytes(), b"PRIVATE")
            extra.unlink()
        extra.mkdir()
        self.reject(portable.check_folder, self.folder, self.expected)
        extra.rmdir()
        approved = self.folder / "app/docs/screenshots/demo.png"
        approved.write_bytes(b"PRIVATE")
        self.reject(portable.check_folder, self.folder, self.expected)
        approved.unlink()
        self.reject(portable.check_folder, self.folder, self.expected)

    def test_reject_aliases_and_unsafe_paths(self):
        for name in ("../PRIVATE", "C" + ":/PRIVATE", "/PRIVATE", "app/../PRIVATE",
                     "app\\PRIVATE", "app//PRIVATE", "APP/PRIVATE", "app/license",
                     "app/LICENSE/PRIVATE", "app/PRIVATE.", "app/CON.txt", "app/PRIVATE:stream"):
            with self.subTest(name=name):
                self.reject(portable._inventory, {**self.expected, name: "0" * 64})

    def test_reparse_point_without_elevation(self):
        directory = SimpleNamespace(st_mode=stat.S_IFDIR,
                                    st_file_attributes=stat.FILE_ATTRIBUTE_REPARSE_POINT)
        with patch.object(Path, "lstat", return_value=directory):
            self.reject(portable.check_folder, self.folder, self.expected)

    def test_hardlink(self):
        (self.base / "PRIVATE").hardlink_to(self.folder / "app/LICENSE")
        self.reject(portable.check_folder, self.folder, self.expected)

    def test_symlink(self):
        path = self.folder / "app/docs"
        private = self.base / "PRIVATE"
        path.rename(private)
        try:
            path.symlink_to(private, target_is_directory=True)
        except OSError:
            self.skipTest("Creating symlinks requires additional permissions on this machine.")
        self.reject(portable.check_folder, self.folder, self.expected)

    def test_exclusive_output_and_cleanup_on_failure(self):
        self.dest.write_bytes(b"PRIVATE")
        self.reject(portable.write_archive, "linux", self.folder, self.dest, self.expected)
        self.assertEqual(self.dest.read_bytes(), b"PRIVATE")
        self.reject(portable.write_archive, "windows", self.folder, self.folder / "output", self.expected)
        self.dest.unlink()
        with patch.object(portable, "check_archive", side_effect=ValueError("PRIVATE")):
            self.reject(portable.write_archive, "windows", self.folder, self.dest, self.expected)
        self.assertFalse(self.dest.exists())

    def test_member_extras_and_hidden_data(self):
        for platform in ("windows", "linux"):
            portable.write_archive(platform, self.folder, self.dest, self.expected)
            original = self.dest.read_bytes()
            for data in (original + b"PRIVATE", b"PRIVATE" + original, original[:-1]):
                self.dest.write_bytes(data)
                self.reject(portable.check_archive, platform, self.dest, self.expected)
            self.dest.write_bytes(original)
            if platform == "windows":
                with zipfile.ZipFile(self.dest, "a") as archive:
                    archive.writestr("JAM APImagen/app/PRIVATE.png", b"PRIVATE")
            else:
                self.dest.write_bytes(original + gzip.compress(b"PRIVATE"))
            self.reject(portable.check_archive, platform, self.dest, self.expected)
            self.dest.unlink()

    def test_archive_duplicate_case_collision_and_traversal(self):
        portable.write_archive("windows", self.folder, self.dest, self.expected)
        original = self.dest.read_bytes()
        for name in (b"app/lib.dll", b"app/LIB.DLL", b"app/../EVIL"):
            self.dest.write_bytes(original.replace(b"app/LICENSE", name))
            self.reject(portable.check_archive, "windows", self.dest, self.expected)

    def test_reject_altered_metadata_and_embedded_data(self):
        portable.write_archive("windows", self.folder, self.dest, self.expected)
        data = bytearray(self.dest.read_bytes())
        position = data.index(b"PK\x01\x02")
        data[position + 38:position + 42] = ((stat.S_IFLNK | 0o777) << 16).to_bytes(4, "little")
        self.dest.write_bytes(data)
        self.reject(portable.check_archive, "windows", self.dest, self.expected)
        self.dest.unlink()
        portable.write_archive("linux", self.folder, self.dest, self.expected)
        raw = bytearray(gzip.decompress(self.dest.read_bytes()))
        raw[-7:] = b"PRIVATE"
        self.dest.write_bytes(gzip.compress(raw, mtime=0))
        self.reject(portable.check_archive, "linux", self.dest, self.expected)
        with tarfile.open(self.dest, "w:gz") as archive:
            entry = tarfile.TarInfo("JAM APImagen/JAM APImagen")
            entry.type = tarfile.SYMTYPE
            entry.linkname = "../PRIVATE"
            archive.addfile(entry)
        self.reject(portable.check_archive, "linux", self.dest, self.expected)


if __name__ == "__main__":
    unittest.main()
