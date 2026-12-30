"""Check the staged or committed Git objects without reading the user's profile or working data."""
import hashlib
from pathlib import Path
import re
import subprocess
import sys
from urllib.parse import unquote

MANIFEST = "packaging/publication.sha256"
# Only the public default collection from JAM Theme Builder (afa2c52).
THEMES = "assets/JAM Themes.json"
THEMES_SHA256 = "df238752347d2ee49eba945cb3367971075f4983d7bc2478371c96f78cb1cc0f"
# Audited initial public history, including its empty root. Later commits need a full manifest.
BASELINE = "a98f0a49f97b5c4fd6d748d5dac9d952ef8224c1"
# This exact historical negative test contains an invented absolute drive path.
ARCHIVE_TEST = "30ba51aec7d21928784a4ba4bc3bcb2769135d5495eb52aae19b96e7bc005b41"
ICONS = {
    "assets/APImagen.ico": "1a9d773562d26bb380857ba664943e1fd31d1c186d527f6b37d0ae160c360d70",
    "assets/APImagen.png": "064851668241918388a826a09de9eca94df85e29741c84ce853645c8be258841",
}
# Only these exact, immutable history entries predate the Quick Edit manual.
LEGACY_REVISIONS = frozenset({
    "482f48b91b783fef9c30eae4e32edd2ced1618b0",
    "1d7a0ad3c2f006c77544a27a91c0382ce237b82b",
})
LEGACY_IMAGES = {
    **ICONS,
    "docs/screenshots/saved-edit.png": "13b1148f0b20308b51aec58cd0e13ab50e0de5c9da67fd15dde9230be2a5935f",
    "docs/screenshots/workspace.png": "4ef46885c5bc46eff88a888c42cf512c9c029e55839c06a3a6c157544d2e23c4",
}
QUICK_EDIT_REVISION = "a1aa9e3e7f3f11eb9dad0c3555671ea17bf1ebd4"
QUICK_EDIT_IMAGES = {
    **ICONS,
    "docs/screenshots/quick-edit.png": "df43dd46ce3a93bcd6f1a553ea96a34dcc79b63a4b3d84a0f5ab6e0163259ce0",
    "docs/screenshots/saved-edit.png": "e6d7a2b43d8ccd79558733fc8ed3b434cc70c404cdbb55894f7128d9add97b09",
    "docs/screenshots/workspace.png": "d267db06879fe2d0705110db3e2acb8e1f5c17e02386a8b00a96136945483f05",
}
BATCH_REVISION = "dcbeee496878471143986270dbf16b12dd94feb8"
BATCH_IMAGES = {
    **ICONS,
    "docs/screenshots/quick-edit.png": "406e11bfe812a3e1f76a31a154f47c6d47b9b5d35884732a7fa8c81e09fee08f",
    "docs/screenshots/saved-edit.png": "9724eb5d277c859eb5cecbc8206de780644212c64130acfb9aad18f04c13a766",
    "docs/screenshots/themes.png": "5f192aa24f0022fd2df97fcc80177e069f1a7b17a6653d69984ccf0b8672b29f",
    "docs/screenshots/workspace.png": "47506e3dc5686af69831c3d1c110387d8fdc1992a3e789fdbe982f4517ff01d5",
}
QUEUE_REVISION = "36a1c78e69dffd3931a423c158a7a2e7e52d0a03"
QUEUE_IMAGES = {
    **ICONS,
    "docs/screenshots/queue.png": "f103b78a8222dc9c4e7879234b7be9ec74df1b6823a864c527da94d5404f960f",
    "docs/screenshots/quick-edit.png": "b83324f0e9d6906f96115899d05aac2007f56386320914b43e576d762201f0f2",
    "docs/screenshots/saved-edit.png": "9724eb5d277c859eb5cecbc8206de780644212c64130acfb9aad18f04c13a766",
    "docs/screenshots/themes.png": "5f192aa24f0022fd2df97fcc80177e069f1a7b17a6653d69984ccf0b8672b29f",
    "docs/screenshots/workspace.png": "47506e3dc5686af69831c3d1c110387d8fdc1992a3e789fdbe982f4517ff01d5",
}
ROTATION_REVISION = "a207037e316b27532f52f968deb285e3ab96c5db"
ROTATION_IMAGES = {
    **ICONS,
    "docs/screenshots/queue.png": "410744c2691124139b9ab3d450307e2d4e2ad6f434d3fe444049019ec0815232",
    "docs/screenshots/quick-edit.png": "50e7135aadd0ffd55e4470dd39a88eb9e5938db4b95b329e6ca55480dd04d09e",
    "docs/screenshots/rotation.png": "ee9febd6061fa0e192ebe4f1e003899f1ab0906f82f7d3b6815e9cc4f8d0dad4",
    "docs/screenshots/saved-edit.png": "9724eb5d277c859eb5cecbc8206de780644212c64130acfb9aad18f04c13a766",
    "docs/screenshots/themes.png": "5f192aa24f0022fd2df97fcc80177e069f1a7b17a6653d69984ccf0b8672b29f",
    "docs/screenshots/workspace.png": "47506e3dc5686af69831c3d1c110387d8fdc1992a3e789fdbe982f4517ff01d5",
}
# These revisions all used the six screenshots in the first published manual.
FIRST_MANUAL_REVISIONS = frozenset({
    "7760bfb4f0299a017529a0f5c7d57f8c6c8182e3",
    "ce4245071ff9a99d5e39e20fea3618c8defdddaf",
    "bc19acabc130061828fa99b279df4fda5ef17748",
    "ffee1e68a0f94fe9af2fddbe36e6c511c32c108f",
    "403a882d1c36e49286032561f5adfaa8a1405fe9",
    "7fbb5c66aa0c9a2efe1332167c3abe4e999d251b",
    "fa629a3c1e4c3a28a40557aad4b882c327051d3d",
})
FIRST_MANUAL_IMAGES = {
    **ICONS,
    "docs/screenshots/queue.png": "97821fe6dc7e02d8d6cac0912e94c593765e15530f4b1af6e62bd418162c1a51",
    "docs/screenshots/quick-edit.png": "1be9d16a9ea613c00f7ba672065dbe76b4079c29a1fede62858868353047f455",
    "docs/screenshots/rotation.png": "072b47a583f6a59efb083f88aeef3e3958d4f83ba94adc4c5c948691409b07b9",
    "docs/screenshots/saved-edit.png": "e3bec81fd6c36e1fa16a40fbb660568e734b8b0dd31c35e0f4eb7de6c98d1e76",
    "docs/screenshots/themes.png": "5f192aa24f0022fd2df97fcc80177e069f1a7b17a6653d69984ccf0b8672b29f",
    "docs/screenshots/workspace.png": "3c4306c7f85838fef86766b9d6ed4503b5eb4b1e8251638475c6f751f52c998e",
}
# Keep the exact images reviewed for the December 26 manual pinned to its commits.
DECEMBER_26_REVISIONS = frozenset({
    "204a754c4532c2a711eeecb7414c7ced01d60c1c",
    "fbbd5e97e03c909eb20510ba7e48446f12ed6f6c",
    "519ac8f516a899c393de21d2486918edb6623275",
    "bd9b21b917551d27d25df6884f6c320dd532de7e",
    "00f36f33e568c4cd680d6ae8e47d59e4f49a55aa",
    "da7439f257aafa60df37039db4dd08a1e5bd0051",
    "55316e453e5a521f0c4a242f85f066da1b8f19df",
    "291e93030eba67bbec1bd43c8b047601628a162a",
    "815b1d95f5e55e0afa0aa68998a804d8476ee850",
    "99e519577512042b7f381a3c8a3a9c6dd4378b14",
})
DECEMBER_26_IMAGES = {
    **ICONS,
    "docs/screenshots/queue.png": "3fa3cb59a2f0b675206b39b44665f50c99b5d92464199a160343903f141e4e86",
    "docs/screenshots/quick-edit.png": "54a99d51a039b6e34908579eabef3c25771195a2a49b0433b8ac5f8dc164add0",
    "docs/screenshots/rotation.png": "da8a881a62ab676a0663146df73d5801a127c5fb386114c6e2e20dfec34eb65b",
    "docs/screenshots/saved-edit.png": "a5937ccc714376e9611d228dbeccbf0c62bde43988110b9bcdd857a4e6785a53",
    "docs/screenshots/themes.png": "5f192aa24f0022fd2df97fcc80177e069f1a7b17a6653d69984ccf0b8672b29f",
    "docs/screenshots/workspace.png": "5da045f6fe918f1245ce68db0f3110b8c037dc9d8a0c3abe5ac50ff10c18fe52",
}
DECEMBER_29_IMAGES = {
    **ICONS,
    "docs/screenshots/queue.png": "a5255b56b531b546c40f66e9f665c9e6faeb51b461514fc2839b19c776285d5a",
    "docs/screenshots/quick-edit.png": "7ed451e6fcd2365a1393876b00cac6f1684dcd61488cb82d5eb7a54e0fea196a",
    "docs/screenshots/rotation.png": "17d9ffbc92a3da4a22be6f6c3f33fa9fce8d9a631c9c01e2ab216c2e36667777",
    "docs/screenshots/saved-edit.png": "ffa67b09c7d017cbeff18ddbe8aa2d410e43d5b35b6b7f54fa6af70cd9fbfb2d",
    "docs/screenshots/themes.png": "33a59382f3de4c4c0d255d966495c46457c4e9879822bab8a14a3f2be4d559f3",
    "docs/screenshots/workspace.png": "af4037171c50403170d5137d604ffc8df8831da4d560e00aca31715f82e2ba8d",
}
IMAGES = {
    **DECEMBER_29_IMAGES,
    "docs/screenshots/themes.png": "8a3b21bbc06718121ce66607298de823504bc250cab6ba1c6a330abc139bd9d5",
}
TEXT = re.compile(
    r"(?:\.gitignore|\.gitattributes|\.githooks/(?:pre-commit|pre-push|commit-msg|privacy)"
    r"|\.github/(?:check/action|workflows/verify)\.yml"
    r"|LICENSE|THIRD-PARTY-NOTICES\.txt|README\.md|AGENTS\.md|Directory\.Build\.props"
    r"|docs/DEVELOPMENT\.md|packaging/linux/(?:launch\.sh|runtime-files\.txt)"
    r"|(?:tools|tests)/[A-Za-z0-9_]+\.py|scripts/build-(?:linux\.sh|windows\.ps1)"
    r"|src/(?:index\.html|editor\.css|editor\.js)"
    r"|(?:tests|src)/(?:[A-Za-z0-9_.-]+\.(?:cs|axaml|csproj)|app\.manifest|packages\.lock\.json))"
)
# These checks supplement review. Arbitrary prose cannot reliably be classified as a private prompt.
PRIVATE = re.compile(
    rb"(?i)(?:\bsk-(?:proj-|svcacct-)?[a-z0-9_-]{18,}|\b(?:gh[pousr]_|github_pat_)[a-z0-9_]{16,}"
    rb"|-----BEGIN [A-Z ]*PRIVATE KEY-----|Bearer +[a-z0-9._~-]{20,}|data:image/[\w.+-]+;base64,[A-Za-z0-9+/]{64,}"
    rb"|[a-z]:[\\/]Users[\\/]|/(?:home|Users)/[\w.-]+/|/mnt/[a-z]/Users/)"
)


