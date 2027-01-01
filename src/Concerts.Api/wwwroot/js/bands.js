// The Bands page: everyone you've seen, have a ticket for, or added by themselves, with how often and how good they
// were. Its rows are worked out from the concerts. A band opens on a page of its own (js/band.js).

(function () {
    const { esc, plural } = UI;
    const $id = (id) => document.getElementById(id);
    const VIEW_KEY = "display:bands"; // the page's <head> script reads it too
    let concerts = [], all = [], shown = [];
    const { api } = Auth;

    // ---------- one row a band ----------

    // a row for each band: { id, name, band, want, seen, asHeadliner, asOpener, rating, last, next }
    function bandRows(bands, list) {
        const row = (b) => ({ id: b.id, name: b.name, band: b, want: b.wantToSee, seen: 0, asHeadliner: 0, asOpener: 0, ratings: [], last: null, next: null });
        const map = new Map(bands.map((b) => [b.id, row(b)]));
        for (const c of list)
            for (const a of c.acts) {
                if (!map.has(a.band.id)) map.set(a.band.id, row(a.band));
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
    const seenText = (r) => (r.seen ? `Seen ${times(r.seen)}` : r.want ? "Want to see them" : "Not seen yet");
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
            { key: "list", label: "Show", pin: true, look: "pair", options: () => [["seen", "Seen"], ["want", "Want to see"]], test: (r, v) => (v === "want" ? r.want : r.seen > 0), when: () => all.some((r) => r.want) },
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
        if (own) return Views.render(grid, shown, { source, onOpen: openBand });
        if (!shown.length) {
            grid.innerHTML = all.length
                ? `<div class="empty"><h2>No band matches</h2><p class="muted">Try a shorter search or clear some filters.</p></div>`
                : `<div class="empty"><h2>No bands yet</h2><p class="muted">They appear here as you add concerts, or add one by itself.</p></div>`;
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
                    ${r.next ? `<p class="card-when is-upcoming">Next ${esc(Gigs.whenShort(r.next))}</p>` : r.want && r.seen ? `<p class="card-when is-upcoming">Want to see them again</p>` : ""}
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

    // ---------- adding one by itself ----------

    function addBand() {
        const d = Auth.dialog("Add a band", `
            <div data-error class="${Auth.CLS.error}" role="alert"></div>
            <form class="stack">
                <div><label class="label" for="new-band">Name</label><input id="new-band" name="name" class="input" maxlength="200" required placeholder="Band or artist"></div>
                <label class="check"><input type="checkbox" name="want" checked> I want to see them</label>
                <p class="muted">Their photo, logo and details are looked up once they're added.</p>
                <div class="actions">
                    <button type="button" class="btn" data-cancel>Cancel</button>
                    <button type="submit" class="btn btn-primary">Add band</button>
                </div>
            </form>`);
        const form = d.$("form");
        ConcertForm.combo(form.name, {
            own: () => [],
            more: async (q) => (await api("GET", `/api/lookup/bands?q=${encodeURIComponent(q)}`)).map((b) => ({ label: b.name, image: b.thumbUrl ?? "" })),
        });
        form.name.addEventListener("entered", () => form.requestSubmit());
        d.guard(() => !!form.name.value.trim());
        d.$("[data-cancel]").onclick = () => d.requestClose();
        form.name.focus({ preventScroll: true });
        form.onsubmit = (e) => {
            e.preventDefault();
            Auth.busy(d, form.querySelector("[type=submit]"), async () => {
                const name = form.name.value.trim();
                if (!name) throw new Error("Who is it?");
                const known = all.find((r) => r.name.toLowerCase() === name.toLowerCase());
                const saved = await api("POST", "/api/bands", { name, wantToSee: form.want.checked });
                d.close();
                await load();
                UI.showSuccess(known ? (form.want.checked ? `${saved.name} is now on your Want to see list` : `${saved.name} is already here`) : `Added ${saved.name}`, { label: "Open their page", run: () => openBand(saved) });
            });
        };
    }

    // one just added is still being looked up: its pictures come in by themselves, a few seconds later
    let polls = 0, poll = null;
    function awaitPictures() {
        clearTimeout(poll);
        if (!all.some((r) => !r.band.synced)) return (polls = 0);
        if (polls++ > 12) return;
        poll = setTimeout(() => (document.hidden || document.querySelector(".overlay:not(.hidden)") ? awaitPictures() : load()), 4000);
    }

    async function load() {
        try {
            const bands = fetch("/api/bands", { cache: "no-store" }).then((r) => (r.ok ? r.json() : Promise.reject(new Error(`HTTP ${r.status}`))));
            [concerts, all] = await Promise.all([Gigs.loadAll(), bands]);
            all = bandRows(all, concerts);
        } catch (e) {
            return UI.showError(`Couldn't load the bands: ${e.message}`);
        }
        awaitPictures();
        const past = all.filter((r) => r.seen), again = past.filter((r) => r.seen > 1).length;
        const wanted = all.filter((r) => r.want).length;
        const figures = [[past.length, past.length === 1 ? "band seen" : "bands seen"], ...(wanted ? [[wanted, "to see"]] : []), ...(again ? [[again, "more than once"]] : []), [past.filter((r) => r.asOpener).length, "as openers"]];
        $id("stats").innerHTML = figures.map(([n, label]) => `<div class="stat"><dt>${label}</dt><dd>${n}</dd></div>`).join("");
        filters.load();
        draw();
    }
    window.App = { reload: load, getAll: () => concerts, add: { label: "Add a band", run: addBand } };
    load();
})();
