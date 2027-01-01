// The views a page can offer, and cover flow: one cover facing you, the rest turned away to either side. The stage is
// js/stage.js; the table, and the grid on Bands, are drawn by each page.
//
//   Views.options(first, not)   the menu's choices, the page's default first
//   Views.render(container, rows, { source, onOpen })   draws cover flow
//   Views.select(id)   brings one into view (the popup's previous/next)
//   Views.reset()      cover flow starts again from the first
// A source says how to draw a row: the concerts' below, or js/bands.js's own. Needs ui.js and gigs.js.

(function () {
    const { esc } = UI;
    const clamp = (n, lo, hi) => Math.max(lo, Math.min(hi, n));

    // Every view the switch can offer
    const LIST = { stage: "Stage", grid: "Grid", flow: "Cover flow", table: "Table" };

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
    };

    let root = null, rows = [], opts = {}, source = concerts;
    const rowOf = (el) => rows.find((r) => r.id === Number(el?.dataset.id));
    const label = (r) => [source.name(r), source.line(r)].filter(Boolean).join(", ");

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

    function render(container, data, options) {
        const active = root?.isConnected && root.contains(document.activeElement) ? document.activeElement.dataset.id : null;
        rows = data;
        opts = options;
        source = options.source ?? concerts;
        root = document.createElement("section");
        root.className = `view view-flow of-${source.kind}`;
        root.setAttribute("aria-label", LIST.flow);
        container.replaceChildren(root);
        flow();
        if (active) root.querySelector(`[data-id="${active}"]`)?.focus({ preventScroll: true });
    }

    window.Views = {
        options, setBanner, render,
        reset: () => (flowId = null),
        select(id) {
            const i = root?.isConnected ? rows.findIndex((r) => r.id === id) : -1;
            if (i >= 0) turn(i);
        },
    };
})();
