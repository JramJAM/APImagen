# Build and test JAM APImagen

## What is shared

Both launchers run the same `src/APImagen.csproj` on .NET 10. Avalonia renders the same windows and controls with Win32 or X11. The edit workflow, model list, request serialization, validation, orientation, preview, PNG saving and recovery code are common. SkiaSharp supplies the image codecs. Platform-specific behavior is limited to desktop integration, protected storage, appearance and packaging.

## Prerequisites

Use an x64 .NET 10 SDK, an internet connection to restore NuGet packages and Windows 11 with PowerShell 7 or an x64 Linux desktop with Bash. For Windows and Linux builds from one PC, install a .NET 10 SDK inside a WSL 2 distribution too. Windows and Linux build intermediates are separated under `build/`. Run the commands at the repository root.

On Ubuntu 26.04 install the .NET 10 SDK, system fonts and desktop libraries including fontconfig, X11, XRandR, XInput and libSM. For a graphical test on a machine without a display, install `xvfb` and `xauth`. Use `xdg-utils` and a desktop file manager for opening result files and folders. Linux uses X11 or XWayland. See [Avalonia on desktop Linux](https://docs.avaloniaui.net/docs/platform-specific-guides/linux/).

## Tests

The same test executable runs on each platform. It uses temporary profiles, generated fixtures and injected HTTP handlers. It never needs a real key, images or API billing.

```sh
dotnet restore tests/APImagen.Tests.csproj --locked-mode
dotnet build tests/APImagen.Tests.csproj -c Release --no-restore -warnaserror
dotnet run --project tests/APImagen.Tests.csproj -c Release --no-build
```

The default run uses an isolated Avalonia display and the Skia renderer. For native Linux windows, run the following inside Linux or WSL 2.

```sh
env -u WAYLAND_DISPLAY xvfb-run -a -s "-screen 0 1520x990x24" dotnet run --project tests/APImagen.Tests.csproj -c Release --no-build -- --native --isolated-clipboard
```

Use `--isolated-clipboard` only under a disposable X server. It replaces the test display’s clipboard with a generated image. To capture the running editor, append `-- --capture build/screenshots` to the default run, or append `--capture build/screenshots` to the Xvfb command. Review the resulting images before copying any of them into the manual.

## Portable builds

On Windows, run the following in PowerShell 7.

```powershell
./scripts/build-windows.ps1
```

On Linux, including inside WSL 2, run the following.

```sh
bash scripts/build-linux.sh
```

The outputs are `dist/windows/JAM APImagen/` and `dist/linux/JAM APImagen/`. Both builds include the .NET runtime. The Windows executable bundles libraries and extracts native dependencies in the user’s temporary area. The Linux launcher resolves its own directory and starts the native executable under `app/`. Preserve both Linux executable bits when transferring the folder. To check a build, copy the entire folder to an unrelated temporary directory and start the top-level launcher there. Verify the editor, License window, app/LICENSE, app/THIRD-PARTY-NOTICES.txt and both manual images. Never use private images or submit a paid edit in a build check.

## API contract

See the [OpenAI image edit reference](https://developers.openai.com/api/reference/resources/images/methods/edit/) and [complexity guide](https://developers.openai.com/api/docs/guides/image-generation/#set-image-complexity). Only the two GPT Image 2.6 models with documented planning controls are offered. A request carries the complete prompt, one data URL, all four chosen settings, `n=1`, `output_format=png` and `store=false`. A new request never includes a previous request ID, edit state, filename or local path. The image endpoint uses `complexity` for image planning. SVG reasoning settings do not apply to this PNG workflow.

When upgrading a dependency or runtime, review the lockfiles and third-party notices together.
