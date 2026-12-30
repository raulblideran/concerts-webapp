// Concerts (/, the ones you've been to) and Upcoming (/upcoming) share this page code: <body data-list> says which
// it is. A concert moves from one to the other by itself, the day after (its .list, see js/gigs.js). Editing lives
// in admin.js.

const LIST = document.body.dataset.list === "upcoming" ? "upcoming" : "seen";
const IS_UPCOMING = LIST === "upcoming";
const $id = (id) => document.getElementById(id);
const esc = UI.esc;
let everything = []; // both lists
let allData = []; // this page's
let filteredData = [];
// the cards on screen, in order: the popup's previous and next step through these
let shownRows = [];

const searchBox = $id("searchBox");
const DEFAULT_SORT = document.querySelector('#sortDropdown [aria-checked="true"]').dataset.sort;
let currentSort = DEFAULT_SORT;

// ---------- the view in the address: search, sort, filters and which view, so Back, a refresh or a shared link land
// on the same one, e.g. /?band=creeper&rating=9 ----------

const VIEW_KEY = `display:${IS_UPCOMING ? "upcoming" : "concerts"}`; // each page's <head> script reads it too

(function readUrl() {
    const p = new URLSearchParams(location.search);
    const option = p.get("sort") && document.querySelector(`#sortDropdown [data-sort="${CSS.escape(p.get("sort"))}"]`);
    if (option) markSort(option);
    if (p.get("q")) searchBox.value = p.get("q");
    // the view switch remembers its choice in this browser; a link's choice wins
    if (p.get("view") in Views.LIST)
        try {
            localStorage.setItem(VIEW_KEY, p.get("view"));
        } catch {
            // storage unavailable: the stage it is
        }
})();

let urlTimer = null;
function writeUrl({ now = false } = {}) {
    clearTimeout(urlTimer);
    if (!now) return (urlTimer = setTimeout(() => writeUrl({ now: true }), 300)); // typing: once it settles
    const p = new URLSearchParams(location.search);
    const set = (k, v, fallback) => (v && v !== fallback ? p.set(k, v) : p.delete(k));
    set("q", searchBox.value.trim(), "");
    set("sort", currentSort, DEFAULT_SORT);
    filters.write(p);
    set("view", view.get(), "stage");
    history.replaceState(history.state, "", location.pathname + (p.size ? `?${p}` : "") + location.hash);
}

// ---------- loading ----------

const searchTextFor = (row) =>
    [
        row.title, row.name, row.tour?.name, row.festival?.name, row.notes, row.year, Gigs.whenText(row),
        ...row.acts.flatMap((a) => [a.band.name, a.notes, ...a.band.genres]),
        row.venue && [row.venue.name, Gigs.address(row.venue)].join(" "),
        ...row.companions,
    ].filter(Boolean).join(" ").toLowerCase();

let polls = 0;
async function load({ quiet = false } = {}) {
    if (!quiet) $id("loadingOverlay").classList.remove("hidden");
    try {
        everything = await Gigs.loadAll();
        allData = everything.filter((r) => r.list === LIST);
        for (const row of allData) row._search = searchTextFor(row);
        displayStats();
        filters.load();
        applyFilters();
        awaitPictures();
        return true;
    } catch (e) {
        UI.showError(`Couldn't load the concerts: ${e.message}`);
        return false;
    } finally {
        $id("loadingOverlay").classList.add("hidden");
    }
}

// A band just added is still being looked up: its pictures come in on their own, a few seconds later
function awaitPictures() {
    clearTimeout(awaitPictures.timer);
    if (!everything.some((r) => r.acts.some((a) => !a.band.synced))) return (polls = 0);
    if (polls++ > 12) return;
    awaitPictures.timer = setTimeout(async () => {
        if (document.hidden || document.querySelector(".overlay:not(.hidden) form")) return awaitPictures();
        const open = ConcertPopup.current();
        await load({ quiet: true });
        const fresh = open && everything.find((r) => r.id === open.id);
        if (fresh && ConcertPopup.current()?.id === fresh.id) ConcertPopup.refresh(fresh);
    }, 4000);
}

// "/?concert=12" opens that concert (the full-page form lands here after saving, and so does a shared link)
addEventListener("DOMContentLoaded", async () => {
    if (!(await load())) return;
    const p = new URLSearchParams(location.search);
    const id = Number(p.get("concert"));
    if (!id) return;
    p.delete("concert");
    history.replaceState(null, "", location.pathname + (p.size ? `?${p}` : "") + location.hash);
    const row = everything.find((r) => r.id === id);
    if (!row) return UI.showError("That concert isn't here any more.");
    if (row.list !== LIST) return location.replace(Gigs.link(row)); // an old link to one that has happened since
    showInView(row);
    ConcertPopup.open(row);
});

