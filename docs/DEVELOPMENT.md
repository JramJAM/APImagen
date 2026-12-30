# Build and test JAM APImagen

## What is shared

Both launchers run the same `src/APImagen.csproj` on .NET 10. Avalonia renders the same windows and controls with Win32, Wayland or X11. The edit workflow, model list, request serialization, validation, orientation, preview, PNG saving and recovery code are common. SkiaSharp supplies the image codecs. Platform-specific behavior is limited to desktop integration, protected storage, appearance and packaging.

## Quick Edit

`QuickEdit.cs` indexes direct, visible image files. On Linux a file type check also skips special files such as named pipes. Only nearby rows get thumbnail controls. Two workers decode thumbnails and cancel stale work as the gallery scrolls. The selected image is prepared separately. Its tile shows the prepared pixels even if the file changes on disk.

`BatchEdit.cs` maintains selection order independently of virtualized thumbnail controls. Sorting uses the filename or the modification time at import. Reselect verifies the complete previous submission in this gallery by path and digest before restoring the picks, mode, locks and Rotation state. A retry never replaces this session-only selection. Switching modes drops locks. Split selection reads file headers and streams a SHA-256 digest for each source without decoding all the pixels. Select all processes small groups of checks in the background.

Combined and Split can retain up to 16 locked images, even across requests still in flight. Combined normally sends the whole selection together. Split and Combined with Rotation use all locked references in selection order followed by one unlocked target per request. APImagen caps each request at 16 inputs, so a target leaves room for 15 references. Freeze the lock flags, source fingerprints and choices before validation. Check each group and all target eligibility before admitting any of them. Previously locked images get the usual duplicate guard when used as separate targets.

`EditQueue.cs` uses one first-in, first-out queue for all modes and retries. No fixed job or aggregate input limit applies. The session starts with five parallel edits. Changing the limit from one to ten applies immediately. Lowering it lets submitted requests finish and returns excess preparations to their original positions. Each file is decoded from the exact bytes compared against its in-memory digest. A changed input fails its job before upload. A pasted bitmap has no backing file, so its prepared bytes stay in memory while needed. Large queues still need memory for entries and any such clipboard data.

The scheduler starts waiting work as request slots open, with a separate bound on outstanding saves and unsaved responses. Three unresolved saves pause new transfers until recovery. The UI virtualizes results. `JobPreview.cs` loads thumbnails for visible cards and checks saved file identity. Successful saves release the returned PNG. No job data goes to a disk cache.

Failed edits retain only their input references or clipboard data and original preferences. A manual retry uses the current key, consumes the old action and appends a new job. Bulk retry snapshots eligible jobs in order before starting any of them. A re-failed card has a brief double-click guard.

Auto retry starts off. If enabled when an accepted job fails, even during local preparation, it appends one fresh attempt with the original inputs, settings and credential. That attempt checks the files again. A missing or changed original blocks the upload. The allowance is used only once across the entire retry chain. Turning it off prevents new automatic retries. Stop pending cancels waiting retries, preflight and unsent preparation, and suppresses automatic retries for active transfers without interrupting them. A local save failure keeps the response for recovery without another generation.

Keep imported paths, gallery contents and job history out of logs, profiles, temporary caches and packages. Keep all test folders disposable and synthetic.

## Browser editor

The desktop owns the server, keys, save destination, editor state and queue. Each launch starts with the server off. Start Server opens a loopback listener and checks the local Tailscale CLI, adapter and address before opening a second listener. The desktop shows which addresses are available. If verification fails, only the loopback address is available. Remote use requires a standard Tailscale IPv4 adapter, the CLI in its normal install location and a tailnet policy that permits the connection. The app does not configure Tailscale or the firewall. HTTP relies on the Tailscale tunnel for encryption. Do not forward the port or put a public proxy in front of it.

The embedded page, stylesheet and script are the only public resources. Pairing consumes a one-time code and returns an in-memory token bound to the peer. Reloading the page requires pairing again. Stop Server and closing the editor revoke all access. Jobs already added to the desktop queue continue when browser access stops.

BrowserSession.cs dispatches operations to the editor. BrowserEditor.cs projects selected fields and uses opaque image handles. It rechecks the displayed revision before changing the shared editor or submitting a paid request. A separate display version keeps idle polls small. Browser uploads stay in memory, with limits of 50 MiB per file and 4,096 files or 384 MiB per import. Unclaimed uploads expire after ten minutes. Saved downloads verify the exact bytes against the job's digest. Manage keys, local folders and the installed theme library from the desktop.

The normal test run uses loopback, simulated Tailscale status, generated inputs, disposable profiles and a mock edit handler. It checks pairing, revocation, cross-origin rejection, stale commands, browser imports, shared actions, downloads and recovery. Never run a test against a live tailnet or real editor profile. Both self-contained builds include the ASP.NET Core runtime from the .NET 10 SDK.

## Appearance

The app ships the exact JAM Themes.json from JAM Theme Builder under app/assets/. The publication pin checks the shipped bytes. The runtime digest allows public labels in the browser only for the exact reviewed catalog. Other valid files still load and use private labels in the browser. Both desktops use the same picker. System Default follows desktop changes, and high contrast takes precedence. A card previews either variant of a reciprocal light and dark pair. Selecting it applies the displayed variant. A manual mode or unpaired theme switches to the opposite built-in mode. Right-click or Shift-click the mode button to restore System Default.

