// The stage: one concert at a time with its band's picture filling the screen, over a strip of covers to move through
// the rest. The Concerts and Upcoming pages' default view; each theme dresses it in its own css file.
// Needs ui.js, gigs.js and concert-popup.js.
//
//   Stage.render(container, rows, { sort, onOpen })   draws it, or updates it in place
//   Stage.groupOf(sort)   row => its year, letter, score or price, whichever that sort goes by
//   Stage.select(id)      brings a concert on (the popup's previous/next)
//   Stage.reset()         forgets the current one, so the next render starts at the first
//   Stage.current()       the concert on it

(function () {
    const { esc } = UI;
    const reducedMotion = () => matchMedia("(prefers-reduced-motion: reduce)").matches;

    let root = null; // the <section>, kept between renders so the artwork can cross-fade
    let rows = [];
    let options = {};
    let currentId = null;

    const index = () => rows.findIndex((r) => r.id === currentId);
    const $ = (sel) => root.querySelector(sel);

    // ---------- what's on it ----------

    // The bill, as a gig poster sets it: the first name biggest, each with the rating you gave them
    const BILL = 9;
    function billHtml(row) {
        const rest = Gigs.bill(row);
        if (!rest.length) return "";
        const act = (a) => `<li${a.role === "Headliner" ? ' class="is-headliner"' : ""}><a href="${Gigs.bandUrl(a.band.id)}">${esc(a.band.name)}</a>${a.rating != null ? `<span class="bill-score" title="Rated ${a.rating} out of 10">${a.rating}</span>` : ""}</li>`;
        const more = rest.length - BILL;
        return `<div class="stage-bill"><span class="bill-lead">${Gigs.isFestival(row) ? "You saw" : "With"}</span><ul class="bill${rest.length > 4 ? " is-long" : ""}">${rest.slice(0, more > 1 ? BILL : rest.length).map(act).join("")}${more > 1 ? `<li class="bill-more">and ${more} more</li>` : ""}</ul></div>`;
    }

    function textHtml(row) {
        const heads = Gigs.headliners(row);
        // one headliner with a logo: that's the title
        const logo = !row.name && !Gigs.isFestival(row) && heads.length === 1 ? Gigs.logo(heads[0].band) : "";
        const long = row.title.length > 34 ? " is-longest" : row.title.length > 16 ? " is-long" : "";
        const upcoming = row.list === "upcoming";
        const [figure, words] = upcoming ? Gigs.countdown(row) : [];
        const solo = heads.length === 1 && heads[0].rating != null && row.rating == null ? heads[0] : null;
        return `
            <h2 class="stage-title${logo ? " is-logo" : long}">${logo || `<span>${esc(row.title)}</span>`}</h2>
            <p class="stage-facts"><span>${esc(Gigs.whenText(row))}</span>${row.venue ? `<span>${esc(Gigs.placeText(row))}</span>` : ""}</p>
            ${row.tour ? `<p class="stage-by">${esc(row.tour.name)}</p>` : ""}
            ${billHtml(row)}
            <div class="stage-verdict">${upcoming
                ? `<p class="countdown"><strong>${esc(figure)}</strong>${words ? ` <span>${esc(words)}</span>` : ""}</p>`
                : solo ? Gigs.ratingHtml(solo.rating, { large: true, what: solo.band.name }) : Gigs.ratingHtml(row.rating, { large: true })}${row.companions.length ? `<p>${upcoming ? "Going" : "You went"} with ${esc(Gigs.listText(row.companions))}</p>` : ""}</div>
            ${row.notes ? `<p class="stage-note">${esc(row.notes)}</p>` : ""}
            <div class="stage-actions">
                <button type="button" class="btn btn-primary" data-stage-open>Open details</button>
                ${upcoming && row.venue ? `<a class="btn" href="${esc(Gigs.mapUrl(row.venue))}" target="_blank" rel="noopener">Get directions</a>` : ""}
            </div>`;
    }

    // ---------- artwork ----------

    // the headliner's wide picture, else their photo, enlarged and blurred
    const artSrc = (row) => Gigs.lead(row)?.artUrl ?? Gigs.lead(row)?.photoUrl ?? "";

    function preload(row) {
        if (row && artSrc(row)) new Image().src = artSrc(row);
    }

    function showArt(row) {
        const box = $(".stage-art");
        const key = artSrc(row);
        if (box.dataset.key === key) return;
        box.dataset.key = key;
        const leaving = [...box.children];
        const leave = () => setTimeout(() => leaving.forEach((el) => el.remove()), reducedMotion() ? 0 : 700);
        if (!key) {
            leaving.forEach((el) => el.remove());
            return;
        }
        const img = new Image();
        img.alt = "";
        img.className = Gigs.lead(row).artUrl ? "" : "is-poster";
        const enter = () => {
            if (box.dataset.key !== key) return; // moved on before it loaded
            box.appendChild(img);
            img.getBoundingClientRect(); // from transparent
            img.classList.add("is-in");
            leave();
        };
        img.onload = enter;
        img.onerror = () => {
            if (box.dataset.key === key) leaving.forEach((el) => el.remove());
        };
        img.src = artSrc(row);
    }

    // ---------- the jump rail: years, letters, scores or prices, whichever the sort goes by ----------

    const letter = (name) => {
        const n = name.replace(/^the /i, "");
        return /^\p{L}/u.test(n) ? n[0].normalize("NFD")[0].toUpperCase() : "0–9";
    };
    const month = new Intl.DateTimeFormat("en-GB", { month: "long", year: "numeric" });
    const PRICES = [[30, "Under 30"], [60, "30 to 60"], [100, "60 to 100"], [Infinity, "100 or more"]];
    const GROUPS = {
        // a year of concerts to come is better told by its months
        "date-desc": (r) => (r.list === "upcoming" && r.date ? month.format(new Date(`${r.date}T12:00`)) : String(r.year)),
        name: (r) => letter(r.title),
        "rating-desc": (r) => (r.rating == null ? "Not rated" : String(Math.floor(r.rating))),
        venue: (r) => r.venue?.name ?? "No venue",
        "price-desc": (r) => (r.ticketPrice == null ? "No price" : PRICES.find(([max]) => r.ticketPrice < max)[1]),
        openers: (r) => UI.plural(Gigs.bill(r).length, Gigs.isFestival(r) ? "band" : "opener"),
    };
    GROUPS["date-asc"] = GROUPS["date-desc"];
    GROUPS["rating-asc"] = GROUPS["rating-desc"];
    GROUPS["price-asc"] = GROUPS["price-desc"];

    const groupOf = () => GROUPS[options.sort];
    let groups = []; // [{ label, id }], id: the group's first concert
    function drawJump() {
        const of = groupOf();
        const seen = new Map();
        if (of) for (const r of rows) if (!seen.has(of(r))) seen.set(of(r), r.id);
        groups = [...seen].map(([label, id]) => ({ label, id }));
        const nav = $(".stage-jump");
        nav.innerHTML = groups.length < 2 ? "" : groups.map((g) => `<button type="button" data-jump="${g.id}">${esc(g.label)}</button>`).join("");
    }

    function markJump(row) {
        const label = groupOf()?.(row);
        $(".stage-jump").querySelectorAll("button").forEach((b, i) => {
            const on = groups[i].label === label;
            b.toggleAttribute("aria-current", on);
            if (on) centre($(".stage-jump"), b, true);
        });
    }

    // ---------- the strip ----------

    // Scrolls the strip only, never the page (scrollIntoView would do both).
    function centre(scroller, el, smooth) {
        if (scroller === $(".strip")) stopGlide();
        const left = el.offsetLeft + el.offsetWidth / 2 - scroller.clientWidth / 2;
        const near = Math.abs(left - scroller.scrollLeft) < scroller.clientWidth * 1.5; // gliding past 200 covers takes too long
        scroller.scrollTo({ left, behavior: smooth && near && !reducedMotion() ? "smooth" : "instant" });
    }

    // Hold the row with the mouse and it follows, then glides on when let go mid-move. Touch does this by itself.
    let stopGlide = () => {};
    function dragScroll(strip) {
        let drag = null; // { id, x, from, lastX, lastT, speed }, speed in px per ms
        let dragged = false; // past the slack, so the click it ends with isn't one on a cover
        let frame = 0;
        stopGlide = () => cancelAnimationFrame(frame);

        function glide(speed) {
            let left = strip.scrollLeft; // kept here, as the browser may round its own
            let then = performance.now();
            const tick = (now) => {
                const ms = Math.max(0, now - then);
                then = now;
                left += speed * ms;
                speed *= Math.exp(-ms / 325);
                strip.scrollLeft = left;
                const ended = left <= 0 || left >= strip.scrollWidth - strip.clientWidth;
                if (Math.abs(speed) > 0.02 && !ended) frame = requestAnimationFrame(tick);
            };
            frame = requestAnimationFrame(tick);
        }

        function end() {
            drag = null;
            strip.classList.remove("is-dragging");
            setTimeout(() => (dragged = false)); // after its click
        }

        strip.addEventListener("pointerdown", (e) => {
            if (e.pointerType !== "mouse" || e.button !== 0) return;
            stopGlide();
            dragged = false;
            drag = { id: e.pointerId, x: e.clientX, from: strip.scrollLeft, lastX: e.clientX, lastT: e.timeStamp, speed: 0 };
        });
        strip.addEventListener("pointermove", (e) => {
            if (!drag || e.pointerId !== drag.id) return;
            if (!(e.buttons & 1)) return end(); // let go where we couldn't see it
            const by = e.clientX - drag.x;
            if (!dragged) {
                if (Math.abs(by) < 6) return;
                dragged = true;
                strip.setPointerCapture(e.pointerId);
                strip.classList.add("is-dragging");
            }
            strip.scrollTo({ left: drag.from - by, behavior: "instant" });
            const ms = e.timeStamp - drag.lastT;
            if (ms > 0) {
                drag.speed = drag.speed * 0.6 + ((drag.lastX - e.clientX) / ms) * 0.4;
                drag.lastX = e.clientX;
                drag.lastT = e.timeStamp;
            }
        });
        strip.addEventListener("pointerup", (e) => {
            if (!drag || e.pointerId !== drag.id) return;
            const { speed, lastT } = drag;
            const moving = dragged && e.timeStamp - lastT < 60 && Math.abs(speed) > 0.1;
            end();
            if (moving && !reducedMotion()) glide(speed);
        });
        for (const ev of ["pointercancel", "lostpointercapture"]) strip.addEventListener(ev, () => drag && end());
        strip.addEventListener("click", (e) => dragged && e.stopPropagation(), true);
        strip.addEventListener("dragstart", (e) => e.preventDefault()); // not the picture on its own

        // The wheel moves the row while the mouse is on it. Not if the page was already scrolling and the row came
        // under the mouse, nor past either end, once the wheel has rested: then it's the page's.
        let target = null; // where the wheel is taking it
        let pageMoved = -Infinity, rolled = -Infinity;
        addEventListener("scroll", () => (pageMoved = performance.now()), { passive: true });
        const roll = (then) => {
            frame = requestAnimationFrame((now) => {
                const left = strip.scrollLeft, gap = target - left;
                const by = gap * (1 - Math.exp(-Math.max(0, now - then) / 70));
                strip.scrollLeft = Math.abs(gap) < 2 ? target : left + Math.sign(gap) * Math.max(1, Math.abs(by));
                if (Math.abs(gap) < 2) target = null;
                else roll(now);
            });
        };
        stopGlide = () => {
            cancelAnimationFrame(frame);
            target = null;
        };
        strip.addEventListener("wheel", (e) => {
            if (e.ctrlKey || e.shiftKey || Math.abs(e.deltaX) >= Math.abs(e.deltaY)) return stopGlide(); // zoom, or sideways already
            if (drag) return e.preventDefault();
            if (performance.now() - pageMoved < 250) return;
            const max = strip.scrollWidth - strip.clientWidth;
            const from = target ?? strip.scrollLeft;
            const atEnd = e.deltaY < 0 ? from < 2 : from > max - 2;
            if (atEnd && performance.now() - rolled > 250) return;
            e.preventDefault();
            rolled = performance.now();
            if (atEnd) return;
            const px = e.deltaY * [1, 40, strip.clientWidth][e.deltaMode] * 1.5; // a notch is about two covers
            const to = Math.max(0, Math.min(max, from + px));
            stopGlide();
            if (reducedMotion()) return strip.scrollTo({ left: to, behavior: "instant" });
            target = to;
            roll(performance.now());
        }, { passive: false });
    }

    // A bar stands where the sort's next group starts, with its label: the year, letter, score...
    function drawStrip() {
        const of = groupOf();
        $(".strip-track").innerHTML = rows
            .map((r, i) => {
                const starts = of && i > 0 && of(r) !== of(rows[i - 1]);
                const mark = starts ? `<span class="strip-mark" aria-hidden="true"><span>${esc(of(r))}</span></span>` : "";
                return `<button type="button" role="option" class="strip-item${starts ? " starts-group" : ""}" data-id="${r.id}" tabindex="-1" aria-selected="false" aria-label="${esc(r.title)}, ${esc(Gigs.whenShort(r))}" title="${esc(r.title)}, ${esc(Gigs.whenShort(r))}">${mark}<span class="strip-cover">${Gigs.cover(r)}${UI.coverOpen}</span></button>`;
            })
            .join("");
    }

    function show(row, { smooth = true, focus = false } = {}) {
        currentId = row.id;
        const i = index();
        const text = $(".stage-text");
        text.innerHTML = textHtml(row);
        text.querySelector("[data-stage-open]").onclick = () => options.onOpen(row);
        showArt(row);

        const old = $('.strip-item[aria-selected="true"]');
        const item = $(".strip-track").children[i];
        if (old && old !== item) {
            old.setAttribute("aria-selected", "false");
            old.tabIndex = -1;
        }
        item.setAttribute("aria-selected", "true");
        item.tabIndex = 0;
        if (focus) item.focus({ preventScroll: true });
        centre($(".strip"), item, smooth);
        markJump(row);
        preload(rows[i + 1]);
        preload(rows[i - 1]);
    }

    // an arrow with nowhere left to go hides
    function markEnds() {
        const { scrollLeft, clientWidth, scrollWidth } = $(".strip");
        $("[data-prev]").disabled = scrollLeft < 2;
        $("[data-next]").disabled = scrollLeft + clientWidth > scrollWidth - 2;
    }

    function step(to, how) {
        const row = rows[Math.max(0, Math.min(rows.length - 1, to))];
        if (row && row.id !== currentId) show(row, how);
    }

    function build(container) {
        root = document.createElement("section");
        root.className = "stage";
        root.setAttribute("aria-label", "On stage");
        const arrow = (d) => `<svg viewBox="0 0 20 20" fill="none" stroke="currentColor" stroke-width="2.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="${d}"/></svg>`;
        root.innerHTML = `
            <div class="stage-art" aria-hidden="true"></div>
            <div class="stage-shade" aria-hidden="true"></div>
            <div class="stage-text"></div>
            <div class="stage-strip">
                <button type="button" class="strip-step" data-prev aria-label="Scroll the covers back">${arrow("M12.5 4 6.5 10l6 6")}</button>
                <div class="strip"><div class="strip-track" role="listbox" aria-label="Concerts" aria-orientation="horizontal"></div></div>
                <button type="button" class="strip-step" data-next aria-label="Scroll the covers on">${arrow("m7.5 4 6 6-6 6")}</button>
            </div>
            <nav class="stage-jump" aria-label="Jump to"></nav>`;
        // the arrows move the row, not the concert on the stage: most of a screenful, so a few covers carry over
        const strip = $(".strip");
        dragScroll(strip);
        const page = (way) => {
            stopGlide();
            strip.scrollBy({ left: way * strip.clientWidth * 0.8, behavior: reducedMotion() ? "instant" : "smooth" });
        };
        $("[data-prev]").onclick = () => page(-1);
        $("[data-next]").onclick = () => page(1);
        strip.addEventListener("scroll", markEnds, { passive: true });
        new ResizeObserver(markEnds).observe(strip);
        $(".strip-track").onclick = (e) => {
            const item = e.target.closest(".strip-item");
            if (!item) return;
            const row = rows.find((r) => r.id === Number(item.dataset.id));
            const open = row.id === currentId || e.target.closest(".cover-open");
            if (row.id !== currentId) show(row, { focus: true });
            if (open) options.onOpen(row);
        };
        $(".strip-track").onkeydown = (e) => {
            if (e.altKey || e.ctrlKey || e.metaKey || e.shiftKey) return; // Alt and an arrow is the browser's back
            const to = { ArrowRight: index() + 1, ArrowLeft: index() - 1, Home: 0, End: rows.length - 1 }[e.key];
            if (to == null) return;
            e.preventDefault();
            step(to, { focus: true });
        };
        $(".stage-jump").onclick = (e) => {
            const b = e.target.closest("[data-jump]");
            if (b) show(rows.find((r) => r.id === Number(b.dataset.jump)));
        };
        container.replaceChildren(root);
    }

    // Left and right change the concert from anywhere on the page, not only from the strip: unless they're moving a
    // cursor or through a menu, or a popup is open (which has its own previous and next)
    document.addEventListener("keydown", (e) => {
        const way = { ArrowRight: 1, ArrowLeft: -1 }[e.key];
        if (!way || e.defaultPrevented || e.altKey || e.ctrlKey || e.metaKey || e.shiftKey) return;
        if (!root?.isConnected || !rows.length || document.querySelector(".overlay:not(.hidden), [aria-modal]:not(.hidden, .overlay *)")) return;
        if (e.target.closest?.("input:not([type=checkbox]), textarea, select, [contenteditable], [role=menu], [role=listbox]")) return;
        e.preventDefault();
        const onText = $(".stage-text").contains(document.activeElement); // its buttons are drawn again
        step(index() + way);
        if (onText && document.activeElement === document.body) $("[data-stage-open]").focus({ preventScroll: true });
    });

    function render(container, data, opts) {
        const refocus = root?.isConnected && document.activeElement?.classList.contains("strip-item");
        rows = data;
        options = opts;
        if (!root || root.parentNode !== container) build(container);
        drawStrip();
        drawJump();
        show(rows.find((r) => r.id === currentId) ?? rows[0], { smooth: false, focus: refocus });
        markEnds();
    }

    window.Stage = {
        render,
        groupOf: (sort) => GROUPS[sort],
        reset: () => (currentId = null),
        select: (id) => {
            const row = rows.find((r) => r.id === id);
            if (row && root?.isConnected && row.id !== currentId) show(row);
        },
        current: () => rows.find((r) => r.id === currentId) ?? null,
    };
})();