// ---------- the figures in the banner ----------

function displayStats() {
    const count = (list) => new Set(list).size;
    const bands = count(allData.flatMap((r) => r.acts.map((a) => a.band.id)));
    const venues = count(allData.map((r) => r.venue?.id).filter(Boolean));
    let stats;
    if (IS_UPCOMING) {
        const next = allData.filter((r) => r.date).sort((a, b) => a.date.localeCompare(b.date))[0];
        const [figure, words] = next ? Gigs.countdown(next) : ["–", "nothing booked"];
        stats = [[allData.length, allData.length === 1 ? "concert" : "concerts"], [bands, bands === 1 ? "band" : "bands"], ...(next ? [[figure, words ? words.replace("to go", "to the next") : "is the next"]] : [])];
    } else {
        const rated = allData.filter((r) => r.rating != null).map((r) => Math.min(10, r.rating));
        stats = [
            [allData.length, allData.length === 1 ? "concert" : "concerts"],
            [bands, bands === 1 ? "band" : "bands"],
            [venues, venues === 1 ? "venue" : "venues"],
            ...(rated.length ? [[(rated.reduce((a, b) => a + b, 0) / rated.length).toFixed(1), "average rating"]] : []),
        ];
    }
    $id("stats").innerHTML = stats.map(([value, label]) => `<div class="stat"><dt>${esc(label)}</dt><dd>${esc(value)}</dd></div>`).join("");
}

// ---------- filters (js/filters.js) ----------

// Unique values across the rows, in any case, keeping the first spelling: [[value, label], …], A to Z
function unique(getList) {
    const map = new Map();
    for (const row of allData) for (const v of getList(row)) if (v && !map.has(v.toLowerCase())) map.set(v.toLowerCase(), v);
    return [...map].sort((a, b) => a[1].localeCompare(b[1]));
}
// a group of names: more than one row can share them, the commonest first
const names = (key, label, of, more = {}) => ({
    key, label, byCount: true,
    options: () => unique(of),
    test: (row, value) => of(row).some((v) => v?.toLowerCase() === value),
    when: () => unique(of).length > 1,
    ...more,
});

const RATINGS = [
    ["<7", "Rated under 7", (r) => r < 7, "<7"],
    ["7-8", "Rated 7", (r) => r >= 7 && r < 8, "7"],
    ["8-9", "Rated 8", (r) => r >= 8 && r < 9, "8"],
    ["9", "Rated 9", (r) => r >= 9 && r < 10, "9"],
    ["10", "Rated 10", (r) => r === 10, "10"],
    ["11", "Rated 11, the best nights", (r) => r > 10, "11"],
];
// Ticket prices are compared in the currency most of them are in; the others only show with no price chosen.
const mainCurrency = () => {
    const n = new Map();
    for (const r of allData) if (r.ticketPrice != null) n.set(r.currency, (n.get(r.currency) ?? 0) + 1);
    return [...n].sort((a, b) => b[1] - a[1])[0]?.[0] ?? "GBP";
};
const PRICES = [["under-30", 0, 30], ["30-60", 30, 60], ["60-100", 60, 100], ["over-100", 100, Infinity]];
const whole = (n) => UI.money(n, mainCurrency()).replace(/[.,]00$/, "");

const FILTERS = {
    rating: {
        key: "rating", label: "Your rating", pin: true, look: "score",
        options: () => RATINGS.map(([v, l, , short]) => [v, l, short]),
        test: (r, v) => r.rating != null && RATINGS.find(([x]) => x === v)[2](r.rating),
    },
    kind: { key: "kind", label: "Kind", pin: true, look: "pair", options: () => [["concert", "Concerts"], ["festival", "Festivals"]], test: (r, v) => r.kind.toLowerCase() === v },
    year: {
        key: "year", label: "Year",
        options: () => [...new Set(allData.map((r) => String(r.year)))].sort().reverse().map((y) => [y, y]),
        test: (r, v) => String(r.year) === v,
        when: () => new Set(allData.map((r) => r.year)).size > 1,
    },
    band: names("band", "Band", (r) => r.acts.map((a) => a.band.name)),
    with: names("with", "Who with", (r) => r.companions, { when: () => allData.some((r) => r.companions.length) }),
    genre: names("genre", "Genre", (r) => [...new Set(r.acts.flatMap((a) => a.band.genres))]),
    tour: names("tour", "Tour", (r) => [r.tour?.name]),
    festival: names("festival", "Festival", (r) => [r.festival?.name], { when: () => allData.some((r) => r.festival) }),
    venue: names("venue", "Venue", (r) => [r.venue?.name]),
    city: names("city", "City", (r) => [r.venue?.city]),
    country: names("country", "Country", (r) => [r.venue?.country]),
    price: {
        key: "price", label: "Ticket price",
        options: () => PRICES.map(([v, lo, hi]) => [v, lo === 0 ? `Under ${whole(hi)}` : hi === Infinity ? `${whole(lo)} or more` : `${whole(lo)} to ${whole(hi)}`]),
        test(r, v) {
            const [, lo, hi] = PRICES.find(([x]) => x === v);
            return r.ticketPrice != null && r.currency === mainCurrency() && r.ticketPrice >= lo && r.ticketPrice < hi;
        },
        when: () => allData.some((r) => r.ticketPrice != null),
    },
};