ThemeFile.cs handles current files and older schema 2 themes, including standalone objects. Validate the five colors and 40 roles, optional links, legacy treatments and dialog dimming before accepting an import. Files are limited to 16 MiB. Preserve unknown record fields and local collection metadata. Import only records from another collection. Skip duplicate personal IDs case-insensitively and unchanged defaults. A distinct personal record can override an installed ID. Export to new JSON files. Combined exports put Light first. Individual exports keep their partner IDs.

At startup and when reopening Color themes, read app/assets/JAM Themes.json and the profile’s User Themes.json independently. Only a successful import creates the personal collection. Removing a variant updates its owning file. Replacing the installed file replaces all defaults. Never seed, restore or merge legacy collections. Keep earlier files untouched. Only the previous manual Light or Dark mode carries over. The selection lives in themes-v2/appearance.dat. Windows protects that preference for the signed-in account. Linux creates owner-only personal files. Use disposable copies of both collections for testing.

The paired browser receives sample colors and generic labels for private themes. Add/remove themes can request a local import, removal, single export, linked export, separate exports or a collection export. The browser sends only a fixed operation and, for a targeted action, an opaque session handle. The desktop checks the displayed revision, target and links before opening the native manager. Cancel has initial focus. Only a local action can confirm removal or open a file or folder dialog. The browser gets no files, paths, private labels or dialog results. The desktop can block new management requests until the server restarts.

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

On Ubuntu 26.04 install the .NET 10 SDK, system fonts and fontconfig. For native Wayland include libwayland-client, libwayland-cursor, libwayland-egl and libxkbcommon. The editor tries Wayland when `WAYLAND_DISPLAY` is set. If the compositor is unavailable, Avalonia can use X11 or XWayland with X11, XRandR, XInput and libSM installed. Unset `WAYLAND_DISPLAY` to use X11 explicitly. Use a desktop portal for file selection and `xdg-utils` and a desktop file manager for opening result files and folders. Linux keeps API keys in memory for the session and omits prompts from saved preferences.

## Tests

The same test executable runs on each platform. It uses temporary profiles, generated fixtures and injected HTTP handlers. It never needs a real key, images or API billing.

The Quick Edit tests hold mock requests open, release them out of order, change inputs while queued, simulate a rejection and a separate failed save, and verify the exact bytes and location of each result. They exercise disabled duplicates, rapid selections, close protection, a scrolling gallery of 251 entries, sorting and Reselect. Batch tests inspect request counts, ordered multi-image data, frozen choices, preflight failures, overlapping requests and per-source results. Rotation and Split tests inspect actual JSON, including the 15-reference boundary and the 16-lock limit. Theme tests exercise import, switching, persistence, contrast and removal. A 100-image queue tests live concurrency changes, automatic retry order and the one-retry limit alongside the manual retry, cancellation and save recovery tests. Capture all six manual views from the disposable editor. Review the filenames, badges, card contents, prompts, settings, destination and sample themes before approving the images. Extra layout test captures stay outside the manual.

```sh
dotnet restore tests/APImagen.Tests.csproj --locked-mode
dotnet build tests/APImagen.Tests.csproj -c Release --no-restore -warnaserror
dotnet run --project tests/APImagen.Tests.csproj -c Release --no-build
```

The default run uses an isolated Avalonia display and the Skia renderer. In a Wayland session or WSLg, run the following with X11 disabled. The test checks the actual window implementation and prints `Avalonia.Wayland`. It uses a generated bitmap directly and leaves the desktop clipboard alone.

```sh
env -u DISPLAY dotnet run --project tests/APImagen.Tests.csproj -c Release --no-build -- --native
```

For X11 and clipboard checks install `xvfb` and `xauth`. Expect `Avalonia.X11` on this separate display.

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

Each earlier reviewed manual retains its own screenshot pins for history checks. Upgrades from approved manuals with two through five images install the additional reviewed images exclusively. Linux upgrades can add the reviewed Avalonia.Wayland and NWayland libraries together. Linux installation needs hard-link support within the distribution filesystem. Unexpected or changed contents stop the upgrade.

Both apps include the .NET runtime. The Windows executable extracts native dependencies in the user’s temporary area. The Linux launcher resolves its own directory and starts the native executable under `app/`. Preserve both Linux executable bits when transferring the folder. Check the editor, License window, app/LICENSE, app/THIRD-PARTY-NOTICES.txt and all six manual images using an isolated profile.

Run the extracted launcher with `--check-install` and check for exit code zero. This initializes the native desktop backend, creates the editor without showing it, checks the batch controls, icons and embedded license, then exits. It uses a new empty temporary profile without a key. Linux still needs a display such as Xvfb. This startup check complements the full offline tests.

## API contract

See the [OpenAI image edit reference](https://developers.openai.com/api/reference/resources/images/methods/edit/) and [complexity guide](https://developers.openai.com/api/docs/guides/image-generation/#set-image-complexity). Only the two GPT Image 2.6 models with documented planning controls are offered. APImagen sends the complete prompt, one to 16 ordered image data URLs, all four chosen settings, `n=1`, `output_format=png` and `store=false`. Each data URL, including its prefix and base64, must fit 20,971,520 characters. The client streams the encoding in chunks. OpenAI can still reject a large request. The transport never resubmits on its own. A new request never includes a previous request ID, edit state, filename or local path. The image endpoint uses `complexity` for image planning. SVG reasoning settings do not apply to this PNG workflow.

When the user applies or explicitly retries an edit, the API key authenticates the HTTPS request in its Authorization header. The request body carries only the prepared image data, prompt and edit settings. Local credentials and preferences files are never uploaded. Disabling edit continuation does not promise zero retention by OpenAI.

When upgrading a dependency or runtime, review the lockfiles, Linux runtime inventory and third-party notices together.
