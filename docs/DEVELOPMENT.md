# Build and test JAM APImagen

## What is shared

Both launchers run the same `src/APImagen.csproj` on .NET 10. Avalonia renders the same windows and controls with Win32 or X11. The edit workflow, model list, request serialization, validation, orientation, preview, PNG saving and recovery code are common. SkiaSharp supplies the image codecs. Platform-specific behavior is limited to desktop integration, protected storage, appearance and packaging.

## Quick Edit

`QuickEdit.cs` indexes direct, visible image files. On Linux a file type check also skips special files such as named pipes. Only nearby rows get thumbnail controls. Two workers decode thumbnails and cancel stale work as the gallery scrolls. The selected image is prepared separately. Its tile shows the prepared pixels even if the file changes on disk.

`EditQueue.cs` runs up to three independent edits. Each explicit submission captures its prepared bytes, MIME type, source name, prompt, options, key and save folder. The queue caps unfinished jobs at 12, including results awaiting local save recovery. Identical active source paths are blocked. Each card has its own state and file actions. Retry uses only the retained response and the current save folder. A successful save releases the response bytes. Finished cards keep small previews until cleared or the session ends.

Keep imported paths, gallery contents and job history out of logs, profiles, temporary caches and packages. The app only persists the existing preferences and optional protected key. Do not use a real folder to test or demonstrate Quick Edit.

## Prerequisites

Use a full Git clone, an x64 .NET 10 SDK, Python 3.11 or later, an internet connection to restore NuGet packages and Windows 11 with PowerShell 7 or an x64 Linux desktop with Bash. For Windows and Linux builds from one PC, install these tools inside a WSL 2 distribution too. Windows and Linux build intermediates are separated under `build/`. Run the commands at the repository root.

## Publication privacy

Personal prompts, credentials, saved profiles, source images and edited images must never enter Git, documentation, screenshots or packages. This includes encrypted copies. Never inspect live user data for testing. Use the procedural artwork, fixed text and mock handler in the shared tests. The manual screenshots are approved synthetic examples.

Keep the entire save destination private, including single folder names and abbreviated labels, even when there are no images. Never collect a real location as a test or scanner input. The editor tests inject a disposable destination before startup, check the label and tooltip before capture, and use distinct synthetic names to test request headers, URLs, bodies and save errors. Keep logs, shared diagnostics, filenames and release notes free of private path fragments.

After checking for existing hooks, enable the project checks with `git config --local core.hooksPath .githooks`. Do not replace unrelated hooks. The project ignores all paths except the named public files. Review the exact changes before staging, including free text and commit messages. A scanner cannot recognize every private sentence.

The review manifest at `packaging/publication.sha256` lists expected Git blob digests for public files except itself, in sorted order. To update an individual pin after reviewing its staged content, use the following command with a known public path in place of README.md. Use `python3` on Linux or your Python 3 interpreter on Windows.

```sh
python3 -I -B -c "import hashlib,subprocess; print(hashlib.sha256(subprocess.check_output(['git','show',':README.md'])).hexdigest())"
```

Review only named changes. Do not automatically approve the checkout or a screenshot directory. Icons and screenshots also have independent pins in `tools/privacy.py`. Inspect the pixels, metadata and fixture provenance before changing those pins. The developer rules in the repository's AGENTS.md cover additions and exceptions.

```sh
python3 -I -B tools/privacy.py index
python3 -I -B -m unittest discover -s tests -p "test_*.py"
python3 -I -B tools/privacy.py history HEAD
```

The index check reads staged blobs. The history check covers commits since the audited initial app, including content subsequently deleted. Stop on any failure. Do not bypass checks, disclose a suspected secret in diagnostics or push a correction over an unsafe commit.

The checks recognize common Windows drives and shares, Linux and WSL locations, file URLs, shortened labels and serialized destination fields. They also check URL-decoded text. A historical archive traversal test has a single approved digest for its synthetic drive example. New staged files always receive the full check. An isolated name can look like ordinary text. Review all changes, messages and screenshot pixels before approving their exact contents. Reject unexpected directories in a build even if empty.

