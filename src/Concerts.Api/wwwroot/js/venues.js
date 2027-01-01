// The Venues page: where you've been, on a map (Leaflet, with OpenStreetMap's tiles) and as a list. Picking one, in
// either, shows its address and the concerts you saw there. Editors can correct a venue's details.

(function () {
    const { esc, plural } = UI;
    const $id = (id) => document.getElementById(id);
    const listBox = $id("venueList");
    const sortSelect = document.querySelector("select[name=sort]"); // its id would go to the button js/select.js draws
    let concerts = [], venues = [], shown = [];
    let selected = Number(new URLSearchParams(location.search).get("venue")) || null;

    function venueRows(list) {
        const map = new Map();
        for (const c of list) {
            if (!c.venue) continue;
            if (!map.has(c.venue.id)) map.set(c.venue.id, { ...c.venue, concerts: [] });
            map.get(c.venue.id).concerts.push(c);
        }
        for (const v of map.values()) {
            v.concerts.sort((a, b) => Gigs.sortDate(b).localeCompare(Gigs.sortDate(a)));
            v.seen = v.concerts.filter((c) => !c.upcoming).length;
            const r = v.concerts.map((c) => c.rating).filter((x) => x != null).map((x) => Math.min(10, x));
            v.rating = r.length ? Math.round((r.reduce((a, b) => a + b, 0) / r.length) * 10) / 10 : null;
        }
        return [...map.values()];
    }
    const visits = (v) => (v.seen ? plural(v.seen, "concert") : "coming up");

    // ---------- the map ----------

    const map = L.map("map", { zoomControl: false, scrollWheelZoom: true, worldCopyJump: true });
    L.control.zoom({ position: "bottomright" }).addTo(map);
    L.tileLayer("https://tile.openstreetmap.org/{z}/{x}/{y}.png", {
        maxZoom: 19,
        attribution: `© <a href="https://www.openstreetmap.org/copyright" target="_blank" rel="noopener">OpenStreetMap</a>`,
    }).addTo(map);
    map.attributionControl.setPrefix(`<a href="https://leafletjs.com" target="_blank" rel="noopener">Leaflet</a>`);
    map.setView([52.8, -1.5], 6);
    const layer = L.layerGroup().addTo(map);
    const NEAR = 30; // closer than this, in pixels, and one pin would hide the other's number
    let pins = []; // { marker, venues }

    // The venues by the pin they share at this zoom: two in one city are one until you're close enough to tell them apart
    function together(zoom) {
        const groups = [];
        for (const v of shown.filter((x) => x.latitude != null)) {
            const at = map.project([v.latitude, v.longitude], zoom);
            const near = groups.find((g) => g.at.distanceTo(at) < NEAR);
            near ? near.venues.push(v) : groups.push({ at, venues: [v] });
        }
        return groups.map((g) => g.venues);
    }
    function drawMarkers() {
        layer.clearLayers();
        pins = together(map.getZoom()).map((some) => {
            const seen = some.reduce((n, v) => n + v.seen, 0), names = Gigs.listText(some.map((v) => v.name));
            const icon = L.divIcon({ className: `venue-pin${some.length > 1 ? " is-group" : ""}`, iconSize: [38, 42], iconAnchor: [19, 41], html: `<span>${seen || ""}</span>` });
            const at = L.latLngBounds(some.map((v) => [v.latitude, v.longitude])).getCenter();
            const marker = L.marker(at, { icon, title: `${names}, ${visits({ seen })}`, alt: names, keyboard: true });
            marker.on("click", () => (some.length > 1 ? openPin(some) : select(some[0].id, { from: "map" })));
            marker.addTo(layer);
            return { marker, venues: some };
        });
        markSelected();
    }
    // Closer in, until each has its own pin. In one building they never do, so they take turns.
    function openPin(some) {
        const bounds = L.latLngBounds(some.map((v) => [v.latitude, v.longitude]));
        const zoom = Math.min(17, map.getBoundsZoom(bounds, false, L.point(160, 160)));
        if (zoom > map.getZoom() && together(zoom).every((g) => g.length < some.length || !g.includes(some[0]))) return map.setView(bounds.getCenter(), zoom);
        select(some[(some.findIndex((v) => v.id === selected) + 1) % some.length].id, { from: "map" });
    }
    map.on("zoomend", drawMarkers);
    function markSelected() {
        for (const { marker, venues: some } of pins) {
            const on = some.some((v) => v.id === selected);
            marker.getElement()?.classList.toggle("is-on", on);
            marker.setZIndexOffset(on ? 1000 : 0);
        }
    }
    function fit() {
        const at = shown.filter((v) => v.latitude != null).map((v) => [v.latitude, v.longitude]);
        if (at.length) map.fitBounds(at, { padding: [60, 60], maxZoom: 13 });
    }

    // ---------- the list ----------

    function venueHtml(v) {
        const on = v.id === selected;
        return `
            <li class="venue${on ? " is-on" : ""}" data-venue="${v.id}">
                <button type="button" class="venue-head" aria-expanded="${on}">
                    <span class="venue-title">${esc(v.name)}</span>
                    <span class="venue-count">${esc(visits(v))}</span>
                    <span class="venue-city">${esc([v.city, v.country].filter(Boolean).join(", "))}</span>
                </button>
                ${v.latitude == null ? `<p class="venue-unplaced">Not on the map yet${Auth.me.canEdit ? ` <button type="button" class="link" data-find>Find it on the map</button>` : ""}</p>` : ""}
                ${on ? `
                <div class="venue-more">
                    <p class="muted">${esc(Gigs.address(v) || "No address yet")}</p>
                    <p class="venue-links">
                        <a class="link" href="${esc(Gigs.mapUrl(v))}" target="_blank" rel="noopener">Open in Google Maps</a>
                        ${v.website ? `<a class="link" href="${esc(v.website)}" target="_blank" rel="noopener">Website</a>` : ""}
                        ${Auth.me.canEdit ? `<button type="button" class="link" data-edit>Edit this venue</button>` : ""}
                    </p>
                    <p class="venue-facts">${[v.capacity ? `Holds ${v.capacity.toLocaleString("en-GB")}` : "", v.rating != null ? `your nights there average ${v.rating}` : ""].filter(Boolean).join(", ")}</p>
                    <ol class="venue-gigs">${v.concerts.map((c) => `<li><a href="${Gigs.link(c)}" data-concert="${c.id}"><span class="venue-gig-name">${esc(c.title)}</span><span>${esc(Gigs.whenShort(c))}</span>${c.upcoming ? "" : Gigs.ratingHtml(c.rating)}</a></li>`).join("")}</ol>
                </div>` : ""}
            </li>`;
    }
    const ORDER = {
        seen: (a, b) => b.seen - a.seen || a.name.localeCompare(b.name),
        name: (a, b) => a.name.localeCompare(b.name),
        last: (a, b) => Gigs.sortDate(b.concerts[0]).localeCompare(Gigs.sortDate(a.concerts[0])),
        capacity: (a, b) => (b.capacity ?? -1) - (a.capacity ?? -1) || a.name.localeCompare(b.name),
        rating: (a, b) => (b.rating ?? -1) - (a.rating ?? -1) || b.seen - a.seen,
    };
    function drawList() {
        listBox.innerHTML = shown.length ? shown.map(venueHtml).join("") : `<li class="empty"><h2>${venues.length ? "No venue matches" : "No venues yet"}</h2><p class="muted">${venues.length ? "Try a shorter search." : "They appear here as you add concerts."}</p></li>`;
    }
    function draw() {
        const q = $id("searchBox").value.trim().toLowerCase();
        shown = venues.filter((v) => !q || [v.name, Gigs.address(v), v.region].filter(Boolean).join(" ").toLowerCase().includes(q)).sort(ORDER[sortSelect.value]);
        $id("resultCount").textContent = q ? `${shown.length} of ${venues.length}` : "";
        drawList();
        drawMarkers();
    }

    function select(id, { from = "list" } = {}) {
        selected = id;
        drawList();
        markSelected();
        const p = new URLSearchParams(location.search);
        id ? p.set("venue", id) : p.delete("venue");
        history.replaceState(null, "", location.pathname + (p.size ? `?${p}` : ""));
        const v = venues.find((x) => x.id === id);
        if (from !== "map" && v?.latitude != null) map.setView([v.latitude, v.longitude], Math.max(map.getZoom(), 13), { animate: !matchMedia("(prefers-reduced-motion: reduce)").matches });
        if (from === "map") listBox.querySelector(".is-on")?.scrollIntoView({ block: "nearest", behavior: "smooth" });
    }

    listBox.addEventListener("click", (e) => {
        const id = Number(e.target.closest("[data-venue]")?.dataset.venue);
        const gig = e.target.closest("[data-concert]");
        if (gig) {
            if (!UI.plainClick(e)) return;
            e.preventDefault();
            return ConcertPopup.open(concerts.find((c) => c.id === Number(gig.dataset.concert)));
        }
        if (e.target.closest("[data-edit], [data-find]")) return edit(venues.find((v) => v.id === id), { find: !!e.target.closest("[data-find]") });
        if (e.target.closest(".venue-head")) {
            select(selected === id ? null : id);
            listBox.querySelector(`[data-venue="${id}"] .venue-head`)?.focus();
        }
    });

    // ---------- editing ----------

    const TEXTS = ["name", "street", "city", "region", "postcode", "country", "website"];
    // find: to put it on the map, so what the map has is looked up at once
    function edit(v, { find = false } = {}) {
        const field = (name, label, value, attrs = "") => `<div><label class="label" for="v-${name}">${label}</label><input id="v-${name}" name="${name}" class="input" value="${esc(value ?? "")}" ${attrs}></div>`;
        const d = Auth.dialog(`Edit ${esc(v.name)}`, `
            <div data-error class="${Auth.CLS.error}" role="alert"></div>
            <form class="stack">
                <div class="row row-2">
                    ${field("name", "Name", v.name, `maxlength="200" required`)}
                    <div><span class="label">Address and place on the map</span><button type="button" class="btn btn-block" data-lookup>Look it up on OpenStreetMap</button></div>
                </div>
                <div class="venue-results hidden" data-results aria-live="polite"></div>
                <div class="row row-3">
                    ${field("street", "Street", v.street, `maxlength="300"`)}${field("city", "City", v.city, `maxlength="200"`)}${field("region", "Region", v.region, `maxlength="200"`)}
                    ${field("postcode", "Postcode", v.postcode, `maxlength="20"`)}${field("country", "Country", v.country, `maxlength="100"`)}${field("capacity", "Capacity", v.capacity, `type="number" min="0" max="1000000"`)}
                </div>
                <div class="row row-3">
                    ${field("latitude", "Latitude", v.latitude, `type="number" step="any" min="-90" max="90"`)}${field("longitude", "Longitude", v.longitude, `type="number" step="any" min="-180" max="180"`)}${field("website", "Website", v.website, `maxlength="500"`)}
                </div>
                <div class="actions"><button type="button" class="btn" data-cancel>Cancel</button><button type="submit" class="btn btn-primary">Save changes</button></div>
            </form>`, { wide: true });
        const form = d.$("form");
        let ids = { countryCode: v.countryCode, osmType: v.osmType, osmId: v.osmId, wikidataId: v.wikidataId };
        const snapshot = () => JSON.stringify([[...new FormData(form)], ids]);
        const before = snapshot();
        d.guard(() => snapshot() !== before);
        d.$("[data-cancel]").onclick = () => d.requestClose();
        d.$("[data-lookup]").onclick = (e) =>
            Auth.busy(d, e.currentTarget, async () => {
                const box = d.$("[data-results]");
                const found = await Auth.api("GET", `/api/lookup/venues?q=${encodeURIComponent([form.name.value, form.city.value].filter(Boolean).join(", "))}`);
                box.classList.remove("hidden");
                box.innerHTML = found.length ? `<p class="muted">Which of these is it?</p><ul class="pick-list">${found.map((x, i) => `<li><button type="button" data-i="${i}"><strong>${esc(x.name)}</strong><span>${esc(Gigs.address(x))}</span></button></li>`).join("")}</ul>` : `<p class="muted">Nothing by that name on the map. Try a shorter name, or type its latitude and longitude.</p>`;
                box.querySelectorAll("[data-i]").forEach((b) => (b.onclick = () => {
                    const x = found[Number(b.dataset.i)];
                    for (const k of [...TEXTS.filter((k) => k !== "name"), "capacity", "latitude", "longitude"]) if (x[k] != null) form[k].value = x[k];
                    ids = { countryCode: x.countryCode, osmType: x.osmType, osmId: x.osmId, wikidataId: x.wikidataId };
                    box.classList.add("hidden");
                }));
            });
        if (find) d.$("[data-lookup]").click();
        const num = (k) => (form[k].value === "" ? null : Number(form[k].value));
        form.onsubmit = (e) => {
            e.preventDefault();
            Auth.busy(d, form.querySelector("[type=submit]"), async () => {
                await Auth.api("PUT", `/api/venues/${v.id}`, { ...Object.fromEntries(TEXTS.map((k) => [k, form[k].value.trim() || null])), ...ids, capacity: num("capacity"), latitude: num("latitude"), longitude: num("longitude") });
                d.close();
                await load();
                UI.showSuccess(`Saved ${form.name.value.trim()}`);
            });
        };
    }

    // ---------- loading ----------

    async function load() {
        try {
            concerts = await Gigs.loadAll();
        } catch (e) {
            return UI.showError(`Couldn't load the venues: ${e.message}`);
        }
        const first = !venues.length;
        venues = venueRows(concerts);
        const been = venues.filter((v) => v.seen);
        const count = (of) => new Set(been.map(of).filter(Boolean)).size;
        $id("stats").innerHTML = [[been.length, been.length === 1 ? "venue" : "venues"], [count((v) => v.city), count((v) => v.city) === 1 ? "city" : "cities"], [count((v) => v.country), count((v) => v.country) === 1 ? "country" : "countries"]]
            .map(([n, label]) => `<div class="stat"><dt>${label}</dt><dd>${n}</dd></div>`).join("");
        draw();
        if (!first) return;
        const v = venues.find((x) => x.id === selected);
        if (v?.latitude != null) map.setView([v.latitude, v.longitude], 14);
        else fit();
        if (v) listBox.querySelector(".is-on")?.scrollIntoView({ block: "nearest" });
    }
    $id("searchBox").addEventListener("input", () => {
        draw();
        fit();
    });
    sortSelect.addEventListener("change", draw);
    document.addEventListener("auth-changed", () => venues.length && drawList());
    ConcertPopup.configure({ rows: () => venues.find((v) => v.id === selected)?.concerts ?? [] });
    window.App = { reload: load, getAll: () => concerts };
    load();
})();
