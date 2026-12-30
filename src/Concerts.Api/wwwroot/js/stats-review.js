// Stats page, Year in review tab (#review, #review-2025): one year of concerts at a glance, built from the blocks
// js/stats.js shares as window.StatsKit.

(function () {
    const K = window.StatsKit;
    const { columns, legend, fmt, esc } = window.Charts;
    const { plural } = UI;
    const root = document.getElementById("reviewRoot");
    let year = Number(location.hash.match(/^#review-(\d{4})$/)?.[1]) || null;

    const yearNow = () => Number(Gigs.today().slice(0, 4));
    // against the year before
    const delta = (now, before, digits = 0) => {
        const d = Number((now - before).toFixed(digits));
        return !before || now == null ? "" : d === 0 ? "the same as the year before" : `${fmt(Math.abs(d), digits)} ${d > 0 ? "more" : "fewer"} than the year before`;
    };

    function render() {
        K.beginTab("review");
        const all = K.concerts();
        const years = [...new Set(all.map((c) => c.year))].sort((a, b) => b - a);
        if (!years.length) {
            root.innerHTML = `<div class="empty"><h2>No concerts yet</h2><p class="muted">Your first year in review starts with the first one you add.</p></div>`;
            return;
        }
        if (!years.includes(year)) year = years[0];
        const Y = all.filter((c) => c.year === year).sort((a, b) => Gigs.sortDate(a).localeCompare(Gigs.sortDate(b)));
        const before = all.filter((c) => c.year === year - 1);
        const sets = K.setsOf(Y), bands = K.bandCounts(sets), fresh = new Set(sets.filter((s) => s.first).map((s) => s.band.id));
        const nights = Y.map((c) => c.r10).filter((r) => r != null), avg = K.mean(nights);
        const soFar = year === yearNow() ? " so far" : "";
        K.setHero([[fmt(Y.length), Y.length === 1 ? `concert in ${year}${soFar}` : `concerts in ${year}${soFar}`], [fmt(bands.length), "bands"], ...(avg != null ? [[avg.toFixed(1), "average night"]] : [])]);

        const venues = new Set(Y.filter((c) => c.venue).map((c) => c.venue.id)), known = new Set(all.filter((c) => c.year < year && c.venue).map((c) => c.venue.id));
        const newVenues = [...venues].filter((v) => !known.has(v)).length;
        const mixed = Y.some((c) => c.festival10) && Y.some((c) => !c.festival10);
        const months = K.MONTHS.map((label, i) => ({ label, values: mixed ? [false, true].map((f) => Y.filter((c) => c.month === i && c.festival10 === f).length) : [Y.filter((c) => c.month === i).length] }));
        const best = Y.filter((c) => c.rating != null).sort((a, b) => b.rating - a.rating || Gigs.sortDate(a).localeCompare(Gigs.sortDate(b)));
        const rated = (role) => sets.filter((s) => s.role === role && s.rating != null).sort((a, b) => b.rating - a.rating);
        const opener = rated("Opener")[0];
        const who = K.people(Y)[0];
        const most = bands[0]?.sets.length > 1 ? bands[0] : null;
        const score = (r) => `${fmt(r, 1)} out of 10`;

        root.innerHTML = [
            `<div class="chips review-years" role="group" aria-label="Year">${years.map((y) => `<button type="button" class="chip" data-year="${y}" aria-pressed="${y === year}">${y}</button>`).join("")}</div>`,
            // the year as a tour poster: every date, in order
            `<section class="year-bill" aria-label="Every concert of ${year}">
                <h2>${year}</h2>
                <ol>${Y.map((c) => `<li><a href="${Gigs.link(c)}" data-concert="${c.id}"><span class="year-bill-date">${c.date ? esc(Gigs.shortDate(c.date).replace(` ${year}`, "")) : "Some night"}</span><span class="year-bill-name">${esc(c.title)}</span><span class="year-bill-place">${esc(c.venue ? Gigs.placeText(c) : "")}</span>${Gigs.ratingHtml(c.rating)}</a></li>`).join("")}</ol>
            </section>`,
            K.kpiTiles([
                ["Concerts", fmt(Y.length), delta(Y.length, before.length)],
                ["Bands", fmt(bands.length), fresh.size ? `${fmt(fresh.size)} for the first time` : "all of them seen before"],
                venues.size && ["Venues", fmt(venues.size), newVenues ? `${fmt(newVenues)} new to you` : "all of them old haunts"],
                avg != null && ["Average night", fmt(avg, 1), `out of 10, from ${plural(nights.length, "night")}`],
                ...K.currencies(Y).slice(0, 2).map((cur) => {
                    const xs = K.priced(Y).filter((c) => c.currency === cur).map((c) => c.ticketPrice);
                    return ["Spent on tickets", K.cash(K.sum(xs), cur, 0), `${K.cash(K.mean(xs), cur)} on average`];
                }),
                most && ["Seen the most", most.band.name, plural(most.sets.length, "time")],
                opener && ["Best opener", opener.band.name, score(opener.rating)],
                who && ["Most often with", who[0], plural(who[1], "concert")],
            ]),
            best.length > 1 ? K.recordsSection("rv-best", "The best nights", "", best.slice(0, 6).map((c) => ["", c, (x) => score(x.rating)])) : "",
            K.section("rv-when", "Month by month", "", [
                Y.filter((c) => c.month != null).length > 2 && K.card("Concerts each month", "", (el) => columns(el, { items: months, series: mixed ? K.KINDS : undefined, label: `Concerts each month of ${year}` }), {
                    extra: mixed ? legend(K.KINDS) : "", head: ["Month", ...(mixed ? ["Concerts", "Festivals"] : ["Concerts"])], rows: months.map((m) => [m.label, ...m.values]),
                }),
                K.ranked("Genres", "Of the bands you saw", K.countBy(bands.flatMap((b) => b.band.genres), (g) => g), { unit: "band", head: "Genre" }),
            ]),
        ].join("");
        for (const b of root.querySelectorAll("[data-year]"))
            b.onclick = () => {
                year = Number(b.dataset.year);
                history.replaceState(null, "", `#review-${year}`);
                render();
                root.querySelector(`[data-year="${year}"]`).focus();
            };
        K.drawAll();
    }
    K.addTab("review", { render });
})();
