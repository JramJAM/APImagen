# JAM APImagen

## Overview

JAM APImagen lets you apply one prompt to a series of photos or illustrations on Windows or Linux. Open one image or import a folder into **Quick Edit**. Edit one picture at a time, combine several pictures into one result, or apply the same instructions separately to a group. Five edits can run at once by default. You can choose anywhere from one to ten. Your originals stay untouched.

**Apply prompt**, **Retry** and **Retry failed** authorize requests to the OpenAI Images API. Each request sends your prompt, chosen settings and prepared images directly to OpenAI and can incur API charges. **Auto retry** starts off. Turning it on allows one extra attempt per failed edit, which may cost extra. OpenAI bills API use separately from a ChatGPT subscription.

## Getting Started

If you haven't installed JAM APImagen yet, follow the [installation steps](#installation) below.

1. Open JAM APImagen and select **Add API key**. You can create or manage a key on the [OpenAI API keys page](https://platform.openai.com/api-keys). Keep it private.
2. Paste the key into the masked field and select **Use key**. This step does not submit an image or check your balance.
3. Look at **Save to**. The default is **JAM APImagen** in your Pictures folder. Select **Change…** to choose another folder. Hover over the displayed folder to see its full path.
4. Paste a description into **Prompt**. For example, “Change the background to pale blue. Keep the subject, framing and lighting unchanged.”

![Empty JAM APImagen workspace showing Sunburst 2.6, Max quality, High complexity and Low moderation](docs/screenshots/workspace.png)

The app starts with **Sunburst 2.6**, **Max** quality, **High** complexity and **Low** moderation. Max quality can cost more. Choose a lower quality before editing if you want to keep costs down. For standard filtering, choose Auto moderation.

**Where your key and settings go**

- On Windows, leave **Remember for my Windows account** checked to protect and save the key under your account. Uncheck it to use a session key and remove a previously saved key. This choice applies only to your key. When you close the app normally, it saves changes to your prompt and edit settings in a separate file protected for your Windows account.
- On Linux, the app keeps your key and prompt in memory for the session. It saves your four edit settings, output folder and appearance preferences in your user configuration directory.
- Your save folder is a local setting. The app never adds its path or your filename to an OpenAI request. The folder label and its tooltip can reveal private names, so hide them before sharing your screen or a screenshot. The examples in this manual use a temporary demo folder.
- Both versions can use an existing `OPENAI_API_KEY` environment variable. An entered key takes priority. Select **API key** to replace or remove it. Removing an override restores the environment key if one is available.

## How to Use

### Quick Edit with a folder

1. Select **Import folder**, press **Ctrl+Shift+O** or drop a folder into the window. The gallery lists the visible PNG, JPEG and WebP files directly inside it. Subfolders, hidden files and links are skipped. Scroll to browse the whole folder. Thumbnails load as you move.
2. Enter your prompt once. Select a thumbnail and check the highlighted image. When it’s ready, select **Apply prompt** or press **Ctrl+Enter**. Importing, browsing and selecting images are local actions. With both batch buttons off, only the highlighted image goes to OpenAI.
3. Immediately choose another thumbnail and apply the same prompt. Repeat for the pictures you want. You can also change the prompt, settings or save folder for your next edit. Each submission keeps its own image, instructions, settings and destination, even while queued.
4. Follow each numbered card in **Results**. Waiting jobs show **Queued** until a slot opens. Results can finish in any order. A card shows the source while waiting or editing, then the returned picture. Select **Open** or **Show file** on a saved card.

**Sort the gallery** using the menu below the thumbnails. Choose Name from A to Z or Z to A, or Date with the oldest or newest files first. Date uses the file’s last modification time when you imported the folder. Sorting keeps your selections, locks and selection order intact.

**Reselect** restores every picture in the last submission from this gallery, including the order, batch mode, locks and Rotation setting. It keeps your current prompt, settings and save folder. For example, select **Reselect**, change the prompt and press **Ctrl+Enter** to try a different edit on the same group. Reselect alone sends nothing. Retries leave the remembered selection unchanged. If an original is missing or has changed, the app leaves your current picks in place. Importing another folder or opening a single file clears the remembered group.

### Use several images at once

After **Import folder**, choose a button beside **Quick Edit**. Check the count beside **Prompt** before you submit. The count shows the initial requests. Retries can add more.

| Mode | Example with three selected pictures | Use it for |
| --- | --- | --- |
| **Split Batch** with no locks | **3 paid requests**, 3 separate results if all succeed | Give each picture the same lighting, framing or style. |
| **Combined Batch** | **1 paid request**, 1 result | Put the subject from one photo into a scene from another. |
| **Split Batch** with locks or **Combined Batch** with **Rotation** | With one locked reference and two unlocked pictures, **2 paid requests**, up to 2 results | Reuse the same reference for several pictures. |

1. Click thumbnails in the order you want. A border and number mark each pick. Click again to remove it. In **Split Batch**, **Select all** adds every remaining image in gallery order. The app checks the files locally. On a large folder this can take a while.
2. For **Combined Batch** with Rotation off, refer to the numbers in your prompt. For example, “Place the balloon from image 1 over the dunes in image 2.” All selected sources travel together in one edit. For **Split Batch**, write instructions that make sense for each picture on its own.
3. Review the selected count, paid requests, prompt, settings and **Save to** folder. Select **Apply prompt** or press **Ctrl+Enter** once. Choosing a mode or selecting pictures never sends an edit. Once the app accepts your group, it clears the unlocked selections and keeps the current mode for your next group.
4. Follow **Results**. Each request has its own card. A multi-image card initially shows the last image in that request. Hover over its title to see all the source names in order. Each request can succeed or fail independently, even if another finishes first.

### Keep a reference image selected

In either batch mode, click the open padlock at the upper right of a selected thumbnail to keep that picture selected after submission. You can lock up to **16 pictures**. Each request can contain **16 images total**, including all references.

In **Split Batch**, every locked picture becomes a shared reference. Leave the pictures you want to edit unlocked. Each request contains the references in selection order followed by one unlocked picture. Use up to **15 references** to leave room for that picture. For example, lock one style sample and select 20 portraits to queue 20 separate edits.

In **Combined Batch** with Rotation off, the numbers show the order in which the pictures travel together in one request. To reuse a reference with a series of pictures you choose one at a time, follow these steps.

1. Select a reference picture and lock it. Select a second picture. Apply your prompt.
2. The locked reference stays selected. Choose a third picture and apply again immediately, even while the first request is running. You get two independent edits, each with the same reference.
3. Lock more than one picture if you need to. The retained pictures keep their relative order and are renumbered from 1. To submit the retained pictures by themselves, change the prompt or a setting first.
4. Click a closed padlock to unlock the picture. It stays selected for the next edit, then clears. A failed check before submission leaves the selection intact.

![Combined Batch with a locked balloon, two unlocked selections and a one-request summary. Sunburst 2.6, Max quality, High complexity and Low moderation are selected.](docs/screenshots/quick-edit.png)

**Clear** removes all current picks and locks. Switching between Combined and Split keeps the selected pictures in order and removes locks. **Single edit**, clicking the active mode again, importing a folder or opening a single file resets the batch selection. These actions leave submitted edits alone.

### Use the same references for several pictures

**Rotation** pairs the locked pictures with one unlocked picture at a time. It leaves the orientation of your pictures alone. For example, select ten pictures and lock two. With Rotation on, **Apply prompt** queues **eight separate requests**. Each includes the same two references and one of the eight remaining pictures. Each successful request saves one PNG.

1. Choose **Combined Batch**. Select your reference pictures and close their padlocks. The circular arrow beside **Combined Batch** appears after you lock the first one.
2. Select the arrow to turn on **Rotation**. Arrows replace the selection numbers. Leave the pictures you want to edit unlocked. Pick them individually or use **Select all** to add the remaining pictures in gallery order.
3. Write one prompt for all targets. For example, “Use the colors of the first two images to repaint the last image. Keep its composition.” References go first in the order you selected them. The app queues targets in their own selection order. Each target is the last image in its request.
4. Check the **paid request count** beside **Prompt**. Selecting, locking and turning on Rotation are local steps. Press **Ctrl+Enter** or select **Apply prompt** to send the batch. You need at least one unlocked target.
5. When the queue accepts the batch, the targets clear. Rotation stays on and the references stay selected. Pick more targets and apply again immediately. A failed check before acceptance keeps your picks intact.

![Rotation with two locked references, eight unlocked targets and an eight-request preview. Sunburst 2.6, Max quality, High complexity and Low moderation are selected.](docs/screenshots/rotation.png)

Use **1 to 15 locked references** and as many targets as you need. Each request fits the 16-image limit. Select the arrow again to restore the numbers and combine everything in one edit. If more than 16 pictures are selected, the app keeps them and waits for you to reduce the selection or turn Rotation back on. Removing the last lock, clearing the selection or leaving Combined Batch turns Rotation off.

### Run a long queue

- **Parallel edits** at the bottom of the window sets how many edits can run at once across all modes. It starts at **5** each session. Choose **1–10** at any time. Raising the limit starts more waiting jobs. Lowering it lets requests already sent finish before the app fills more slots.
- **Split Batch** and **Rotation** have no fixed queue length limit. You can add more edits while others run. For example, if you queue 100 edits with **Parallel edits** set to 5, the next waiting edit starts whenever a slot opens. With Rotation off, **Combined Batch** sends up to **16 images** in one request. The app never splits that request automatically.
- Each entry keeps its own instructions, settings, source order and save folder. Leave the original files in place. The app checks that each file still matches the selected copy as it loads the pixels. A changed or missing source fails locally, and later entries continue.
- **Stop pending** cancels all unsent requests, including queued retries. It leaves completed results alone. Requests already sent still finish and may incur charges, but they won’t trigger automatic retries.
- **Clear finished** removes saved, failed and stopped cards and their retry actions. It leaves files on disk, pending jobs and images waiting for a local save intact.

### Retry a failed edit or save

| Action | What happens | API charges |
| --- | --- | --- |
| **Retry** on a failed card | Adds that edit to the end of the queue. Rotation repeats only the failed target with its original references. Other edits repeat the original group or single picture. | One new request if sent |
| **Retry failed (number)** | Adds all eligible failures to the end in their original order. The number shows how many new requests you are authorizing. | Up to the displayed number of requests |
| **Auto retry** | If enabled when an edit fails, adds one attempt to the end of the queue behind all waiting jobs. | Up to one extra request per edit |
| **Retry save** | Saves an image already returned by OpenAI to the folder currently shown under **Save to**. | No new request |

![Results with Parallel edits set to three, a failed edit, one queued edit and controls for Stop pending, Auto retry, Retry failed and Clear finished](docs/screenshots/queue.png)

Generation retries use the **original** prompt, settings, images and destination. Manual retries use your current API key. An automatic retry uses the key from the failed attempt. If you want different instructions or settings after a rejection, start a new edit.

**Auto retry** starts off each session. In **Results**, check the box to include failures from that point on, even for jobs already running. This includes rejections, timeouts and files that become unavailable while queued. The app checks each original again before upload. If the file is still missing or has changed, the attempt fails locally. Turning the box off prevents new automatic retries. Use **Stop pending** to cancel retries already queued.

Only one automatic retry is allowed for the same edit, even if you retry it manually later. Only the most recent failed card offers another manual retry. Successful, stopped and unfinished jobs and results waiting for a local save are excluded.

The gallery, locks, queue and retries last only for this session. Keep the app open to finish your work. If three returned images need saving, the app pauses new transfers to protect the results in memory. Choose a writable folder and use **Retry save** to continue. Earlier queued edits keep their original destination.

### Edit one image or replace it as you go

1. Drag one local PNG, JPEG or WebP file into the window, click the source area or select **Browse**. **Paste** accepts a copied image or a single copied file.
2. Check the source preview, prompt and settings. Select **Apply prompt** or press **Ctrl+Enter** once. The app checks that it can save to your folder before sending anything.
3. Drop, browse for or paste the next image whenever you’re ready. The prompt and settings stay in place. Press **Ctrl+Enter** again. You can switch between the gallery and a single source without losing submitted jobs.
4. Once a result shows **Saved**, use **Open** to view the new PNG, **Show file** to locate it in your file manager or **Open folder** for the current destination. With several results, **All** shows the session list and **Preview** returns to the current single-image result.

![Editor showing an alpine lake and sunset example with Sunburst 2.6, Max quality, High complexity, Low moderation and the Saved indicator](docs/screenshots/saved-edit.png)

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

Open **Color themes** with the palette button. The download includes 13 JAM themes with light and dark versions. **System Default** comes first, followed by the themes in alphabetical order.

1. Select the **sun** or **moon** on a paired card to try the other version. Only the miniature APImagen editor changes. Compare the image icon, color strip and **Apply prompt** button before choosing.
2. Select the card to apply the version shown. Choose **Done** to close the picker.
3. To switch later, select the sun or moon on the main toolbar. With a pair, this switches to its partner. With an unpaired theme or a standard mode, it switches to the opposite standard mode.
4. To follow your desktop again, choose **System Default** in the picker. You can also right-click or **Shift+click** the toolbar sun or moon. High contrast takes priority while your desktop reports it.

![Color themes picker with System Default, miniature APImagen editors and controls to preview light and dark JAM themes](docs/screenshots/themes.png)

With a card focused, **Arrow keys**, **Home** and **End** select and apply a card. Use **Tab** to reach a preview button and **Space** to try the other version. **Esc** closes the picker and keeps the last applied choice.

### Add, remove or export themes

Open **Color themes** and choose **Add/remove themes**. The list shows each version and the file it belongs to.

- **Installed themes** come from `app/assets/JAM Themes.json` inside the extracted folder. Replacing this file replaces all installed themes, including any changes you made. A new copy can bring back removed defaults.
- **Personal themes** stay in `User Themes.json` in your APImagen settings folder. The first successful import creates it. Personal themes and your personal selection still work if the installed file changes or goes missing.

APImagen reads both files at startup and when you reopen **Color themes**. It leaves older combined libraries untouched and ignores them. Standard Light and Dark choices carry over. An unavailable selection falls back to **System Default**. You can still import themes if both files are missing.

- **Add themes…** imports a local JSON theme or collection from [JAM Theme Builder](https://github.com/JramJAM/Theme-Builder). APImagen adds themes to the personal file and leaves the import source alone. It skips unchanged defaults and existing personal IDs. A personal theme takes priority over an installed theme with the same ID, regardless of capitalization. Different IDs can share a name. Choose **Close** and select a card to apply it.
- **Remove…** asks you to confirm with **Remove**. This edits the file shown in the confirmation. Removing a personal override reveals the installed version. Removing one partner leaves the other available. Removing the active version restores **System Default**.
- **Export…** beside a version saves it as JSON. For a linked pair, choose **Export theme…** for just that version, **Export light and dark together…** for one file containing both, or **Export light and dark separately…** to choose a folder and create two files in one step. Import both files to reunite the pair.
- **Export collection…** saves the whole library in one JSON file. Choose a new file name for each export. For two separate files, choose a folder where neither name is in use.

### Use the editor in a browser

**Only pair a device you trust.** A paired browser can see your images and prompt, change the shared editor and submit paid edits. The API key and save folder stay on the desktop. Browser access starts off each time you launch the app.

1. Select **Start Server** on the desktop. Open the displayed address on this computer or use the Tailscale address on a connected device if shown. Keep the address and code private. Do not expose the server to the public internet.
2. Enter the eight-digit **One-time code** in the browser and choose **Connect**. Use **Pair** on the desktop to show the details again. Reloading the page requires a new code.
3. Use **Browse** or **Import folder** to send images from your device to the desktop. Review the shared prompt, selection and request count before applying an edit. Results save on the desktop. Choose **Download PNG** for a copy on your device.
4. Choose **Disconnect** to leave from this browser or **Stop Server** on the desktop to disconnect all browsers. Edits already queued continue.

The browser shares the desktop's appearance. Under **Color themes** you can preview and apply cards. Personal themes and themes from a modified installed file use generic labels to keep private names off the browser.

For **Add themes…** or **Export collection…**, open **Add/remove themes** and choose the action. To remove a version or export it alone or with its partner, first choose **Theme and mode**. Finish on the desktop, where you confirm the request and choose any files or folders. The browser receives no theme files or paths. Select **Block theme requests** on the desktop to decline and prevent further management requests until the server restarts.

### Keyboard shortcuts

| Shortcut | Action |
| --- | --- |
| **Ctrl+O** | Choose or replace the source. |
| **Ctrl+Shift+O** | Import a folder into Quick Edit. |
| **Arrow keys**, **Home**, **End** | Move between focused gallery thumbnails. In a batch this moves focus without changing the selection. |
| **Space** or **Enter** | Select the focused thumbnail, toggle a lock or turn Rotation on or off. Use **Tab** to move between controls. |
| **Ctrl+Shift+V** | Paste a copied image or file, even while typing a prompt. |
| **Ctrl+V** | Paste text in the prompt or paste an image when focus is elsewhere in the editor. |
| **Ctrl+Enter** | Apply the prompt to the selected image or batch. If the main button says **Retry save**, save the existing result locally. |

## System Requirements

- A 64-bit x86 Windows 11 PC or a 64-bit x86 Linux desktop with Wayland, X11 or XWayland. WSL 2 needs a graphical display such as WSLg. The Linux build was tested on Ubuntu 26.04 under WSL 2 with an isolated X11 display.
- A connection to OpenAI, an API project with access to the selected model and available API billing. Check [API pricing](https://openai.com/api/pricing/) before editing.
- A writable folder with room for your PNGs. Use a private folder if you do not want results synced by a cloud storage service.

## Installation

1. Open the [latest JAM APImagen release](https://github.com/JramJAM/APImagen/releases/latest). Under **Assets**, choose the ZIP starting with **JAM.APImagen-Windows-** for Windows or the tar.gz starting with **JAM.APImagen-Linux-** for Linux. The **Source code** downloads are for developers.
2. Extract the entire archive into a new folder. Keep the lowercase **app** folder beside the launcher. Both downloads include the .NET runtime and an offline copy of this manual in **app/README.md**. Open it with a Markdown viewer to see the included screenshots.
3. On Windows, double-click **JAM APImagen.exe**. On Linux, open **JAM APImagen** in the top folder. If prompted, allow it to run as a program. From a terminal in that folder, run `./"JAM APImagen"`.

To update, finish any queued edits, save any results still in memory and close the old copy. Extract the new version into a separate folder and open it. Your saved preferences are stored separately. Keep any images you saved in the old folder.

## Troubleshooting

- **Apply prompt is unavailable** — Select valid images, wait for preparation to finish and enter a prompt of up to 32,000 characters. If replacing the image fails, choose it again before applying.
- **Empty gallery or unavailable thumbnail** — Check that the folder contains supported images directly inside it. Damaged images do not stop you from selecting another. Import the folder again to refresh its contents.
- **Queue appears paused** — Check for results marked **Needs save**. Free space or choose a writable folder, then retry saving those images. For a large selection, wait for the local file checks to complete.
- **Theme will not import** — Choose a local JSON export from JAM Theme Builder. Each theme needs five colors and 40 color roles. The file and saved library each have a 16 MiB limit. IDs must be unique within the file, even if they differ only in capitalization.
- **A paired theme shows only one version** — Import the other version too. The two versions must link to each other and use opposite modes.
- **Only this computer can connect** — Check that Tailscale is connected on both devices and allows the connection. Stop and restart the server on the desktop to check again.
- **Image is too large** — Use a still image up to 50 MiB, 50 megapixels and 16,384 pixels per side. The prepared upload must also fit the API data URL limit, roughly 15 MiB of image data. Export a smaller JPEG copy if necessary.
- **Retry save appears** — Keep the app open. Free some space or choose another folder with **Change…**, then select **Retry save**. The result stays in memory and saving it again makes no API request. Closing and discarding it loses that result.
- **Key, model or billing error** — Check the key, model permissions, organization verification and API usage limits in your OpenAI project.
- **Connection lost or edit timed out** — Check **Results** and [API usage](https://platform.openai.com/usage) before submitting again. OpenAI may have processed the first request. If **Auto retry** was on, a second request may already be queued or billed.
- **Linux cannot show a file** — Check that your desktop has a file manager. If selecting the file is unsupported, the app tries to open its folder. The result name and folder also appear in the editor.

Bundled components retain their [third-party licenses](THIRD-PARTY-NOTICES.txt).

---

This software is source-available under the [MIT License with Commons Clause v1.0](LICENSE).
