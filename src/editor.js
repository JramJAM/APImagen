"use strict";

const $ = id => document.getElementById(id);
const clone = id => $(id).content.cloneNode(true);
const fields = ["model", "quality", "complexity", "moderation"];
const numberFormat = new Intl.NumberFormat();

function write(element, value) {
    if (element.textContent !== value) element.textContent = value;
}

function fill(select, labels, index) {
    if (select.length !== labels.length || labels.some((label, i) => select.options[i].text !== label)) {
        select.replaceChildren(...labels.map(label => new Option(label)));
    }
    if (select.selectedIndex !== index) select.selectedIndex = index;
}

// As in the GTK picker, animate only a change of applied appearance. The
// browser retargets transitions from the currently displayed colors. Keep
// the rule active for a full fade after the most recent switch.
let fadeFrame;
function setTheme(state, previous) {
    const root = document.documentElement;
    if (!previous || !state || previous.contrast || state.contrast || document.hidden) {
        cancelAnimationFrame(fadeFrame);
        root.classList.remove("fading");
    } else if (state.theme !== previous.theme || state.dark !== previous.dark ||
        (state.catalog !== previous.catalog && state.palette)) {
        cancelAnimationFrame(fadeFrame);
        root.classList.add("fading");
        let start;
        function finish(now) {
            start ??= now;
            if (now - start < 200) fadeFrame = requestAnimationFrame(finish);
            else root.classList.remove("fading");
        }
        fadeFrame = requestAnimationFrame(finish);
    }
    if (state) root.dataset.mode = state.dark ? "dark" : "light";
    else delete root.dataset.mode;
    root.classList.toggle("contrast", Boolean(state?.contrast));
    const palette = state?.contrast ? null : state?.palette;
    root.style.setProperty("--scrimOpacity", Number.isFinite(palette?.scrimOpacity) ? String(palette.scrimOpacity) : "");
    for (const name of ["ink", "accent", "surface", "background", "canvas", "muted", "line", "positive",
        "warning", "focus", "primary", "onPrimary", "secondary", "onSecondary", "hover", "onHover",
        "pressed", "onPressed", "chosen", "onChosen", "edge", "input", "inputText", "placeholder",
        "inputBorder", "scrim"]) {
        const color = palette?.[name];
        root.style.setProperty("--" + name, /^#[0-9a-f]{6}$/i.test(color) ? color : "");
    }
    root.style.removeProperty("--on-accent");
    if (/^#[0-9a-f]{6}$/i.test(palette?.accent)) {
        const [r, g, b] = [1, 3, 5].map(offset => {
            const c = parseInt(palette.accent.slice(offset, offset + 2), 16) / 255;
            return c <= .04045 ? c / 12.92 : ((c + .055) / 1.055) ** 2.4;
        });
        const luminance = .2126 * r + .7152 * g + .0722 * b;
        root.style.setProperty("--on-accent", luminance > .179 ? "black" : "white");
    }
}

// A preview belongs to this open dialog, never the shared editor. The server
// supplies only display colors, safe labels and revision-checked option indices.
function colorThemes(api, change) {
    const picker = $("themePicker"), grid = $("themeGrid"), toggle = $("toggleTheme");
    const manager = $("themeManager"), target = $("themeTarget"), actions = $("themeActions");
    let state, catalog, cards = [], requestNumber = 0;
    let targets = [], chosenHandle, catalogReady = false;
    const mode = theme => theme.dark ? "Dark" : "Light";
    const label = theme => theme.name + " (" + mode(theme) + ")";
    const icon = (button, dark) => button.querySelector("use").setAttribute("href", dark ? "#moon" : "#sun");
    toggle.onclick = event => change("toggleTheme", { value: event.shiftKey });
    toggle.oncontextmenu = event => {
        event.preventDefault();
        if (!toggle.disabled) change("toggleTheme", { value: true });
    };
    $("themeDone").onclick = () => picker.close();
    $("systemTheme").onclick = () => change("theme", { value: 0 });

    // The browser asks the desktop to open its matching command. A successful
    // response acknowledges that request only. All file choices stay local.
    function updateActions() {
        const choice = targets[target.selectedIndex - 1];
        actions.disabled = !catalogReady || $("systemTheme").disabled;
        $("exportCollection").disabled = !targets.length;
        target.disabled = !targets.length;
        $("linkedActions").hidden = !choice?.partner;
        for (const button of actions.querySelectorAll("[data-operation]")) {
            if (!["add", "collection"].includes(button.dataset.operation)) button.disabled = !choice;
        }
        write($("manageStatus"), state.themeManagerOpen ? "Continue on desktop. Check the result there." :
            !catalogReady ? "Waiting for the theme list…" : !targets.length ? "No themes added yet." :
            choice?.partner ? "Linked with " + label(choice.partner) + "." : "");
    }

    function loadTargets() {
        targets = [];
        for (const { current, alternate } of cards) {
            targets.push({ theme: current, partner: alternate });
            if (alternate) targets.push({ theme: alternate, partner: current });
        }
        targets.sort((a, b) => a.theme.name.localeCompare(b.theme.name, undefined, { sensitivity: "accent" })
            || Number(a.theme.dark) - Number(b.theme.dark) || a.theme.index - b.theme.index);
        const index = targets.findIndex(item => item.theme.handle === chosenHandle);
        if (index < 0) chosenHandle = null;
        fill(target, ["Choose a theme and mode", ...targets.map(item => label(item.theme))], index + 1);
        updateActions();
    }

    $("manageThemes").onclick = () => {
        write($("manageError"), "");
        chosenHandle = null;
        loadTargets();
        manager.showModal();
    };
    $("manageClose").onclick = () => manager.close();
    target.onchange = () => {
        chosenHandle = targets[target.selectedIndex - 1]?.theme.handle;
        updateActions();
    };
    for (const button of actions.querySelectorAll("[data-operation]")) {
        button.onclick = () => {
            if (actions.disabled || state.themeManagerOpen || !catalogReady || state.catalog !== catalog) return;
            const operation = button.dataset.operation;
            const value = { operation };
            if (operation !== "add" && operation !== "collection") {
                const choice = targets[target.selectedIndex - 1];
                if (!choice || choice.theme.handle !== chosenHandle) return;
                if ((operation === "pair" || operation === "split") && !choice.partner) return;
                value.handle = chosenHandle;
            }
            change("manageTheme", { value });
        };
    }

    function show(card) {
        const { current, alternate, root } = card;
        const option = root.querySelector(".themeOption"), variant = root.querySelector(".variant");
        option.title = label(current) + (current.description ? "\n" + current.description : "");
        option.setAttribute("aria-label", option.title);
        write(root.querySelector("strong"), current.name);
        write(root.querySelector(".themeDescription"), current.description);
        const sample = root.querySelector(".sample");
        for (const [role, color] of Object.entries(current.colors)) sample.style.setProperty("--" + role, color);
        current.swatches.forEach((color, i) => sample.style.setProperty("--s" + (i + 1), color));
        variant.hidden = !alternate;
        root.querySelector(".modeBadge").hidden = Boolean(alternate);
        if (alternate) {
            icon(variant, current.dark);
            write(variant.querySelector("span"), mode(current));
            variant.title = "Preview " + label(alternate) + ". Select the card to apply it.";
            variant.setAttribute("aria-label", variant.title);
        } else write(root.querySelector(".modeBadge"), mode(current));
    }

    function arrange() {
        const focused = document.activeElement;
        cards.sort((a, b) => a.current.name.localeCompare(b.current.name, undefined, { sensitivity: "accent" })
            || a.order - b.order);
        cards.forEach((card, i) => {
            if (grid.children[i + 1] !== card.root) grid.insertBefore(card.root, grid.children[i + 1] || null);
            card.root.querySelector(".themeOption").setAttribute("aria-pressed", String(card.current.index === state.theme));
        });
        if (grid.contains(focused)) focused.focus();
    }

    function flip(card) {
        [card.current, card.alternate] = [card.alternate, card.current];
        show(card);
    }

    function create({ first, second }, overrides) {
        const root = clone("themeCard").firstElementChild;
        const card = { current: first, alternate: second, root, order: Math.min(first.index, second?.index ?? first.index) };
        // Each cover has its own gradient stops, even when two cards show
        // different modes. Only numeric catalog positions enter local IDs.
        for (const gradient of root.querySelectorAll("linearGradient")) {
            gradient.id = gradient.dataset.layer + card.order;
            root.querySelector("." + gradient.dataset.layer).setAttribute("fill", "url(#" + gradient.id + ")");
        }
        root.querySelector(".themeOption").disabled = $("systemTheme").disabled;
        root.querySelector(".themeOption").onclick = () => change("theme", { value: card.current.index });
        root.querySelector(".variant").onclick = () => {
            flip(card);
            arrange();
            root.scrollIntoView({ block: "nearest" });
        };
        const manual = second && overrides.has(state.dark ? first.handle : second.handle);
        if (second && (manual ? first.dark === state.dark : first.dark !== state.dark)) flip(card);
        else show(card);
        return card;
    }

    function refresh() {
        $("systemTheme").setAttribute("aria-pressed", String(state.theme === 0));
        const match = cards.find(c => c.current.index === state.theme || c.alternate?.index === state.theme);
        const selected = match && (match.current.index === state.theme ? match.current : match.alternate);
        const title = selected ? (match.alternate ? label(selected) : selected.name)
            : ["System Default", "Light mode", "Dark mode"][state.theme];
        write($("themeStatus"), title ? title + " selected." : "");
        write($("themeHint"), state.contrast ? "High contrast takes priority. Your choice applies when it ends." :
            cards.some(c => c.alternate) ? "Use the sun or moon to preview. Select a card to apply it." :
            cards.length ? "Choose a theme to apply it immediately." : "Use Add/remove themes to import a JSON theme or collection.");
        arrange();
    }

    async function populate(keepPreviews = false) {
        const ticket = ++requestNumber;
        catalog = state.catalog;
        catalogReady = false;
        $("manageThemes").disabled = true;
        if (manager.open) updateActions();
        const dark = state.dark;
        const overrides = new Set(keepPreviews ? cards.filter(card => card.alternate && card.current.dark !== dark)
            .map(card => card.current.handle) : []);
        const restore = grid.contains(document.activeElement);
        for (const card of cards) card.root.remove();
        cards = [];
        write($("themeHint"), "Loading themes…");
        write($("themeStatus"), "");
        try {
            const data = await api("themes");
            if (ticket !== requestNumber || !picker.open || !picker.isConnected) return;
            if (data.catalog !== catalog) {
                catalog = null;
                write($("themeHint"), "Waiting for the desktop theme list…");
                return;
            }
            if (dark !== state.dark) overrides.clear();
            cards = data.cards.map(pair => create(pair, overrides));
            catalogReady = true;
            $("manageThemes").disabled = false;
            if (manager.open) loadTargets();
            refresh();
            if (restore && (document.activeElement === document.body || grid.contains(document.activeElement)))
                (grid.querySelector('[aria-pressed="true"]') ?? $("systemTheme")).focus();
        } catch {
            if (ticket === requestNumber && picker.isConnected) {
                write($("themeHint"), "Reopen Color themes to try again.");
                if (manager.open) write($("manageError"), "Could not load themes. Reopen Color themes to try again.");
            }
        }
    }

    $("theme").onclick = () => {
        write($("themeError"), "");
        picker.showModal();
        populate();
    };
    grid.onkeydown = event => {
        if (!event.target.matches(".themeOption") || event.ctrlKey || event.metaKey || event.altKey) return;
        const items = [...grid.querySelectorAll(".themeOption")];
        const i = items.indexOf(event.target), last = items.length - 1;
        const columns = getComputedStyle(grid).gridTemplateColumns.split(" ").length;
        const destination = {
            Home: 0, End: last, ArrowLeft: i - 1, ArrowRight: i + 1, ArrowUp: i - columns,
            ArrowDown: !i ? 1 : Math.floor((i - 1) / columns) === Math.floor((last - 1) / columns) ? i : i + columns
        }[event.key];
        if (destination === undefined) return;
        event.preventDefault();
        const target = items[Math.max(0, Math.min(last, destination))];
        target.focus();
        target.click();
    };
    return next => {
        const modeChanged = state?.dark !== next.dark;
        const selectedChanged = state?.theme !== next.theme || state?.contrast !== next.contrast;
        const managerClosed = state?.themeManagerOpen && !next.themeManagerOpen;
        state = next;
        $("desktopThemes").hidden = $("themePending").hidden = !state.themeManagerOpen;
        icon(toggle, state.dark);
        toggle.title = state.contrast ? "High contrast is active" :
            "Click to switch to " + (state.partner || (state.dark ? "light mode" : "dark mode")) +
            ". Right-click or Shift-click to restore System Default.";
        toggle.setAttribute("aria-label", toggle.title);
        if (!picker.open) return;
        if (manager.open) updateActions();
        // A native manager can change the collection several times before
        // closing. Keep the pending previews until its final state arrives.
        if (managerClosed || (!state.themeManagerOpen && catalog !== state.catalog)) return populate(!modeChanged);
        if (!modeChanged && !selectedChanged) return;
        if (modeChanged) for (const card of cards) {
            if (card.alternate && card.current.dark !== state.dark) flip(card);
        }
        refresh();
    };
}

class RequestError extends Error {
    constructor(status, message) {
        super(message);
        this.status = status;
    }
}

async function request(route, body, type, token, signal, binary = false) {
    const headers = { "Content-Type": type };
    if (token) headers.Authorization = "Bearer " + token;
    const response = await fetch(route, {
        method: "POST", body, headers, signal, cache: "no-store",
        credentials: "omit", redirect: "error", mode: "same-origin"
    });
    if (!response.ok) {
        const info = await response.json().catch(() => null);
        throw new RequestError(response.status, info?.error || "Request declined. Check the desktop app.");
    }
    return binary ? response.blob() : response.json();
}

let pairing;
$("pair").onsubmit = async event => {
    event.preventDefault();
    if (pairing || $("welcome").hidden) return;
    pairing = new AbortController();
    $("connect").disabled = true;
    $("pairMessage").textContent = "";
    const code = $("code").value;
    $("code").value = "";
    const timeout = setTimeout(() => pairing.abort(), 10000);
    try {
        const { token } = await request("/pair", code, "text/plain", null, pairing.signal);
        if (token && !pairing.signal.aborted) startSession(token);
    } catch (error) {
        $("pairMessage").textContent = error.status === 401 ? "Check the code shown on your desktop." :
            error.status === 429 ? "Too many attempts. Wait 30 seconds and use the new desktop code." :
            "Could not connect. Check the server and your connection.";
        $("code").focus();
    } finally {
        clearTimeout(timeout);
        $("connect").disabled = false;
        pairing = null;
    }
};
window.addEventListener("pagehide", () => {
    pairing?.abort();
    $("code").value = "";
});

// Only visible previews own a blob URL. Queue at most three reads at once, and
// check identity after each read so recycled controls cannot show another image.
function imageLoader(api) {
    const records = new Map();
    let active = 0;
    const observer = new IntersectionObserver(entries => {
        for (const entry of entries) {
            const record = records.get(entry.target);
            if (!record) continue;
            record.visible = entry.isIntersecting;
            if (!record.visible) release(entry.target, record);
        }
        pump();
    }, { rootMargin: "100px" });

    function release(img, record) {
        if (record.url) URL.revokeObjectURL(record.url);
        record.url = null;
        img.removeAttribute("src");
    }

    function forget(img) {
        const record = records.get(img);
        if (record) release(img, record);
        observer.unobserve(img);
        records.delete(img);
    }

    function show(img, id, kind, version = "") {
        img.hidden = !id;
        const old = records.get(img);
        if (old && old.id === id && old.kind === kind && old.version === version) return;
        forget(img);
        if (!id) return;
        img.alt = "Loading preview…";
        records.set(img, { id, kind, version });
        observer.observe(img);
    }

    function pump() {
        for (const [img, record] of records) {
            if (active >= 3) break;
            if (!record.visible || record.busy || record.url || record.failed) continue;
            record.busy = true;
            active++;
            api("image", { id: record.id, kind: record.kind }).then(blob => {
                if (records.get(img) !== record || !record.visible) return;
                record.url = URL.createObjectURL(blob);
                img.alt = "Image preview";
                img.src = record.url;
            }).catch(() => {
                record.failed = true;
                if (records.get(img) === record) img.alt = "Preview unavailable";
            }).finally(() => {
                active--;
                record.busy = false;
                pump();
            });
        }
    }

    function dispose() {
        observer.disconnect();
        for (const [img, record] of records) release(img, record);
        records.clear();
    }
    return { show, forget, dispose };
}

// Bound the DOM independently of gallery and queue size. Keep existing buttons
// (including keyboard focus) and loaded images across updates on the same page.
function pagedList(listId, pagerId, template, size, loader, render) {
    const list = $(listId);
    const pager = $(pagerId);
    const [previous, counter, next] = pager.children;
    let page = 0, items = [];
    const rows = new Map();
    previous.onclick = () => update(items, page - 1);
    next.onclick = () => update(items, page + 1);

    function update(values, target = page) {
        items = values;
        const pages = Math.ceil(values.length / size);
        const current = Math.max(0, Math.min(target, pages - 1));
        if (current !== page) list.scrollTop = 0;
        page = current;
        pager.hidden = pages <= 1;
        previous.disabled = !page;
        next.disabled = page >= pages - 1;
        write(counter, (page + 1) + " / " + pages);
        const slice = values.slice(page * size, (page + 1) * size);
        const keys = new Set(slice.map(item => item.id ?? item.number));
        for (const [key, row] of rows) {
            if (keys.has(key)) continue;
            loader.forget(row.querySelector("img"));
            row.remove();
            rows.delete(key);
        }
        slice.forEach((item, index) => {
            const key = item.id ?? item.number;
            if (!rows.has(key)) rows.set(key, clone(template).firstElementChild);
            const row = rows.get(key);
            if (list.children[index] !== row) list.insertBefore(row, list.children[index] || null);
            render(row, item);
        });
    }
    return update;
}

function startSession(token) {
    const lifetime = new AbortController();
    const { signal } = lifetime;
    const urls = new Set();
    $("session").replaceChildren(clone("workspace"));
    $("session").hidden = true;
    $("welcome").hidden = true;
    const loader = imageLoader(api);
    const updateThemes = colorThemes(api, change);
    const tiles = pagedList("tiles", "imagePages", "tile", 48, loader, renderTile);
    const jobs = pagedList("jobs", "jobPages", "job", 32, loader, renderJob);
    const prompt = $("prompt");
    let state, pollTimer, pollBusy, generation = 0, writing = false, uploading = false;
    let draft = false, conflict = false, draftTimer, composing = false;
    let previewId, downloading;

    function disconnect(message, revoke = false) {
        if (signal.aborted) return;
        if (revoke) {
            fetch("/disconnect", {
                method: "POST", headers: { Authorization: "Bearer " + token },
                mode: "same-origin", credentials: "omit", redirect: "error", keepalive: true
            }).catch(() => {});
        }
        token = "";
        lifetime.abort();
        clearTimeout(pollTimer);
        clearTimeout(draftTimer);
        loader.dispose();
        for (const url of urls) URL.revokeObjectURL(url);
        urls.clear();
        prompt.value = "";
        state = null;
        $("session").replaceChildren();
        setTheme(null);
        $("welcome").hidden = false;
        $("pairMessage").textContent = message;
        $("code").focus();
    }

    $("disconnect").onclick = () => disconnect("Disconnected. Your desktop session is still open.", true);
    window.addEventListener("pagehide", () => disconnect("Pair again to continue.", true), { signal });
    document.addEventListener("visibilitychange", () => {
        if (!document.hidden) poll();
    }, { signal });

    function notify(message) {
        if (signal.aborted) return;
        $("alert").hidden = !message;
        write($("error"), message);
        if ($("themePicker").open) write($("themeError"), message);
        if ($("themeManager").open) write($("manageError"), message);
    }
    $("dismiss").onclick = () => notify("");

    async function send(route, body, type, binary = false, seconds = 60, cancel) {
        const controller = new AbortController();
        const abort = () => controller.abort();
        const timer = setTimeout(abort, seconds * 1000);
        signal.addEventListener("abort", abort);
        cancel?.addEventListener("abort", abort);
        try {
            signal.throwIfAborted();
            cancel?.throwIfAborted();
            const value = await request(route, body, type, token, controller.signal, binary);
            signal.throwIfAborted();
            return value;
        } catch (error) {
            if (error.status === 401) disconnect("Session ended. Enter a new pairing code to reconnect.");
            throw error;
        } finally {
            clearTimeout(timer);
            signal.removeEventListener("abort", abort);
            cancel?.removeEventListener("abort", abort);
        }
    }

    function api(action, fields = {}) {
        return send("/api", JSON.stringify({ action, ...fields }), "application/json",
            action === "image", action === "state" ? 10 : 90);
    }

    async function poll() {
        if (signal.aborted || pollBusy) return;
        clearTimeout(pollTimer);
        const before = generation;
        pollBusy = true;
        try {
            const next = await api("state", { since: state?.version });
            if (!next.unchanged && before === generation && !writing) render(next);
        } catch {
            disconnect("Connection lost. Check the desktop queue before submitting another edit.", true);
        } finally {
            pollBusy = false;
            if (!signal.aborted) pollTimer = setTimeout(poll, document.hidden ? 4000 : 1000);
        }
    }

    // One mutation at a time. Never replay a mutation, even after a timeout.
    // Discard poll responses that raced a write. The server checks the revision
    // the user saw, including the one captured before a confirmation or an upload.
    async function change(action, fields = {}, revision = state.revision) {
        if (signal.aborted || writing) return false;
        const focus = document.activeElement;
        writing = true;
        generation++;
        notify("");
        gate();
        try {
            const next = await api(action, { revision, ...fields });
            render(next, action);
            return true;
        } catch (error) {
            if (signal.aborted) return false;
            // Refresh controls after a rejected change even if the server
            // still has the same values as our previous successful poll.
            state.version = null;
            if (action === "prompt") conflict = true;
            notify(error instanceof RequestError ? error.message :
                "Could not confirm this action. Check the desktop and queue before trying again.");
            return false;
        } finally {
            generation++;
            writing = false;
            if (!signal.aborted) {
                gate();
                if (focus.isConnected && document.activeElement === document.body) focus.focus({ preventScroll: true });
                if (draft && !conflict && !composing) schedulePrompt();
            }
        }
    }

    function confirmAction(title, description, label, action, fields = {}) {
        if (writing || $("confirm").open) return;
        const revision = state.revision;
        write($("confirmTitle"), title);
        write($("description"), description);
        write($("proceed"), label);
        $("proceed").onclick = () => {
            $("confirm").close();
            if (state.revision !== revision) {
                notify("The shared editor changed. Review the latest settings and try again.");
                return;
            }
            change(action, fields, revision);
        };
        $("confirm").showModal();
    }
    $("cancel").onclick = () => $("confirm").close();
    $("apply").onclick = () => {
        const job = currentJob();
        if (job?.needsSave) {
            change("save", { number: job.number });
            return;
        }
        const choices = fields.map(field => state.choices[field][state.options[field]]).join(" · ");
        const retry = state.autoRetry ? "\nAuto retry can add one charge per failed edit." : "";
        confirmAction("Apply prompt?", state.requestCount + "\n" + choices +
            "\n\nSend the selected images and shared prompt to OpenAI? API charges apply." + retry,
            "Apply prompt", "apply");
    };
    $("autoRetry").onchange = () => {
        $("autoRetry").checked = state.autoRetry;
        if (state.autoRetry) change("autoRetry", { value: false });
        else confirmAction("Turn on auto retry?",
            "For this session, a failed edit can send one extra paid request at the end of the queue, even after a rejection or timeout. API charges apply.",
            "Turn on auto retry", "autoRetry", { value: true });
    };
    $("retryFailed").onclick = () => confirmAction("Retry failed edits?",
        "Add " + state.retryCount + (state.retryCount === 1 ? " new paid request" : " new paid requests") +
        " to the end of the queue using the original inputs. OpenAI API charges apply.",
        "Retry failed", "retryFailed");
    $("clear").onclick = () => confirmAction("Clear finished edits?",
        "Remove saved, failed and stopped entries and their retry actions from the shared queue. Saved files stay on your desktop.",
        "Clear finished", "clear");
    for (const action of ["stop", "selectAll", "deselect", "reselect"]) {
        $(action).onclick = () => change(action);
    }
    $("rotation").onchange = () => change("rotation", { value: $("rotation").checked });
    for (const button of $("modes").children) {
        button.onclick = () => {
            const value = button.dataset.mode;
            if (value !== state.mode) change("mode", { value });
        };
    }
    fill($("parallel"), Array.from({ length: 10 }, (_, i) => String(i + 1)), 0);
    for (const field of [...fields, "sort", "parallel"]) {
        const select = $(field);
        select.onchange = () => {
            const value = select.selectedIndex + (field === "parallel" ? 1 : 0);
            if (fields.includes(field)) change("option", { field, value });
            else change(field, { value });
        };
    }

    function schedulePrompt() {
        clearTimeout(draftTimer);
        if (!draft || composing || conflict || Array.from(prompt.value).length > 32000) return;
        draftTimer = setTimeout(() => {
            if (!writing && draft && !conflict && !composing) change("prompt", { value: prompt.value });
        }, 400);
    }
    prompt.oncompositionstart = () => { composing = true; };
    prompt.oncompositionend = () => { composing = false; schedulePrompt(); };
    prompt.oninput = () => {
        draft = true;
        gate();
        schedulePrompt();
    };
    $("useShared").onclick = () => {
        prompt.value = state.prompt;
        conflict = draft = false;
        gate();
    };
    $("useDraft").onclick = () => change("prompt", { value: prompt.value });

    function currentJob() {
        return !state.gallery && state.jobs.find(job => job.number === state.currentJob);
    }

    function gate() {
        const length = Array.from(prompt.value).length;
        const over = length > 32000;
        write($("characters"), numberFormat.format(length) + " / 32,000");
        $("characters").classList.toggle("warning", over);
        $("conflict").hidden = !conflict;
        write($("shared"), conflict ? state.prompt : "");
        write($("sync"), conflict ? "Your draft hasn’t synced. Choose which prompt to keep." :
            over ? "Shorten the prompt to sync it." : draft ? "Syncing…" : "Shared with desktop");
        $("sync").classList.toggle("warning", conflict || over);
        $("useDraft").disabled = writing || over;
        $("useShared").disabled = writing;
        const busy = writing || uploading || !state.canReplace;
        $("browse").disabled = $("import").disabled = busy;
        $("apply").disabled = writing || uploading || !state.canApply ||
            (!currentJob()?.needsSave && (!state.keyReady || draft || composing || over));
        const themeBusy = writing || Boolean(state.themeManagerOpen);
        $("toggleTheme").disabled = themeBusy || state.contrast;
        $("theme").disabled = writing;
        $("themeActions").disabled = themeBusy || $("manageThemes").disabled;
        for (const option of $("themeGrid").querySelectorAll(".themeOption")) option.disabled = themeBusy;
        for (const field of [...fields, "parallel", "autoRetry"]) $(field).disabled = writing;
        $("stop").disabled = writing;
        $("clear").disabled = writing || !state.canClear;
        $("retryFailed").disabled = writing || !state.retryCount || !state.keyReady;
        for (const button of $("modes").children) button.disabled = busy || !state.images.length;
        $("rotation").disabled = $("sort").disabled = busy;
        $("reselect").disabled = busy || !state.canReselect;
        $("deselect").disabled = busy || !state.images.some(item => item.order);
        $("selectAll").disabled = busy || state.images.every(item => item.order);
        for (const button of $("tiles").querySelectorAll(".pick, .lock")) button.disabled = busy;
        for (const button of $("jobs").querySelectorAll(".save, .retry")) {
            button.disabled = writing || (button.classList.contains("retry") && !state.keyReady);
        }
    }

    function render(next, action) {
        // A successful write can acknowledge an earlier draft while the user
        // is still typing. Keep newer text. Never merge another editor's change.
        // Textareas normalize Windows line breaks on assignment.
        next.prompt = next.prompt.replace(/\r\n?/g, "\n");
        if (!draft || next.prompt === prompt.value) {
            if (next.prompt !== prompt.value) prompt.value = next.prompt;
            draft = conflict = false;
        } else if (action === "prompt") conflict = false;
        else if (next.prompt !== state.prompt) conflict = true;
        const reset = !state || state.images[0]?.id !== next.images[0]?.id || state.sort !== next.sort;
        const newJobs = !state || state.jobs.at(-1)?.number !== next.jobs.at(-1)?.number;
        setTheme(next, state);
        state = next;
        $("session").hidden = false;
        updateThemes(state);
        for (const field of fields) fill($(field), state.choices[field], state.options[field]);
        $("parallel").selectedIndex = state.parallel - 1;
        $("autoRetry").checked = state.autoRetry;
        $("autoNotice").hidden = !state.autoRetry;
        $("key").hidden = state.keyReady;
        $("paused").hidden = !state.paused;
        $("recovery").hidden = !state.jobs.some(job => job.needsSave);
        $("stop").hidden = !state.canStop;
        const queued = state.jobs.filter(job => job.status === "Queued").length;
        const active = state.jobs.filter(job => ["Preparing", "Editing", "Saving"].includes(job.status)).length;
        write($("summary"), state.jobs.length ? active + " active · " + queued + " queued · " +
            state.summary : "No edits yet");
        write($("retryFailed"), "Retry failed (" + state.retryCount + ")");
        write($("jobCount"), String(state.jobs.length));
        write($("badge"), state.jobs.length ? String(state.jobs.length) : "");
        write($("requests"), state.requestCount);
        write($("apply"), state.applyLabel);
        write($("notice"), state.notice || "");
        write($("problem"), state.problem || "");
        write($("sourceHeading"), state.gallery ? "Quick Edit" : "Single edit");
        $("gallery").hidden = !state.gallery;
        $("single").hidden = state.gallery;
        $("rotationLabel").hidden = !state.canRotate;
        $("rotation").checked = state.rotation;
        $("sort").selectedIndex = state.sort;
        $("selectAll").hidden = !state.canSelectAll;
        $("deselect").hidden = state.mode === "Single";
        for (const button of $("modes").children) {
            button.setAttribute("aria-pressed", String(button.dataset.mode === state.mode));
        }
        write($("modeHint"), state.mode === "Single" ? "Choose one image to edit." :
            state.rotation || state.mode === "Split" ? "One edit per unlocked image. Locked references go into every edit." :
            "Select up to 16 images in order for one result. Lock a reference to enable Rotation.");
        write($("selection"), state.selectionInfo);
        const restore = action === "reselect" ? state.images.findIndex(item => item.order === 1) : -1;
        tiles(state.images, restore >= 0 ? Math.floor(restore / 48) : reset ? 0 : undefined);
        if (reset) $("tiles").scrollTop = 0;
        if (restore >= 0) $("tiles").children[restore % 48]?.scrollIntoView({ block: "nearest" });
        jobs(state.jobs.slice().reverse(), newJobs ? 0 : undefined);
        if (newJobs) $("jobs").scrollTop = 0;
        if (previewId && !state.images.some(item => item.id === previewId) &&
            state.source?.id !== previewId && !state.jobs.some(item => jobId(item) === previewId)) {
            $("preview").close();
        }
        renderComparison();
        gate();
    }

    const jobId = job => "job-" + job.number;
    const hasResult = job => job?.saved || job?.needsSave;

    function renderComparison() {
        const source = state.gallery ? null : state.source;
        const job = currentJob();
        const ready = hasResult(job);
        $("original").setAttribute("aria-label", source ? "Preview source" : "Choose images");
        $("empty").hidden = Boolean(source);
        loader.show($("original").querySelector("img"), source?.id, "preview");
        write($("sourceName"), source ? source.name + "\n" + source.width + " × " + source.height : "");
        $("result").disabled = !ready;
        $("result").setAttribute("aria-label", ready ? "Preview result" : "Result preview unavailable");
        $("download").hidden = !ready;
        loader.show($("result").querySelector("img"), ready ? jobId(job) : null, "preview", job?.status);
        write($("resultHint"), ready ? "" : job ? job.status + " · " + job.time : "Your edit will appear here");
        write($("resultStatus"), ready ? job.status : "");
        $("original").onclick = () => source ? preview(source.id, source.name) : $("browse").click();
        $("result").onclick = () => preview(jobId(job), job.title, job);
        $("download").onclick = () => download(job);
    }

    function renderTile(row, item) {
        const pick = row.querySelector(".pick");
        const lock = row.querySelector(".lock");
        const expand = row.querySelector(".expand");
        const selected = item.order > 0;
        const command = { id: item.id };
        pick.setAttribute("aria-pressed", String(selected));
        pick.setAttribute("aria-label", item.name + (selected ? ", selected " + item.order : "") +
            (item.locked ? ", locked reference" : "") + (item.status ? ", " + item.status : ""));
        pick.title = item.name;
        pick.onclick = () => change("select", command);
        lock.hidden = !selected || state.mode === "Single";
        lock.setAttribute("aria-pressed", String(item.locked));
        lock.setAttribute("aria-label", (item.locked ? "Unlock " : "Lock ") + item.name);
        lock.title = item.locked ? "Unlock this reference" : "Keep as a reference for the next edit";
        lock.querySelector("use").setAttribute("href", item.locked ? "#lockIcon" : "#unlockIcon");
        lock.onclick = () => change("lock", command);
        expand.setAttribute("aria-label", "Preview " + item.name);
        expand.title = "Enlarge preview";
        expand.onclick = () => preview(item.id, item.name);
        write(row.querySelector(".name"), item.name);
        const order = row.querySelector(".order");
        order.hidden = !selected;
        write(order, state.rotation ? "↻ " + item.order : String(item.order));
        const status = row.querySelector(".status");
        status.hidden = !item.status;
        write(status, item.status);
        loader.show(row.querySelector("img"), item.id, "thumb", selected);
    }

    function renderJob(row, job) {
        const thumb = row.querySelector(".thumbnail");
        const png = row.querySelector(".png");
        const retry = row.querySelector(".retry");
        const save = row.querySelector(".save");
        const available = hasResult(job) || job.hasPreview;
        thumb.disabled = !available;
        thumb.setAttribute("aria-label", "Preview edit " + job.number);
        thumb.onclick = () => preview(jobId(job), job.title, job);
        loader.show(thumb.querySelector("img"), available ? jobId(job) : null, "thumb", job.status);
        row.classList.toggle("saved", job.saved);
        write(row.querySelector("strong"), job.title);
        const note = job.status === "Failed" ? job.retryLabel : "";
        write(row.querySelector("small"), [job.status, job.time, note].filter(Boolean).join(" · "));
        write(row.querySelector("p"), job.problem || "");
        png.hidden = !hasResult(job);
        png.onclick = () => download(job);
        save.hidden = !job.needsSave;
        save.onclick = () => change("save", { number: job.number });
        retry.hidden = !job.canRetry;
        retry.onclick = () => confirmAction("Retry edit #" + job.number + "?",
            "Add a new request to the end of the queue with the original inputs. OpenAI API charges apply.",
            "Retry", "retry", { number: job.number });
        if (previewId === jobId(job)) {
            if (!available) $("preview").close();
            else showLarge(jobId(job), job);
        }
    }

    function showLarge(id, job) {
        loader.show($("large"), id, "preview", job?.status);
        $("getPng").hidden = !hasResult(job);
        $("getPng").onclick = () => download(job);
    }

    function preview(id, title, job) {
        previewId = id;
        write($("previewTitle"), title);
        $("preview").showModal();
        showLarge(id, job);
    }
    $("close").onclick = () => $("preview").close();
    $("preview").onclose = () => {
        if (signal.aborted) return;
        previewId = null;
        loader.forget($("large"));
    };

    async function download(job) {
        if (downloading || !hasResult(job)) return;
        downloading = true;
        try {
            const png = await api("image", { id: jobId(job), kind: "download" });
            const link = document.createElement("a");
            const url = URL.createObjectURL(png);
            urls.add(url);
            link.href = url;
            link.download = "APImagen-" + job.number + ".png";
            link.click();
            setTimeout(() => {
                if (urls.delete(url)) URL.revokeObjectURL(url);
            }, 15000);
        } catch {
            if (signal.aborted) return;
            $("preview").close();
            notify("Download unavailable. Check the result on your desktop.");
        } finally {
            downloading = false;
        }
    }

    // Transfer only the file name, modification time and bytes. The picker may
    // include nested folders, but only direct children are admitted to the batch.
    async function importFiles(files, directory, revision) {
        if (signal.aborted || uploading || writing || !state?.canReplace) return;
        const inputs = Array.from(files).filter(file =>
            (!directory || !file.name.startsWith(".")) &&
            (!directory || !file.webkitRelativePath || file.webkitRelativePath.split("/").length === 2) &&
            /\.(png|jpe?g|webp)$/i.test(file.name));
        const mib = 1024 * 1024;
        if (!inputs.length) return notify("Choose a PNG, JPEG or WebP image directly in the selected folder.");
        if (inputs.some(file => !file.size || file.size > 50 * mib)) {
            return notify("Choose nonempty images up to 50 MiB each.");
        }
        if (inputs.length > 4096 || inputs.reduce((sum, file) => sum + file.size, 0) > 384 * mib) {
            return notify("Choose up to 4,096 images and 384 MiB per import.");
        }
        if (revision !== state.revision) return notify("The editor changed. Check the shared selection and choose the images again.");

        const cancel = new AbortController();
        const ids = [];
        uploading = true;
        gate();
        notify("");
        $("transfer").hidden = false;
        $("cancelUpload").disabled = false;
        $("cancelUpload").onclick = () => cancel.abort();
        try {
            for (const file of inputs) {
                write($("progress"), "Uploading image " + (ids.length + 1) + " of " + inputs.length + "…");
                const header = new TextEncoder().encode(JSON.stringify({
                    name: file.name.split(/[\\/]/).pop(), modified: file.lastModified
                }));
                const length = new ArrayBuffer(4);
                new DataView(length).setUint32(0, header.length);
                const upload = await send("/upload", new Blob([length, header, file]),
                    "application/octet-stream", false, 180, cancel.signal);
                ids.push(upload.id);
                cancel.signal.throwIfAborted();
                if (revision !== state.revision) {
                    notify("The editor changed during upload. Review the shared selection before importing again.");
                    return;
                }
            }
            write($("progress"), "Opening images…");
            $("cancelUpload").disabled = true;
            if (await change("import", { ids, gallery: directory || ids.length > 1 }, revision)) {
                ids.length = 0;
                if (!signal.aborted) $("images").scrollIntoView({ block: "nearest" });
            }
        } catch (error) {
            notify(cancel.signal.aborted ? "Import cancelled." : error instanceof RequestError ?
                error.message : "Could not upload these images. Check the connection and try again.");
        } finally {
            uploading = false;
            if (!signal.aborted) {
                if (ids.length) api("discard", { ids }).catch(() => {});
                $("transfer").hidden = true;
                gate();
            }
        }
    }

    for (const [button, picker] of [["browse", "files"], ["import", "folder"]]) {
        const input = $(picker);
        let revision;
        $(button).onclick = () => {
            revision = state.revision;
            input.click();
        };
        input.onchange = () => {
            if (input.files.length) importFiles(input.files, picker === "folder", revision ?? state.revision);
            input.value = "";
            revision = null;
        };
    }
    if (!("webkitdirectory" in $("folder"))) {
        $("import").hidden = true;
        write($("uploadHint"), "Choose multiple files for Quick Edit.");
    }
    function canImport() {
        return state && !$("browse").disabled && !document.querySelector("dialog[open]");
    }
    window.addEventListener("paste", event => {
        if (!canImport() || !event.clipboardData?.files.length) return;
        event.preventDefault();
        importFiles(event.clipboardData.files, false, state.revision);
    }, { signal });
    window.addEventListener("dragover", event => {
        if (!event.dataTransfer.types.includes("Files")) return;
        event.preventDefault();
        $("drop").hidden = !canImport();
    }, { signal });
    window.addEventListener("dragleave", event => {
        if (!event.relatedTarget) $("drop").hidden = true;
    }, { signal });
    window.addEventListener("drop", async event => {
        event.preventDefault();
        $("drop").hidden = true;
        if (!canImport()) return;
        const transfer = event.dataTransfer;
        const entry = transfer.items[0]?.webkitGetAsEntry?.();
        const revision = state.revision;
        if (!entry?.isDirectory) return importFiles(transfer.files, false, revision);
        if (transfer.items.length !== 1) return notify("Drop one folder at a time.");
        try {
            const reader = entry.createReader();
            const files = [];
            while (!signal.aborted) {
                const entries = await new Promise((resolve, reject) => reader.readEntries(resolve, reject));
                if (!entries.length) break;
                for (const child of entries) {
                    if (child.isFile && /\.(png|jpe?g|webp)$/i.test(child.name)) {
                        files.push(await new Promise((resolve, reject) => child.file(resolve, reject)));
                    }
                }
                if (files.length > 4096) return notify("Choose up to 4,096 images per import.");
            }
            await importFiles(files, true, revision);
        } catch {
            notify("Could not read that folder. Try Import folder.");
        }
    }, { signal });
    window.addEventListener("keydown", event => {
        if (!state || document.querySelector("dialog[open]") || event.isComposing) return;
        if ((event.ctrlKey || event.metaKey) && !event.altKey) {
            if (event.key === "Enter") {
                event.preventDefault();
                if (!event.repeat) $("apply").click();
            }
            if (event.key.toLowerCase() === "o") {
                event.preventDefault();
                if (!event.repeat) $(event.shiftKey ? "import" : "browse").click();
            }
        }
    }, { signal });
    $("tiles").onkeydown = event => {
        const row = event.target.closest(".tile");
        if (!row || event.ctrlKey || event.metaKey || event.altKey || event.shiftKey) return;
        const rows = Array.from($("tiles").children);
        const columns = rows.filter(item => item.offsetTop === rows[0].offsetTop).length;
        const index = rows.indexOf(row);
        const positions = {
            ArrowLeft: index - 1, ArrowRight: index + 1, ArrowUp: index - columns,
            ArrowDown: index + columns, Home: 0, End: rows.length - 1
        };
        const target = rows[positions[event.key]]?.querySelector(".pick");
        if (target) {
            event.preventDefault();
            target.focus();
            if (state.mode === "Single") target.click();
        }
    };
    poll();
}
