// Adding your own photos: choose or drop any number, or a whole folder. Each one's date is read here, in the browser, and
// says which show it's from; you check, then they're sent one after the other. At a festival
// you can say whose set they're from too. Needs ui.js, gigs.js, auth.js and photo-bands.js.
//
//   PhotoUpload.open({ concert, files, concerts, onDone })
//     concert     optional: they're all from this one
//     files       optional: already dropped on the page
//     concerts()  every concert
//     onDone()    after any were added
//   PhotoUpload.filesIn(dataTransfer)   what was dropped, folders included

(function () {
    const { esc, plural } = UI;
    const { api } = Auth;
    const MAX_MB = 40, AT_ONCE = 2, THUMBS = 24;
    const isPhoto = (f) => /^image\/(jpeg|png|webp)$/.test(f.type) || /\.(jpe?g|png|webp)$/i.test(f.name);
    const isHeic = (f) => /^image\/hei[cf]/.test(f.type) || /\.hei[cf]$/i.test(f.name);
    // An iPhone turns its own HEIC photos into JPEGs when a page doesn't take HEIC, and keeps their date
    const onIphone = /iP(hone|ad|od)/.test(navigator.userAgent) || (navigator.platform === "MacIntel" && navigator.maxTouchPoints > 1);
    const ACCEPT = `image/jpeg,image/png,image/webp${onIphone ? "" : ",.heic,.heif"}`;

    // ---------- when a photo was taken ----------

    const pad = (n) => String(n).padStart(2, "0");
    const real = (y, m, d, h = 0, min = 0) => m >= 1 && m <= 12 && d >= 1 && d <= new Date(y, m, 0).getDate() && h < 24 && min < 60;
    const stamp = (d) => `${Gigs.isoOf(d)}T${pad(d.getHours())}:${pad(d.getMinutes())}:${pad(d.getSeconds())}`;

    // The camera's own note of it (EXIF), which every kind of photo file keeps in the same shape: found by its marker, so
    // JPEG, PNG, WebP and HEIC are all read alike
    function exifDate(bytes) {
        const view = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
        for (let i = 0; i < bytes.length - 20; i++) {
            if (bytes[i + 1] !== 0x58 && bytes[i + 1] !== 0x78) continue; // "Exif", "eXIf" or "EXIF"
            if (String.fromCharCode(...bytes.subarray(i, i + 4)).toLowerCase() !== "exif") continue;
            for (let tiff = i + 4; tiff < i + 20 && tiff + 8 < bytes.length; tiff++) {
                const little = bytes[tiff] === 0x49 && bytes[tiff + 1] === 0x49 && bytes[tiff + 2] === 0x2a, big = bytes[tiff] === 0x4d && bytes[tiff + 1] === 0x4d && bytes[tiff + 3] === 0x2a;
                if (!little && !big) continue;
                try {
                    const found = readTiff(view, tiff, little);
                    if (found) return found;
                } catch {
                    // cut short, or not one after all: on to the next marker
                }
            }
        }
        return null;
    }
    function readTiff(view, tiff, little) {
        const u16 = (o) => view.getUint16(tiff + o, little), u32 = (o) => view.getUint32(tiff + o, little);
        const entry = (dir, tag) => {
            for (let k = 0; k < u16(dir); k++) if (u16(dir + 2 + k * 12) === tag) return dir + 2 + k * 12;
            return null;
        };
        const text = (e) => String.fromCharCode(...Array.from({ length: 19 }, (_, k) => view.getUint8(tiff + u32(e + 8) + k)));
        const first = u32(4), sub = entry(first, 0x8769);
        const at = (sub !== null && (entry(u32(sub + 8), 0x9003) ?? entry(u32(sub + 8), 0x9004))) || entry(first, 0x0132);
        const m = at && /^(\d{4})[:-](\d\d)[:-](\d\d)[ T](\d\d):(\d\d):(\d\d)/.exec(text(at));
        if (!m) return null;
        const [y, mo, d, h, min] = m.slice(1).map(Number);
        return y >= 1990 && real(y, mo, d, h, min) ? `${m[1]}-${m[2]}-${m[3]}T${m[4]}:${m[5]}:${m[6]}` : null;
    }

    // "IMG_20251210_213045.jpg", "WhatsApp Image 2025-12-10 at 21.30.45.jpeg", "IMG-20251210-WA0012.jpg"
    function nameDate(name) {
        const m = /(?<!\d)(20\d\d)[-_.]?(\d\d)[-_.]?(\d\d)(?:(?:[-_ T]| at )(\d\d)[-.:_]?(\d\d)[-.:_]?(\d\d))?/.exec(name);
        if (!m) return null;
        const [y, mo, d, h, min, s] = m.slice(1).map((x) => (x === undefined ? undefined : Number(x)));
        if (!real(y, mo, d, h, min)) return null;
        if (h === undefined) return { when: `${y}-${pad(mo)}-${pad(d)}`, sure: false };
        if (/^PXL_/.test(name)) return { when: stamp(new Date(Date.UTC(y, mo - 1, d, h, min, s))), sure: true }; // a Pixel names them by UTC
        return { when: `${y}-${pad(mo)}-${pad(d)}T${pad(h)}:${pad(min)}:${pad(s)}`, sure: !/whatsapp|signal|telegram/i.test(name) };
    }

    // { when, sure }: local time where it was. Not sure: the day it was sent or saved, which is only good for guessing the show
    async function dateOf(file) {
        const read = async (from, to) => exifDate(new Uint8Array(await file.slice(from, to).arrayBuffer()));
        try {
            const found = (await read(0, 131072)) ?? (file.size > 131072 ? await read(0, 1572864) : null) ?? (file.size > 1572864 && /webp|png/i.test(file.type) ? await read(file.size - 262144, file.size) : null);
            if (found) return { when: found, sure: true };
        } catch {
            // it may still be a fine photo: the server says so if it isn't
        }
        return nameDate(file.name) ?? (file.lastModified ? { when: stamp(new Date(file.lastModified)), sure: false } : { when: null, sure: false });
    }

    const { dayBefore, nightOf } = Gigs;
    // The show someone was at then. Until six in the morning it's still the night before.
    function showOn({ when, sure }, concerts) {
        if (!when) return null;
        const day = when.slice(0, 10), early = when.length > 10 && Number(when.slice(11, 13)) < 6;
        const on = (d) => concerts.find((c) => c.date && c.date <= d && d <= (c.endDate ?? c.date));
        if (early) return on(dayBefore(day)) ?? on(day) ?? null;
        return on(day) ?? (sure ? null : on(dayBefore(day))) ?? null; // sent the morning after
    }

    // ---------- what was dropped ----------

    async function filesIn(data) {
        const entries = [...(data.items ?? [])].map((i) => i.webkitGetAsEntry?.()).filter(Boolean);
        if (!entries.some((e) => e.isDirectory)) return [...data.files];
        const files = [];
        async function walk(entry) {
            if (entry.isFile) return files.push(await new Promise((ok, no) => entry.file(ok, no)));
            const reader = entry.createReader();
            for (;;) {
                const some = await new Promise((ok, no) => reader.readEntries(ok, no)); // a hundred at a time
                if (!some.length) return;
                for (const e of some) await walk(e);
            }
        }
        for (const e of entries) await walk(e).catch(() => {});
        return files;
    }

    // ---------- small pictures of them, made as they come into view ----------

    let queue = [], drawing = 0;
    function drawNext() {
        while (drawing < 2 && queue.length) {
            const { canvas, item } = queue.shift();
            if (!canvas.isConnected) continue;
            drawing++;
            createImageBitmap(item.file, { resizeWidth: 200, resizeQuality: "medium" })
                .then((b) => {
                    const side = Math.min(b.width, b.height);
                    canvas.getContext("2d").drawImage(b, (b.width - side) / 2, (b.height - side) / 2, side, side, 0, 0, canvas.width, canvas.height);
                    b.close();
                    canvas.classList.add("is-drawn");
                }, () => canvas.classList.add("is-broken"))
                .finally(() => {
                    drawing--;
                    drawNext();
                });
        }
    }

    // Safari opens HEIC, and can hand it on as a JPEG. Nothing else can, and nor can the site.
    async function opened(file) {
        if (!isHeic(file)) return file;
        const b = await createImageBitmap(file), c = document.createElement("canvas");
        [c.width, c.height] = [b.width, b.height];
        c.getContext("2d").drawImage(b, 0, 0);
        b.close();
        return new Promise((ok, no) => c.toBlob((x) => (x ? ok(x) : no(new Error("Your browser can't open this photo."))), "image/jpeg", 0.95));
    }

    // ---------- the dialog ----------

    function open({ concert = null, files = null, concerts, onDone = () => {} }) {
        const shows = concerts().filter((c) => (c.date ? c.date <= Gigs.today() : !c.upcoming)).sort((a, b) => Gigs.sortDate(b).localeCompare(Gigs.sortDate(a)));
        let items = [], notes = [], busy = false, stopped = false, added = false;
        const touch = matchMedia("(pointer: coarse)").matches;
        const d = Auth.dialog(concert ? `Photos from ${esc(concert.title)}` : "Add photos", `
            <div data-error class="${Auth.CLS.error}" role="alert"></div>
            <div data-pick class="up-pick">
                <p class="up-lead">${touch ? "Choose as many as you like." : "Drop photos or a whole folder here."}</p>
                <p class="muted">${concert ? "They keep their full size. Everyone can see them." : "Their dates say which show they're from, and you can check before they're added. They keep their full size, and everyone can see them."}</p>
                <div class="up-buttons">
                    <label class="btn btn-primary cover-attach">Choose photos<input type="file" accept="${ACCEPT}" multiple class="sr-only" data-files></label>
                    ${touch ? "" : `<label class="btn cover-attach">Choose a folder<input type="file" webkitdirectory class="sr-only" data-folder></label>`}
                </div>
            </div>
            <div data-check class="hidden"></div>`, {
            wide: true,
            onClose: () => {
                if (stopped) return;
                stopped = true;
                queue = [];
                removeEventListener("beforeunload", stay);
                if (added) onDone();
            },
        });
        d.root.classList.add("up-dialog");
        const pick = d.$("[data-pick]"), check = d.$("[data-check]");
        d.requestClose = async () => {
            const n = waiting().length;
            const ask = busy ? { title: "Stop adding photos?", message: "The ones that are in already stay.", confirmLabel: "Stop", cancelLabel: "Keep going", danger: true }
                : n && { title: "Close without adding them?", message: `${plural(n, "photo")} ${n === 1 ? "hasn't" : "haven't"} been added yet.`, confirmLabel: "Close", cancelLabel: "Go back", danger: true };
            if (ask && !(await Auth.confirm(ask))) return false;
            d.close();
            return true;
        };
        const stay = (e) => busy && e.preventDefault(); // leaving the page while they're being sent
        addEventListener("beforeunload", stay);

        for (const input of d.$$("input[type=file]")) input.onchange = () => take([...input.files]);
        const panel = d.$(".panel");
        for (const type of ["dragover", "dragleave", "drop"])
            panel.addEventListener(type, async (e) => {
                if (!e.dataTransfer?.types.includes("Files")) return;
                e.preventDefault();
                e.stopPropagation();
                panel.classList.toggle("is-dropping", type === "dragover" && !busy);
                if (type === "drop" && !busy) take(await filesIn(e.dataTransfer));
            });

        // ---------- reading them ----------

        async function take(chosen) {
            d.error("");
            notes = [];
            const known = new Set(items.map((i) => `${i.file.name}|${i.file.size}`));
            const visible = chosen.filter((f) => !f.name.startsWith("."));
            let photos = visible.filter((f) => isPhoto(f) || isHeic(f));
            const others = visible.length - photos.length;
            if (others) notes.push(`${plural(others, "file")} left out: not ${others === 1 ? "a photo" : "photos"}.`);
            const big = photos.filter((f) => f.size > MAX_MB * 1024 * 1024);
            if (big.length) notes.push(`${plural(big.length, "photo")} left out: over ${MAX_MB} MB.`);
            const heic = photos.filter(isHeic);
            if (heic.length && !(await createImageBitmap(heic[0]).then((b) => (b.close(), true), () => false))) {
                photos = photos.filter((f) => !isHeic(f));
                notes.push(`${plural(heic.length, "photo")} left out: this browser can't open HEIC, the iPhone's own format. Add ${heic.length === 1 ? "it" : "them"} from the iPhone itself or from Safari, or save ${heic.length === 1 ? "it as a JPEG" : "them as JPEGs"} first.`);
            }
            photos = photos.filter((f) => !big.includes(f) && !known.has(`${f.name}|${f.size}`));
            pick.classList.add("hidden");
            check.classList.remove("hidden");
            let read = 0;
            const fresh = new Array(photos.length);
            const say = () => (check.innerHTML = `<p class="up-lead pulse">Reading ${photos.length === 1 ? "its date" : "their dates"}… ${photos.length > 20 ? `${read} of ${photos.length}` : ""}</p>`);
            say();
            await Promise.all(Array.from({ length: 4 }, async (_, lane) => {
                for (let i = lane; i < photos.length; i += 4) {
                    const date = await dateOf(photos[i]);
                    const fits = showOn(date, shows);
                    fresh[i] = { file: photos[i], ...date, show: concert ?? fits, off: concert && date.sure && fits?.id !== concert.id, act: null, done: false };
                    if (++read % 20 === 0) say();
                }
            }));
            if (stopped) return;
            items.push(...fresh);
            draw();
        }

        // ---------- checking them ----------

        const waiting = () => items.filter((i) => i.show && !i.done);
        function groups() {
            const map = new Map();
            for (const i of items.filter((x) => !x.done)) {
                const bands = PhotoBands.canAsk(i.show), night = (bands && i.act?.day) || nightOf(i.when); // a festival's are by the day and the band
                const key = i.show ? `show-${i.show.id}${bands ? `-${night ?? ""}-${i.act?.id ?? 0}` : ""}` : i.left ? "left" : `night-${night ?? ""}`;
                if (!map.has(key)) map.set(key, { key, show: i.show, left: i.left, night, day: night, concert: i.show, act: i.act, bands, items: [] });
                map.get(key).items.push(i);
            }
            for (const g of map.values()) g.items.sort((a, b) => (a.when ?? "9").localeCompare(b.when ?? "9"));
            // the ones to sort out first, then the shows, newest first, then what's left out
            const rank = (g) => (g.show ? 1 : g.left ? 2 : 0);
            return [...map.values()].sort((a, b) => rank(a) - rank(b) || (b.show ? Gigs.sortDate(b.show) : b.night ?? "").localeCompare(a.show ? Gigs.sortDate(a.show) : a.night ?? "")
                || (a.show && b.show && (a.show.id - b.show.id || (a.night ?? "9").localeCompare(b.night ?? "9") || !!a.act - !!b.act)) || 0);
        }
        // "Linkin Park", "Download Festival 2026, Sunday 14 June 2026"; or the festival and the day, until there's a band
        const during = (g) => g.night && g.night >= g.show.date && g.night <= (g.show.endDate ?? g.show.date);
        const groupName = (g) => (g.act ? g.act.band.name : g.show.title);
        const groupLine = (g) => (!g.bands || !during(g) ? [g.act && g.show.title, showLine(g.show)] : [g.act && g.show.title, PhotoBands.dayText(g.night), !g.act && g.show.venue && Gigs.placeText(g.show)]).filter(Boolean).join(", ");
        const showLine = (c) => [Gigs.whenText(c), c.venue && Gigs.placeText(c)].filter(Boolean).join(", ");
        const all = new Set(); // groups with every photo showing

        function draw() {
            const list = groups(), n = waiting().length, lost = list.filter((g) => !g.show && !g.left).reduce((x, g) => x + g.items.length, 0);
            const off = concert ? items.filter((i) => i.off && !i.done && i.show) : [];
            const options = (g) => `
                <option value="">${g.show ? "Leave these out" : g.left ? "Left out" : "Which show?"}</option>
                ${!g.show && !g.left ? `<option value="left">Leave these out</option>` : ""}
                ${shows.map((c) => `<option value="${c.id}" ${c.id === g.show?.id ? "selected" : ""}>${esc(c.title)}, ${esc(Gigs.whenShort(c))}</option>`).join("")}`;
            check.innerHTML = `
                ${notes.length ? `<ul class="up-notes">${notes.map((x) => `<li>${esc(x)}</li>`).join("")}</ul>` : ""}
                ${items.length ? "" : `<p class="up-lead">There are no photos to add there.</p>`}
                ${off.length ? `<p class="up-off">${off.length === items.length ? (off.length === 1 ? "It wasn't taken that night." : "None of them were taken that night.") : `${plural(off.length, "photo")} ${off.length === 1 ? "wasn't" : "weren't"} taken that night.`} <button type="button" class="link" data-off>Leave ${off.length === 1 ? "it" : "them"} out</button></p>` : ""}
                ${list.map((g) => `
                    <section class="up-group${g.show ? "" : g.left ? " is-left" : " is-lost"}" data-group="${g.key}">
                        <header>
                            <div><h3>${g.show ? esc(groupName(g)) : g.left ? "Left out" : g.night ? esc(Gigs.longDate(g.night)) : "No date on these"}</h3>
                            <p>${g.show ? `${esc(groupLine(g))}. ` : g.left ? "" : g.night ? "No show on the site that night. " : ""}${plural(g.items.length, "photo")}</p></div>
                            <div class="up-selects">
                                ${g.bands ? `<div data-band-slot></div>` : ""}
                                ${concert && g.show ? "" : `<select class="input" data-to aria-label="Which show are these from?">${options(g)}</select>`}
                            </div>
                            ${g.bands ? `<p class="band-line" data-band-line role="status"></p>` : ""}
                        </header>
                        ${g.left ? "" : `<ul class="up-thumbs">${g.items.slice(0, all.has(g.key) ? undefined : THUMBS).map((i, k) => `<li>${g.bands ? `<button type="button" class="mark" data-mark="${k}" aria-label="Pick ${esc(i.file.name)}">` : ""}<canvas width="176" height="176" data-i="${items.indexOf(i)}" title="${esc(i.file.name)}"></canvas>${g.bands ? "</button>" : ""}${g.show ? `<button type="button" data-drop="${items.indexOf(i)}" aria-label="Leave ${esc(i.file.name)} out" title="Leave it out">×</button>` : ""}</li>`).join("")}${g.items.length > THUMBS && !all.has(g.key) ? `<li><button type="button" class="up-more" data-all="${g.key}">+${g.items.length - THUMBS}<span class="sr-only"> more</span></button></li>` : ""}</ul>`}
                    </section>`).join("")}
                <div class="up-foot">
                    ${lost && n ? `<p class="muted">${plural(lost, "photo")} without a show ${lost === 1 ? "stays" : "stay"} out until you pick one.</p>` : ""}
                    <div class="actions">
                        <label class="btn push cover-attach">Choose more<input type="file" accept="${ACCEPT}" multiple class="sr-only" data-files></label>
                        <button type="button" class="btn" data-cancel>${added ? "Close" : "Cancel"}</button>
                        <button type="button" class="btn btn-primary" data-send ${n ? "" : "disabled"}>Add ${n ? plural(n, "photo") : "photos"}</button>
                    </div>
                </div>`;
            check.querySelector("[data-files]").onchange = (e) => take([...e.target.files]);
            check.querySelector("[data-cancel]").onclick = () => d.requestClose();
            check.querySelector("[data-send]").onclick = send;
            check.querySelector("[data-off]")?.addEventListener("click", () => put(off, null, true));
            for (const s of check.querySelectorAll("[data-to]"))
                s.onchange = () => {
                    const g = list.find((x) => x.key === s.closest("[data-group]").dataset.group);
                    put(g.items, shows.find((c) => String(c.id) === s.value) ?? null, !shows.some((c) => String(c.id) === s.value));
                };
            check.querySelectorAll("[data-group]").forEach((el, k) => {
                if (!list[k].bands) return;
                PhotoBands.wire(el, list[k], (some, act) => {
                    for (const i of some) i.act = act;
                    draw();
                });
            });
            for (const b of check.querySelectorAll("[data-drop]")) b.onclick = () => put([items[Number(b.dataset.drop)]], null, true);
            for (const b of check.querySelectorAll("[data-all]"))
                b.onclick = () => {
                    all.add(b.dataset.all);
                    draw();
                };
            queue = [];
            const seen = new IntersectionObserver((entries) => {
                for (const e of entries.filter((x) => x.isIntersecting)) {
                    seen.unobserve(e.target);
                    queue.push({ canvas: e.target, item: items[Number(e.target.dataset.i)] });
                }
                drawNext();
            }, { rootMargin: "200px" });
            for (const c of check.querySelectorAll("canvas")) {
                const i = items[Number(c.dataset.i)];
                if (i.canvas?.classList.contains("is-drawn")) c.replaceWith(i.canvas); // already made: no flicker
                else seen.observe((i.canvas = c));
            }
        }
        function put(some, show, left) {
            for (const i of some) Object.assign(i, { show, left, off: false, act: i.show === show ? i.act : null });
            draw();
        }

        // ---------- sending them ----------

        async function sendOne(item) {
            const body = await opened(item.file);
            const about = new URLSearchParams();
            if (item.sure && item.when?.length > 10) about.set("taken", item.when);
            if (item.act) about.set("act", item.act.id);
            for (let attempt = 1; ; attempt++) {
                try {
                    return await api("POST", `/api/concerts/${item.show.id}/photos?${about}`, body.type ? body : new Blob([body], { type: "image/jpeg" }));
                } catch (e) {
                    // the connection dropped, or the server was busy: twice more, a little later
                    if (stopped || attempt === 3 || (e.status && e.status < 500 && e.status !== 429)) throw e.status ? e : new Error("The connection dropped.");
                    await new Promise((r) => setTimeout(r, attempt * 2500));
                }
            }
        }

        async function send() {
            const todo = waiting(), failed = [], there = [], shownAt = new Set();
            busy = true;
            let done = 0, signedOut = null;
            check.innerHTML = `
                <p class="up-lead" data-say role="status"></p>
                <progress class="up-bar" max="${todo.length}" value="0"></progress>
                <p class="muted">Keep this open until they're all in.</p>
                <div class="actions"><button type="button" class="btn" data-cancel>Stop</button></div>`;
            check.querySelector("[data-cancel]").onclick = () => d.requestClose();
            const say = () => {
                check.querySelector("[data-say]").textContent = `Adding ${Math.min(done + 1, todo.length)} of ${todo.length}…`;
                check.querySelector("progress").value = done;
            };
            say();
            const left = [...todo];
            await Promise.all(Array.from({ length: AT_ONCE }, async () => {
                while (left.length && !stopped && !signedOut) {
                    const item = left.shift();
                    try {
                        const { photo, already } = await sendOne(item);
                        item.done = true;
                        if (already) {
                            there.push({ item, concertId: photo.concertId });
                            if (item.act && photo.actId === item.act.id) added = true; // its band may be new
                        } else {
                            added = true;
                            shownAt.add(item.show.id);
                        }
                    } catch (e) {
                        if (e.status === 401 || e.status === 403) signedOut = e.message;
                        failed.push({ item, why: e.message });
                    }
                    done++;
                    if (!stopped) say();
                }
            }));
            busy = false;
            if (stopped) return;
            finish({ sent: todo.filter((i) => i.done).length - there.length, there, failed, shownAt, signedOut });
        }

        function finish({ sent, there, failed, shownAt, signedOut }) {
            const elsewhere = there.filter((t) => t.concertId !== t.item.show.id);
            const names = [...new Set(elsewhere.map((t) => concerts().find((c) => c.id === t.concertId)?.title).filter(Boolean))];
            if (sent && !there.length && !failed.length && !waiting().length) {
                d.close();
                return UI.showSuccess(`Added ${plural(sent, "photo")}${shownAt.size > 1 ? ` to ${shownAt.size} shows` : ""}`);
            }
            check.innerHTML = `
                <p class="up-lead">${sent ? `Added ${plural(sent, "photo")}${shownAt.size > 1 ? ` to ${shownAt.size} shows` : ""}.` : "Nothing new was added."}</p>
                ${there.length ? `<p>${there.length === 1 && !sent && !failed.length ? "It was" : `${plural(there.length, "photo")} ${there.length === 1 ? "was" : "were"}`} already on the site${names.length ? `, with ${esc(Gigs.listText(names))}. To change that, open ${there.length === 1 ? "it" : "one"} there and choose Move` : there.some((t) => t.item.act) ? `, and now ${there.length === 1 ? "has" : "have"} the band you chose` : ""}.</p>` : ""}
                ${failed.length ? `<p class="status-bad">${plural(failed.length, "photo")} didn't go through${signedOut ? `: ${esc(signedOut)}` : ":"}</p>${signedOut ? "" : `<ul class="up-failed">${failed.slice(0, 12).map((f) => `<li><strong>${esc(f.item.file.name)}</strong> ${esc(f.why)}</li>`).join("")}${failed.length > 12 ? `<li>and ${failed.length - 12} more</li>` : ""}</ul>`}` : ""}
                <div class="actions">
                    ${failed.length ? `<button type="button" class="btn" data-again>Try ${failed.length === 1 ? "it" : "them"} again</button>` : ""}
                    <button type="button" class="btn btn-primary" data-close-now>Done</button>
                </div>`;
            check.querySelector("[data-again]")?.addEventListener("click", send);
            check.querySelector("[data-close-now]").onclick = () => d.close();
        }

        if (files) take(files);
    }

    window.PhotoUpload = { open, filesIn, dateOf, showOn };
})();