# Supplement exact blob approval and review. Unlabelled fragments can look like ordinary words.
DESTINATION = re.compile(
    r"""(?imx)
    (?<!\w)[a-z]:[\\/]
    | \bfile:/+
    | (?:\\{2}|(?<![:/\w])//)[\w.$?-]+[\\/]
    | (?:~|%userprofile%|%homedrive%|%homepath%|\$\{?home\}?)[\\/]
    | /(?:home|users|mnt|media|run/media|volumes|srv|root|tmp|var/tmp)/[\w.%~$-]
    | (?:^|[\s"'\x60(=])/(?!usr/bin/gdbus"|org/freedesktop/FileManager1")[\w.-]+/
    | (?:…|\.{3})[\\/]
    | (?<!\w)(?:folder|destination|save[ _-]?to|(?:save|output|destination)[ _-]?(?:folder|dir(?:ectory)?|path))
        (?:\\?["'])?\s*[:=]\s*\\?["']
    | (?<!\w)(?:save[ _-]?to|(?:save|output|destination)[ _-]?(?:folder|dir(?:ectory)?|path))
        \s*[:=]\s*[\w.-]+
    | ^[ \t]*(?:folder|destination)\s*:\s*[\w.-]+
    """
)


def require(ok, reason):
    if not ok:
        raise ValueError(reason)


