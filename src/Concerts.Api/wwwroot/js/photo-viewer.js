// One photo at a time over the whole screen, for the gallery and the strip on a concert's ticket. Arrows, a swipe or
// the buttons go through them. Needs ui.js, gigs.js, auth.js and photo-bands.js.
//
//   PhotoViewer.open(photos, index, { concertOf, concerts, onChanged, onConcert })
//     photos        as /api/photos gives them, in the order to go through
//     concertOf(p)  the concert a photo is from
//     concerts()    the ones a photo can be moved to
//     onChanged()   after one was moved or deleted, or got a band
//     onConcert(c)  optional: opens the concert when its name is clicked; otherwise it's a link to its page

(function () {
    const { esc } = UI;
    const { api } = Auth;
    let close = null;

    const timeOf = (p) => (p.takenAt && !p.takenAt.endsWith("T00:00:00") ? p.takenAt.slice(11, 16) : "");

    function open(list, index, { concertOf, concerts = () => [], onChanged = () => {}, onConcert = null }) {
        close?.();
        const photos = [...list], opener = document.activeElement;
        let at = index, zoomed = false, changed = false;
        const el = document.createElement("div");
        el.className = "overlay photo-viewer";
        el.setAttribute("role", "dialog");
        el.setAttribute("aria-modal", "true");
        el.setAttribute("aria-label", "Photo");
        el.innerHTML = `
            <div class="viewer-stage" data-stage><img class="viewer-photo" alt="" data-photo draggable="false"></div>
            <button type="button" class="modal-nav modal-prev" data-prev aria-label="Previous photo"><svg viewBox="0 0 24 24" aria-hidden="true"><path d="M15 5 8 12l7 7" /></svg></button>
            <button type="button" class="modal-nav modal-next" data-next aria-label="Next photo"><svg viewBox="0 0 24 24" aria-hidden="true"><path d="m9 5 7 7-7 7" /></svg></button>
            <button type="button" class="close" data-close aria-label="Close">×</button>
            <div class="viewer-bar">
                <p class="viewer-text" data-text aria-live="polite"></p>
                <span class="viewer-count" data-count></span>
                <div class="viewer-tools">
                    <button type="button" class="btn btn-small" data-zoom aria-pressed="false">Full size</button>
                    <a class="btn btn-small" data-download>Download</a>
                    <span class="viewer-edit" data-edit><button type="button" class="btn btn-small" data-band>Band</button><button type="button" class="btn btn-small" data-move>Move</button><button type="button" class="btn btn-small btn-danger" data-delete>Delete</button></span>
                </div>
            </div>`;
        const $ = (s) => el.querySelector(s);
        const img = $("[data-photo]"), stage = $("[data-stage]");

        function show() {
            const p = photos[at], c = concertOf(p), alt = `${c ? Gigs.photoTitle(p, c) : "Concert"}, photo ${at + 1} of ${photos.length}`;
            zoom(false);
            // the small one straight away, and the sharp one over it as soon as it's here
            const src = Gigs.photoUrl(p, "screen");
            img.alt = alt;
            img.style.aspectRatio = `${p.width} / ${p.height}`;
            img.style.setProperty("--w", p.width);
            img.style.setProperty("--h", p.height);
            img.src = Gigs.photoUrl(p, "small");
            const sharp = new Image();
            sharp.src = src;
            sharp.decode().then(() => photos[at] === p && !zoomed && (img.src = src), () => {}); // offline there's only the small one
            // at a festival, its own day
            const day = c && Gigs.isFestival(c) && Gigs.photoDay(p, c), when = [c && (day ? Gigs.longDate(day) : Gigs.whenText(c)), timeOf(p)].filter(Boolean).join(", ");
            $("[data-text]").innerHTML = c ? `<a href="${Gigs.link(c)}" data-concert>${esc(Gigs.photoTitle(p, c))}</a> <span>${esc([when, c.venue && Gigs.placeText(c)].filter(Boolean).join(", "))}</span>` : "";
            $("[data-count]").textContent = photos.length > 1 ? `${at + 1} of ${photos.length}` : "";
            $("[data-download]").href = `${Gigs.photoUrl(p, "full")}&download=true`;
            $("[data-prev]").hidden = $("[data-next]").hidden = photos.length < 2;
            $("[data-edit]").hidden = !Auth.me.canEdit;
            $("[data-band]").hidden = !PhotoBands.canAsk(c);
            for (const next of [at + 1, at - 1]) if (photos[next]) new Image().src = Gigs.photoUrl(photos[next], "screen");
        }
        const step = (by) => {
            at = (at + by + photos.length) % photos.length;
            show();
        };

        // at 100%, a pixel of the photo for each of the screen's: dragged or scrolled around
        function zoom(on, x = 0.5, y = 0.5) {
            zoomed = on;
            el.classList.toggle("is-zoomed", on);
            $("[data-zoom]").setAttribute("aria-pressed", String(on));
            $("[data-zoom]").textContent = on ? "Fit to screen" : "Full size";
            if (!on) return;
            const p = photos[at];
            img.style.setProperty("--dpr", devicePixelRatio || 1);
            stage.scrollTo((stage.scrollWidth - stage.clientWidth) * x, (stage.scrollHeight - stage.clientHeight) * y);
            const full = new Image();
            full.src = Gigs.photoUrl(p, "full");
            full.decode().then(() => photos[at] === p && zoomed && (img.src = full.src), () => UI.showError("The full-size photo isn't loading. Try again in a moment."));
        }
        let drag = null;
        img.addEventListener("click", (e) => {
            if (drag?.moved) return;
            const r = img.getBoundingClientRect();
            zoom(!zoomed, (e.clientX - r.left) / r.width, (e.clientY - r.top) / r.height);
        });
        stage.addEventListener("pointerdown", (e) => {
            drag = zoomed && e.pointerType === "mouse" ? { x: e.clientX, y: e.clientY, left: stage.scrollLeft, top: stage.scrollTop, moved: false } : null;
        });
        stage.addEventListener("pointermove", (e) => {
            if (!drag || !e.buttons) return;
            const dx = e.clientX - drag.x, dy = e.clientY - drag.y;
            if (Math.abs(dx) + Math.abs(dy) > 6) drag.moved = true;
            stage.scrollTo(drag.left - dx, drag.top - dy);
        });

        let from = null;
        stage.addEventListener("touchstart", (e) => (from = e.touches.length === 1 && !zoomed && (visualViewport?.scale ?? 1) < 1.05 ? [e.touches[0].clientX, e.touches[0].clientY] : null), { passive: true });
        stage.addEventListener("touchend", (e) => {
            if (!from) return;
            const dx = e.changedTouches[0].clientX - from[0], dy = e.changedTouches[0].clientY - from[1];
            from = null;
            if (Math.abs(dx) > 50 && Math.abs(dx) > Math.abs(dy) * 1.5 && photos.length > 1) step(dx < 0 ? 1 : -1);
            else if (dy > 110 && Math.abs(dy) > Math.abs(dx) * 1.5) end();
        }, { passive: true });

        async function gone(run, words) {
            try {
                await run();
            } catch (e) {
                return UI.showError(e.message);
            }
            changed = true;
            UI.showSuccess(words);
            photos.splice(at, 1);
            if (!photos.length) return end();
            at = Math.min(at, photos.length - 1);
            show();
        }
        $("[data-delete]").onclick = async () => {
            const p = photos[at];
            if (await Auth.confirm({ title: "Delete this photo?", message: "It goes from the site for good. Your own copy stays where it is.", confirmLabel: "Delete", danger: true })) gone(() => api("DELETE", `/api/photos/${p.id}`), "Deleted the photo");
        };
        $("[data-band]").onclick = () => {
            const p = photos[at], c = concertOf(p);
            PhotoBands.ask(c, { day: Gigs.photoDay(p, c), act: Gigs.actOf(p, c) }, async (act) => {
                try {
                    await PhotoBands.save([p], act);
                } catch (e) {
                    return UI.showError(e.message);
                }
                changed = true;
                UI.showSuccess(act ? `It's ${act.band.name} now` : "It has no band now");
                if (close === end && photos[at] === p) show();
            });
        };
        $("[data-move]").onclick = () => {
            const p = photos[at], others = concerts().filter((c) => c.id !== p.concertId);
            const d = Auth.dialog("Which show is it from?", `
                <ul class="pick-list move-list">${others.map((c) => `<li><button type="button" data-to="${c.id}">${esc(c.title)}<span>${esc([Gigs.whenText(c), c.venue && Gigs.placeText(c)].filter(Boolean).join(", "))}</span></button></li>`).join("")}</ul>
                ${others.length ? "" : `<p class="muted">There's no other show to move it to.</p>`}`);
            d.$("[data-to]")?.focus();
            d.body.onclick = (e) => {
                const to = others.find((c) => String(c.id) === e.target.closest("[data-to]")?.dataset.to);
                if (!to) return;
                d.close();
                gone(() => api("PUT", `/api/photos/${p.id}`, { concertId: to.id }), `Moved it to ${to.title}`);
            };
        };
        $("[data-prev]").onclick = () => step(-1);
        $("[data-next]").onclick = () => step(1);
        $("[data-zoom]").onclick = () => zoom(!zoomed);
        $("[data-close]").onclick = () => end();
        el.addEventListener("click", (e) => {
            if (e.target === stage && !zoomed) return end(); // beside the photo
            const a = e.target.closest("[data-concert]");
            if (!a || !onConcert || !UI.plainClick(e)) return;
            e.preventDefault();
            const c = concertOf(photos[at]);
            end();
            onConcert(c);
        });

        function key(e) {
            if ([...document.querySelectorAll(".overlay:not(.hidden)")].pop() !== el) return; // a question over it
            if (e.key === "Escape") zoomed ? zoom(false) : end();
            else if (e.key === "ArrowLeft" && photos.length > 1 && !zoomed) step(-1);
            else if (e.key === "ArrowRight" && photos.length > 1 && !zoomed) step(1);
            else if (e.key === "Tab") {
                const stops = [...el.querySelectorAll("button, a[href]")].filter((x) => x.offsetParent);
                const first = stops[0], last = stops.at(-1);
                if (e.shiftKey && document.activeElement === first) last.focus();
                else if (!e.shiftKey && document.activeElement === last) first.focus();
                else return;
            } else return;
            e.preventDefault();
            e.stopImmediatePropagation(); // nothing under it hears the same key
        }
        function end() {
            if (!close) return;
            close = null;
            removeEventListener("keydown", key, true);
            el.remove();
            if (!document.querySelector(".overlay:not(.hidden)")) document.body.style.overflow = "";
            if (opener?.isConnected) opener.focus({ preventScroll: true });
            if (changed) onChanged();
        }
        close = end;
        addEventListener("keydown", key, true);
        document.body.append(el);
        document.body.style.overflow = "hidden";
        show();
        $("[data-close]").focus({ preventScroll: true });
    }

    window.PhotoViewer = { open, isOpen: () => !!close };
})();
