// The Gallery: your own photos, by show (/gallery, or one show's at ?concert=12) or shuffled (?view=shuffle), a wall of
// them that fills the screen and keeps changing. Needs photo-viewer.js, photo-upload.js and photo-bands.js.

(function () {
    const { esc, plural } = UI;
    const $id = (id) => document.getElementById(id);
    const root = $id("galleryRoot"), views = $id("galleryViews");
    let concerts = [], photos = [];

    const params = () => new URLSearchParams(location.search);
    const only = () => concerts.find((c) => c.id === Number(params().get("concert"))) ?? null;
    const shuffling = () => params().get("view") === "shuffle" && photos.length > 0;
    const byId = (id) => concerts.find((c) => c.id === id) ?? null;
    const concertOf = (p) => byId(p.concertId);
    const of = (c) => photos.filter((p) => p.concertId === c.id);

    const view = (list, index) =>
        PhotoViewer.open(list, index, { concertOf, concerts: () => concerts.filter((c) => !c.upcoming).sort(newestFirst), onChanged: load, onConcert: (c) => ConcertPopup.open(c) });
    const newestFirst = (a, b) => Gigs.sortDate(b).localeCompare(Gigs.sortDate(a)) || b.id - a.id;

    function go(url) {
        history.pushState(null, "", url);
        draw();
        scrollTo(0, 0);
    }
    addEventListener("popstate", draw);

    // ---------- by show ----------

    // one of them, or with more, the last there's room for, which opens the rest
    const tile = (p, c, more = 0) =>
        `<a class="photo-tile${more ? " has-more" : ""}" ${more ? `href="/gallery?concert=${c.id}" data-go aria-label="See ${more} more from ${esc(c.title)}"` : `href="${Gigs.photoUrl(p, "screen")}" data-photo="${p.id}"`} style="--r:${(p.width / p.height).toFixed(3)}"><img src="${Gigs.photoUrl(p, "small")}" alt="${more ? "" : esc(Gigs.photoTitle(p, c))}" loading="lazy" draggable="false">${more ? `<span>${more} more</span>` : ""}</a>`;

    // How many fill that many rows, which wrap as css/photos.css .photo-rows has it: none is left half empty
    function few(list, most) {
        const row = innerWidth <= 760 ? 116 : Math.min(250, Math.max(150, innerWidth * 0.13)), gap = innerWidth <= 760 ? 4 : 6;
        const width = root.clientWidth - (innerWidth <= 900 ? 14 : 300); // beside the show: css/photos.css .photo-show
        let rows = 1, used = 0;
        for (let i = 0; i < list.length; i++) {
            const w = (list[i].width / list[i].height) * row;
            if (used && used + gap + w > width) {
                if (++rows > most) return list.slice(0, i);
                used = 0;
            }
            used += (used ? gap : 0) + w;
        }
        return list;
    }
    function rowsHtml(list, c, most) {
        const some = few(list, most), cut = list.length - some.length;
        return `<div class="photo-rows${cut ? " is-cut" : ""}">${some.map((p, i) => tile(p, c, cut && i === some.length - 1 ? cut + 1 : 0)).join("")}</div>`;
    }

    // A festival's, by the day and then by whose set they're from, in the order they played. The ones nobody's been
    // named for come last in their day. Any other show's are all one.
    function sets(c) {
        const map = new Map();
        for (const p of of(c)) {
            const day = Gigs.isFestival(c) ? Gigs.photoDay(p, c) : "", act = Gigs.actOf(p, c), key = `${day} ${act?.id ?? 0}`;
            if (!map.has(key)) map.set(key, { day, act, photos: [] });
            map.get(key).photos.push(p);
        }
        return [...map.values()].sort((a, b) => (a.day || "9").localeCompare(b.day || "9") || !a.act - !b.act);
    }

    // A show: its logo, or its name, down the side of everything from it, and there as you scroll, so a festival's bands
    // are never taken for concerts of their own. On the page with every show, only the first rows of each band's.
    function showHtml(c, { whole = false } = {}) {
        const all = sets(c), most = whole ? Infinity : all.length < 3 ? 3 : all.length < 5 || innerWidth <= 760 ? 2 : 1;
        const dayName = (d) => `${Gigs.weekday(d)} ${Number(d.slice(8))}`;
        const nameHtml = ({ day, act }, i) => {
            if (act) return `<h3><a href="/bands/${act.band.id}">${Gigs.logo(act.band) || esc(act.band.name)}</a>${day ? `<span>${esc(dayName(day))}</span>` : ""}</h3>`;
            return all.length < 2 ? "" : `<h3><span>${!day ? "Day not known" : `${all[i - 1]?.day === day ? "The rest of " : ""}${esc(dayName(day))}`}</span></h3>`;
        };
        return `
            <section class="photo-show">
                <header><div>
                    <h2><a href="${Gigs.link(c)}" data-concert="${c.id}">${Gigs.logo(Gigs.titled(c)) || esc(c.title)}</a></h2>
                    <p>${esc(Gigs.whenText(c))}</p>
                    ${c.venue ? `<p>${esc(Gigs.placeText(c))}</p>` : ""}
                    ${Auth.me.canEdit && PhotoBands.canAsk(c) ? `<button type="button" class="link" data-bands="${c.id}">Choose bands</button>` : ""}
                </div></header>
                <div class="photo-sets">${all.map((s, i) => `<div>${nameHtml(s, i)}${rowsHtml(s.photos, c, most)}</div>`).join("")}</div>
            </section>`;
    }

    function drawShows() {
        const one = only();
        if (one) {
            root.innerHTML = `
                <a class="link gallery-back" href="/gallery" data-go>All the photos</a>
                ${of(one).length ? showHtml(one, { whole: true }) : `<div class="empty"><h2>No photos from ${esc(one.title)} yet</h2>${Auth.me.canEdit ? `<button type="button" class="btn btn-primary" data-add-to="${one.id}">Add photos</button>` : ""}</div>`}`;
            return;
        }
        root.innerHTML = photos.length
            ? concerts.filter((c) => of(c).length).sort(newestFirst).map((c) => showHtml(c)).join("")
            : `<div class="empty"><h2>No photos yet</h2><p class="muted">${Auth.me.canEdit ? "Add yours all at once: their dates say which show they're from." : "They'll be here once some are added."}</p>${Auth.me.canEdit ? `<button type="button" class="btn btn-primary" data-add>Add photos</button>` : ""}</div>`;
    }

    root.addEventListener("click", (e) => {
        const t = e.target.closest("[data-photo]"), c = e.target.closest("[data-concert]"), a = e.target.closest("[data-go]"), to = e.target.closest("[data-add-to]");
        const bands = byId(Number(e.target.closest("[data-bands]")?.dataset.bands));
        if (bands) return PhotoBands.open({ concert: bands, photos: of(bands), onDone: load });
        if (to) return add({ concert: byId(Number(to.dataset.addTo)) });
        if (e.target.closest("[data-add]")) return add();
        if (!(t || c || a) || !UI.plainClick(e)) return; // a new tab
        e.preventDefault();
        if (a) return go(a.getAttribute("href"));
        if (c) return ConcertPopup.open(byId(Number(c.dataset.concert)));
        const p = photos.find((x) => x.id === Number(t.dataset.photo)), list = of(concertOf(p));
        view(list, list.indexOf(p));
    });

    // ---------- shuffled ----------

    const still = matchMedia("(prefers-reduced-motion: reduce)");
    const CHANGE_MS = 2400, IDLE_MS = 3000;
    let wall = null;

    const shuffled = (list) => {
        const a = [...list];
        for (let i = a.length - 1; i > 0; i--) {
            const j = Math.floor(Math.random() * (i + 1));
            [a[i], a[j]] = [a[j], a[i]];
        }
        return a;
    };

    // Shows take turns, so the one with 300 photos isn't all there is to see. Each goes through all its photos before one
    // comes back. deal(fits): the next that does, or null.
    function dealer(list) {
        const shows = shuffled([...new Set(list.map((p) => p.concertId))]).map((id) => list.filter((p) => p.concertId === id)).map((all) => ({ all, pile: shuffled(all) }));
        let turn = 0;
        return (fits) => {
            for (const again of [false, true])
                for (let k = 0; k < shows.length; k++) {
                    const s = shows[(turn + k) % shows.length];
                    if (again) s.pile.push(...shuffled(s.all.filter((p) => !s.pile.includes(p))));
                    const i = s.pile.findIndex(fits);
                    if (i < 0) continue;
                    turn = (turn + k + 1) % shows.length;
                    return s.pile.splice(i, 1)[0];
                }
            return null;
        };
    }

    const shape = (p) => (p.width / p.height > 1.15 ? "wide" : p.width / p.height < 0.87 ? "tall" : "square");
    // The cells one may take, [across, down], the first that fits. A cell is 3:2, a camera's own shape, so one is a wide
    // photo and two on top of each other are a tall one: hardly anything is cut off.
    const CELL = 1.45;
    const sizes = (p) => [...(Math.random() < 0.26 && shape(p) !== "tall" ? [[2, 2]] : []), ...(shape(p) === "tall" ? [[1, 2]] : []), [1, 1]];

    // Fills width x height with photos, in cells of about the width asked for
    function layOut(width, height, unit, deal) {
        const cols = Math.max(1, Math.round(width / unit)), rows = Math.max(1, Math.round((height / (width / cols)) * CELL));
        const taken = Array.from({ length: rows }, () => new Array(cols).fill(false)), cells = [], used = new Set();
        for (let y = 0; y < rows; y++)
            for (let x = 0; x < cols; x++) {
                if (taken[y][x]) continue;
                const p = deal((q) => !used.has(q.id));
                if (!p) return null; // not enough of them for cells this small
                used.add(p.id);
                const fits = ([w, h]) => x + w <= cols && y + h <= rows && Array.from({ length: h }, (_, j) => taken[y + j].slice(x, x + w)).every((r) => !r.some(Boolean));
                const [w, h] = cols === 1 && rows === 1 ? [1, 1] : sizes(p).find(fits);
                for (let j = 0; j < h; j++) for (let i = 0; i < w; i++) taken[y + j][x + i] = true;
                cells.push({ x, y, w, h, photo: p });
            }
        return { cols, rows, cells };
    }

    function drawWall() {
        root.innerHTML = `
            <section class="wall" aria-label="A shuffle of the photos">
                <div class="wall-cells"></div>
                <div class="wall-bar">
                    <button type="button" class="btn" data-shuffle>Shuffle again</button>
                    <button type="button" class="btn" data-pause aria-pressed="false">Pause</button>
                    <button type="button" class="btn" data-full>Full screen</button>
                </div>
            </section>`;
        const el = root.querySelector(".wall"), box = el.querySelector(".wall-cells");
        const pause = el.querySelector("[data-pause]"), full = el.querySelector("[data-full]");
        let cells = [], deal = null, paused = false, timer = null, recent = [], awake = null, idle = null;

        const source = (c) => Gigs.photoUrl(c.photo, c.el.clientWidth * Math.min(devicePixelRatio || 1, 2) > 900 ? "screen" : "small");
        const label = (p) => {
            const c = concertOf(p);
            return `${Gigs.photoTitle(p, c)}, ${Gigs.whenShort(c)}`;
        };
        function name(c) {
            c.el.setAttribute("aria-label", label(c.photo));
            c.el.querySelector(".wall-name").textContent = label(c.photo);
        }

        function lay() {
            clearTimeout(timer);
            const isFull = document.documentElement.classList.contains("is-wall-full");
            // down to the bottom of the window, under the page's toolbar
            box.style.height = isFull ? "" : `${Math.max(360, innerHeight - (el.getBoundingClientRect().top + scrollY) - 24)}px`;
            const width = box.clientWidth, height = box.clientHeight;
            deal = dealer(photos);
            // some are kept back, or there'd be nothing to change to
            const most = Math.max(1, Math.floor(photos.length * 0.75));
            let plan = null;
            for (let unit = width < 600 ? width / 2 : Math.min(400, Math.max(260, width / 6.5)); ; unit *= 1.15) {
                plan = layOut(width, height, unit, deal);
                if (plan && (plan.cells.length <= most || plan.cells.length === 1)) break;
                deal = dealer(photos);
            }
            box.style.setProperty("--cols", plan.cols);
            box.style.setProperty("--rows", plan.rows);
            box.replaceChildren(...plan.cells.map((c, i) => {
                const b = document.createElement("button");
                b.type = "button";
                b.className = "wall-cell";
                b.style.gridArea = `${c.y + 1} / ${c.x + 1} / span ${c.h} / span ${c.w}`;
                b.style.setProperty("--wait", `${Math.min(i * 30, 900)}ms`);
                b.innerHTML = `<img alt="" draggable="false"><span class="wall-name"></span>`;
                b.onclick = () => {
                    const list = of(concertOf(c.photo));
                    view(list, list.findIndex((p) => p.id === c.photo.id));
                };
                c.el = b;
                c.shape = c.h > c.w ? "tall" : "wide";
                name(c);
                return b;
            }));
            cells = plan.cells;
            recent = [];
            for (const c of cells) c.el.querySelector("img").src = source(c);
            next();
        }

        // one of them fades into another
        async function change() {
            if (!el.isConnected) return;
            if (document.hidden || PhotoViewer.isOpen() || document.querySelector(".overlay:not(.hidden)")) return next();
            const c = shuffled(cells.filter((x) => !recent.includes(x)))[0], on = new Set(cells.map((x) => x.photo.id));
            const p = c && (deal((q) => !on.has(q.id) && (shape(q) === "tall") === (c.shape === "tall")) ?? deal((q) => !on.has(q.id)));
            if (!p) return next();
            recent = [c, ...recent].slice(0, Math.floor(cells.length / 2));
            const img = new Image();
            img.alt = "";
            img.draggable = false;
            img.src = source({ el: c.el, photo: p });
            try {
                await img.decode();
            } catch {
                return next(); // no connection: what's there stays
            }
            if (!c.el.isConnected || paused) return;
            const old = [...c.el.querySelectorAll("img")];
            img.className = "is-coming";
            old.at(-1).after(img);
            c.photo = p;
            name(c);
            setTimeout(() => {
                old.forEach((x) => x.remove());
                img.className = "";
            }, 1300);
            next();
        }
        function next() {
            clearTimeout(timer);
            if (!paused && !still.matches && photos.length > 1) timer = setTimeout(change, CHANGE_MS);
        }

        el.querySelector("[data-shuffle]").onclick = lay;
        pause.hidden = still.matches || photos.length < 2; // nothing moves by itself
        pause.onclick = () => {
            paused = !paused;
            pause.textContent = paused ? "Carry on" : "Pause";
            pause.setAttribute("aria-pressed", String(paused));
            next();
        };

        // The whole page goes full screen, and the wall covers it, so a photo opened from it still comes on top
        const html = document.documentElement;
        full.hidden = !document.fullscreenEnabled;
        full.onclick = () => (document.fullscreenElement ? document.exitFullscreen() : html.requestFullscreen().catch(() => UI.showError("Your browser didn't allow full screen.")));
        async function onFull() {
            const on = !!document.fullscreenElement;
            html.classList.toggle("is-wall-full", on);
            full.textContent = on ? "Leave full screen" : "Full screen";
            lay();
            stir();
            if (on) awake = await navigator.wakeLock?.request("screen").catch(() => null); // or the screen goes dark
            else awake?.release();
        }
        // in full screen the buttons step aside until the mouse moves
        function stir() {
            clearTimeout(idle);
            el.classList.remove("is-idle");
            if (document.fullscreenElement) idle = setTimeout(() => !el.querySelector(".wall-bar :focus-visible") && el.classList.add("is-idle"), IDLE_MS);
        }
        let settle = null, was = innerWidth;
        const onResize = () => {
            if (innerWidth === was && !document.fullscreenElement) return; // a phone's address bar coming and going
            was = innerWidth;
            clearTimeout(settle);
            settle = setTimeout(lay, 200);
        };
        document.addEventListener("fullscreenchange", onFull);
        addEventListener("resize", onResize);
        for (const type of ["pointermove", "pointerdown", "keydown"]) addEventListener(type, stir);
        wall = {
            end() {
                clearTimeout(timer);
                clearTimeout(idle);
                document.removeEventListener("fullscreenchange", onFull);
                removeEventListener("resize", onResize);
                for (const type of ["pointermove", "pointerdown", "keydown"]) removeEventListener(type, stir);
                if (document.fullscreenElement) document.exitFullscreen();
                html.classList.remove("is-wall-full");
                awake?.release();
                wall = null;
            },
        };
        lay();
    }

    // ---------- the page ----------

    function draw() {
        wall?.end();
        const on = shuffling(), one = !on && only();
        document.title = one ? `${one.title} photos | Concerts` : "Gallery | Concerts";
        views.innerHTML = photos.length ? [["", "By show"], ["shuffle", "Shuffle"]].map(([v, name]) => `<a href="/gallery${v ? `?view=${v}` : ""}" ${(v === "shuffle") === on ? `aria-current="true"` : ""}>${name}</a>`).join("") : "";
        on ? drawWall() : drawShows();
    }
    views.addEventListener("click", (e) => {
        const a = e.target.closest("a");
        if (!a || !UI.plainClick(e)) return;
        e.preventDefault();
        go(a.getAttribute("href"));
    });

    const add = (more = {}) => PhotoUpload.open({ concerts: () => concerts, onDone: load, ...more });

    // photos dropped anywhere on the page
    addEventListener("dragover", (e) => Auth.me.canEdit && e.dataTransfer?.types.includes("Files") && e.preventDefault());
    addEventListener("drop", async (e) => {
        if (!Auth.me.canEdit || !e.dataTransfer?.types.includes("Files")) return;
        e.preventDefault();
        if (document.querySelector(".overlay:not(.hidden)")) return;
        const files = await PhotoUpload.filesIn(e.dataTransfer);
        if (files.length) add({ files, concert: shuffling() ? null : only() });
    });

    async function load() {
        try {
            const mine = fetch("/api/photos", { cache: "no-store" }).then((r) => (r.ok ? r.json() : Promise.reject(new Error(`HTTP ${r.status}`))));
            const [list, all] = await Promise.all([Gigs.loadAll(), mine]);
            concerts = list;
            photos = all.filter((p) => byId(p.concertId));
        } catch (e) {
            root.innerHTML = `<p class="status-bad">Couldn't load the photos: ${esc(e.message)}</p>`;
            return;
        }
        const shows = new Set(photos.map((p) => p.concertId)).size;
        $id("stats").innerHTML = (photos.length ? [[photos.length, photos.length === 1 ? "photo" : "photos"], [shows, shows === 1 ? "show" : "shows"]] : []).map(([n, label]) => `<div class="stat"><dt>${label}</dt><dd>${n.toLocaleString("en-GB")}</dd></div>`).join("");
        draw();
        const open = ConcertPopup.current(), fresh = open && byId(open.id);
        if (fresh) ConcertPopup.refresh(fresh);
    }

    document.addEventListener("auth-changed", () => concerts.length && !shuffling() && draw()); // the Add buttons
    window.App = { reload: load, getAll: () => concerts, add: { label: "Add photos", run: () => add({ concert: shuffling() ? null : only() }) } };
    load();
})();
