# JAM APImagen

## Overview

JAM APImagen lets you apply one prompt to a series of photos or illustrations on Windows or Linux. Open one image or import a folder into **Quick Edit**. Edit one picture at a time, combine several pictures into one result, or apply the same instructions separately to a group. Up to three edits can run at once. Your originals stay untouched.

When you select **Apply prompt**, the app sends your prompt, selected settings and prepared images directly to the OpenAI Images API. **Each request can incur API charges.** OpenAI bills API use separately from a ChatGPT subscription.

## Getting Started

1. Open JAM APImagen and select **Add API key**. You can create or manage a key on the [OpenAI API keys page](https://platform.openai.com/api-keys). Keep it private.
2. Paste the key into the masked field and select **Use key**. This step does not submit an image or check your balance.
3. Look at **Save to**. The default is **JAM APImagen** in your Pictures folder. Select **Change…** to choose another folder. Hover over the displayed folder to see its full path.
4. Paste a description into **Prompt**. For example, “Change the background to pale blue. Keep the subject, framing and lighting unchanged.”

![Empty JAM APImagen workspace on Linux showing Sunburst 2.6, Max quality, High complexity and Low moderation](docs/screenshots/workspace.png)

The app starts with **Sunburst 2.6**, **Max** quality, **High** complexity and **Low** moderation. Max quality can cost more. Choose a lower quality before editing if you want to keep costs down. For standard filtering, choose Auto moderation.

**Where your key and settings go**

- On Windows, leave **Remember for my Windows account** checked to protect and save the key under your account. Uncheck it to use a session key and remove a previously saved key. Windows also protects your last prompt and settings when you close the app.
- On Linux, the app keeps your key and prompt in memory for the session. It saves your four edit settings, output folder and appearance preferences in your user configuration directory.
- Your save folder is a local setting. The app never adds its path or your filename to an OpenAI request. The folder label and its tooltip can reveal private names, so hide them before sharing your screen or a screenshot. The examples in this manual use a temporary demo folder.
- Both versions can use an existing `OPENAI_API_KEY` environment variable. An entered key takes priority. Select **API key** to replace or remove it. Removing an override restores the environment key if one is available.

## How to Use

### Quick Edit with a folder

1. Select **Import folder**, press **Ctrl+Shift+O** or drop a folder into the window. The gallery lists the visible PNG, JPEG and WebP files directly inside it. Subfolders, hidden files and links are skipped. Scroll to browse the whole folder. Thumbnails load as you move.
2. Enter your prompt once. Select a thumbnail and check the highlighted image. When it’s ready, select **Apply prompt** or press **Ctrl+Enter**. Importing, browsing and selecting images are local actions. With both batch buttons off, only the highlighted image goes to OpenAI.
3. Immediately choose another thumbnail and apply the same prompt. Repeat for the pictures you want. You can also change the prompt, settings or save folder for your next edit. Each submission keeps its own image, instructions, settings and destination, even while queued.
4. Follow each numbered card in **Results**. Up to three jobs run together. Others show **Queued** until a slot opens. Results can finish in any order. A card shows the source while waiting or editing, then the returned picture. Select **Open** or **Show file** on a saved card.

### Use several images at once

After **Import folder**, choose a button beside **Quick Edit**. Check the count beside **Prompt** before you submit.

| Mode | Example with three selected pictures | Use it for |
| --- | --- | --- |
| **Combined Batch** | **1 paid request**, 1 result | Put the subject from one photo into a scene from another. |
| **Split Batch** | **3 paid requests**, 3 separate results if all succeed | Give each picture the same lighting, framing or style. |

1. Click thumbnails in the order you want. A border and number mark each pick. Click again to remove it. The numbers adjust automatically. You can switch between batch modes without losing the order.
2. For **Combined Batch**, refer to the numbers in your prompt. For example, “Place the balloon from image 1 over the dunes in image 2.” All selected sources travel together in one edit. For **Split Batch**, write instructions that make sense for each picture on its own.
3. Review the selected count, paid requests, prompt, settings and **Save to** folder. Select **Apply prompt** or press **Ctrl+Enter** once. Choosing a mode or selecting pictures never sends an edit. The app checks the whole selection and destination before adding any jobs. Once accepted, the selection clears and the mode stays on for your next group.
4. Follow **Results**. A combined edit has one card. Hover over its title to see the source names in order. A split batch has one card per source. Each can succeed or fail independently, even if another finishes first.

![Combined Batch with three numbered selections, a one-request summary and four independent edits in Results. Sunburst 2.6, Max quality, High complexity and Low moderation are selected.](docs/screenshots/quick-edit.png)

**Clear** removes the current picks. To return to ordinary Quick Edit, choose **Single edit** or click the active batch button again. You can scroll the results separately or import another folder while edits run.

### Queue limits and saving

- **Combined Batch** accepts up to 16 images and uses one queue slot. **Split Batch** needs one free slot for every selection. The app never drops extra images or converts an oversized combined edit into separate paid requests.
- The queue holds up to **12 unfinished jobs** in total, including results waiting to be saved, and up to **256 MiB of prepared inputs**. Up to three requests run together. If the group will not fit, wait for space or select fewer pictures. You cannot resubmit a source while its edit or save is pending.
- **Clear finished** removes saved and failed cards from this session. It keeps files on disk, queued and running edits, and results that still need saving.

The gallery and job list live only in the current session. Keep the window open until all jobs finish. If a save fails, select **Retry save** on that card to save the existing result in the folder currently shown under **Save to**. This sends no new request. A failed OpenAI request is never retried automatically.

### Edit one image or replace it as you go

1. Drag one local PNG, JPEG or WebP file into the window, click the source area or select **Browse**. **Paste** accepts a copied image or a single copied file.
2. Check the source preview, prompt and settings. Select **Apply prompt** or press **Ctrl+Enter** once. The app checks that it can save to your folder before sending anything.
3. Drop, browse for or paste the next image whenever you’re ready. The prompt and settings stay in place. Press **Ctrl+Enter** again. You can switch between the gallery and a single source without losing submitted jobs.
4. Once a result shows **Saved**, use **Open** to view the new PNG, **Show file** to locate it in your file manager or **Open folder** for the current destination. With several results, **All** shows the session list and **Preview** returns to the current single-image result.

![Windows editor showing an alpine lake and sunset example with Sunburst 2.6, Max quality, High complexity, Low moderation and the Saved indicator](docs/screenshots/saved-edit.png)

The screenshots use generated sample illustrations and offline simulated responses. No paid requests were made to create them.

Each saved filename includes the source name or a combined batch label, the time and a unique suffix. Selecting the same source again creates a separate output. The app prepares each source from its pixels, corrects orientation and removes camera metadata before upload. JPEG sources are re-encoded. The app requests one PNG per edit, lets OpenAI choose its size and turns off storage for edit continuation. [OpenAI’s data controls](https://developers.openai.com/api/docs/guides/your-data) describe other API data handling.

### Choose how the image is edited

| Control | Choices | What it changes |
| --- | --- | --- |
| **Model** | Flare 2.6, Sunburst 2.6 | Start with Flare for speed or try Sunburst for detailed work. |
| **Quality** | Auto, Low, Medium, High, Extra high, Max | Rendering quality. Higher settings can take longer and cost more. Extra high sends `xhigh`. |
| **Complexity** | Low, Medium, High | How much the model plans before rendering. Try Low for a small change or High for detailed layouts. |
| **Moderation** | Auto, Low | Auto uses standard filtering. Low is less restrictive. OpenAI safety rules still apply. |

The app remembers your selections, including Auto. If a saved choice is missing, only that control returns to its starting value. All four selections are sent with each edit. See [OpenAI’s editing reference](https://developers.openai.com/api/reference/resources/images/methods/edit/) and [image planning guide](https://developers.openai.com/api/docs/guides/image-generation/#set-image-complexity).

### Change the colors

The **sun** shows light mode and the **moon** shows dark mode. Select the icon next to **JAM APImagen** to switch. Open the **palette** next to it and choose **System Default** to follow your desktop again. High contrast takes priority where the desktop reports it.

1. Open the palette and choose **Add/remove themes**, then **Add themes…**.
2. Choose an individual theme or a collection exported by [JAM Theme Builder](https://github.com/JramJAM/Theme-Builder) as a version 2 JSON file.
3. Choose **Back**, then select a preview to apply its colors immediately. Select **Done** to close the picker. The app remembers your choice.

![Color themes picker showing System Default and four sample previews with the dark Harbor theme selected](docs/screenshots/themes.png)

The examples above are demo themes. Your library starts empty. Both versions keep a private local copy of imported colors, names and IDs. The original file stays untouched. In **Add/remove themes**, select **Remove** and **Confirm remove** to delete a local copy. Removing the current theme restores System Default.

### Keyboard shortcuts

| Shortcut | Action |
| --- | --- |
| **Ctrl+O** | Choose or replace the source. |
| **Ctrl+Shift+O** | Import a folder into Quick Edit. |
| **Arrow keys**, **Home**, **End** | Move between focused gallery thumbnails. In a batch this moves focus without changing the selection. |
| **Space** or **Enter** | Add or remove the focused thumbnail in batch mode. |
| **Ctrl+Shift+V** | Paste a copied image or file, even while typing a prompt. |
| **Ctrl+V** | Paste text in the prompt or paste an image when focus is elsewhere in the editor. |
| **Ctrl+Enter** | Apply the prompt to the selected image or batch. If the main button says **Retry save**, save the existing result locally. |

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

- **Apply prompt is unavailable** — Select valid images, wait for preparation to finish and enter a prompt of up to 32,000 characters. If replacing the image fails, choose it again before applying.
- **Empty gallery or unavailable thumbnail** — Check that the folder contains supported images directly inside it. Damaged images do not stop you from selecting another. Import the folder again to refresh its contents.
- **Queue full** — Wait for an edit to finish or save a pending result. Resolve individual failures in the results list. Choosing another image never cancels a submitted job.
- **Theme will not import** — Use a version 2 export with five colors and all 40 color roles. The file and saved library each have a 2 MiB limit. The library holds up to 256 themes. IDs must be unique inside the file. Existing IDs are skipped.
- **Image is too large** — Use a still image up to 50 MiB, 50 megapixels and 16,384 pixels per side. The prepared upload must also fit the API data URL limit, roughly 15 MiB of image data. Export a smaller JPEG copy if necessary.
- **Retry save appears** — Keep the app open. Free some space or choose another folder with **Change…**, then select **Retry save**. The result stays in memory and saving it again makes no API request. Closing and discarding it loses that result.
- **Key, model or billing error** — Check the key, model permissions, organization verification and API usage limits in your OpenAI project.
- **Connection lost or edit timed out** — Check [API usage](https://platform.openai.com/usage) before submitting again. OpenAI may have processed the request. The app does not automatically resubmit it.
- **Linux cannot show a file** — Check that your desktop has a file manager. If selecting the file is unsupported, the app tries to open its folder. The result name and folder also appear in the editor.

Choose **License** in the app to read the terms. Bundled components retain their [third-party licenses](THIRD-PARTY-NOTICES.txt).

---

This software is source-available under the [MIT License with Commons Clause v1.0](LICENSE).