def git(*args, data=None):
    return subprocess.run(["git", "--no-replace-objects", *args], input=data, stdout=subprocess.PIPE,
                          stderr=subprocess.DEVNULL, check=True).stdout


def review_text(data, *, historic_archive_test=False):
    require(b"\0" not in data and not PRIVATE.search(data), "possible private or binary content")
    text = data.decode("utf-8")
    if historic_archive_test and hashlib.sha256(data).hexdigest() == ARCHIVE_TEST:
        return
    require(not DESTINATION.search(text) and not DESTINATION.search(unquote(text)),
            "possible private destination")


def approved_images(revision: str | None) -> dict[str, str]:
    # Never infer a historical exemption from a filename, branch or manifest.
    if revision in LEGACY_REVISIONS:
        return LEGACY_IMAGES
    if revision == QUICK_EDIT_REVISION:
        return QUICK_EDIT_IMAGES
    if revision == BATCH_REVISION:
        return BATCH_IMAGES
    if revision == QUEUE_REVISION:
        return QUEUE_IMAGES
    if revision == ROTATION_REVISION:
        return ROTATION_IMAGES
    if revision in FIRST_MANUAL_REVISIONS:
        return FIRST_MANUAL_IMAGES
    if revision in DECEMBER_26_REVISIONS:
        return DECEMBER_26_IMAGES
    if revision in {
        "bb9c5a722170cf34f91453f2990d17da1cb3407d",
        "13d772d07d6b9c133c047ee0ce96822924815dc0",
        "8f538ac5e3adba90babda187290c05ba38916f37",
    }:
        return DECEMBER_29_IMAGES
    return IMAGES


