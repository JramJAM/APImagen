"""Create and verify JAM APImagen archives from a closed build inventory."""

import functools
import gzip
import hashlib
import os
from pathlib import Path
import re
import shutil
import stat
import struct
import tarfile
import zipfile


ROOT = "JAM APImagen"
EXECUTABLES = {ROOT, f"app/{ROOT}", "app/createdump"}
BLOCK = 256 * 1024


def _guard(function):
    # Never propagate filenames, member metadata or decompressor diagnostics.
    @functools.wraps(function)
    def guarded(*args, **kwargs):
        try:
            return function(*args, **kwargs)
        except Exception:
            raise ValueError("Portable build failed its privacy or integrity check.") from None
    return guarded


def _require(condition):
    if not condition:
        raise ValueError


def _inventory(expected):
    _require(expected)
    directories = set()
    for name, digest in expected.items():
        _require(re.fullmatch("[0-9a-f]{64}", digest))
        parts = name.split("/")
        for index, part in enumerate(parts):
            _require(re.fullmatch(r"[a-zA-Z0-9_][a-zA-Z0-9_+ .-]*", part))
            _require(not part.endswith((" ", ".")))
            _require(not re.fullmatch(r"CON|PRN|AUX|NUL|COM\d|LPT\d",
                                      part.split(".")[0].rstrip().upper()))
            if index:
                directories.add("/".join(parts[:index]))
    # Also reject case collisions in directory names and file/directory aliases.
    names = set(expected) | directories
    _require(len({name.lower() for name in names}) == len(expected) + len(directories))
    return directories


def _inspect(path, directory=False):
    info = path.lstat()
    _require(not getattr(info, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT)
    if directory:
        _require(stat.S_ISDIR(info.st_mode))
    else:
        _require(stat.S_ISREG(info.st_mode) and info.st_nlink == 1)
    return info


@_guard
def check_folder(folder: Path, expected: dict[str, str]) -> None:
    """Reject even empty extra directories, links, junctions and stale files."""
    directories = _inventory(expected)
    missing = set(expected)
    pending = [folder]
    while pending:
        current = pending.pop()
        _inspect(current, directory=True)
        for path in current.iterdir():
            name = path.relative_to(folder).as_posix()
            if name in directories:
                directories.remove(name)
                pending.append(path)
            else:
                missing.remove(name)
                _inspect(path)
                with path.open("rb") as source:
                    _require(hashlib.file_digest(source, "sha256").hexdigest() == expected[name])
    _require(not missing and not directories)


class _Sink:
    """Use identical, non-seekable encoding for file output and hash-only replay."""

    def __init__(self, destination=None):
        self.destination = destination
        self.digest = hashlib.sha256()

    def write(self, data):
        if self.destination is not None:
            self.destination.write(data)
        self.digest.update(data)
        return len(data)

    def flush(self):
        if self.destination is not None:
            self.destination.flush()


class _Reader:
    def __init__(self, source):
        self.source = source
        self.digest = hashlib.sha256()

    def read(self, size):
        data = self.source.read(size)
        self.digest.update(data)
        return data


def _tar_info(name, size):
    info = tarfile.TarInfo(f"{ROOT}/{name}")
    info.mode = 0o755 if name in EXECUTABLES else 0o644
    info.size = size
    return info


def _encode(platform, sink, members, expected):
    if platform == "windows":
        with zipfile.ZipFile(sink, "w", allowZip64=False) as archive:
            for name, source, size in members:
                info = zipfile.ZipInfo(f"{ROOT}/{name}")
                info.create_system = 3
                info.external_attr = (stat.S_IFREG | 0o644) << 16
                info.compress_type = zipfile.ZIP_DEFLATED
                info.file_size = size
                reader = _Reader(source)
                with archive.open(info, "w") as target:
                    shutil.copyfileobj(reader, target, BLOCK)
                _require(reader.digest.hexdigest() == expected[name])
    else:
        _require(platform == "linux")
        with gzip.GzipFile(filename="", fileobj=sink, mode="wb", mtime=0, compresslevel=6) as gz:
            with tarfile.open(fileobj=gz, mode="w", format=tarfile.USTAR_FORMAT) as archive:
                for name, source, size in members:
                    reader = _Reader(source)
                    archive.addfile(_tar_info(name, size), reader)
                    _require(reader.digest.hexdigest() == expected[name])


def _files(folder, expected):
    for name in sorted(expected):
        path = folder / name
        info = _inspect(path)
        with path.open("rb") as source:
            _require(os.path.samestat(info, os.fstat(source.fileno())))
            yield name, source, info.st_size


def _zip_members(source, expected):
    # Bound the central directory before the ZIP parser allocates memory for it.
    source.seek(-22, os.SEEK_END)
    size = sum(46 + len(ROOT) + 1 + len(name) for name in expected)
    offset = source.tell() - size
    _require(source.read(22) == struct.pack("<4s4H2IH", b"PK\x05\x06", 0, 0,
                                            len(expected), len(expected), size, offset, 0))
    with zipfile.ZipFile(source) as archive:
        for name, info in zip(sorted(expected), archive.infolist(), strict=True):
            _require(info.orig_filename == f"{ROOT}/{name}")
            _require(info.compress_type == zipfile.ZIP_DEFLATED)
            with archive.open(info) as member:
                yield name, member, info.file_size


def _tar_members(source, expected):
    # Parse only plain USTAR records. Never load arbitrary extended metadata.
    with gzip.GzipFile(fileobj=source, mode="rb") as gz:
        for name in sorted(expected):
            header = gz.read(512)
            info = tarfile.TarInfo.frombuf(header, "ascii", "strict")
            _require(header == _tar_info(name, info.size).tobuf(tarfile.USTAR_FORMAT))
            yield name, gz, info.size
            gz.read(-info.size % 512)


@_guard
def check_archive(platform: str, path: Path, expected: dict[str, str]) -> None:
    """Replay the canonical encoding with the build interpreter, without extraction."""
    _inventory(expected)
    _inspect(path)
    with path.open("rb") as source:
        members = _zip_members if platform == "windows" else _tar_members
        replay = _Sink()
        _encode(platform, replay, members(source, expected), expected)
        source.seek(0)
        # Includes all headers, permissions, padding, trailers and trailing bytes.
        _require(hashlib.file_digest(source, "sha256").digest() == replay.digest.digest())


@_guard
def write_archive(platform: str, folder: Path, destination: Path, expected: dict[str, str]) -> None:
    """Create a new archive only. Never replace a pre-existing file."""
    _require(platform in ("windows", "linux"))
    _require(not destination.resolve().is_relative_to(folder.resolve()))
    check_folder(folder, expected)
    output = destination.open("xb")
    created = None
    try:
        with output:
            created = os.fstat(output.fileno())
            _encode(platform, _Sink(output), _files(folder, expected), expected)
        check_archive(platform, destination, expected)
    except BaseException:
        if created and os.path.samestat(created, destination.lstat()):
            destination.unlink()
        raise