const filters = Filters.create({
    groups: (IS_UPCOMING
        ? ["kind", "band", "with", "genre", "tour", "festival", "venue", "city", "country", "price"]
        : ["rating", "kind", "band", "year", "with", "genre", "tour", "festival", "venue", "city", "country", "price"]
    ).map((key) => ({ ...FILTERS[key], fold: true })),
    rows: () => allData,
    text: matchesSearch,
    noun: ["concert", "concerts"],
    onChange() {
        applyFilters();
        writeUrl({ now: true });
    },
});
filters.read(new URLSearchParams(location.search));

function applyFilters() {
    filteredData = allData.filter(filters.matches);
    sortCards();
}
function matchesSearch(row) {
    const q = searchBox.value.toLowerCase().trim();
    return !q || row._search.includes(q);
}
function searchCards() {
    const shown = filteredData.filter(matchesSearch);
    displayCards(shown);
    filters.count(shown.length, allData.length);
}
searchBox.addEventListener("input", () => {
    if (!allData.length) return;
    writeUrl();
    searchCards();
});

// ---------- sorting ----------

const sortMenu = $id("sortDropdown"), sortButton = $id("sortButton");
function setSortMenu(open) {
    sortMenu.classList.toggle("hidden", !open);
    sortButton.setAttribute("aria-expanded", String(open));
}
sortButton.onclick = () => setSortMenu(sortMenu.classList.contains("hidden"));
document.addEventListener("click", (e) => !sortButton.contains(e.target) && !sortMenu.contains(e.target) && setSortMenu(false));
sortMenu.addEventListener("keydown", (e) => {
    if (e.key !== "Escape") return;
    setSortMenu(false);
    sortButton.focus();
});

function markSort(option) {
    currentSort = option.dataset.sort;
    document.getElementById("sortButtonText").textContent = option.textContent;
    for (const o of document.querySelectorAll("#sortDropdown [data-sort]")) o.setAttribute("aria-checked", String(o === option));
}
for (const option of sortMenu.querySelectorAll("[data-sort]"))
    option.onclick = () => {
        markSort(option);
        setSortMenu(false);
        Stage.reset(); // a new order starts from its first concert
        Views.reset();
        sortCards();
        writeUrl({ now: true });
    };

const byName = (a, b) => a.title.replace(/^the /i, "").localeCompare(b.title.replace(/^the /i, ""));
const latest = (a, b) => Gigs.sortDate(b).localeCompare(Gigs.sortDate(a)) || b.id - a.id;
const orLast = (v, low) => v ?? (low ? Infinity : -Infinity);
const ORDER = {
    "date-desc": latest,
    "date-asc": (a, b) => (a.date ?? `${a.year}-99`).localeCompare(b.date ?? `${b.year}-99`) || a.id - b.id,
    name: (a, b) => byName(a, b) || latest(a, b),
    "rating-desc": (a, b) => orLast(b.rating) - orLast(a.rating) || latest(a, b),
    "rating-asc": (a, b) => orLast(a.rating, true) - orLast(b.rating, true) || latest(a, b),
    venue: (a, b) => (a.venue?.name ?? "\uffff").localeCompare(b.venue?.name ?? "\uffff") || latest(a, b),
    "price-desc": (a, b) => orLast(b.ticketPrice) - orLast(a.ticketPrice) || latest(a, b),
    "price-asc": (a, b) => orLast(a.ticketPrice, true) - orLast(b.ticketPrice, true) || latest(a, b),
    openers: (a, b) => Gigs.bill(b).length - Gigs.bill(a).length || latest(a, b),
    "added-desc": (a, b) => b.id - a.id,
};
function sortCards() {
    filteredData.sort((a, b) => ORDER[currentSort](a, b) || 0);
    searchCards();
}

// ---------- the cards ----------

const view = UI.viewToggle($id("viewToggle"), () => {
    searchCards();
    writeUrl({ now: true });
}, { key: VIEW_KEY, views: Views.options("stage") });

