// A concert's popup, on every page that lists concerts: a concert ticket. The live photo is printed across it with the
// headliner's logo, then the date, venue and price, the special guests and the set list, and past the punched line the
// stub with your verdict and a barcode. Adds its own markup the first time it's opened. Needs ui.js, gigs.js,
// ticket-image.js, photo-viewer.js and photo-upload.js.
//
// ConcertPopup.configure({...}), by the page; all optional:
//   rows()        the concerts previous/next step through, in order (none: no previous/next)
//   onStep(row)   after stepping to one, e.g. to keep the page behind in step
//   onOpened(row) after it renders (js/admin.js adds Edit and Delete)
//
// It shares a layer with the other dialogs (js/auth.js): whichever was opened last is on top.

(function () {
    const { esc, plural } = UI;
    let config = {};
    let current = null;
    let opener = null;

    const $ = (id) => document.getElementById(id);

    function ensureMarkup() {
        if ($("modal")) return;
        document.body.insertAdjacentHTML("beforeend", `
        <div class="overlay hidden" id="modal">
            <div class="panel panel-title" id="modalPanel" role="dialog" aria-modal="true" aria-labelledby="modalTitle">
                <button type="button" class="close" aria-label="Close">×</button>
                <div class="modal-scroll" id="modalScroll"></div>
            </div>
            <button type="button" class="modal-nav modal-prev" id="modalPrev" aria-label="Previous concert"><svg viewBox="0 0 24 24" aria-hidden="true"><path d="M15 5 8 12l7 7" /></svg></button>
            <button type="button" class="modal-nav modal-next" id="modalNext" aria-label="Next concert"><svg viewBox="0 0 24 24" aria-hidden="true"><path d="m9 5 7 7-7 7" /></svg></button>
            <span class="modal-count" id="modalCount" aria-live="polite"></span>
        </div>`);
        wire();
    }

    // ---------- the line-up ----------

    // The headliner the ticket's title already names, so the line-up only needs the guests. A festival, a night with a
    // name of its own or one with two headliners lists everyone.
    const titled = (row) => (!Gigs.isFestival(row) && Gigs.titled(row) ? Gigs.headliners(row)[0] : null);

    function actHtml(act) {
        return `
            <li class="act">
                <span class="act-mark">
                    <a class="act-name" href="${Gigs.bandUrl(act.band.id)}">${Gigs.logo(act.band) || esc(act.band.name)}</a>
                    ${Gigs.ratingHtml(act.rating, { what: act.band.name })}
                </span>
                ${act.notes ? `<p class="act-notes">${esc(act.notes)}</p>` : ""}
            </li>`;
    }

    // As a gig poster has it: the headliners big, everyone else on the lines under them
    function billHtml(acts) {
        const list = (some, cls = "", label = "") => (some.length ? `<ol class="lineup${cls}"${label ? ` aria-label="${label}"` : ""}>${some.map(actHtml).join("")}</ol>` : "");
        return list(acts.filter((a) => a.role === "Headliner"), " is-top", "Headliners") + list(acts.filter((a) => a.role !== "Headliner"));
    }

    // A festival has a column for each day. Whoever's day isn't known comes last.
    function lineupHtml(row) {
        const top = titled(row);
        const acts = row.acts.filter((a) => a !== top);
        if (!acts.length) return "";
        const days = [...new Set(acts.map((a) => a.day).filter(Boolean))].sort();
        if (days.length) {
            const columns = [...days, null].map((d) => [d, acts.filter((a) => (a.day ?? null) === d)]).filter(([, some]) => some.length);
            return `<div class="bill-days" style="--days:${Math.min(columns.length, 4)}">${columns.map(([d, some]) => `<section class="bill-day"><h3>${d ? `${esc(Gigs.weekday(d))} ${Number(d.slice(8))}` : "Day not known"}</h3>${billHtml(some)}</section>`).join("")}</div>`;
        }
        const heading = Gigs.isFestival(row) ? (row.upcoming ? "Who's playing" : "Who you saw") : !top ? "Line-up" : acts.length === 1 ? "With special guest" : "With special guests";
        return `<section class="modal-section"><h3>${heading}</h3>${billHtml(acts)}</section>`;
    }

    // ---------- the set list ----------

    // Asked from setlist.fm each time, never saved here: only remembered until the page is left.
    const sets = new Map(); // act id → its set list, or null when nobody has written it down
    let shownSet = null; // the act whose songs are showing
    const canAskSongs = (row, act) => !row.upcoming && (act.setlistFmId || act.day || row.date);

    async function getSet(act) {
        if (sets.has(act.id)) return sets.get(act.id);
        const resp = await fetch(`/api/acts/${act.id}/setlist`);
        if (!resp.ok) throw new Error(resp.status === 429 ? "That's a lot of set lists at once. Try again in a minute." : "setlist.fm isn't answering. Try again in a moment.");
        const set = resp.status === 204 ? null : await resp.json();
        sets.set(act.id, set);
        return set;
    }

    // the headliner's set, for the ticket as a picture; null when there isn't one to be had
    async function leadSet(row) {
        const act = Gigs.headliners(row)[0] ?? row.acts[0];
        if (!act || Gigs.isFestival(row) || !canAskSongs(row, act) || !(await Gigs.setlistsOn())) return null;
        return getSet(act).catch(() => null);
    }

    function setHtml(row) {
        const acts = row.acts.filter((a) => canAskSongs(row, a));
        if (!acts.length) return "";
        const bands = acts.length > 1 ? `<div class="set-bands">${acts.map((a) => `<button type="button" class="set-band" data-set-of="${a.id}" aria-pressed="false">${esc(a.band.name)}</button>`).join("")}</div>` : "";
        return `<section class="modal-section ticket-set hidden" data-set><div class="set-head"><h3>Set list</h3>${bands}</div><div class="setlist" data-songs aria-live="polite"></div></section>`;
    }

    async function showSet(row, act) {
        const box = $("modalScroll").querySelector("[data-songs]");
        shownSet = act.id;
        $("modalScroll").querySelectorAll("[data-set-of]").forEach((b) => b.setAttribute("aria-pressed", String(b.dataset.setOf === String(act.id))));
        if (!sets.has(act.id)) box.innerHTML = `<p class="muted pulse">Asking setlist.fm…</p>`;
        let html;
        try {
            html = songsHtml(await getSet(act));
        } catch (e) {
            html = `<p class="status-bad">${esc(e.message)}</p>`;
        }
        if (!box.isConnected || shownSet !== act.id) return; // moved on meanwhile
        box.innerHTML = html;
        fitTicket();
    }

    // The songs need a key the site may not have yet: whoever can add it is told, nobody else sees a gap
    async function startSet(row) {
        const section = $("modalScroll").querySelector("[data-set]");
        if (!section) return;
        const on = await Gigs.setlistsOn();
        if (!section.isConnected) return;
        if (!on) {
            if (!window.Auth?.me?.canEdit) return;
            section.innerHTML = `<p class="set-hint">Set lists show here once the site has a <a class="link" href="https://www.setlist.fm/settings/api" target="_blank" rel="noopener">free setlist.fm key</a> (Lookup__SetlistFmKey in its settings).</p>`;
        }
        section.classList.remove("hidden");
        fitTicket();
        if (!on) return;
        section.querySelectorAll("[data-set-of]").forEach((b) => (b.onclick = () => showSet(row, row.acts.find((a) => String(a.id) === b.dataset.setOf))));
        const acts = row.acts.filter((a) => canAskSongs(row, a));
        const first = acts.find((a) => a.id === shownSet) ?? acts.find((a) => a.role === "Headliner") ?? acts[0];
        // not for every concert passed on the way to another one
        if (!sets.has(first.id)) await new Promise((r) => setTimeout(r, 350));
        if (section.isConnected) showSet(row, first);
    }

    function songsHtml(set) {
        if (!set?.songs?.length) return `<p class="faint">Nobody has written this set list down yet.</p>`;
        let part = null;
        const lines = set.songs.map((s) => {
            const head = s.part && s.part !== part ? `<li class="setlist-part">${esc(s.part)}</li>` : "";
            part = s.part;
            const extra = [s.coverOf && `${esc(s.coverOf)} cover`, s.with && `with ${esc(s.with)}`, s.info && esc(s.info)].filter(Boolean).join(", ");
            return `${head}<li class="setlist-song${s.tape ? " is-tape" : ""}"><span>${esc(s.name || "Unknown song")}</span>${s.tape || extra ? ` <span class="faint">${[s.tape && "from tape", extra].filter(Boolean).join(", ")}</span>` : ""}</li>`;
        });
        return `<ol class="setlist-songs">${lines.join("")}</ol><p class="setlist-credit">Set list from <a class="link" href="${esc(set.url)}" target="_blank" rel="noopener">setlist.fm</a></p>`;
    }

    // ---------- your photos ----------

    const canAddPhotos = (row) => !!window.Auth?.me?.canEdit && (row.date ? row.date <= Gigs.today() : !row.upcoming);

    function photosHtml(row) {
        const n = row.photoCount ?? 0, add = canAddPhotos(row);
        if (!n && !add) return "";
        const links = [n > row.photos.length && `<a class="link" href="/gallery?concert=${row.id}">See all ${n}</a>`, add && `<button type="button" class="link" data-add-photos>Add photos</button>`].filter(Boolean).join("");
        return `<section class="modal-section ticket-photos"><div class="set-head"><h3>Your photos</h3><div class="ticket-photo-links">${links}</div></div>
            ${n ? `<div class="photo-strip">${row.photos.map((p, i) => `<button type="button" data-photo="${i}" aria-label="Photo ${i + 1} of ${n}"><img src="${Gigs.photoUrl(p, "small")}" alt="" loading="lazy" draggable="false"></button>`).join("")}</div>` : ""}</section>`;
    }

    async function openPhoto(row, index) {
        let all = row.photos;
        if (row.photoCount > all.length) all = await fetch(`/api/photos?concert=${row.id}`).then((r) => (r.ok ? r.json() : all), () => all); // offline: the first few
        const others = () => (window.App?.getAll?.() ?? []).filter((c) => !c.upcoming).sort((a, b) => Gigs.sortDate(b).localeCompare(Gigs.sortDate(a)));
        PhotoViewer.open(all, Math.max(0, all.findIndex((p) => p.id === row.photos[index].id)), { concertOf: () => row, concerts: others, onChanged: () => changed(row), onConcert: () => {} });
    }
    async function changed(row) {
        await window.App?.reload?.();
        const fresh = window.App?.getAll?.().find((r) => r.id === row.id);
        if (fresh && current?.id === row.id) render(fresh, { keepScroll: true });
    }

    // ---------- what's printed on it, and the stub ----------

    function printHtml(row) {
        const v = row.venue;
        const oneDay = row.date && (!row.endDate || row.endDate === row.date);
        const fields = [`<div><dt>${oneDay ? esc(Gigs.weekday(row.date)) : row.date ? "Dates" : "Year"}</dt><dd>${esc(Gigs.whenText(row))}</dd></div>`];
        if (v) {
            const address = Gigs.address(v);
            fields.push(`<div class="print-venue"><dt>Venue</dt><dd><a class="person-link" href="/venues?venue=${v.id}">${esc(v.name)}</a></dd>
                ${address ? `<dd class="print-small">${esc(address)}</dd>` : ""}
                <dd class="print-small print-links">${v.capacity ? `<span>Holds ${v.capacity.toLocaleString("en-GB")}</span>` : ""}<a class="link" href="${esc(Gigs.mapUrl(v))}" target="_blank" rel="noopener">Open in Google Maps</a>${v.website ? `<a class="link" href="${esc(v.website)}" target="_blank" rel="noopener">Website</a>` : ""}</dd></div>`);
        }
        if (row.ticketPrice != null) fields.push(`<div><dt>Ticket</dt><dd>${esc(Gigs.price(row))}</dd></div>`);
        return `<dl class="ticket-print">${fields.join("")}</dl>`;
    }

    const ordinal = (n) => `${n}${["th", "st", "nd", "rd"][n % 100 > 10 && n % 100 < 14 ? 0 : n % 10 > 3 ? 0 : n % 10]}`;
    // "2nd time seeing them", once there's been more than one
    function nthTime(row) {
        const band = Gigs.headliners(row).length === 1 ? Gigs.lead(row) : null;
        const all = window.App?.getAll?.() ?? [];
        if (!band || row.upcoming) return "";
        const seen = all.filter((r) => !r.upcoming && r.acts.some((a) => a.band.id === band.id)).sort((a, b) => Gigs.sortDate(a).localeCompare(Gigs.sortDate(b)) || a.id - b.id);
        const i = seen.findIndex((r) => r.id === row.id);
        return seen.length > 1 && i >= 0 ? `Your ${ordinal(i + 1)} time seeing them` : "";
    }

    function stubHtml(row) {
        const [figure, words] = row.upcoming ? Gigs.countdown(row) : [];
        const again = nthTime(row);
        const { number, bars, width } = TicketImage.barcode(row);
        return `
        <aside class="stub" aria-label="${row.upcoming ? "Coming up" : "Your verdict"}">
            <div class="stub-main">
                ${row.upcoming
                    ? `<p class="stub-waiting"><span class="stub-waiting-time">${esc(figure)}</span>${words ? `<span class="stub-waiting-since">${esc(words)}</span>` : ""}</p>`
                    : Gigs.ratingHtml(row.rating, { large: true }) || `<p class="stub-unrated">Not rated yet</p>`}
                ${again ? `<p class="stub-again">${esc(again)}</p>` : ""}
                ${row.companions.length ? `<div class="stub-with"><h3>${row.upcoming ? "Going with" : "You went with"}</h3><p>${esc(Gigs.listText(row.companions))}</p></div>` : ""}
            </div>
            <div class="ticket-tools"><button type="button" class="btn" data-share-ticket>Share</button><div id="modalAdminBar"></div></div>
            <div class="stub-code" aria-hidden="true">
                <svg viewBox="0 0 ${width} 1" preserveAspectRatio="none">${bars.map(([x, w]) => `<rect x="${x}" width="${w}" height="1" />`).join("")}</svg>
                <span>${number}</span>
            </div>
        </aside>`;
    }

    // The picture printed across the ticket: the headliner's wide one, or their photo at its right-hand end
    function artHtml(row) {
        const band = Gigs.lead(row);
        const src = band?.artUrl ?? band?.photoUrl;
        return `<div class="ticket-art${!src ? " is-plain" : band.artUrl ? "" : " is-portrait"}" aria-hidden="true">${src ? `<img src="${esc(src)}" alt="" draggable="false">` : ""}</div>`;
    }

    // On a computer the ticket keeps its size: what doesn't fit scrolls under what's printed, and fades out at its foot
    // (.has-more), and at its top once scrolled (.has-less), to say so. On a phone the whole sheet scrolls.
    const markOverflow = (el) => {
        el.classList.toggle("has-more", el.scrollHeight - el.scrollTop - el.clientHeight > 2);
        el.classList.toggle("has-less", el.scrollTop > 2);
    };
    const fitTicket = () => document.querySelectorAll("#modalScroll .ticket-body").forEach(markOverflow);
    addEventListener("resize", () => current && fitTicket());

    // ---------- opening and drawing ----------

    const visibleOverlays = () => [...document.querySelectorAll(".overlay:not(.hidden)")];
    const isOnTop = (el) => visibleOverlays().pop() === el;

    // Shows the concert, refreshing the popup where it is if it's already open
    function open(row) {
        ensureMarkup();
        const modal = $("modal");
        const wasOpen = !modal.classList.contains("hidden");
        if (!wasOpen) {
            opener = document.activeElement;
            document.body.appendChild(modal); // last in the page = on top
            modal.classList.remove("hidden");
        }
        render(row);
        if (!wasOpen) $("modalPanel").querySelector(".close").focus();
        document.body.style.overflow = "hidden";
    }

    function render(row, { keepScroll = false } = {}) {
        current = row;
        const scroll = $("modalScroll");
        const at = keepScroll ? [scroll.scrollTop, scroll.querySelector(".ticket-body")?.scrollTop ?? 0] : [0, 0];
        const size = row.title.length > 48 ? " is-very-long" : row.title.length > 24 ? " is-long" : "";
        const heads = Gigs.headliners(row);
        const top = titled(row);
        const mark = Gigs.logo(Gigs.titled(row));
        // a name of its own ("Birthday gig") or a festival's: a line under it then says who it was
        const under = row.name && !Gigs.isFestival(row) && heads.length ? Gigs.listText(heads.map((a) => a.band.name)) : "";
        // then the tour, or the festival when the title doesn't say it: its logo, or its name
        const event = row.tour ?? (row.name ? row.festival : null);
        const eventMark = Gigs.logo(event);

        scroll.innerHTML = `
        <div class="ticket">
            ${artHtml(row)}
            <div class="ticket-main">
                <header class="ticket-front">
                    ${row.posterUrl ? `<a class="ticket-poster" href="${esc(row.posterUrl)}" target="_blank" rel="noopener" title="See it full size"><img src="${esc(row.posterUrl)}" alt="Your poster or ticket"></a>` : ""}
                    <div class="ticket-bill">
                        <h2 class="modal-title${mark ? " has-logo" : size}" id="modalTitle">${top ? `<a href="${Gigs.bandUrl(top.band.id)}">${mark || esc(row.title)}</a>` : mark || esc(row.title)}</h2>
                        ${under ? `<p class="modal-tour">${esc(under)}</p>` : ""}
                        ${event ? `<p class="modal-tour${eventMark ? " has-logo" : ""}">${eventMark || esc(event.name)}</p>` : ""}
                        ${top && (top.rating != null || top.notes) ? `<p class="ticket-lead">${Gigs.ratingHtml(top.rating, { what: top.band.name })}<span>${top.notes ? esc(top.notes) : "for their set"}</span></p>` : ""}
                    </div>
                </header>
                ${printHtml(row)}
                <div class="ticket-body">
                    ${row.notes ? `<blockquote class="modal-note">${esc(row.notes)}</blockquote>` : ""}
                    ${lineupHtml(row)}
                    ${photosHtml(row)}
                    ${setHtml(row)}
                </div>
            </div>
            ${stubHtml(row)}
        </div>`;

        const body = scroll.querySelector(".ticket-body");
        body.addEventListener("scroll", () => markOverflow(body), { passive: true });
        [scroll.scrollTop, body.scrollTop] = at;
        updateNav();
        scroll.querySelector("[data-share-ticket]").onclick = () => TicketImage.open(row, leadSet(row));
        scroll.querySelectorAll("[data-photo]").forEach((b) => (b.onclick = () => openPhoto(row, Number(b.dataset.photo))));
        scroll.querySelector("[data-add-photos]")?.addEventListener("click", () => PhotoUpload.open({ concert: row, concerts: () => window.App?.getAll?.() ?? [row], onDone: () => changed(row) }));
        config.onOpened?.(row);
        window.Admin?.onPopupOpened(row);
        fitTicket();
        startSet(row);
    }

    // ---------- previous / next ----------

    const rows = () => config.rows?.() ?? [];
    const index = () => (current ? rows().findIndex((r) => r.id === current.id) : -1);

    function updateNav() {
        const list = rows(), i = index();
        const prev = $("modalPrev"), next = $("modalNext");
        prev.hidden = next.hidden = i < 0 || list.length < 2;
        prev.disabled = i <= 0;
        next.disabled = i < 0 || i >= list.length - 1;
        const label = (r) => `${r.title}, ${Gigs.whenShort(r)}`;
        prev.title = prev.disabled ? "" : `Previous: ${label(list[i - 1])}`;
        next.title = next.disabled ? "" : `Next: ${label(list[i + 1])}`;
        $("modalCount").textContent = i >= 0 && list.length > 1 ? `${i + 1} of ${list.length}` : "";
    }

    function step(by) {
        const i = index();
        const target = i >= 0 ? rows()[i + by] : null;
        if (!target) return;
        open(target);
        config.onStep?.(target);
    }

    function close() {
        const modal = $("modal");
        if (!modal || modal.classList.contains("hidden")) return;
        if (opener?.isConnected) opener.focus();
        opener = null;
        current = null;
        modal.classList.add("hidden");
        if (!visibleOverlays().length) document.body.style.overflow = "";
    }

    function wire() {
        $("modalPrev").onclick = () => step(-1);
        $("modalNext").onclick = () => step(1);
        // only × and Esc close it: a click on the backdrop does nothing
        $("modalPanel").querySelector(".close").onclick = close;

        // swipe left or right on a touch screen
        let from = null;
        const panel = $("modalPanel");
        panel.addEventListener("touchstart", (e) => (from = [e.touches[0].clientX, e.touches[0].clientY]), { passive: true });
        panel.addEventListener("touchend", (e) => {
            if (!from) return;
            const dx = e.changedTouches[0].clientX - from[0], dy = e.changedTouches[0].clientY - from[1];
            from = null;
            if (Math.abs(dx) > 70 && Math.abs(dx) > Math.abs(dy) * 1.5) step(dx < 0 ? 1 : -1);
        }, { passive: true });
    }

    document.addEventListener("keydown", (e) => {
        // only while the popup is on top; dialogs over it handle their own keys
        const modal = $("modal");
        if (!current || !modal || !isOnTop(modal)) return;
        if (e.key === "Escape") {
            e.stopImmediatePropagation(); // or a dialog underneath would see the same Escape once this is closed
            return close();
        }
        if (e.target.closest?.("input, textarea, select, [contenteditable]")) return;
        if (e.key === "ArrowLeft" || e.key === "ArrowRight") {
            e.preventDefault();
            step(e.key === "ArrowLeft" ? -1 : 1);
        }
    });

    window.ConcertPopup = {
        configure: (c) => (config = c),
        open,
        close,
        refresh: (row) => current && render(row, { keepScroll: true }),
        current: () => current,
    };
})();
