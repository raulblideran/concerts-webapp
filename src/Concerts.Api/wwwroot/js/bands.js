// The Bands page: everyone you've seen, or have a ticket for, with how often and how good they were. Its rows are
// worked out from the concerts. A band opens on a page of its own (js/band.js).

(function () {
    const { esc, plural } = UI;
    const $id = (id) => document.getElementById(id);
    const VIEW_KEY = "display:bands"; // the page's <head> script reads it too
    let concerts = [], all = [], shown = [];

    // ---------- one row a band ----------

    // rows for the bands of these concerts: { id, name, band, seen, asHeadliner, asOpener, rating, last, next }
    function bandRows(list) {
        const map = new Map();
        for (const c of list)
            for (const a of c.acts) {
                if (!map.has(a.band.id)) map.set(a.band.id, { id: a.band.id, name: a.band.name, band: a.band, seen: 0, asHeadliner: 0, asOpener: 0, ratings: [], last: null, next: null });
                const r = map.get(a.band.id);
                if (c.upcoming) {
                    if (!r.next || Gigs.sortDate(c) < Gigs.sortDate(r.next)) r.next = c;
                    continue;
                }
                r.seen++;
                r[a.role === "Headliner" ? "asHeadliner" : "asOpener"]++;
                if (a.rating != null) r.ratings.push(Math.min(10, a.rating));
                if (!r.last || Gigs.sortDate(c) > Gigs.sortDate(r.last)) r.last = c;
            }
        for (const r of map.values()) r.rating = r.ratings.length ? Math.round((r.ratings.reduce((x, y) => x + y, 0) / r.ratings.length) * 10) / 10 : null;
        return [...map.values()];
    }
    const times = (n) => (n === 1 ? "once" : n === 2 ? "twice" : `${n} times`);
    const seenText = (r) => (r.seen ? `Seen ${times(r.seen)}` : "Not seen yet");
    const lineText = (r) => [seenText(r), r.next ? `next ${Gigs.whenShort(r.next)}` : r.last ? `last ${Gigs.whenShort(r.last)}` : ""].filter(Boolean).join(", ");

    // ---------- sorting ----------

    const byName = (a, b) => a.name.replace(/^the /i, "").localeCompare(b.name.replace(/^the /i, ""));
    const lastOf = (r) => (r.last ? Gigs.sortDate(r.last) : "");
    const ORDER = {
        seen: (a, b) => b.seen - a.seen || lastOf(b).localeCompare(lastOf(a)) || byName(a, b),
        name: byName,
        rating: (a, b) => (b.rating ?? -1) - (a.rating ?? -1) || b.seen - a.seen || byName(a, b),
        last: (a, b) => lastOf(b).localeCompare(lastOf(a)) || byName(a, b),
    };
    const GROUP = {
        seen: seenText,
        name: (r) => (/^\p{L}/u.test(r.name.replace(/^the /i, "")) ? r.name.replace(/^the /i, "")[0].normalize("NFD")[0].toUpperCase() : "0–9"),
        rating: (r) => (r.rating == null ? "Not rated" : String(Math.floor(r.rating))),
        last: (r) => (r.last ? String(r.last.year) : "Not yet"),
    };
    const sortSelect = document.querySelector("select[name=sort]"); // its id would go to the button js/select.js draws
    const params = new URLSearchParams(location.search);
    if (ORDER[params.get("sort")]) {
        sortSelect.value = params.get("sort");
        sortSelect.dispatchEvent(new Event("change")); // so its button says so too
    }
    if (params.get("q")) $id("searchBox").value = params.get("q");

    // ---------- drawing ----------

    const source = {
        kind: "bands",
        name: (r) => r.name,
        cover: (r) => Gigs.bandCover(r.band),
        line: lineText,
        badge: (r) => Gigs.ratingHtml(r.rating, { what: "On average" }),
        backdrop: (r) => r.band.artUrl ?? r.band.photoUrl,
        logo: (r) => Gigs.logo(r.band),
        spine: (r) => ({ width: Math.min(68, 34 + r.seen * 5), foot: r.rating ?? "", cap: r.seen ? `${r.seen}×` : "" }),
        weight: (r) => (r.seen >= 4 ? 3 : r.seen >= 2 ? 2 : 1),
        wallNote: "The more you've seen them, the bigger they hang.",
        group: (sort) => GROUP[sort],
    };
    const COLUMNS = [
        { key: "name", label: "Band", value: (r) => r.name, html: (r) => `<a class="person-link" href="${Gigs.bandUrl(r.id)}">${esc(r.name)}</a>` },
        { key: "seen", label: "Seen", value: (r) => r.seen, num: true },
        { key: "head", label: "Headlining", value: (r) => r.asHeadliner, num: true },
        { key: "open", label: "Opening", value: (r) => r.asOpener, num: true },
        { key: "rating", label: "Average", value: (r) => r.rating, num: true },
        { key: "last", label: "Last seen", value: lastOf, html: (r) => (r.last ? esc(Gigs.whenShort(r.last)) : "") },
        { key: "genre", label: "Genre", value: (r) => r.band.genres.join(", "), wrap: true },
        { key: "country", label: "From", value: (r) => r.band.country, wrap: true },
    ];
    let tableSort = { key: "seen", dir: "desc" };
    const openBand = (r) => (location.href = Gigs.bandUrl(r.id));

    const view = UI.viewToggle($id("viewToggle"), () => {
        draw();
        writeUrl();
    }, { key: VIEW_KEY, views: Views.options("grid", ["stage"]) });

    const unique = (of) => [...new Set(all.flatMap(of).filter(Boolean))].sort((a, b) => a.localeCompare(b)).map((x) => [x.toLowerCase(), x]);
    const filters = Filters.create({
        groups: [
            { key: "role", label: "Seen as", pin: true, look: "pair", options: () => [["headliner", "Headliner"], ["opener", "Opener"]], test: (r, v) => (v === "headliner" ? r.asHeadliner : r.asOpener) > 0 },
            { key: "genre", label: "Genre", byCount: true, fold: true, options: () => unique((r) => r.band.genres), test: (r, v) => r.band.genres.some((g) => g.toLowerCase() === v), when: () => unique((r) => r.band.genres).length > 1 },
            { key: "country", label: "From", byCount: true, fold: true, options: () => unique((r) => [r.band.country]), test: (r, v) => r.band.country?.toLowerCase() === v, when: () => unique((r) => [r.band.country]).length > 1 },
        ],
        rows: () => all,
        text: (r) => matches(r),
        noun: ["band", "bands"],
        onChange() {
            draw();
            writeUrl();
        },
    });
    filters.read(params);

    function matches(r) {
        const q = $id("searchBox").value.trim().toLowerCase();
        return !q || [r.name, r.band.country, ...r.band.genres].filter(Boolean).join(" ").toLowerCase().includes(q);
    }
    function draw() {
        const grid = $id("cardsGrid"), v = view.get(), sort = sortSelect.value;
        shown = all.filter((r) => filters.matches(r) && matches(r)).sort(ORDER[sort]);
        filters.count(shown.length, all.length);
        Views.setBanner(v);
        const own = shown.length > 0 && v !== "grid" && v !== "table";
        grid.classList.toggle("is-view", own);
        grid.classList.toggle("is-table", v === "table" && shown.length > 0);
        if (own) return Views.render(v, grid, shown, { source, sort, onOpen: openBand });
        if (!shown.length) {
            grid.innerHTML = all.length
                ? `<div class="empty"><h2>No band matches</h2><p class="muted">Try a shorter search or clear some filters.</p></div>`
                : `<div class="empty"><h2>No bands yet</h2><p class="muted">They appear here as you add concerts.</p></div>`;
            return;
        }
        if (v === "table") {
            UI.renderTable(grid, { rows: shown, columns: COLUMNS, sort: tableSort, caption: "Bands", onRow: openBand, onSort(s) {
                tableSort = s;
                draw();
            } });
            return;
        }
        grid.innerHTML = shown.map((r) => `
            <a class="card" href="${Gigs.bandUrl(r.id)}">
                <div class="card-art"><div class="card-poster is-square">${Gigs.bandCover(r.band)}</div>${Gigs.ratingHtml(r.rating, { what: "On average" })}</div>
                <div class="card-body">
                    <h3 class="card-title">${esc(r.name)}</h3>
                    <p class="card-when">${esc(seenText(r))}</p>
                    ${r.next ? `<p class="card-when is-upcoming">Next ${esc(Gigs.whenShort(r.next))}</p>` : ""}
                </div>
            </a>`).join("");
    }

    let urlTimer = null;
    function writeUrl(wait = 0) {
        clearTimeout(urlTimer);
        urlTimer = setTimeout(() => {
            const p = new URLSearchParams(location.search);
            const set = (k, v, fallback) => (v && v !== fallback ? p.set(k, v) : p.delete(k));
            set("q", $id("searchBox").value.trim(), "");
            set("sort", sortSelect.value, "seen");
            set("view", view.get(), "grid");
            filters.write(p);
            history.replaceState(history.state, "", location.pathname + (p.size ? `?${p}` : ""));
        }, wait);
    }
    $id("searchBox").addEventListener("input", () => {
        draw();
        writeUrl(300);
    });
    sortSelect.addEventListener("change", () => {
        Views.reset();
        draw();
        writeUrl();
    });

    async function load() {
        try {
            concerts = await Gigs.loadAll();
        } catch (e) {
            return UI.showError(`Couldn't load the bands: ${e.message}`);
        }
        all = bandRows(concerts);
        const past = all.filter((r) => r.seen), again = past.filter((r) => r.seen > 1).length;
        const figures = [[past.length, past.length === 1 ? "band seen" : "bands seen"], ...(again ? [[again, "more than once"]] : []), [past.filter((r) => r.asOpener).length, "as openers"]];
        $id("stats").innerHTML = figures.map(([n, label]) => `<div class="stat"><dt>${label}</dt><dd>${n}</dd></div>`).join("");
        filters.load();
        draw();
    }
    window.App = { reload: load, getAll: () => concerts };
    load();
})();