let tableSort = IS_UPCOMING ? { key: "date", dir: "asc" } : { key: "date", dir: "desc" };
const COLUMNS = [
    { key: "date", label: "Date", value: Gigs.sortDate, html: (r) => esc(Gigs.whenShort(r)) },
    { key: "name", label: "Headliner", value: (r) => r.title },
    { key: "openers", label: "With", value: (r) => Gigs.bill(r).map((a) => a.band.name).join(", "), wrap: true },
    ...(IS_UPCOMING ? [] : [{ key: "rating", label: "Rating", value: (r) => r.rating, num: true }]),
    { key: "venue", label: "Venue", value: (r) => r.venue?.name },
    { key: "city", label: "City", value: (r) => r.venue?.city },
    { key: "tour", label: "Tour or festival", value: (r) => r.festival?.name ?? r.tour?.name, wrap: true },
    { key: "price", label: "Ticket", value: (r) => r.ticketPrice, html: (r) => esc(Gigs.price(r)), num: true },
    { key: "with", label: "Who with", value: (r) => r.companions.join(", "), wrap: true },
];

const open = (row) => ConcertPopup.open(row);

// Bring a concert into view behind its popup: onto the stage, or scrolled to in the other views
function showInView(row) {
    if (view.get() === "stage") Stage.select(row.id);
    else if (Views.has(view.get())) Views.select(row.id);
    else if (view.get() === "grid") $id("cardsGrid").children[shownRows.indexOf(row)]?.scrollIntoView({ block: "center" });
}

const openersText = (row) => {
    const o = Gigs.bill(row).map((a) => a.band.name);
    return o.length ? `${Gigs.isFestival(row) ? "" : "with "}${o.length > 5 ? `${o.slice(0, 4).join(", ")} and ${o.length - 4} more` : Gigs.listText(o)}` : "";
};

function cardHtml(row) {
    return `
        <div class="card-art"><div class="card-poster">${Gigs.cover(row)}</div>${Gigs.ratingHtml(row.rating)}</div>
        <div class="card-body">
            <h3 class="card-title">${esc(row.title)}</h3>
            <p class="card-when${IS_UPCOMING ? " is-upcoming" : ""}">${esc(IS_UPCOMING ? Gigs.countdownText(row) : Gigs.whenShort(row))}</p>
            <div class="card-more">
                ${openersText(row) ? `<p class="card-line">${esc(openersText(row))}</p>` : ""}
                ${row.venue ? `<p class="card-line">${esc(Gigs.placeText(row))}</p>` : ""}
            </div>
        </div>`;
}

const EMPTY = {
    seen: ["No concerts yet", "Add the first band you've seen live: who played, when and where."],
    upcoming: ["Nothing coming up", "Add a concert you have tickets for and it waits here until the day after, then joins your concerts."],
};

function displayCards(data) {
    const grid = $id("cardsGrid");
    shownRows = data;
    const v = view.get();
    Views.setBanner(v);
    const own = data.length > 0 && v !== "grid" && v !== "table"; // drawn by stage.js or views.js
    grid.classList.toggle("is-view", own);
    grid.classList.toggle("is-table", v === "table" && data.length > 0);
    if (own) {
        if (v === "stage") Stage.render(grid, data, { sort: currentSort, onOpen: open });
        else Views.render(v, grid, data, { sort: currentSort, onOpen: open });
        return;
    }
    if (!data.length) {
        const [heading, words] = allData.length ? ["Nothing matches", "Try a shorter search or clear some filters."] : EMPTY[LIST];
        grid.innerHTML = `<div class="empty"><h2>${heading}</h2><p class="muted">${words}</p>${filters.anyOn() ? `<button type="button" class="btn" data-clear-filters>Clear filters</button>` : ""}</div>`;
        grid.querySelector("[data-clear-filters]")?.addEventListener("click", () => filters.clear());
        return;
    }
    if (v === "table") {
        // the popup's previous and next follow the table's order
        shownRows = UI.renderTable(grid, {
            rows: data, columns: COLUMNS, sort: tableSort, caption: Gigs.LISTS[LIST].name, onRow: open,
            onSort(s) {
                tableSort = s;
                displayCards(data);
            },
        });
        return;
    }
    grid.replaceChildren(...data.map((row) => {
        const card = document.createElement("button");
        card.type = "button";
        card.className = "card";
        card.onclick = () => open(row);
        card.innerHTML = cardHtml(row);
        return card;
    }));
}

// ---------- the popup (js/concert-popup.js), and what admin.js uses ----------

ConcertPopup.configure({
    rows: () => shownRows,
    // keep the page behind in step, so closing lands on the concert you ended up on
    onStep: (row) => showInView(row),
});

window.App = {
    list: LIST,
    reload: () => {
        polls = 0;
        return load({ quiet: true });
    },
    getAll: () => everything,
    showInView,
    closeModal: () => ConcertPopup.close(),
    showError: UI.showError,
    showSuccess: UI.showSuccess,
};