def manifest_paths(data: bytes, *, revision: str | None = None) -> dict[str, str]:
    images = approved_images(revision)
    pins = {}
    for line in data.decode("ascii").splitlines():
        digest, separator, name = line.partition("  ")
        require(separator and re.fullmatch("[a-f0-9]{64}", digest), "invalid approval record")
        if name == THEMES:
            require(digest == THEMES_SHA256, "unreviewed theme collection")
        else:
            require(name in images or TEXT.fullmatch(name), "unapproved publication path")
        require(name not in pins and name.lower() not in {p.lower() for p in pins}, "duplicate approval")
        pins[name] = digest
    require(images.items() <= pins.items(), "unreviewed screenshot or icon")
    require(data == "".join(f"{pins[k]}  {k}\n" for k in sorted(pins)).encode("ascii"),
            "manifest must be canonical and sorted")
    return pins


def blobs(ids):
    # Batched reads avoid spawning a process per approved file. Reject unexpectedly
    # large objects before loading content. No path or blob text enters diagnostics.
    query = b"".join(oid + b"\n" for oid in ids)
    entries = git("cat-file", "--batch-check", data=query).splitlines()
    require(len(entries) == len(ids), "missing objects")
    for entry in entries:
        oid, kind, size = entry.split()
        require(kind == b"blob" and int(size) <= 2_000_000, "unexpected object type or size")
    stream = git("cat-file", "--batch", data=query)
    pos = 0
    for entry in entries:
        require(stream.startswith(entry + b"\n", pos), "Git object read failed")
        pos += len(entry) + 1
        end = pos + int(entry.split()[2])
        yield stream[pos:end]
        pos = end + 1


def snapshot(revision: str | None) -> dict[str, bytes]:
    entries = git("ls-files", "--stage", "-z") if revision is None else git("ls-tree", "-rz", revision)
    objects = {}
    for record in entries.split(b"\0")[:-1]:
        meta, name = record.split(b"\t", 1)
        mode, second, third = meta.split()
        require(mode in (b"100644", b"100755") and (third == b"0" if revision is None else second == b"blob"),
                "links, submodules and unresolved entries are not allowed")
        objects[name.decode("ascii")] = second if revision is None else third
    require(MANIFEST in objects, "missing review manifest")
    approval = next(blobs([objects.pop(MANIFEST)]))
    pins = manifest_paths(approval, revision=revision)
    if revision is None:
        require(THEMES in pins, "missing default theme collection")
    require(pins.keys() == objects.keys(), "file list differs from the reviewed manifest")
    contents = {}
    for name, data in zip(objects, blobs(list(objects.values())), strict=True):
        require(hashlib.sha256(data).hexdigest() == pins[name], "staged or committed bytes need review")
        if name not in IMAGES:
            review_text(data, historic_archive_test=revision is not None and name == "tests/test_portable.py")
        contents[name] = data
    return contents


def history(ref: str) -> None:
    require(git("rev-parse", "--is-shallow-repository").strip() == b"false", "full history required")
    commit = git("rev-parse", "--verify", "--end-of-options", ref + "^{commit}").decode().strip()
    if git("cat-file", "-t", ref).strip() == b"tag":
        review_text(git("cat-file", "tag", ref))
    exclusions = []
    if git("cat-file", "--batch-check", data=BASELINE.encode() + b"\n").split()[1] == b"commit":
        exclusions.append("^" + BASELINE)
    for oid in git("rev-list", commit, *exclusions).decode().splitlines():
        review_text(git("show", "-s", "--format=%B", oid))
        snapshot(oid)


def main(args):
    match args:
        case ["index"]:
            snapshot(None)
        case ["message", path]:
            review_text(Path(path).read_bytes())
        case ["history", ref]:
            history(ref)
        case ["push"]:
            for line in sys.stdin:
                _, local, _, _ = line.split()
                require(re.fullmatch("[0-9a-f]{40}", local), "invalid push input")
                if local != "0" * 40:
                    history(local)
        case _:
            raise ValueError("expected index, history REF, message FILE or push")


if __name__ == "__main__":
    try:
        main(sys.argv[1:])
    except (UnicodeError, OSError, subprocess.SubprocessError, ValueError):
        sys.exit("Privacy check stopped publication. Check reviewed paths, blob hashes, messages and full history locally.")
    print("APImagen publication checks passed.")