On Ubuntu 26.04 install the .NET 10 SDK, system fonts and desktop libraries including fontconfig, X11, XRandR, XInput and libSM. For a graphical test on a machine without a display, install `xvfb` and `xauth`. Use `xdg-utils` and a desktop file manager for opening result files and folders. Linux uses X11 or XWayland. See [Avalonia on desktop Linux](https://docs.avaloniaui.net/docs/platform-specific-guides/linux/).

## Tests

The same test executable runs on each platform. It uses temporary profiles, generated fixtures and injected HTTP handlers. It never needs a real key, images or API billing.

The Quick Edit tests hold three mock requests open, release them out of order, change inputs while queued, simulate a rejected request and a separate failed save, and verify the exact bytes and location of each result. They exercise disabled duplicates, rapid selections, close protection, a scrolling gallery of 251 entries, and thumbnail replacement after a file changes. Capture all three manual views from the disposable editor. Review the filenames, badge and card contents, prompt, settings and destination before approving the images.

```sh
dotnet restore tests/APImagen.Tests.csproj --locked-mode
dotnet build tests/APImagen.Tests.csproj -c Release --no-restore -warnaserror
dotnet run --project tests/APImagen.Tests.csproj -c Release --no-build
```

The default run uses an isolated Avalonia display and the Skia renderer. For native Linux windows, run the following inside Linux or WSL 2.

```sh
env -u WAYLAND_DISPLAY xvfb-run -a -s "-screen 0 1520x990x24" dotnet run --project tests/APImagen.Tests.csproj -c Release --no-build -- --native --isolated-clipboard
```

Use `--isolated-clipboard` only under a disposable X server. It replaces the test display’s clipboard with a generated image. To capture the running editor, append `-- --capture build/screenshots` to the default run, or append `--capture build/screenshots` to the Xvfb command. Choose a new directory every time. Inspect the resulting images before copying any of them into the manual.

## Portable builds

On Windows, run the following in PowerShell 7.

```powershell
./scripts/build-windows.ps1
./scripts/build-windows.ps1 -Verify
```

On Linux, including inside WSL 2, run the following.

```sh
bash scripts/build-linux.sh
bash scripts/build-linux.sh --verify
```

Both scripts build from the reviewed **HEAD** commit in a new temporary directory. Untracked or uncommitted files do not enter the build. To exercise a staged candidate before committing, run `python3 -I -B tools/build.py test-index linux` or the Windows equivalent ending in `windows`. This produces no deliverable.

The folders are `dist/windows/JAM APImagen/` and `dist/linux/JAM APImagen/`. The scripts also create a verified ZIP or tar.gz in `dist/packages/`. Keep the local receipts in `build/privacy/` out of Git. If the destination contains unexpected files, has changed since verification or lacks a receipt, preserve it and use a new clean clone. Do not package a live directory or reuse existing archives as build inputs.

Verify on the same platform with the same Python and compression library that built the archive. The checks compare the commit, inventory, exact bytes, archive metadata and help files. Only transfer verified archives. Compare their SHA-256 hashes after any copy or rename. For a requested release, verify both platforms against the same reviewed commit, inspect each extracted package outside the source tree and verify the published downloads. Never upload a build directory, receipt or test capture folder.

The two reviewed commits with earlier screenshot approvals retain those exact pins for history checks only. Upgrading their verified distributions permits one additional manual image, `docs/screenshots/quick-edit.png`. The installer creates it exclusively and refuses an unrecognized file or a modified distribution.

Both apps include the .NET runtime. The Windows executable extracts native dependencies in the user’s temporary area. The Linux launcher resolves its own directory and starts the native executable under `app/`. Preserve both Linux executable bits when transferring the folder. Check the editor, License window, app/LICENSE, app/THIRD-PARTY-NOTICES.txt and all three manual images using an isolated profile.

## API contract

See the [OpenAI image edit reference](https://developers.openai.com/api/reference/resources/images/methods/edit/) and [complexity guide](https://developers.openai.com/api/docs/guides/image-generation/#set-image-complexity). Only the two GPT Image 2.6 models with documented planning controls are offered. A request carries the complete prompt, one data URL, all four chosen settings, `n=1`, `output_format=png` and `store=false`. A new request never includes a previous request ID, edit state, filename or local path. The image endpoint uses `complexity` for image planning. SVG reasoning settings do not apply to this PNG workflow.

Only when the user applies an edit, the API key authenticates the HTTPS request in its Authorization header. The request body carries the prepared image, prompt and edit settings. Local credentials and preferences files are never uploaded. Disabling edit continuation does not promise zero retention by OpenAI.

When upgrading a dependency or runtime, review the lockfiles, Linux runtime inventory and third-party notices together.
