// Whose set a festival's photos are from: the same picker for photos being added (photo-upload.js) and ones already there
// (open, from the Gallery page). A band is for all of a group's photos, or for the ones picked first. Needs ui.js,
// gigs.js and auth.js.
//
//   PhotoBands.canAsk(concert)                    is there more than one band to choose from?
//   PhotoBands.wire(section, group, choose)       makes a group's picker work. section has a [data-band-slot] for the
//                                                 list, a [data-band-line] for the words and a [data-mark] on each photo
//   PhotoBands.ask(concert, { day, act }, choose) one photo's, as a list to pick from
//   PhotoBands.open({ concert, photos, onDone })  every photo already there
//
// A group is { concert, day, act, items }, and choose(items, act) is told what was picked; act is null for none.

(function () {
    const { esc, plural } = UI;
    const { api } = Auth;
    const canAsk = (c) => !!c && Gigs.isFestival(c) && c.acts.length > 1;

    // that day's first, and the others with their day
    function bands(c, day) {
        const bill = Gigs.bill(c), on = (a) => !!day && a.day === day;
        return [...bill.filter(on), ...bill.filter((a) => !on(a))].map((act) => ({ act, when: act.day && !on(act) ? Gigs.weekday(act.day) : "" }));
    }

    function wire(section, group, choose) {
        const { concert, day, act, items } = group, marks = new Set();
        const slot = section.querySelector("[data-band-slot]"), line = section.querySelector("[data-band-line]");
        let last = -1;

        // the photos between the first and the last one picked that aren't
        function between() {
            const at = [...marks].sort((a, b) => a - b);
            return at.length < 2 ? [] : items.map((_, i) => i).filter((i) => i > at[0] && i < at.at(-1) && !marks.has(i));
        }
        function fill() {
            const n = marks.size, first = n ? `Band for ${n === 1 ? "this one" : `these ${n}`}` : act ? "" : "Which band?";
            slot.innerHTML = `<select class="input" aria-label="${n ? "Which band are the picked ones from?" : "Which band are these from?"}">
                ${first ? `<option value="">${first}</option>` : ""}
                ${bands(concert, day).map(({ act: a, when }) => `<option value="${a.id}" ${!n && a.id === act?.id ? "selected" : ""}>${esc(a.band.name)}${when ? `, ${esc(when)}` : ""}</option>`).join("")}
                ${act ? `<option value="none">No band</option>` : ""}</select>`;
            slot.firstElementChild.onchange = (e) => {
                const to = e.target.value;
                if (to) choose(n ? [...marks].map((i) => items[i]) : items, concert.acts.find((a) => String(a.id) === to) ?? null);
            };
            line.innerHTML = n
                ? `${n} picked. ${between().length ? `<button type="button" class="link" data-between>Pick the ${between().length} between too</button>` : ""} <button type="button" class="link" data-none>Clear</button>`
                : items.length < 2 ? "" : act ? "Not all theirs? Pick the others first." : "More than one band? Pick photos first.";
            line.hidden = !line.innerHTML;
            for (const b of section.querySelectorAll("[data-mark]")) b.setAttribute("aria-pressed", String(marks.has(Number(b.dataset.mark))));
        }
        section.addEventListener("click", (e) => {
            const b = e.target.closest("[data-mark]");
            if (b) {
                const i = Number(b.dataset.mark);
                if (e.shiftKey && last >= 0) for (let k = Math.min(i, last); k <= Math.max(i, last); k++) marks.add(k);
                else marks.has(i) ? marks.delete(i) : marks.add(i);
                last = i;
            } else if (e.target.closest("[data-between]")) between().forEach((i) => marks.add(i));
            else if (e.target.closest("[data-none]")) marks.clear();
            else return;
            fill();
        });
        fill();
    }

    function ask(concert, { day, act }, choose) {
        const d = Auth.dialog("Which band is it?", `
            <ul class="pick-list move-list">
                ${bands(concert, day).map(({ act: a }) => `<li><button type="button" data-to="${a.id}" ${a.id === act?.id ? `aria-current="true"` : ""}>${esc(a.band.name)}${a.day ? `<span>${esc(Gigs.weekday(a.day))}</span>` : ""}</button></li>`).join("")}
                ${act ? `<li><button type="button" data-to="none">No band</button></li>` : ""}
            </ul>`);
        (d.$("[aria-current]") ?? d.$("[data-to]")).focus();
        d.body.onclick = (e) => {
            const to = e.target.closest("[data-to]")?.dataset.to;
            if (!to) return;
            d.close();
            choose(concert.acts.find((a) => String(a.id) === to) ?? null);
        };
    }

    const save = (photos, act) => api("PUT", "/api/photos/act", { ids: photos.map((p) => p.id), actId: act?.id ?? null }).then(() => photos.forEach((p) => (p.actId = act?.id ?? null)));

    function open({ concert, photos, onDone = () => {} }) {
        let changed = false;
        const d = Auth.dialog("Which bands are they?", `
            <div data-error class="${Auth.CLS.error}" role="alert"></div>
            <div data-groups></div>
            <div class="up-foot"><div class="actions"><button type="button" class="btn btn-primary" data-done>Done</button></div></div>`, { wide: true, onClose: () => changed && onDone() });
        d.$("[data-done]").onclick = () => d.close();

        function groups() {
            const map = new Map();
            for (const p of photos) {
                const act = Gigs.actOf(p, concert), day = Gigs.photoDay(p, concert), key = `${day} ${act?.id ?? 0}`;
                if (!map.has(key)) map.set(key, { concert, day, act, items: [] });
                map.get(key).items.push(p);
            }
            return [...map.values()].sort((a, b) => (a.day || "9").localeCompare(b.day || "9") || !!a.act - !!b.act);
        }
        function draw() {
            const list = groups();
            d.$("[data-groups]").innerHTML = list.map((g) => `
                <section class="up-group">
                    <header>
                        <div><h3>${esc(g.act?.band.name ?? "No band yet")}</h3><p>${g.day ? `${esc(dayText(g.day))}. ` : ""}${plural(g.items.length, "photo")}</p></div>
                        <div class="up-selects"><div data-band-slot></div></div>
                        <p class="band-line" data-band-line role="status"></p>
                    </header>
                    <ul class="up-thumbs">${g.items.map((p, i) => `<li><button type="button" class="mark" data-mark="${i}" aria-label="Pick photo ${i + 1}"><img src="${Gigs.photoUrl(p, "small")}" alt="" loading="lazy" draggable="false"></button></li>`).join("")}</ul>
                </section>`).join("");
            d.$$(".up-group").forEach((section, i) => wire(section, list[i], async (some, act) => {
                d.error("");
                try {
                    await save(some, act);
                    changed = true;
                } catch (e) {
                    d.error(e.message);
                }
                draw();
            }));
        }
        draw();
    }

    const dayText = (day) => `${Gigs.weekday(day)} ${Gigs.longDate(day)}`;

    window.PhotoBands = { canAsk, wire, ask, open, save, dayText };
})();
