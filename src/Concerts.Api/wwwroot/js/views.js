// The other ways of looking at a list of concerts or bands (the stage is js/stage.js; Covers and Table are drawn by
// each page):
//   spines   shelves of spines, with a divider for each year, letter or score, whichever the sort goes by
//   flow     cover flow: one cover facing you, the rest turned away to either side
//   wall     every cover, edge to edge
//   scenes   the bands' wide pictures as tiles
//
//   Views.render(kind, container, rows, { source, sort, onOpen })
//   Views.select(id)   brings one into view (the popup's previous/next)
//   Views.reset()      cover flow starts again from the first
// A source says how to draw a row: Views.concerts below, or js/bands.js's own. Needs ui.js, gigs.js and stage.js.

(function () {
    const { esc } = UI;
    const clamp = (n, lo, hi) => Math.max(lo, Math.min(hi, n));

    // Every view the switch can offer
    const LIST = { stage: "Stage", grid: "Covers", spines: "Spines", flow: "Cover flow", wall: "Wall", scenes: "Scenes", table: "Table" };

    // The banner for the view on screen (html[data-banner] and [data-layout], css/stage.css). The page's head has
    // already set it for the first paint, and says which windows have room for the tall one (tallBanner).
    let current = null;
    function setBanner(view = current) {
        current = view;
        const root = document.documentElement.dataset;
        root.layout = view === "grid" ? "sheet" : view === "table" ? "table" : "view";
        root.banner = root.layout === "sheet" && tallBanner.matches ? "full" : "slim";
    }
    tallBanner.addEventListener("change", () => current && setBanner());

    const options = (first, not = []) => [first, ...Object.keys(LIST).filter((v) => v !== first && !not.includes(v))].map((v) => [v, LIST[v]]);

    const concerts = {
        kind: "concerts",
        name: (r) => r.title,
        cover: (r) => Gigs.cover(r),
        line: (r) => [Gigs.whenShort(r), Gigs.placeText(r)].filter(Boolean).join(", "),
        badge: (r) => (r.list === "upcoming" ? `<span class="countdown-chip">${esc(Gigs.countdownText(r))}</span>` : Gigs.ratingHtml(r.rating)),
        backdrop: (r) => Gigs.lead(r)?.artUrl ?? Gigs.lead(r)?.photoUrl,
        logo: (r) => (!r.name && !Gigs.isFestival(r) && Gigs.headliners(r).length === 1 ? Gigs.logo(Gigs.lead(r)) : ""),
        // the more bands on the bill, the thicker the spine
        spine: (r) => ({ width: clamp(32 + r.acts.length * 3, 35, 68), foot: r.rating ?? "", cap: r.date ? `${r.date.slice(8, 10)}/${r.date.slice(5, 7)}` : "" }),
        // the better the night, the bigger it hangs
        weight: (r) => (r.rating >= 10 ? 3 : r.rating >= 9 ? 2 : 1),
        wallNote: "The higher you rated the night, the bigger it hangs.",
        group: (sort) => Stage.groupOf(sort),
    };

    let root = null, kind = null, rows = [], opts = {}, source = concerts;
    const rowOf = (el) => rows.find((r) => r.id === Number(el?.dataset.id));
    const label = (r) => [source.name(r), source.line(r)].filter(Boolean).join(", ");

    // ---------- spines ----------

    function spines() {
        const of = source.group(opts.sort);
        let last;
        root.innerHTML = `<div class="spine-case">${rows
            .map((r) => {
                const s = source.spine(r);
                const spine = `<button type="button" class="spine ${s.cls ?? ""}" data-id="${r.id}" style="--w:${Math.round(s.width)}px" aria-label="${esc(label(r))}">
                    <span class="spine-art" aria-hidden="true">${source.cover(r)}</span>
                    ${s.cap ? `<span class="spine-cap">${esc(s.cap)}</span>` : ""}
                    <span class="spine-name">${esc(source.name(r))}</span>
                    <span class="spine-foot">${esc(s.foot)}</span>
                </button>`;
                const group = of?.(r);
                if (group == null || group === last) return spine;
                last = group;
                return `<span class="spine-lead"><h3 class="spine-tab"><span>${esc(group)}</span></h3>${spine}</span>`; // never a divider alone at a row's end
            })
            .join("")}</div><div class="spine-peek" aria-hidden="true"></div>`;

        // the cover, held out beside the spine you point at
        const peek = root.querySelector(".spine-peek");
        const show = (e) => {
            const el = e.target.closest?.(".spine");
            if (!el || (e.type === "pointerover" ? e.pointerType !== "mouse" : !el.matches(":focus-visible"))) return;
            const r = rowOf(el);
            peek.innerHTML = `<span class="spine-peek-cover">${source.cover(r)}</span><strong>${esc(source.name(r))}</strong><span>${esc(source.line(r))}</span>`;
            const at = el.getBoundingClientRect(), w = peek.offsetWidth, h = peek.offsetHeight;
            const left = at.right + 14 + w < innerWidth ? at.right + 14 : at.left - 14 - w;
            peek.style.transform = `translate(${Math.max(8, left)}px, ${clamp(at.bottom - h, 8, innerHeight - h - 8)}px)`;
            peek.classList.add("is-on");
        };
        const hide = () => peek.classList.remove("is-on");
        const box = root.querySelector(".spine-case");
        box.addEventListener("pointerover", show);
        box.addEventListener("focusin", show);
        box.addEventListener("pointerleave", hide);
        box.addEventListener("focusout", hide);
    }

    // ---------- the wall ----------

    // Few covers hang large, many hang small: as many across as makes the wall about a screen tall, up to a limit
    function hang() {
        if (kind !== "wall" || !root?.isConnected) return;
        const cells = rows.reduce((n, r) => n + source.weight(r) ** 2, 0);
        const most = innerWidth > 1900 ? 18 : innerWidth > 1000 ? 14 : innerWidth > 640 ? 9 : 5;
        root.style.setProperty("--cols", clamp(Math.round(Math.sqrt(cells * 1.5 * (innerWidth / innerHeight))), 3, most));
    }
    addEventListener("resize", hang);

    function wall() {
        const mixed = rows.some((r) => source.weight(r) > 1);
        root.innerHTML = `${mixed && source.wallNote ? `<p class="wall-note">${esc(source.wallNote)}</p>` : ""}<div class="wall">${rows
            .map((r) => `<button type="button" class="wall-item is-${source.weight(r)}" data-id="${r.id}" aria-label="${esc(label(r))}">${source.cover(r)}<span class="wall-name" aria-hidden="true">${esc(source.name(r))}</span></button>`)
            .join("")}</div>`;
        hang();
    }

    // ---------- scenes ----------

    function scenes() {
        root.innerHTML = `<div class="scenes">${rows
            .map((r) => {
                const path = source.backdrop(r);
                const art = path ? `<img src="${esc(path)}" alt="" loading="lazy">` : `<span class="scene-poster">${source.cover(r)}</span>`;
                return `<button type="button" class="scene" data-id="${r.id}">
                    <span class="scene-art" aria-hidden="true">${art}</span>
                    <span class="scene-text"><span class="scene-name">${source.logo?.(r) || esc(source.name(r))}</span><span class="scene-line">${esc(source.line(r))}</span></span>
                    ${source.badge(r)}
                </button>`;
            })
            .join("")}</div>`;
        // offline, only covers are saved
        root.querySelectorAll(".scene-art > img").forEach((img) => {
            img.onerror = () => {
                const r = rowOf(img.closest(".scene"));
                if (r) img.outerHTML = `<span class="scene-poster">${source.cover(r)}</span>`;
            };
        });
    }

    // ---------- cover flow ----------

    const SIDE = 8; // covers shown either side
    let flowId = null;
    const flowIndex = () => Math.max(0, rows.findIndex((r) => r.id === flowId));

    function flow() {
        root.innerHTML = `
            <div class="flow-room" role="listbox" aria-label="Covers" aria-orientation="horizontal">${rows
                .map((r) => `<button type="button" role="option" class="flow-item" data-id="${r.id}" tabindex="-1" aria-label="${esc(label(r))}" hidden><span class="flow-cover">${source.cover(r)}${UI.coverOpen}</span><span class="flow-mirror" aria-hidden="true"><span class="flow-cover">${source.cover(r)}</span></span></button>`)
                .join("")}</div>
            <div class="flow-caption"></div>
            <input type="range" class="flow-slider" min="0" max="${rows.length - 1}" aria-label="Move through the covers"${rows.length < 2 ? " hidden" : ""}>`;
        const room = root.querySelector(".flow-room");
        const slider = root.querySelector(".flow-slider");
        slider.oninput = () => turn(Number(slider.value));

        room.onkeydown = (e) => {
            const i = flowIndex();
            const to = { ArrowRight: i + 1, ArrowLeft: i - 1, Home: 0, End: rows.length - 1 }[e.key];
            if (to == null) return;
            e.preventDefault();
            turn(to, { focus: true });
        };
        // drag or swipe the row; a drag isn't a click on the cover it ends on
        let drag = null, dragged = false;
        room.onpointerdown = (e) => {
            drag = { x: e.clientX, from: flowIndex() };
            dragged = false;
        };
        room.onpointermove = (e) => {
            if (!drag) return;
            if (e.pointerType === "mouse" && !e.buttons) return (drag = null);
            const by = drag.x - e.clientX;
            if (Math.abs(by) > 10) dragged = true;
            if (dragged) turn(drag.from + Math.round(by / 56));
        };
        room.onpointerup = room.onpointercancel = () => (drag = null);
        // a sideways swipe on a trackpad (up and down still scrolls the page)
        let wheel = 0;
        room.addEventListener("wheel", (e) => {
            if (Math.abs(e.deltaX) <= Math.abs(e.deltaY)) return;
            e.preventDefault();
            wheel += e.deltaX;
            const by = Math.trunc(wheel / 50);
            if (by) turn(flowIndex() + by);
            wheel -= by * 50;
        }, { passive: false });
        room.onclick = (e) => {
            const el = e.target.closest(".flow-item");
            if (!el || dragged) return;
            const row = rowOf(el);
            const open = row.id === flowId || e.target.closest(".cover-open");
            if (row.id !== flowId) turn(rows.indexOf(row), { focus: true });
            if (open) opts.onOpen(row);
        };
        turn(flowIndex());
    }

    function turn(to, { focus = false } = {}) {
        const i = clamp(to, 0, rows.length - 1);
        const row = rows[i];
        flowId = row.id;
        [...root.querySelector(".flow-room").children].forEach((el, k) => {
            const d = k - i;
            el.hidden = Math.abs(d) > SIDE;
            el.setAttribute("aria-selected", String(d === 0));
            el.classList.toggle("is-left", d < 0);
            el.tabIndex = d === 0 ? 0 : -1;
            if (el.hidden) return;
            el.style.setProperty("--d", d);
            el.style.setProperty("--side", Math.sign(d));
            el.style.zIndex = SIDE + 1 - Math.abs(d);
            if (d === 0 && focus) el.focus({ preventScroll: true });
        });
        root.querySelector(".flow-caption").innerHTML = `<h2>${esc(source.name(row))}</h2><p>${esc(source.line(row))}</p>${source.badge(row)}`;
        const slider = root.querySelector(".flow-slider");
        slider.value = i;
        slider.setAttribute("aria-valuetext", source.name(row));
    }

    // ---------- shared ----------

    const DRAW = { spines, wall, scenes, flow };

    function render(view, container, data, options) {
        const active = root?.isConnected && root.contains(document.activeElement) ? document.activeElement.dataset.id : null;
        kind = view;
        rows = data;
        opts = options;
        source = options.source ?? concerts;
        root = document.createElement("section");
        root.className = `view view-${view} of-${source.kind}`;
        root.setAttribute("aria-label", LIST[view]);
        container.replaceChildren(root);
        if (view !== "flow")
            root.onclick = (e) => {
                const row = rowOf(e.target.closest("[data-id]"));
                if (row) opts.onOpen(row);
            };
        DRAW[view]();
        if (active) root.querySelector(`[data-id="${active}"]`)?.focus({ preventScroll: true });
    }

    window.Views = {
        LIST, options, setBanner, concerts, render,
        has: (view) => view in DRAW,
        reset: () => (flowId = null),
        select(id) {
            if (!root?.isConnected) return;
            if (kind === "flow") {
                const i = rows.findIndex((r) => r.id === id);
                if (i >= 0) turn(i);
            } else root.querySelector(`[data-id="${id}"]`)?.scrollIntoView({ block: "center" });
        },
    };
})();
