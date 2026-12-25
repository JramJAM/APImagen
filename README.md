# JAM APImagen

## Overview

JAM APImagen lets you apply one prompt to a series of photos or illustrations on Windows or Linux. Paste your instructions once, choose an image and select **Apply prompt**. Replace the source and repeat. Each edit starts from the image on the left. The original file stays untouched.

The app sends your prompt and the prepared image directly to the OpenAI Images API when you apply the prompt. **Each edit can incur API charges.** OpenAI bills API use separately from a ChatGPT subscription.

## Getting Started

1. Open JAM APImagen and select **Add API key**. You can create or manage a key on the [OpenAI API keys page](https://platform.openai.com/api-keys). Keep it private.
2. Paste the key into the masked field and select **Use key**. This step does not submit an image or check your balance.
3. Look at **Save to**. The default is **JAM APImagen** in your Pictures folder. Select **Change…** to choose another folder. Hover over the displayed folder to see its full path.
4. Paste a description into **Prompt**. For example, “Change the background to pale blue. Keep the subject, framing and lighting unchanged.”

![Empty JAM APImagen workspace on Linux showing Sunburst 2.6, Max quality, High complexity and Low moderation](docs/screenshots/workspace.png)

The app starts with **Sunburst 2.6**, **Max** quality, **High** complexity and **Low** moderation. Max quality can cost more. Choose a lower quality before editing if you want to keep costs down. For standard filtering, choose Auto moderation.

**Where your key and settings go**

- On Windows, leave **Remember for my Windows account** checked to protect and save the key under your account. Uncheck it to use a session key and remove a previously saved key. Windows also protects your last prompt and settings when you close the app.
- On Linux, the app keeps your key and prompt in memory for the session. It saves only your four settings and output folder in your user configuration directory.
- Your save folder is a local setting. The app never adds its path or your filename to an OpenAI request. The folder label and its tooltip can reveal private names, so hide them before sharing your screen or a screenshot. The examples in this manual use a temporary demo folder.
- Both versions can use an existing `OPENAI_API_KEY` environment variable. An entered key takes priority. Select **API key** to replace or remove it. Removing an override restores the environment key if one is available.

## How to Use

### Edit several images with the same prompt

1. Drag one local PNG, JPEG or WebP file into the window, click the source area or select **Browse**. **Paste** accepts a copied image or a single copied file.
2. Check the source preview, prompt and settings. Select **Apply prompt** or press **Ctrl+Enter** once. The app checks that it can save to your folder before sending anything.
3. Wait for **Saved**. Use **Open** to view the new PNG, **Show file** to locate it in your file manager or **Open folder** for the current destination.
4. Drop, browse for or paste the next image. The prompt and settings stay in place. Press **Ctrl+Enter** again.

![Windows editor showing an alpine lake and sunset example with Sunburst 2.6, Max quality, High complexity, Low moderation and the Saved indicator](docs/screenshots/saved-edit.png)

The two illustrations above are offline test images. They demonstrate the workflow without making a paid request.

Each saved filename includes the source name, time and a unique suffix. Selecting the same source again creates a separate output. The app prepares the image from its pixels, corrects orientation and removes camera metadata before upload. JPEG sources are re-encoded. The app requests one PNG, lets OpenAI choose its size and turns off storage for edit continuation. [OpenAI’s data controls](https://developers.openai.com/api/docs/guides/your-data) describe other API data handling.

### Choose how the image is edited

| Control | Choices | What it changes |
| --- | --- | --- |
| **Model** | Flare 2.6, Sunburst 2.6 | Start with Flare for speed or try Sunburst for detailed work. |
| **Quality** | Auto, Low, Medium, High, Extra high, Max | Rendering quality. Higher settings can take longer and cost more. Extra high sends `xhigh`. |
| **Complexity** | Low, Medium, High | How much the model plans before rendering. Try Low for a small change or High for detailed layouts. |
| **Moderation** | Auto, Low | Auto uses standard filtering. Low is less restrictive. OpenAI safety rules still apply. |

The app remembers your selections, including Auto. If a saved choice is missing, only that control returns to its starting value. All four selections are sent with each edit. See [OpenAI’s editing reference](https://developers.openai.com/api/reference/resources/images/methods/edit/) and [image planning guide](https://developers.openai.com/api/docs/guides/image-generation/#set-image-complexity).

### Keyboard shortcuts

| Shortcut | Action |
| --- | --- |
| **Ctrl+O** | Choose or replace the source. |
| **Ctrl+Shift+V** | Paste a copied image or file, even while typing a prompt. |
| **Ctrl+V** | Paste text in the prompt or paste an image when focus is elsewhere in the editor. |
| **Ctrl+Enter** | Apply the prompt. When **Retry save** is visible, save the existing result locally. |

## System Requirements

- A 64-bit x86 Windows 11 PC or a 64-bit x86 Linux desktop with X11 or XWayland. WSL 2 needs a graphical display such as WSLg. The Linux build was tested on Ubuntu 26.04 under WSL 2 with an isolated X11 display.
- A connection to OpenAI, an API project with access to the selected model and available API billing. Check [API pricing](https://openai.com/api/pricing/) before editing.
- A writable folder with room for your PNGs. Use a private folder if you do not want results synced by a cloud storage service.

## Installation

1. Use the complete **JAM APImagen** folder built for your operating system. Keep the lowercase **app** folder beside the launcher. The portable builds include the .NET runtime.
2. On Windows, double-click **JAM APImagen.exe**.
3. On Linux, open **JAM APImagen** in the top folder. If prompted, allow it to run as a program. From a terminal in that folder, run `./"JAM APImagen"`.

This repository currently provides source code. A GitHub source ZIP needs to be built before use. The [build guide](docs/DEVELOPMENT.md) explains how to create the portable folder.

## Troubleshooting

- **Apply prompt is unavailable** — Select one valid image and enter a prompt of up to 32,000 characters. If replacing the image fails, choose it again before applying.
- **Image is too large** — Use a still image up to 50 MiB, 50 megapixels and 16,384 pixels per side. The prepared upload must also fit the API data URL limit, roughly 15 MiB of image data. Export a smaller JPEG copy if necessary.
- **Retry save appears** — Keep the app open. Free some space or choose another folder with **Change…**, then select **Retry save**. The result stays in memory and saving it again makes no API request. Closing and discarding it loses that result.
- **Key, model or billing error** — Check the key, model permissions, organization verification and API usage limits in your OpenAI project.
- **Connection lost or edit timed out** — Check [API usage](https://platform.openai.com/usage) before submitting again. OpenAI may have processed the request. The app does not automatically resubmit it.
- **Linux cannot show a file** — Check that your desktop has a file manager. If selecting the file is unsupported, the app tries to open its folder. The result name and folder also appear in the editor.

Choose **License** in the app to read the terms. Bundled components retain their [third-party licenses](THIRD-PARTY-NOTICES.txt).

---

This software is source-available under the [MIT License with Commons Clause v1.0](LICENSE).
