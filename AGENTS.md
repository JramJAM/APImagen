# JAM APImagen publication privacy

These project rules apply to development, support, Git commits, screenshots, portable builds and releases on every platform.

## Keep personal material private

- Never publish, commit, stage for sharing, show in screenshots, document, package or upload any real user prompt, key, source image or generated image. This includes keys and settings in protected or encrypted form, image metadata, thumbnails, clipboard data, file paths, request bodies, logs, dumps, hidden files and backups.
- Never read a live profile, personal image collection or clipboard for a test or privacy audit. Never use a real key, a paid request or a real edit for testing. Preserve user files, local settings, key storage choices and image destinations, even if the user chooses a location inside the checkout or a distribution.
- The only intended network transfer of edit material happens when the user submits an edit. The app authenticates directly to OpenAI and sends the prepared image, prompt and chosen settings. Keep this separate from publishing. Never log credentials, error bodies or user content.
- If exposure is suspected, stop outbound writes. Report only a sanitized finding. Do not reproduce the material, delete user data, rewrite history or change visibility.

## Review before committing or sharing

1. Keep the project hooks active. On a clean clone check for existing hooks before setting `git config --local core.hooksPath .githooks`. Preserve any unrelated hooks. Use Python 3.11 or newer. The checks also run directly as described in [the build guide](docs/DEVELOPMENT.md).
2. Inspect changes locally. Stage only named, reviewed public files. Never force-add a personal or runtime file. The root ignore list and `packaging/publication.sha256` restrict paths. The manifest pins SHA-256 of the exact LF-normalized Git blobs. Review each changed file before changing its pin. Never regenerate approval from a directory scan or accept hashes automatically.
3. Screenshots must come from the isolated test editor with its fixed synthetic prompt, procedural illustrations and mock response. Keep captures in a new temporary folder. Review pixels and metadata before approving each named image. Only the approved icon files and two manual screenshots can enter this repository. A replacement requires explicit review of its content and provenance, then updates to its image pin and manifest. Never run captures on a user's desktop profile or use the system clipboard outside an isolated test display.
4. Review free text and commit messages manually for personal content. Run the index check before committing and the history check before pushing. Check every outgoing commit, including changes later reverted. Treat hook failures and unknown files as blockers for publication. Do not bypass hooks.
5. Build from a reviewed committed revision with the platform scripts. Use the same revision for Windows and Linux. Each build must use a fresh isolated export and a fresh publish directory. Never package a working directory, old distribution, live app folder, existing profile or arbitrary screenshot directory. Inspect changes to the approved runtime inventory against vendor and SDK inputs.
6. Verify both final archives and their receipts against the reviewed commit before distribution. Check the exact names, bytes, modes, links, archive metadata and offline manual. Compare any transferred copies by SHA-256. A failed check stops publication. Keep any unexpected existing output intact and investigate locally without displaying its contents. Only release when the user explicitly requests it.

Use synthetic negative tests to exercise the safeguards when changing Git, screenshot, storage, build or packaging behavior. Private material must never be used as a test fixture.
