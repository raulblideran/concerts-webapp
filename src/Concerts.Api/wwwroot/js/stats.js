// Stats page: everything is worked out in the browser from the concerts you've been to (upcoming ones don't count).
// Charts come from js/charts.js and take their colours from the theme. A chart only appears once there's enough to
// draw it. The page has tabs; this file owns the first and the switching, and shares its building blocks as
// window.StatsKit with js/stats-review.js. Needs gigs.js, ui.js and concert-popup.js.

(function () {
    const { columns, hbars, lines, dumbbell, heatmap, scatter, legend, table, fmt, esc } = window.Charts;
    const { plural } = UI;
    const MONTHS = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];
    const DAYS = ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"];
    const slot = (i) => `var(--chart-${i + 1})`;
    const OTHER = "var(--viz-other)";

    const sum = (xs) => xs.reduce((a, b) => a + b, 0);
    const mean = (xs) => (xs.length ? sum(xs) / xs.length : null);
    const median = (xs) => {
        const s = [...xs].sort((a, b) => a - b), h = s.length >> 1;
        return !s.length ? null : s.length % 2 ? s[h] : (s[h - 1] + s[h]) / 2;
    };
    const countBy = (xs, key) => {
        const m = new Map();
        for (const x of xs) {
            const k = key(x);
            if (k != null && k !== "") m.set(k, (m.get(k) ?? 0) + 1);
        }
        return [...m].sort((a, b) => b[1] - a[1] || String(a[0]).localeCompare(String(b[0])));
    };
    // every year from the first to the last, so a quiet one shows as a gap
    const yearSpan = (ys) => (ys.length ? Array.from({ length: Math.max(...ys) - Math.min(...ys) + 1 }, (_, i) => Math.min(...ys) + i) : []);
    const cap = (r) => (r == null ? null : Math.min(10, r)); // an 11 counts as a 10 in averages
    const cash = (v, currency, digits = 2) => (v == null ? "–" : new Intl.NumberFormat("en-GB", { style: "currency", currency, minimumFractionDigits: digits, maximumFractionDigits: digits }).format(v));

    let everything = [], all = []; // every concert, and the ones that have been
    const filter = { kind: "all", from: null, to: null };
    // Each tab keeps the draw calls of its charts; only the tab showing is drawn (a hidden one has no width).
    const tabs = { concerts: { draws: [], render: () => render() } };
    let target = tabs.concerts.draws, current = "concerts", seq = 0;

    // a concert with what the charts ask of it
    function shape(c) {
        const heads = Gigs.headliners(c), openers = Gigs.openers(c);
        return {
            ...c,
            month: c.date ? Number(c.date.slice(5, 7)) - 1 : null,
            weekday: c.date ? (new Date(`${c.date}T12:00`).getDay() + 6) % 7 : null,
            r10: cap(c.rating),
            festival10: Gigs.isFestival(c),
            heads, openers,
            headRating: mean(heads.map((a) => cap(a.rating)).filter((r) => r != null)),
        };
    }
    // every band's set, in the order you saw them: { band, role, rating, c, first } (first: it was new to you)
    function setsOf(rows) {
        const seen = new Set(), out = new Map();
        for (const c of [...all].sort((a, b) => Gigs.sortDate(a).localeCompare(Gigs.sortDate(b)) || a.id - b.id))
            out.set(c.id, c.acts.map((a) => {
                const first = !seen.has(a.band.id);
                seen.add(a.band.id);
                return { band: a.band, role: a.role, rating: a.rating, c, first };
            }));
        return rows.flatMap((c) => out.get(c.id) ?? []);
    }
    const filtered = () => all.filter((c) => (filter.kind === "all" || c.kind === filter.kind) && c.year >= (filter.from ?? 0) && c.year <= (filter.to ?? 9999));

    // ---------- building blocks ----------

    function card(title, sub, draw, { size = "", rows = null, head = null, note = "", extra = "" } = {}) {
        const id = `viz${++seq}`;
        target.push(() => {
            const el = document.getElementById(id);
            if (el) draw(el);
        });
        return `
            <article class="viz-card ${size}">
                <header class="viz-head"><h3>${esc(title)}</h3>${sub ? `<p class="viz-sub">${esc(sub)}</p>` : ""}</header>
                ${extra}
                <div class="viz-body" id="${id}"></div>
                ${note ? `<p class="viz-note">${esc(note)}</p>` : ""}
                ${rows?.length ? `<details class="viz-details"><summary>Show table</summary><div class="viz-table-wrap">${table(head, rows)}</div></details>` : ""}
            </article>`;
    }
    // cards that had nothing to draw are "" and drop out, and a section with none isn't there
    const section = (id, title, intro, cards) => {
        const list = cards.filter(Boolean);
        return !list.length ? "" : `
        <section class="viz-section" aria-labelledby="${id}">
            <div class="viz-section-head"><h2 id="${id}">${esc(title)}</h2>${intro ? `<p>${esc(intro)}</p>` : ""}</div>
            <div class="viz-grid">${list.join("")}</div>
        </section>`;
    };
    const kpiTiles = (tiles) => `<dl class="kpis">${tiles.filter(Boolean).map(([label, value, sub]) => `<div class="kpi"><dt>${esc(label)}</dt><dd${/\p{L}{3}/u.test(value) && !/^[A-Z]{3}\s/.test(value) ? ` class="is-words"` : ""}>${esc(value)}</dd><p>${esc(sub ?? "")}</p></div>`).join("")}</dl>`;
    // the most of something, as bars: [[name, n], …]
    const ranked = (title, sub, counts, { n = 10, unit = "concert", label, many = 2, top = 1, head = "Name" } = {}) =>
        counts.length < many || counts[0][1] < top ? "" : card(title, sub, (el) => hbars(el, { items: counts.slice(0, n).map(([k, v]) => ({ label: String(k), value: v, tip: plural(v, unit) })), label: label ?? title }), {
            head: [head, `${unit[0].toUpperCase()}${unit.slice(1)}s`], rows: counts, note: counts.length > n ? `The top ${n} of ${counts.length}. The table has the rest.` : "",
        });
    // a concert as a small ticket that opens its popup
    const record = (c, label, value) => `
        <a class="record" href="${Gigs.link(c)}" data-concert="${c.id}">
            <span class="record-cover">${Gigs.cover(c)}</span>
            <span class="record-text">
                ${label ? `<span class="record-label">${esc(label)}</span>` : ""}
                <span class="record-name">${esc(c.title)}</span>
                <span class="record-value">${esc(value)}</span>
            </span>
        </a>`;
    const recordsSection = (id, title, intro, items) => {
        const list = items.filter(([, c]) => c);
        return !list.length ? "" : `
        <section class="viz-section" aria-labelledby="${id}">
            <div class="viz-section-head"><h2 id="${id}">${esc(title)}</h2>${intro ? `<p>${esc(intro)}</p>` : ""}</div>
            <div class="records">${list.map(([label, c, value]) => record(c, label, value(c))).join("")}</div>
        </section>`;
    };
    const pick = (xs, cmp) => (xs.length ? [...xs].sort(cmp)[0] : null);
    const priced = (rows) => rows.filter((c) => c.ticketPrice != null);
    const currencies = (rows) => countBy(priced(rows), (c) => c.currency).map(([k]) => k); // most used first
    const people = (rows) => countBy(rows.flatMap((c) => c.companions), (p) => p);
    const bandCounts = (sets) => {
        const m = new Map();
        for (const s of sets) {
            const e = m.get(s.band.id) ?? { band: s.band, sets: [] };
            e.sets.push(s);
            m.set(s.band.id, e);
        }
        return [...m.values()].sort((a, b) => b.sets.length - a.sets.length || a.band.name.localeCompare(b.band.name));
    };

    // ---------- the first tab ----------

    function kpis(F, sets) {
        const bands = bandCounts(sets), again = bands.filter((b) => b.sets.length > 1).length;
        const nights = F.map((c) => c.r10).filter((r) => r != null);
        const by = (role) => sets.filter((s) => s.role === role && s.rating != null).map((s) => cap(s.rating));
        const heads = by("Headliner"), opens = by("Opener");
        const venues = new Set(F.filter((c) => c.venue).map((c) => c.venue.id)).size;
        const places = (of) => new Set(F.map((c) => c.venue && of(c.venue)).filter(Boolean)).size;
        const festivals = F.filter((c) => c.festival10).length;
        const spent = currencies(F).map((cur) => [cur, priced(F).filter((c) => c.currency === cur).map((c) => c.ticketPrice)]);
        const alone = F.filter((c) => c.companions.length).length;
        return kpiTiles([
            ["Concerts", fmt(F.length), festivals ? `${plural(festivals, "festival")} among them` : `since ${Math.min(...F.map((c) => c.year))}`],
            ["Bands seen", fmt(bands.length), again ? `${fmt(again)} more than once` : "each of them once"],
            ["Bands a night", fmt(sets.length / F.length, 1), `${plural(sets.length, "set")} in all`],
            nights.length && ["Average night", fmt(mean(nights), 1), `out of 10, from ${plural(nights.length, "night")}`],
            heads.length && opens.length && ["Headliners, openers", `${fmt(mean(heads), 1)}, ${fmt(mean(opens), 1)}`, "your average for each"],
            venues && ["Venues", fmt(venues), `in ${plural(places((v) => v.city), "city", "cities")}, ${plural(places((v) => v.country), "country", "countries")}`],
            ...spent.slice(0, 2).map(([cur, xs]) => ["Spent on tickets", cash(sum(xs), cur, 0), `${cash(mean(xs), cur)} on average, from ${plural(xs.length, "ticket")}`]),
            alone && ["In company", fmt(alone), `with ${plural(people(F).length, "person", "people")}`],
        ]);
    }

    const KINDS = [{ name: "Concerts", color: slot(0) }, { name: "Festivals", color: slot(1) }];
    const NEWNESS = [{ name: "New to you", color: slot(0) }, { name: "Seen before", color: slot(1) }];

    function timeSection(F, sets) {
        const years = yearSpan(F.map((c) => c.year));
        const mixed = F.some((c) => c.festival10) && F.some((c) => !c.festival10);
        const perYear = years.map((y) => ({ label: String(y), values: mixed ? [false, true].map((f) => F.filter((c) => c.year === y && c.festival10 === f).length) : [F.filter((c) => c.year === y).length] }));
        const bands = years.map((y) => {
            const of = (first) => new Set(sets.filter((s) => s.c.year === y && s.first === first).map((s) => s.band.id));
            const fresh = of(true);
            return { label: String(y), values: [fresh.size, [...of(false)].filter((id) => !fresh.has(id)).length] };
        });
        const dated = F.filter((c) => c.month != null);
        const longMonth = (i) => new Intl.DateTimeFormat("en-GB", { month: "long" }).format(new Date(2024, i, 1)), longDay = (i) => new Intl.DateTimeFormat("en-GB", { weekday: "long" }).format(new Date(2024, 0, i + 1));
        const months = MONTHS.map((label, i) => ({ label, value: dated.filter((c) => c.month === i).length }));
        const days = DAYS.map((label, i) => ({ label, value: dated.filter((c) => c.weekday === i).length }));
        const cell = (ri, ci) => dated.filter((c) => c.year === years[ri] && c.month === ci).length;
        const top = pick(months, (a, b) => b.value - a.value), day = pick(days, (a, b) => b.value - a.value);
        return section("s-time", "Through the years", dated.length > 4 ? `${longMonth(months.indexOf(top))} is your busiest month, and ${longDay(days.indexOf(day))} your usual night.` : "", [
            years.length > 1 && card("Concerts each year", "", (el) => columns(el, { items: perYear, series: mixed ? KINDS : undefined, label: "Concerts each year" }), {
                extra: mixed ? legend(KINDS) : "", head: ["Year", ...(mixed ? ["Concerts", "Festivals"] : ["Concerts"])], rows: perYear.map((x) => [x.label, ...x.values]),
            }),
            years.length > 1 && card("Bands each year", "Counted once a year, however often you saw them", (el) => columns(el, { items: bands, series: NEWNESS, label: "Bands each year" }), {
                extra: legend(NEWNESS), head: ["Year", "New to you", "Seen before"], rows: bands.map((x) => [x.label, ...x.values]),
            }),
            dated.length > 4 && card("Time of year", "", (el) => columns(el, { items: months, label: "Concerts by month" }), { head: ["Month", "Concerts"], rows: months.map((x) => [x.label, x.value]) }),
            dated.length > 4 && card("Night of the week", "", (el) => columns(el, { items: days, label: "Concerts by weekday" }), { head: ["Day", "Concerts"], rows: days.map((x) => [x.label, x.value]) }),
            years.length > 2 && dated.length > 9 && card("Every month", "", (el) => heatmap(el, { rows: years.map(String), cols: MONTHS, value: cell, cell: 40, tipFor: (ri, ci, v) => [plural(v, "concert"), `${MONTHS[ci]} ${years[ri]}`], label: "Concerts by month and year" }), {
                head: ["Year", ...MONTHS], rows: years.map((y, ri) => [y, ...MONTHS.map((_, ci) => cell(ri, ci) || "")]),
            }),
        ]);
    }

    function ratingSection(F, sets) {
        const rated = F.filter((c) => c.rating != null);
        const spread = Array.from({ length: 12 }, (_, i) => ({ label: String(i), value: rated.filter((c) => Math.floor(c.rating) === i).length }));
        const from = spread.findIndex((x) => x.value);
        const by = (role) => sets.filter((s) => s.role === role && s.rating != null);
        const heads = by("Headliner"), opens = by("Opener");
        const years = yearSpan([...heads, ...opens].map((s) => s.c.year));
        const avg = (xs, y) => mean(xs.filter((s) => s.c.year === y).map((s) => cap(s.rating)));
        const ROLES = [{ name: "Headliners", color: slot(0) }, { name: "Openers", color: slot(1) }];
        // openers rated above that night's headliner (festivals have no one headliner to beat)
        const outdid = F.filter((c) => !c.festival10 && c.headRating != null)
            .flatMap((c) => c.openers.filter((a) => a.rating != null && cap(a.rating) > c.headRating).map((a) => ({ c, a, by: cap(a.rating) - c.headRating })))
            .sort((x, y) => y.by - x.by);
        const cur = currencies(F)[0];
        const both = priced(F).filter((c) => c.currency === cur && c.r10 != null);
        const nights = rated.map((c) => c.r10);
        return section("s-rating", "How good they were", rated.length > 2 ? `Half your nights got ${fmt(median(nights), 2)} or better.` : "", [
            rated.length > 2 && card("Nights by rating", "By whole point: an 8.5 is with the 8s", (el) => columns(el, { items: spread.slice(from), label: "Nights by rating" }), { head: ["Out of 10", "Nights"], rows: spread.slice(from).map((x) => [x.label, x.value]) }),
            heads.length > 2 && opens.length > 2 && years.length > 2 && card("Headliners and openers", "Your average for their sets, each year", (el) => lines(el, { points: years.map((y) => ({ label: String(y) })), series: [{ ...ROLES[0], values: years.map((y) => avg(heads, y)) }, { ...ROLES[1], values: years.map((y) => avg(opens, y)) }], yMin: Math.max(0, 2 * Math.floor((Math.min(...[...heads, ...opens].map((s) => cap(s.rating))) - 1) / 2)), valueFmt: (v) => fmt(v, 1), label: "Average rating of headliners and openers each year" }), {
                extra: legend(ROLES), head: ["Year", "Headliners", "Openers"], rows: years.map((y) => [y, fmt(avg(heads, y), 1), fmt(avg(opens, y), 1)]),
            }),
            outdid.length > 0 && card("Openers who beat the headliner", "Your rating for the opener, and for who they opened for", (el) => dumbbell(el, {
                items: outdid.slice(0, 10).map(({ c, a }) => ({ label: a.band.name, a: c.headRating, b: cap(a.rating), valueLabel: `+${fmt(cap(a.rating) - c.headRating, 1)}`, tip: `${fmt(a.rating, 1)} against ${fmt(c.headRating, 1)}`, full: `${a.band.name}, opening for ${Gigs.listText(c.heads.map((h) => h.band.name))}, ${Gigs.whenShort(c)}` })),
                series: ROLES, xTicks: [0, 2, 4, 6, 8, 10], label: "Openers you rated above the headliner",
            }), { extra: legend(ROLES), head: ["Opener", "Headliner", "When", "Opener's", "Headliner's"], rows: outdid.map(({ c, a }) => [a.band.name, Gigs.listText(c.heads.map((h) => h.band.name)), Gigs.whenShort(c), fmt(a.rating, 1), fmt(c.headRating, 1)]) }),
            both.length > 4 && card("Does a dearer ticket mean a better night?", "Each dot is a concert", (el) => {
                const topPrice = Math.max(...both.map((c) => c.ticketPrice));
                const step = [5, 10, 20, 50, 100, 200, 500, 1000].find((x) => topPrice / x <= 6) ?? topPrice;
                scatter(el, { points: both.map((c) => ({ x: c.ticketPrice, y: c.r10, label: `${c.title}, ${Gigs.whenShort(c)}` })), xDomain: [0, topPrice * 1.05], yDomain: [0, 10.4], xLabel: "Ticket price", yLabel: "Rating", xFmt: (v) => cash(v, cur, 0), yFmt: (v) => fmt(v, 1), xTicks: Array.from({ length: Math.floor((topPrice * 1.05) / step) + 1 }, (_, i) => i * step), yTicks: [0, 2, 4, 6, 8, 10], label: "Ticket price against rating" });
            }, { head: ["Concert", "When", "Price", "Rating"], rows: [...both].sort((a, b) => b.ticketPrice - a.ticketPrice).map((c) => [c.title, Gigs.whenShort(c), cash(c.ticketPrice, cur), fmt(c.rating, 1)]) }),
        ]);
    }

    // "London, England" is the United Kingdom, and "Boston, USA" the United States, however TheAudioDB writes it
    const HOMES = { england: "United Kingdom", scotland: "United Kingdom", wales: "United Kingdom", "northern ireland": "United Kingdom", uk: "United Kingdom", usa: "United States", us: "United States", "united states of america": "United States" };
    const home = (country) => {
        const last = country?.split(",").at(-1).trim();
        return HOMES[last?.toLowerCase()] ?? last;
    };

    function bandSection(F, sets) {
        const bands = bandCounts(sets);
        const opened = bandCounts(sets.filter((s) => s.role === "Opener"));
        const scored = bands.map((b) => ({ ...b, r: b.sets.map((s) => cap(s.rating)).filter((r) => r != null) })).filter((b) => b.r.length).sort((a, b) => mean(b.r) - mean(a.r) || b.r.length - a.r.length);
        const asCounts = (xs) => xs.map((b) => [b.band.name, b.sets.length]);
        // a band counts once for each genre and home, however often you saw them
        const genres = countBy(bands.flatMap((b) => b.band.genres), (g) => g), homes = countBy(bands.map((b) => home(b.band.country)), (x) => x);
        return section("s-bands", "The bands", bands[0]?.sets.length > 1 ? `You've seen ${bands[0].band.name} more than anyone.` : "", [
            bands[0]?.sets.length > 1 && ranked("Seen the most", "", asCounts(bands).filter(([, n]) => n > 1), { unit: "time", many: 1, head: "Band" }),
            opened[0]?.sets.length > 1 && ranked("Openers you keep running into", "", asCounts(opened).filter(([, n]) => n > 1), { unit: "time", many: 1, head: "Band" }),
            scored.length > 2 && card("Rated the highest", "Your average for their sets", (el) => hbars(el, { items: scored.slice(0, 10).map((b) => ({ label: b.band.name, value: mean(b.r), valueLabel: fmt(mean(b.r), 1), tip: `${fmt(mean(b.r), 1)} from ${plural(b.r.length, "set")}` })), max: 10, label: "Bands by average rating" }), {
                head: ["Band", "Average", "Sets rated"], rows: scored.map((b) => [b.band.name, fmt(mean(b.r), 1), b.r.length]),
            }),
            ranked("Genres", "Of the bands you've seen", genres, { unit: "band", head: "Genre" }),
            ranked("Where they're from", "", homes, { unit: "band", head: "Country" }),
        ]);
    }

    const ROOMS = [["Under 500", 0, 500], ["500 to 2,000", 500, 2000], ["2,000 to 5,000", 2000, 5000], ["5,000 to 20,000", 5000, 20000], ["Over 20,000", 20000, Infinity]];
    function placeSection(F) {
        const at = F.filter((c) => c.venue), sized = at.filter((c) => c.venue.capacity);
        const rooms = ROOMS.map(([label, lo, hi]) => ({ label, value: sized.filter((c) => c.venue.capacity >= lo && c.venue.capacity < hi).length }));
        return section("s-places", "The places", "", [
            ranked("Venues", "", countBy(at, (c) => c.venue.name), { top: 2, head: "Venue" }),
            ranked("Cities", "", countBy(at, (c) => c.venue.city), { top: 2, head: "City" }),
            sized.length > 3 && card("Size of the room", "By how many the venue holds", (el) => hbars(el, { items: rooms.map((r) => ({ ...r, tip: plural(r.value, "concert") })), label: "Concerts by venue capacity" }), { head: ["Holds", "Concerts"], rows: rooms.map((r) => [r.label, r.value]) }),
        ]);
    }

    // a section for each currency: they're never added together
    function ticketSection(F, cur) {
        const P = priced(F).filter((c) => c.currency === cur);
        if (P.length < 3) return "";
        const years = yearSpan(P.map((c) => c.year)), of = (y) => P.filter((c) => c.year === y).map((c) => c.ticketPrice);
        const dearest = [...P].sort((a, b) => b.ticketPrice - a.ticketPrice);
        const whole = (v) => cash(v, cur, 0);
        const name = new Intl.NumberFormat("en-GB", { style: "currency", currency: cur, currencyDisplay: "name" }).formatToParts(2).find((p) => p.type === "currency").value;
        return section(`s-tickets-${cur}`, currencies(F).length > 1 ? `Tickets in ${name}` : "Tickets", `${whole(sum(P.map((c) => c.ticketPrice)))} on ${plural(P.length, "ticket")}. The middle one was ${cash(median(P.map((c) => c.ticketPrice)), cur)}.`, [
            years.length > 1 && card("Spent each year", "", (el) => columns(el, { items: years.map((y) => ({ label: String(y), value: sum(of(y)) })), valueFmt: whole, label: "Ticket money each year" }), { head: ["Year", "Spent", "Tickets"], rows: years.map((y) => [y, cash(sum(of(y)), cur), of(y).length]) }),
            years.length > 2 && card("Price of a ticket", "The average each year", (el) => lines(el, { points: years.map((y) => ({ label: String(y) })), series: [{ name: "Average", color: "var(--viz-main)", values: years.map((y) => mean(of(y))) }], valueFmt: whole, label: "Average ticket price each year" }), { head: ["Year", "Average"], rows: years.map((y) => [y, cash(mean(of(y)), cur)]) }),
            card("Dearest tickets", "", (el) => hbars(el, { items: dearest.slice(0, 8).map((c) => ({ label: c.title, value: c.ticketPrice, valueLabel: cash(c.ticketPrice, cur), full: `${c.title}, ${Gigs.whenShort(c)}` })), label: "Dearest tickets" }), { head: ["Concert", "When", "Price"], rows: dearest.map((c) => [c.title, Gigs.whenShort(c), cash(c.ticketPrice, cur)]) }),
        ]);
    }

    function companySection(F) {
        const who = people(F);
        const nights = who.map(([p]) => [p, F.filter((c) => c.companions.includes(p) && c.r10 != null).map((c) => c.r10)]).filter(([, r]) => r.length > 1).sort((a, b) => mean(b[1]) - mean(a[1]));
        return section("s-company", "Who with", "", [
            ranked("Concerts together", "", who, { many: 1, head: "Who" }),
            nights.length > 1 && card("Best company", "The average of your nights together, from two or more", (el) => hbars(el, { items: nights.slice(0, 10).map(([p, r]) => ({ label: p, value: mean(r), valueLabel: fmt(mean(r), 1), tip: `${fmt(mean(r), 1)} over ${plural(r.length, "night")}` })), max: 10, label: "Average night by who you went with" }), { head: ["Who", "Average", "Nights"], rows: nights.map(([p, r]) => [p, fmt(mean(r), 1), r.length]) }),
        ]);
    }

    function records(F) {
        const dated = F.filter((c) => c.date), rated = F.filter((c) => c.rating != null), sized = F.filter((c) => c.venue?.capacity);
        const cur = currencies(F)[0], P = priced(F).filter((c) => c.currency === cur && c.ticketPrice > 0);
        const byDate = (a, b) => a.date.localeCompare(b.date), openers = F.filter((c) => !c.festival10 && c.openers.length > 1);
        if (F.length < 2) return "";
        return recordsSection("s-records", "Records", "", [
            ["Best night", pick(rated, (a, b) => b.rating - a.rating || Gigs.sortDate(b).localeCompare(Gigs.sortDate(a))), (c) => `${fmt(c.rating, 1)} out of 10`],
            ["The first", pick(dated, byDate), Gigs.whenShort],
            ["The latest", pick(dated, (a, b) => byDate(b, a)), Gigs.whenShort],
            ["Most openers", pick(openers, (a, b) => b.openers.length - a.openers.length), (c) => plural(c.openers.length, "opener")],
            ["Biggest venue", pick(sized, (a, b) => b.venue.capacity - a.venue.capacity), (c) => `${c.venue.name}, holds ${fmt(c.venue.capacity)}`],
            ["Smallest venue", sized.length > 1 ? pick(sized, (a, b) => a.venue.capacity - b.venue.capacity) : null, (c) => `${c.venue.name}, holds ${fmt(c.venue.capacity)}`],
            ["Dearest ticket", pick(P, (a, b) => b.ticketPrice - a.ticketPrice), (c) => cash(c.ticketPrice, cur)],
            ["Best value", P.length > 2 ? pick(P.filter((c) => c.r10 != null), (a, b) => b.r10 / b.ticketPrice - a.r10 / a.ticketPrice) : null, (c) => `${fmt(c.rating, 1)} out of 10 for ${cash(c.ticketPrice, cur)}`],
        ]);
    }

    function renderFilters() {
        const years = [...new Set(all.map((c) => c.year))].sort();
        const el = document.getElementById("statsFilters");
        const festivals = all.some((c) => c.festival10) && all.some((c) => !c.festival10);
        const options = (chosen) => years.map((y) => `<option value="${y}"${y === chosen ? " selected" : ""}>${y}</option>`).join("");
        el.hidden = years.length < 2 && !festivals;
        el.innerHTML = `
            ${festivals ? `<div class="segmented" role="group" aria-label="Concerts or festivals">${[["all", "Everything"], ["Concert", "Concerts"], ["Festival", "Festivals"]].map(([v, l]) => `<button type="button" data-kind="${v}" aria-pressed="${filter.kind === v}">${l}</button>`).join("")}</div>` : ""}
            ${years.length > 1 ? `<div class="stats-years"><span>From</span><select class="input" data-end="from" aria-label="From">${options(filter.from ?? years[0])}</select><span>to</span><select class="input" data-end="to" aria-label="To">${options(filter.to ?? years.at(-1))}</select></div>` : ""}
            <button type="button" class="link hidden" id="resetFilters">Clear filters</button>
            <span class="result-count" id="statsCount" aria-live="polite"></span>`;
        for (const b of el.querySelectorAll("[data-kind]"))
            b.onclick = () => {
                filter.kind = b.dataset.kind;
                renderFilters();
                render();
            };
        for (const s of el.querySelectorAll("select"))
            s.addEventListener("change", () => {
                filter[s.dataset.end] = Number(s.value);
                // one end can't pass the other
                if (filter.from && filter.to && filter.from > filter.to) filter[s.dataset.end === "from" ? "to" : "from"] = Number(s.value);
                renderFilters();
                render();
            });
        el.querySelector("#resetFilters").onclick = () => {
            Object.assign(filter, { kind: "all", from: null, to: null });
            renderFilters();
            render();
        };
        const on = filter.kind !== "all" || (filter.from ?? 0) > years[0] || (filter.to ?? 9999) < years.at(-1);
        el.querySelector("#resetFilters").classList.toggle("hidden", !on);
    }

    // [[value, label], …] into the banner
    const setHero = (stats) => (document.getElementById("stats").innerHTML = stats.map(([v, l]) => `<div class="stat"><dt>${esc(l)}</dt><dd>${esc(v)}</dd></div>`).join(""));
    function hero(F = filtered()) {
        const nights = F.map((c) => c.r10).filter((r) => r != null);
        setHero([[fmt(F.length), F.length === 1 ? "concert" : "concerts"], [fmt(new Set(F.flatMap((c) => c.acts.map((a) => a.band.id))).size), "bands"], ...(nights.length ? [[mean(nights).toFixed(1), "average night"]] : [])]);
    }

    function render() {
        const F = filtered(), sets = setsOf(F);
        beginTab("concerts");
        hero(F);
        document.getElementById("statsCount").textContent = F.length === all.length ? "" : `${F.length} of ${plural(all.length, "concert")}`;
        const root = document.getElementById("statsRoot");
        if (!F.length) {
            root.innerHTML = all.length ? `<div class="empty"><h2>Nothing in those years</h2><p class="muted">Try a wider range.</p></div>` : `<div class="empty"><h2>No concerts yet</h2><p class="muted">Add the ones you've been to and the numbers fill in.</p></div>`;
            return;
        }
        const missing = [[F.some((c) => c.rating != null), "ratings"], [priced(F).length, "ticket prices"], [people(F).length, "who you went with"]].filter(([has]) => !has).map(([, what]) => what);
        root.innerHTML = [
            kpis(F, sets), timeSection(F, sets), ratingSection(F, sets), bandSection(F, sets), placeSection(F),
            ...currencies(F).map((cur) => ticketSection(F, cur)), companySection(F), records(F),
            missing.length ? `<p class="muted stats-more">Add ${Gigs.listText(missing)} to your concerts and more charts appear here.</p>` : "",
        ].join("");
        drawAll();
    }

    // ---------- tabs ----------

    const drawAll = () => tabs[current].draws.forEach((d) => d());
    // a fresh list for a tab's charts, before its cards are built
    function beginTab(name) {
        tabs[name].draws = [];
        target = tabs[name].draws;
    }
    function showTab(name) {
        if (!tabs[name]) name = "concerts";
        current = name;
        for (const b of document.querySelectorAll("[data-tab]")) {
            const on = b.dataset.tab === name;
            b.setAttribute("aria-selected", String(on));
            b.tabIndex = on ? 0 : -1;
            document.getElementById(b.getAttribute("aria-controls")).hidden = !on;
        }
        tabs[name].render();
    }
    const tabButtons = [...document.querySelectorAll("[data-tab]")];
    tabButtons.forEach((b, i) => {
        const go = (to) => {
            history.replaceState(null, "", to === "concerts" ? location.pathname : `#${to}`);
            showTab(to);
        };
        b.addEventListener("click", () => go(b.dataset.tab));
        b.addEventListener("keydown", (e) => {
            const step = { ArrowRight: 1, ArrowLeft: -1 }[e.key];
            if (!step) return;
            const t = tabButtons[(i + step + tabButtons.length) % tabButtons.length];
            t.focus();
            go(t.dataset.tab);
        });
    });

    // charts are drawn in pixels, so they're drawn again when the page changes width
    let lastWidth = 0, pending;
    new ResizeObserver(([entry]) => {
        const w = Math.round(entry.contentRect.width);
        if (Math.abs(w - lastWidth) < 4) return;
        lastWidth = w;
        clearTimeout(pending);
        pending = setTimeout(drawAll, 120);
    }).observe(document.querySelector(".stats-page"));

    // a concert opens in its popup
    document.querySelector(".stats-page").addEventListener("click", (e) => {
        const a = e.target.closest("[data-concert]");
        if (!a || !UI.plainClick(e)) return;
        e.preventDefault();
        ConcertPopup.open(everything.find((c) => c.id === Number(a.dataset.concert)));
    });

    async function load() {
        try {
            everything = await Gigs.loadAll();
        } catch (e) {
            document.getElementById("statsRoot").innerHTML = `<div class="empty"><h2>Couldn't load your concerts</h2><p class="muted">${esc(e.message)}</p></div>`;
            return;
        }
        all = everything.filter((c) => !c.upcoming).map(shape);
        renderFilters();
        showTab(location.hash.slice(1).replace(/-\d{4}$/, "") || current); // #review-2025: Year in review, on that year
    }
    ConcertPopup.configure({ rows: () => everything.filter((c) => !c.upcoming).sort((a, b) => Gigs.sortDate(b).localeCompare(Gigs.sortDate(a))) });
    window.App = { reload: load, getAll: () => everything };
    window.StatsKit = {
        card, section, recordsSection, kpiTiles, ranked, setHero, beginTab, drawAll, setsOf, bandCounts, currencies, priced, people, countBy, pick, cash, cap, mean, sum, slot, MONTHS, KINDS,
        concerts: () => all,
        addTab: (name, tab) => (tabs[name] = { draws: [], ...tab }),
    };
    load();
})();
