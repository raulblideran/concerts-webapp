// The add/edit form for a concert, shared by the popup form (js/admin.js) and the full page (js/edit-page.js). It's the
// concert's ticket, filled in: who played and how good they were, when and where, the tour or festival, the price and
// the poster. Adding one asks who you saw first, and the night you pick from their shows fills in the rest: from
// setlist.fm, or Ticketmaster for one that's coming up, when the site has their keys. Every field can be typed too.
// Needs auth.js, gigs.js and datepicker.js.

(function () {
    const { api, busy, esc, CLS } = Auth;

    const numOrNull = (v) => (v === "" || v == null ? null : Number(v));
    const text = (v) => (v ?? "").trim() || null;
    const CURRENCIES = ["GBP", "EUR", "USD", "RON", "CHF", "DKK", "SEK", "NOK", "PLN", "CZK", "HUF", "CAD", "AUD", "JPY"];

    // Chips with a themed suggestion list (a native <datalist> popup can't be styled).
    function chipInput(container, initial, suggestions, listId, placeholder = "Type and press Enter") {
        const values = [...initial];
        container.className = "input chip-input";
        container.innerHTML = `<ul class="suggest hidden" id="${listId}" role="listbox"></ul>`;
        const list = container.querySelector(".suggest");
        const input = document.createElement("input");
        input.placeholder = placeholder;
        input.autocomplete = "off";
        input.setAttribute("role", "combobox");
        input.setAttribute("aria-autocomplete", "list");
        input.setAttribute("aria-controls", listId);
        input.setAttribute("aria-expanded", "false");
        if (container.dataset.label) input.setAttribute("aria-label", container.dataset.label);
        let matches = [];
        let active = -1;

        function render() {
            container.querySelectorAll("[data-chip]").forEach((c) => c.remove());
            values.forEach((v, i) => {
                const chip = document.createElement("span");
                chip.dataset.chip = "";
                chip.className = "chip-value";
                chip.innerHTML = `${esc(v)} <button type="button" aria-label="Remove ${esc(v)}">×</button>`;
                chip.querySelector("button").onclick = (e) => {
                    e.stopPropagation();
                    values.splice(i, 1);
                    render();
                };
                container.insertBefore(chip, input);
            });
        }
        function hideList() {
            list.classList.add("hidden");
            input.setAttribute("aria-expanded", "false");
            input.removeAttribute("aria-activedescendant");
            active = -1;
        }
        function showList() {
            const q = input.value.trim().toLowerCase();
            const taken = new Set(values.map((v) => v.toLowerCase()));
            matches = suggestions
                .filter((s) => !taken.has(s.toLowerCase()) && s.toLowerCase().includes(q))
                .sort((a, b) => a.toLowerCase().startsWith(q) === b.toLowerCase().startsWith(q) ? 0 : a.toLowerCase().startsWith(q) ? -1 : 1);
            if (!matches.length) return hideList();
            active = Math.min(active, matches.length - 1);
            list.innerHTML = matches
                .map((m, i) => `<li role="option" id="${listId}-${i}" data-i="${i}" aria-selected="${i === active}">${esc(m)}</li>`)
                .join("");
            list.classList.remove("hidden");
            input.setAttribute("aria-expanded", "true");
            if (active >= 0) {
                input.setAttribute("aria-activedescendant", `${listId}-${active}`);
                list.children[active].scrollIntoView({ block: "nearest" });
            } else input.removeAttribute("aria-activedescendant");
        }
        function add(v) {
            v = v.trim();
            if (v && !values.some((x) => x.toLowerCase() === v.toLowerCase())) values.push(v);
        }
        function commit() {
            for (const part of input.value.split(",")) add(part);
            input.value = "";
            render();
        }
        function pick(i) {
            add(matches[i]);
            input.value = "";
            render();
            active = -1;
            showList();
            input.focus();
        }
        input.addEventListener("keydown", (e) => {
            const open = !list.classList.contains("hidden");
            if (e.key === "ArrowDown" || e.key === "ArrowUp") {
                e.preventDefault();
                if (!open) return showList();
                // -1 means "nothing highlighted" (Enter adds what's typed); the cycle wraps through it
                if (e.key === "ArrowDown") active = active + 1 >= matches.length ? -1 : active + 1;
                else active = active - 1 < -1 ? matches.length - 1 : active - 1;
                showList();
            } else if (e.key === "Enter" || e.key === ",") {
                e.preventDefault();
                if (open && active >= 0 && e.key === "Enter") pick(active);
                else {
                    commit();
                    showList();
                }
            } else if (e.key === "Escape" && open) {
                e.preventDefault();
                e.stopPropagation(); // keep the dialog open
                hideList();
            } else if (e.key === "Backspace" && !input.value && values.length) {
                values.pop();
                render();
            }
        });
        input.addEventListener("input", () => {
            active = -1;
            showList();
        });
        input.addEventListener("focus", showList);
        input.addEventListener("blur", () => {
            commit();
            hideList();
        });
        // mousedown so the pick lands before the input's blur
        list.addEventListener("mousedown", (e) => {
            const li = e.target.closest("[data-i]");
            e.preventDefault();
            if (li) pick(Number(li.dataset.i));
        });
        container.addEventListener("click", () => input.focus());
        container.insertBefore(input, list);
        render();
        return {
            get: () => (commit(), values),
            has: (v) => values.some((x) => x.toLowerCase() === v.toLowerCase()),
            // what it holds, plus anything typed but not yet added (doesn't add it)
            peek: () => [...values, input.value.trim()].filter(Boolean),
            addAll(list) {
                list.forEach(add);
                render();
            },
        };
    }

    // A text box that suggests what the site already has, and optionally more from elsewhere as you type.
    //   own(q)      items to offer at once: [{ label, hint, image, ...}]
    //   more(q)     optional, a promise of further items
    //   onPick(item), after the box has taken its label
    function combo(input, { own, more, onPick }) {
        const listId = `suggest-${Math.random().toString(36).slice(2, 8)}`;
        const wrap = document.createElement("div");
        wrap.className = "combo";
        input.replaceWith(wrap);
        wrap.append(input);
        wrap.insertAdjacentHTML("beforeend", `<ul class="suggest hidden" id="${listId}" role="listbox"></ul>`);
        const list = wrap.querySelector(".suggest");
        input.autocomplete = "off";
        for (const [k, v] of [["role", "combobox"], ["aria-autocomplete", "list"], ["aria-controls", listId], ["aria-expanded", "false"]]) input.setAttribute(k, v);
        let items = [], active = -1, timer = null, seq = 0;

        function hide() {
            seq++; // an answer still on its way comes too late
            clearTimeout(timer);
            list.classList.add("hidden");
            input.setAttribute("aria-expanded", "false");
            input.removeAttribute("aria-activedescendant");
            active = -1;
        }
        function draw() {
            if (!items.length) return list.classList.add("hidden");
            list.innerHTML = items.map((m, i) => `<li role="option" id="${listId}-${i}" data-i="${i}" aria-selected="${i === active}">${m.image !== undefined ? `<span class="suggest-photo">${m.image ? `<img src="${esc(m.image)}" alt="">` : ""}</span>` : ""}<span class="suggest-text">${esc(m.label)}${m.hint ? ` <span class="suggest-hint">${esc(m.hint)}</span>` : ""}</span></li>`).join("");
            list.classList.remove("hidden");
            input.setAttribute("aria-expanded", "true");
            if (active >= 0) {
                input.setAttribute("aria-activedescendant", `${listId}-${active}`);
                list.children[active].scrollIntoView({ block: "nearest" });
            } else input.removeAttribute("aria-activedescendant");
        }
        function show() {
            const q = input.value.trim();
            const mine = ++seq;
            clearTimeout(timer);
            items = own(q).slice(0, 8);
            active = -1;
            draw();
            if (!more || q.length < 2) return;
            timer = setTimeout(async () => {
                const found = await more(q).catch(() => []);
                if (mine !== seq || document.activeElement !== input) return;
                const have = new Set(items.map((i) => i.label.toLowerCase()));
                items = [...items, ...found.filter((i) => !have.has(i.label.toLowerCase()))].slice(0, 10);
                draw();
            }, 300);
        }
        function pick(i) {
            const item = items[i];
            input.value = item.label;
            hide();
            onPick?.(item);
        }
        input.addEventListener("input", show);
        // on a click, not on focus: the form puts the cursor in the first box as it opens, and a list there covers the rest
        input.addEventListener("click", () => !input.value.trim() && list.classList.contains("hidden") && show());
        input.addEventListener("blur", hide);
        input.addEventListener("keydown", (e) => {
            const open = !list.classList.contains("hidden");
            if (e.key === "ArrowDown" || e.key === "ArrowUp") {
                e.preventDefault();
                if (!open) return show();
                // -1 is "nothing highlighted" (what's typed stands); the cycle goes through it
                active = e.key === "ArrowDown" ? (active + 1 >= items.length ? -1 : active + 1) : active - 1 < -1 ? items.length - 1 : active - 1;
                draw();
            } else if (e.key === "Enter") {
                e.preventDefault(); // never saves the form from inside a suggestion box
                if (open && active >= 0) pick(active);
                else {
                    hide();
                    input.dispatchEvent(new CustomEvent("entered", { bubbles: true }));
                }
            } else if (e.key === "Escape" && open) {
                e.preventDefault();
                e.stopPropagation(); // keep the dialog open
                hide();
            }
        });
        // mousedown, so the pick lands before the box loses its focus
        list.addEventListener("mousedown", (e) => {
            e.preventDefault();
            const li = e.target.closest("[data-i]");
            if (li) pick(Number(li.dataset.i));
        });
        return { hide };
    }

    const unique = (values) => {
        const map = new Map();
        for (const v of values) if (v && !map.has(v.toLowerCase())) map.set(v.toLowerCase(), v);
        return [...map.values()].sort((a, b) => a.localeCompare(b));
    };
    // what starts with it first, then what contains it
    const matching = (list, q, of = (x) => x) => {
        const s = q.toLowerCase();
        const rank = (x) => (of(x).toLowerCase().startsWith(s) ? 0 : of(x).toLowerCase().includes(s) ? 1 : 2);
        return list.filter((x) => rank(x) < 2).sort((a, b) => rank(a) - rank(b));
    };
    // one name however it's written, by the server's rule (Services/Names.cs): setlist.fm's "Guns N’ Roses" is "Guns N' Roses"
    const nameKey = (name) => {
        const plain = (name ?? "").trim().toLowerCase();
        const words = plain.normalize("NFD").replace(/\p{Mn}|['’‘.]/gu, "").replace(/&/g, " and ").split(/[^\p{L}\p{N}]+/u).filter(Boolean);
        if (words.length > 1 && words[0] === "the" && words[1] !== "the") words.shift();
        return words.join(" ") || plain;
    };
    const same = (a, b) => nameKey(a) === nameKey(b);

    // ---------- the poster, and the tour's or festival's logo ----------

    async function redraw(file, longest, paint, type, quality) {
        const bitmap = await createImageBitmap(file);
        const scale = Math.min(1, longest / Math.max(bitmap.width, bitmap.height));
        const canvas = document.createElement("canvas");
        canvas.width = Math.max(1, Math.round(bitmap.width * scale));
        canvas.height = Math.max(1, Math.round(bitmap.height * scale));
        const g = canvas.getContext("2d");
        if (paint) {
            g.fillStyle = paint;
            g.fillRect(0, 0, canvas.width, canvas.height);
        }
        g.drawImage(bitmap, 0, 0, canvas.width, canvas.height);
        bitmap.close?.();
        return { canvas, blob: await new Promise((resolve, reject) => canvas.toBlob((b) => (b ? resolve(b) : reject(new Error("Couldn't read that picture."))), type, quality)) };
    }
    const asPoster = (file) => redraw(file, 1200, "#fff", "image/jpeg", 0.86);
    // keeps what's see-through, and says so when nothing is
    async function asLogo(file) {
        const { canvas, blob } = await redraw(file, 1400, null, "image/png");
        const c = document.createElement("canvas");
        [c.width, c.height] = [60, 60];
        const g = c.getContext("2d");
        g.drawImage(canvas, 0, 0, 60, 60);
        const clear = g.getImageData(0, 0, 60, 60).data.some((x, i) => i % 4 === 3 && x < 200);
        return { blob, note: clear ? "" : "It has a background, so it'll show as a box. A see-through PNG looks best." };
    }

    // Shows a picture and takes yours: chosen, dropped, pasted, or fetched from a link. It's kept until the form is
    // saved. In the markup its parts are data-{key}-drop, -slot, -status, -file, -url, -fetch, -remove and -undo.
    //   saved()   the link of the one it has now, or null
    //   read      asPoster or asLogo
    //   words     { alt, fresh, own, stand, none } for its status line
    //   paste     whether a picture pasted anywhere in the form is for it
    //   onTake    optional, when it's given one
    function pictureField(d, { key, saved, read, words, paste = false, onTake }) {
        const part = (name) => d.$(`[data-${key}-${name}]`);
        const box = part("drop"), slot = part("slot"), status = part("status"), fileInput = part("file"), linkInput = part("url"), fetchButton = part("fetch");
        const state = { action: "keep", blob: null, url: null, note: "" }; // keep | set | remove
        let problem = "", stand = "";

        function show() {
            const url = state.action === "set" ? state.url : state.action === "remove" ? null : saved();
            slot.innerHTML = url || stand ? `<img src="${esc(url ?? stand)}" alt="${url ? words.alt : ""}">` : "None yet";
            status.textContent = problem || (state.action === "set" ? state.note || words.fresh : url ? words.own : stand ? words.stand : words.none);
            status.classList.toggle("status-bad", !!problem);
            part("remove").classList.toggle("hidden", !(state.action === "keep" && saved()));
            part("undo").classList.toggle("hidden", state.action === "keep");
        }
        const fail = (message) => {
            problem = message;
            show();
        };
        async function take(file) {
            if (!file?.type?.startsWith("image/")) return fail("That isn't a picture.");
            onTake?.();
            problem = "";
            status.textContent = "Reading the picture…";
            try {
                const { blob, note = "" } = await read(file);
                if (state.url) URL.revokeObjectURL(state.url);
                Object.assign(state, { action: "set", blob, note, url: URL.createObjectURL(blob) });
                show();
            } catch {
                fail("Couldn't read that picture.");
            }
        }
        // the browser can't read another site's pictures: the server fetches it (public internet only)
        async function fromLink(link = linkInput.value.trim()) {
            if (!link) return linkInput.focus();
            fetchButton.disabled = true;
            problem = "";
            status.textContent = "Fetching the picture…";
            try {
                const resp = await fetch(`/api/concerts/picture-from?url=${encodeURIComponent(link)}`, { credentials: "same-origin" });
                if (!resp.ok) {
                    const data = await resp.json().catch(() => null);
                    throw new Error(Object.values(data?.errors ?? {}).flat()[0] ?? data?.detail ?? `Couldn't fetch that picture (${resp.status}).`);
                }
                await take(await resp.blob());
                if (!problem) linkInput.value = "";
            } catch (e) {
                fail(e.message);
            } finally {
                fetchButton.disabled = false;
            }
        }

        fileInput.addEventListener("change", () => {
            take(fileInput.files[0]);
            fileInput.value = "";
        });
        fetchButton.onclick = () => fromLink();
        linkInput.addEventListener("keydown", (e) => {
            if (e.key !== "Enter") return;
            e.preventDefault(); // fetches it rather than saving the form
            fromLink();
        });
        part("remove").onclick = () => {
            state.action = "remove";
            show();
        };
        part("undo").onclick = () => {
            if (state.url) URL.revokeObjectURL(state.url);
            Object.assign(state, { action: "keep", blob: null, url: null, note: "" });
            problem = "";
            show();
        };
        // text pastes as usual
        (paste ? d.root : box).addEventListener("paste", (e) => {
            const file = [...(e.clipboardData?.files ?? [])].find((f) => f.type.startsWith("image/"));
            if (!file) return;
            e.preventDefault();
            e.stopPropagation();
            take(file);
        });
        // a file dropped on it, or a picture dragged from another tab (its link)
        box.addEventListener("dragover", (e) => {
            e.preventDefault();
            box.classList.add("is-dropping");
        });
        box.addEventListener("dragleave", (e) => !box.contains(e.relatedTarget) && box.classList.remove("is-dropping"));
        box.addEventListener("drop", (e) => {
            e.preventDefault();
            box.classList.remove("is-dropping");
            const file = [...(e.dataTransfer?.files ?? [])].find((f) => f.type.startsWith("image/"));
            if (file) return take(file);
            const link = (e.dataTransfer?.getData("text/uri-list") || e.dataTransfer?.getData("text/plain") || "").split("\n").find((l) => /^https?:\/\//.test(l.trim()));
            if (link) fromLink(link.trim());
            else fail("Drop a picture, or a picture from another tab.");
        });
        show();
        return {
            // it's about another tour or festival now: taking the last one's logo off doesn't carry over
            moved() {
                problem = "";
                if (state.action === "remove") state.action = "keep";
                show();
            },
            standIn(url) {
                stand = url ?? "";
                show();
            },
            change: () => (state.action === "set" ? `set:${state.blob.size}` : state.action),
            // sends it to its address once the concert is saved: the answer, or null when it didn't change
            async save(address) {
                if (state.action === "set") return api("PUT", address, state.blob);
                if (state.action === "remove") return api("DELETE", address);
                return null;
            },
            dispose: () => state.url && URL.revokeObjectURL(state.url),
        };
    }

    // ---------- the rating: a row of ten guitar picks, and one more ----------

    // Click a pick (its left half for a half), or type the number beside them. Clicking the same one again clears it.
    // An 11 is rare, so it can't be hit by accident: its pick only shows once there's a 10.
    // The number is the real field; the picks are only another way to set it.
    function pickRater(host, input) {
        host.innerHTML = "<i></i>".repeat(11);
        host.setAttribute("aria-hidden", "true");
        const all = [...host.children];
        all[10].title = "This one goes to 11";
        const now = () => (input.value === "" ? null : Number(input.value));
        const paint = (n) => {
            input.style.setProperty("--len", Math.max(1, input.value.length));
            all.forEach((el, i) => el.style.setProperty("--fill", `${Math.max(0, Math.min(1, (n ?? 0) - i)) * 100}%`));
            host.classList.toggle("is-gold", n > 10);
            host.classList.toggle("has-eleven", now() >= 10);
        };
        // null where the eleventh isn't showing
        const at = (e) => {
            const r = host.getBoundingClientRect();
            const n = Math.max(0.5, Math.min(11, Math.ceil(((e.clientX - r.left) / r.width) * 22) / 2));
            return n > 10 && !(now() >= 10) ? null : n;
        };
        host.addEventListener("pointermove", (e) => e.pointerType === "mouse" && paint(at(e) ?? now()));
        host.addEventListener("pointerleave", () => paint(now()));
        host.addEventListener("click", (e) => {
            const n = at(e);
            if (n == null) return;
            input.value = n === now() ? "" : n;
            input.dispatchEvent(new Event("input", { bubbles: true }));
        });
        input.addEventListener("input", () => paint(now()));
        paint(now());
    }

    // a long name is set smaller instead of being cut off; how much depends on the theme's lettering
    function fit(input, least) {
        input.style.fontSize = "";
        const room = input.clientWidth, needs = input.scrollWidth;
        if (room && needs > room) input.style.fontSize = `${Math.max(least, Math.floor(parseFloat(getComputedStyle(input).fontSize) * (room / needs) * 0.98))}px`;
    }

    const icon = (path) => `<svg viewBox="0 0 20 20" aria-hidden="true"><path d="${path}" /></svg>`;

    // ---------- the form ----------

    /**
     * Renders the form into container. Adding starts with one question, who you saw (or are going to see): their shows
     * come up, and the one you pick fills in the ticket, which is the form. By hand, it goes straight to that.
     *   row        the concert to edit, or null to add one
     *   all        every concert: the bands, venues, tours and people it suggests
     *   list       "upcoming" when a new one is being added from the Upcoming page
     *   onSaved(saved, isNew), onCancel()
     *   pageLink   optional href shown as "Open as page"
     * Returns { isDirty, markClean }.
     */
    function mount(container, row, { all = [], list = "seen", onSaved, onCancel, pageLink } = {}) {
        const isNew = !row, ahead = list === "upcoming";
        const uid = Math.random().toString(36).slice(2, 8);
        // Field: a label tied to the first control in html (by name)
        const f = (label, html, { cls = "", after = "" } = {}) => {
            const name = html.match(/name="(\w+)"/)?.[1];
            const id = name ? `cf-${uid}-${name}` : "";
            return `<div class="${cls}"><label class="label"${id ? ` for="${id}"` : ""}>${label}</label>${id ? html.replace(`name="${name}"`, `name="${name}" id="${id}"`) : html}${after}</div>`;
        };
        const v = (x) => (x == null ? "" : esc(x));
        const input = (name, value, attrs = "") => `<input name="${name}" class="input" value="${v(value)}" ${attrs}>`;

        // what the site already knows
        const bands = [...new Map(all.flatMap((r) => r.acts.map((a) => [a.band.id, a.band]))).values()].sort((a, b) => a.name.localeCompare(b.name));
        const venues = [...new Map(all.filter((r) => r.venue).map((r) => [r.venue.id, r.venue])).values()].sort((a, b) => a.name.localeCompare(b.name));
        const lastCurrency = [...all].sort((a, b) => b.id - a.id).find((r) => r.ticketPrice != null)?.currency ?? "GBP";
        const currency = row?.ticketPrice != null ? row.currency : row?.currency ?? lastCurrency;
        const festivalNow = row ? row.kind === "Festival" : false;
        // the country most of your concerts were in: where to look first
        const abroad = venues.filter((x) => x.countryCode).reduce((n, x) => n.set(x.countryCode, (n.get(x.countryCode) ?? 0) + 1), new Map());
        const homeCode = [...abroad].sort((a, b) => b[1] - a[1])[0]?.[0] ?? null;
        const home = homeCode && { code: homeCode, name: venues.find((x) => x.countryCode === homeCode).country ?? homeCode };

        container.classList.add("concert-form");
        container.innerHTML = `
            <div class="ticket-art" data-art aria-hidden="true"></div>
            <div data-error class="${CLS.error}" role="alert"></div>

            <section class="ask hidden" data-ask>
                <label class="ask-question" for="ask-${uid}" data-ask-question></label>
                <div class="ask-line">
                    <input class="ask-band" id="ask-${uid}" data-ask-band maxlength="200" placeholder="Band or artist" enterkeyhint="search">
                    <button type="button" class="btn btn-primary" data-ask-go>Find</button>
                </div>
                <div class="ask-found hidden" data-ask-found>
                    <div class="ask-narrow">
                        ${home ? `<div class="ask-places" role="group" aria-label="Where"><button type="button" data-place="${esc(home.code)}" aria-pressed="true">${esc(home.name)}</button><button type="button" data-place="" aria-pressed="false">Everywhere</button></div>` : ""}
                        <input class="input" data-ask-year type="number" min="1950" max="2200" placeholder="Any year" aria-label="Year">
                        <input class="input" data-ask-city maxlength="100" placeholder="Any city" aria-label="City">
                    </div>
                    <div data-ask-results aria-live="polite"></div>
                </div>
                <p class="ask-foot"><span data-ask-why></span> <button type="button" class="link" data-by-hand>Fill it in yourself</button></p>
            </section>

            <form class="fill hidden" novalidate>
                <div class="fill-main">
                    <div class="fill-front">
                        <fieldset class="fill-kind">
                            <legend class="sr-only">Concert or festival</legend>
                            <label><input type="radio" name="kind" value="Concert" ${festivalNow ? "" : "checked"}><span>Concert</span></label>
                            <label><input type="radio" name="kind" value="Festival" ${festivalNow ? "checked" : ""}><span>Festival</span></label>
                        </fieldset>
                        <div class="ticket-bill"><p class="modal-title" data-mark></p><p class="modal-tour" data-tour-mark></p></div>
                    </div>
                    <p class="fill-from hidden" data-from role="status"></p>

                    <div class="fill-print">
                        <div class="fill-when">
                            ${f("Date", `<input name="date" data-date class="input" value="${v(row?.date)}">`, { cls: "not-year-only" })}
                            ${f("Last day", `<input name="endDate" data-date class="input" value="${v(row?.endDate)}">`, { cls: "only-festival not-year-only" })}
                            ${f("Year", input("year", row && !row.date ? row.year : "", `type="number" min="1950" max="2200" placeholder="2019"`), { cls: "only-year-only" })}
                            <button type="button" class="link fill-small" data-year-only></button>
                        </div>
                        <div class="fill-where">
                            ${f("Venue", input("venue", row?.venue?.name, `maxlength="200" placeholder="${ahead ? "Where is it?" : "Where was it?"}"`))}
                            <p class="fill-small" data-venue-line></p>
                            <div class="hidden" data-venue-results aria-live="polite"></div>
                            <div class="fill-address hidden" data-venue-fields>
                                ${f("Street", input("street", "", `maxlength="300"`))}
                                ${f("City", input("city", "", `maxlength="200"`))}
                                ${f("Postcode", input("postcode", "", `maxlength="20"`))}
                                ${f("Country", input("country", "", `maxlength="100"`))}
                            </div>
                        </div>
                        ${f("Tour", input("tour", row?.tour?.name, `maxlength="300" placeholder="If it had a name"`), { cls: "fill-event only-concert", after: `<p class="fill-small hidden" data-tour-hint role="status"></p>` })}
                        ${f("Festival", input("festival", row?.festival?.name, `maxlength="300" placeholder="Download, Mad Cool, Electric Castle…"`), { cls: "fill-event only-festival" })}
                    </div>

                    <fieldset class="fill-lineup">
                        <legend class="fill-head" data-lineup-legend></legend>
                        <ol class="act-rows" data-acts></ol>
                        <div class="fill-add">
                            <button type="button" class="add-link" data-add-act>${icon("M10 4v12M4 10h12")}<span></span></button>
                            <button type="button" class="link hidden" data-find></button>
                        </div>
                    </fieldset>

                    ${f("Notes", `<textarea name="notes" rows="2" maxlength="4000" class="input" placeholder="What you'll want to remember">${v(row?.notes)}</textarea>`, { cls: "fill-notes" })}

                    <details class="fill-extras" ${row?.posterUrl || row?.name ? "open" : ""}>
                        <summary>Poster, logo and another name</summary>
                        <div class="extra" data-poster-drop>
                            <div data-poster-slot class="poster-slot"></div>
                            <div class="extra-tools">
                                <h4>Poster</h4>
                                <p class="cover-status" data-poster-status role="status"></p>
                                <label class="btn btn-small cover-attach">Choose a picture<input type="file" accept="image/*" class="sr-only" data-poster-file></label>
                                <div class="cover-link"><input type="url" class="input" data-poster-url placeholder="Or paste its link" aria-label="Link to a picture"><button type="button" class="btn btn-small" data-poster-fetch>Get</button></div>
                                <button type="button" class="btn btn-small hidden" data-poster-remove>Remove the poster</button>
                                <button type="button" class="btn btn-small hidden" data-poster-undo>Undo</button>
                            </div>
                        </div>
                        <div class="extra hidden" data-logo-drop>
                            <div data-logo-slot class="logo-slot"></div>
                            <div class="extra-tools">
                                <h4 data-logo-head></h4>
                                <p class="cover-status" data-logo-status role="status"></p>
                                <label class="btn btn-small cover-attach">Choose a logo<input type="file" accept="image/*" class="sr-only" data-logo-file></label>
                                <div class="cover-link"><input type="url" class="input" data-logo-url placeholder="Or paste its link" aria-label="Link to a logo"><button type="button" class="btn btn-small" data-logo-fetch>Get</button></div>
                                <button type="button" class="btn btn-small hidden" data-logo-remove>Remove the logo</button>
                                <button type="button" class="btn btn-small hidden" data-logo-undo>Undo</button>
                            </div>
                        </div>
                        ${f("Call it something else", input("name", row?.name, `maxlength="300" placeholder="Empty: the band's or festival's name"`))}
                    </details>
                </div>

                <aside class="fill-stub">
                    <div class="fill-stub-in">
                        <div class="fill-night only-past">
                            <label class="label" for="cf-${uid}-rating" data-night></label>
                            <span class="night-figure"><input name="rating" id="cf-${uid}-rating" class="input" type="number" min="0" max="11" step="0.5" value="${v(row?.rating)}" placeholder="?"><small>/10</small></span>
                            <span class="picks" data-night-picks></span>
                        </div>
                        <div><span class="label">${ahead ? "Going with" : "Who with"}</span><div data-companions data-label="Add who you went with"></div></div>
                        ${f("Ticket price", `<div class="price-ask"><input name="ticketPrice" type="number" min="0" step="0.01" class="input" value="${v(row?.ticketPrice)}" placeholder="0.00"><select name="currency" class="input" aria-label="Currency">${[...new Set([currency, ...CURRENCIES])].map((c) => `<option ${c === currency ? "selected" : ""}>${c}</option>`).join("")}</select></div>`)}
                        <div class="fill-actions">
                            <button type="submit" class="btn btn-primary">${isNew ? "Add concert" : "Save changes"}</button>
                            <button type="button" data-cancel class="btn">Cancel</button>
                            ${pageLink ? `<a href="${esc(pageLink)}" class="link" title="Open this form on its own page">Open as page</a>` : ""}
                        </div>
                    </div>
                </aside>
            </form>`;

        const d = {
            root: container,
            $: (sel) => container.querySelector(sel),
            $$: (sel) => [...container.querySelectorAll(sel)],
            error(msg) {
                const el = container.querySelector("[data-error]");
                el.textContent = msg || "";
                el.classList.toggle("hidden", !msg);
                if (msg) el.scrollIntoView({ block: "nearest" });
            },
        };
        d.error("");
        const form = d.$("form");
        form.querySelectorAll("[data-date]").forEach(DatePicker.attach);
        pickRater(d.$("[data-night-picks]"), form.rating);
        const companions = chipInput(d.$("[data-companions]"), row?.companions ?? [], unique(all.flatMap((r) => r.companions)), `companions-${uid}`, "Add a name");
        const isFestival = () => form.kind.value === "Festival";
        const poster = pictureField(d, {
            key: "poster",
            saved: () => row?.posterUrl ?? null,
            read: asPoster,
            words: { alt: "The poster", fresh: "Your new poster: it's kept when you save.", own: "Your own poster.", stand: "The headliner's photo stands in until you add one.", none: "The poster, or a photo of your ticket." },
            paste: true,
            onTake: () => (d.$(".fill-extras").open = true),
        });
        // The logo is the tour's or the festival's, so every concert of it has it: the one the name in the box has now
        const eventKind = () => (isFestival() ? "festival" : "tour");
        const eventNow = () => [row, ...all].map((r) => r?.[eventKind()]).find((e) => e && same(e.name, form[eventKind()].value)) ?? null;
        const logo = pictureField(d, {
            key: "logo",
            saved: () => eventNow()?.logoUrl ?? null,
            read: asLogo,
            words: { alt: "The logo", fresh: "The new logo: it's kept when you save.", get own() { return isFestival() ? "Shown on every year of this festival." : "Shown on every concert of this tour."; }, stand: "", none: "A see-through PNG looks best. Some are found by themselves after you save." },
        });

        // ---------- who played: one row a band, in the order they're listed ----------

        const actRows = d.$("[data-acts]");
        const acts = () => [...actRows.children].map((li) => li.act);
        const named = () => acts().filter((a) => a.name);
        const leadAct = () => named().find((a) => a.role === "Headliner") ?? named()[0];
        const knownBand = (name) => bands.find((b) => same(b.name, name));
        const bandItems = (q) => matching(bands, q, (b) => b.name).map((b) => ({ label: b.name, image: b.photoUrl ?? "", band: b }));
        const moreBands = async (q) => (await api("GET", `/api/lookup/bands?q=${encodeURIComponent(q)}`)).map((b) => ({ label: b.name, image: b.thumbUrl ?? "", thumb: b.thumbUrl }));

        function addAct(a = {}, { focus = false } = {}) {
            const li = document.createElement("li");
            li.className = "act-row";
            li.innerHTML = `
                <span class="act-photo" data-photo></span>
                <input class="input act-band" data-a="band" maxlength="200" value="${v(a.band?.name ?? a.name)}" placeholder="Band or artist" aria-label="Band or artist">
                <button type="button" class="act-role" data-role></button>
                <span class="act-days only-days" role="group" aria-label="Which day"></span>
                <span class="act-rate only-past"><span class="picks" data-picks></span><input class="input" data-a="rating" type="number" min="0" max="11" step="0.5" value="${v(a.rating)}" placeholder="?" aria-label="Your rating out of 10"></span>
                <span class="act-tools">
                    <button type="button" class="tool" data-note title="A note on their set" aria-label="A note on their set">${icon("M4 15.5V13L13 4l2.5 2.5-9 9H4Z")}</button>
                    <button type="button" class="tool" data-up title="Move up" aria-label="Move up">${icon("m5 12 5-5 5 5")}</button>
                    <button type="button" class="tool" data-down title="Move down" aria-label="Move down">${icon("m5 8 5 5 5-5")}</button>
                    <button type="button" class="tool" data-remove title="Take off the line-up" aria-label="Take off the line-up">${icon("m5 5 10 10M15 5 5 15")}</button>
                </span>
                <input class="input act-note${a.notes ? "" : " hidden"}" data-a="notes" maxlength="2000" value="${v(a.notes)}" placeholder="Anything about their set" aria-label="Notes on their set">`;
            const $a = (k) => li.querySelector(`[data-a="${k}"]`);
            const roleButton = li.querySelector("[data-role]"), dayBox = li.querySelector(".act-days");
            let ids = { id: a.id ?? null, bandId: a.band?.id ?? null, for: a.band?.name ?? a.name ?? "", musicBrainzId: a.musicBrainzId ?? null, setlistFmId: a.setlistFmId ?? null, setlistFmUrl: a.setlistFmUrl ?? null };
            let thumb = a.thumb ? { for: a.name, url: a.thumb } : null, role = a.role ?? "Opener", onDay = a.day ?? "";
            const photo = () => {
                const name = $a("band").value;
                const url = knownBand(name)?.photoUrl ?? (thumb && same(thumb.for, name) ? thumb.url : null);
                li.querySelector("[data-photo]").innerHTML = url ? `<img src="${esc(url)}" alt="">` : name.trim() ? `<span aria-hidden="true">${esc(Gigs.initials(name.trim()))}</span>` : "";
            };
            li.act = {
                li,
                found: !!a.found, // setlist.fm put it here: picking another night takes it off again
                get name() { return $a("band").value.trim(); },
                set name(n) {
                    $a("band").value = n;
                    photo();
                },
                get role() { return role; },
                set role(r) {
                    role = r;
                    const top = r === "Headliner";
                    li.classList.toggle("is-top", top);
                    roleButton.textContent = r;
                    roleButton.title = top ? "Make them an opener" : "Make them a headliner";
                },
                get photo() { return li.querySelector("[data-photo] img")?.src ?? null; },
                set thumb(url) {
                    thumb = url ? { for: this.name, url } : null;
                    photo();
                },
                get rated() { return $a("rating").value !== "" || $a("notes").value !== ""; },
                take(more) {
                    ids = { ...ids, ...more, for: this.name };
                },
                days(options) {
                    dayBox.innerHTML = options.map((o) => `<button type="button" data-day="${o}" aria-pressed="${o === onDay}">${esc(Gigs.weekday(o).slice(0, 3))} ${Number(o.slice(8))}</button>`).join("");
                },
                // null for a row left empty. Another band in the box is another band: the old one's ids go
                value(past, days) {
                    const name = this.name;
                    if (!name) return null;
                    const keep = same(name, ids.for);
                    return {
                        id: keep ? ids.id : null,
                        bandId: keep && ids.bandId ? ids.bandId : knownBand(name)?.id ?? null,
                        band: name,
                        audioDbId: null,
                        musicBrainzId: keep ? ids.musicBrainzId : null,
                        role,
                        day: days.includes(onDay) ? onDay : null,
                        rating: past ? numOrNull($a("rating").value) : null,
                        notes: text($a("notes").value),
                        setlistFmId: keep ? ids.setlistFmId : null,
                        setlistFmUrl: keep ? ids.setlistFmUrl : null,
                    };
                },
            };
            li.act.role = role;
            actRows.append(li);
            const box = $a("band");
            box.addEventListener("input", photo);
            combo(box, {
                own: bandItems,
                more: moreBands,
                onPick(item) {
                    li.act.thumb = item.thumb;
                    refreshShape();
                },
            });
            // Enter goes on to the next band, for typing in a whole bill
            box.addEventListener("entered", () => {
                if (!li.act.name) return;
                const next = li.nextElementSibling;
                if (next) next.querySelector('[data-a="band"]').focus();
                else addAct({ role: "Opener", day: onDay }, { focus: true });
                refreshShape();
            });
            pickRater(li.querySelector("[data-picks]"), $a("rating"));
            roleButton.onclick = () => {
                li.act.role = role === "Headliner" ? "Opener" : "Headliner";
                refreshShape();
            };
            dayBox.onclick = (e) => {
                const b = e.target.closest("[data-day]");
                if (!b) return;
                onDay = onDay === b.dataset.day ? "" : b.dataset.day;
                dayBox.querySelectorAll("[data-day]").forEach((x) => x.setAttribute("aria-pressed", String(x.dataset.day === onDay)));
            };
            li.querySelector("[data-note]").onclick = () => {
                $a("notes").classList.remove("hidden");
                $a("notes").focus();
            };
            const move = (to, before) => {
                if (!to) return;
                actRows.insertBefore(before ? li : to, before ? to : li);
                refreshShape();
            };
            li.querySelector("[data-up]").onclick = () => move(li.previousElementSibling, true);
            li.querySelector("[data-down]").onclick = () => move(li.nextElementSibling, false);
            li.querySelector("[data-remove]").onclick = () => {
                const next = li.nextElementSibling ?? li.previousElementSibling;
                li.remove();
                if (!actRows.children.length) addAct({ role: "Headliner" });
                (next ?? actRows.firstElementChild)?.querySelector('[data-a="band"]')?.focus();
                refreshShape();
            };
            photo();
            if (focus) box.focus();
            return li.act;
        }
        d.$("[data-add-act]").onclick = () => {
            addAct({ role: "Opener" }, { focus: true });
            refreshShape();
        };
        // a photo for the bands the site doesn't have yet, one after the other
        async function findPhotos() {
            for (const a of named().filter((x) => !x.photo)) {
                const name = a.name, hit = await moreBands(name).then((l) => l.find((x) => same(x.label, name)), () => null);
                if (hit?.thumb && a.name === name) a.thumb = hit.thumb;
            }
            refreshShape();
        }

        // ---------- when, and what that changes in the form ----------

        const day = (name) => DatePicker.iso(form[name]);
        let yearOnly = !!row && !row.date;
        const isPast = () => {
            const date = yearOnly ? null : day("date");
            if (date) return (day("endDate") && isFestival() ? day("endDate") : date) < Gigs.today();
            return yearOnly && form.year.value ? Number(form.year.value) <= new Date().getFullYear() : !ahead;
        };
        function festivalDays() {
            const from = day("date"), to = day("endDate");
            if (yearOnly || !isFestival() || !from || !to || to <= from) return [];
            const days = [], [y, m, dd] = from.split("-").map(Number);
            for (let i = 0; i < 32; i++) {
                const iso = Gigs.isoOf(new Date(y, m - 1, dd + i));
                days.push(iso);
                if (iso >= to) break;
            }
            return days;
        }
        d.$("[data-year-only]").onclick = () => {
            yearOnly = !yearOnly;
            refreshShape();
            (yearOnly ? form.year : form.date).focus();
        };

        // ---------- the ticket as it'll look: the band's picture, and the logo or the name ----------

        const longClass = (name) => (name.length > 26 ? "is-very-long" : name.length > 13 ? "is-long" : "");
        let drawn = {};
        function redrawTicket() {
            const asking = !d.$("[data-ask]").classList.contains("hidden");
            if (asking) fit(askBand, 20);
            else acts().forEach((a) => fit(a.li.querySelector('[data-a="band"]'), 15));
            const lead = asking ? askLead() : leadAct() && { name: leadAct().name, photo: leadAct().photo };
            const band = lead && knownBand(lead.name);
            const wide = band?.artUrl, src = wide ?? band?.photoUrl ?? lead?.photo;
            const art = src ? `<img src="${esc(src)}" alt="" draggable="false">` : "";
            if (art !== drawn.art) {
                const el = d.$("[data-art]");
                el.className = `ticket-art${!src ? " is-empty" : wide ? "" : " is-portrait"}`;
                el.innerHTML = drawn.art = art;
            }
            const heads = named().filter((a) => a.role === "Headliner").map((a) => a.name);
            const own = text(form.name.value), event = text(form[eventKind()].value);
            const mark = own ? { name: own }
                : isFestival() ? event && { name: event, logoUrl: eventNow()?.logoUrl }
                : heads.length === 1 ? { name: heads[0], logoUrl: knownBand(heads[0])?.logoUrl }
                : heads.length ? { name: Gigs.listText(heads) } : leadAct() && { name: leadAct().name };
            const title = mark ? Gigs.logo(mark) || esc(mark.name) : isNew ? "Your ticket" : "";
            if (title !== drawn.title) {
                const el = d.$("[data-mark]");
                el.className = `modal-title${mark?.logoUrl ? " has-logo" : ""}${mark ? "" : " is-blank"} ${longClass(mark?.name ?? "")}`;
                el.innerHTML = drawn.title = title;
            }
            const tour = isFestival() || !event ? "" : Gigs.logo({ name: event, logoUrl: eventNow()?.logoUrl });
            if (tour !== drawn.tour) {
                const el = d.$("[data-tour-mark]");
                el.className = `modal-tour${tour ? " has-logo" : " hidden"}`;
                el.innerHTML = drawn.tour = tour;
            }
            // the headliner's photo is the cover until there's a poster
            if (leadAct()?.photo !== drawn.stand) poster.standIn((drawn.stand = leadAct()?.photo));
        }

        let shape = "", eventShown = eventNow()?.id;
        function refreshShape() {
            const festival = isFestival(), days = festivalDays();
            form.classList.toggle("is-festival", festival);
            form.classList.toggle("is-year-only", yearOnly);
            form.classList.toggle("is-ahead", !isPast()); // nothing to rate yet
            form.classList.toggle("has-days", days.length > 0);
            d.$("[data-year-only]").textContent = yearOnly ? "I know the date" : "Only know the year?";
            d.$("[data-lineup-legend]").textContent = festival ? (isPast() ? "Who you saw" : "Who's playing") : "Line-up";
            d.$("[data-add-act] span").textContent = festival ? "Add a band" : "Add an opener";
            d.$("[data-night]").textContent = festival ? "The whole festival" : "The whole night";
            d.$("[data-logo-head]").textContent = festival ? "The festival's logo" : "The tour's logo";
            d.$("[data-logo-drop]").classList.toggle("hidden", !text(form[eventKind()].value));
            if (eventNow()?.id !== eventShown) {
                eventShown = eventNow()?.id;
                logo.moved();
            }
            const next = `${days.join()}|${actRows.children.length}`;
            if (next !== shape) acts().forEach((a) => a.days(days));
            shape = next;
            showFind();
            redrawTicket();
        }
        for (const ev of ["input", "change"]) form.addEventListener(ev, refreshShape);

        // ---------- where ----------

        const venueFields = ["street", "city", "postcode", "country"];
        const PLACE = ["region", "countryCode", "latitude", "longitude", "website", "capacity", "osmType", "osmId", "wikidataId"];
        let venue = { id: null, name: "", place: {} }; // what the name in the box stands for: one of the site's, or a place looked up
        const holds = (a, b) => a.toLowerCase().includes(b.toLowerCase());
        // setlist.fm says "Motorpoint Arena", in Nottingham, for the site's "Motorpoint Arena Nottingham"
        const knownVenue = (name, city) =>
            venues.find((x) => same(x.name, name) && (!city || same(x.city, city)))
            ?? (city && venues.find((x) => same(x.city, city) && (holds(x.name, name) || holds(name, x.name)))) ?? null;
        function showVenue() {
            const known = venue.id ? venues.find((x) => x.id === venue.id) ?? row?.venue : null;
            const line = d.$("[data-venue-line]"), fields = d.$("[data-venue-fields]");
            const name = form.venue.value.trim();
            if (known || !name) fields.classList.add("hidden");
            const typing = !fields.classList.contains("hidden");
            const address = Gigs.address(known ?? Object.fromEntries(venueFields.map((k) => [k, form[k].value.trim()])));
            line.innerHTML = !name || typing ? ""
                : known ? esc(address || "No address yet. You can add it on the Venues page.")
                : `${address ? `${esc(address)} ` : ""}<button type="button" class="link" data-look>${address ? "Not that one?" : "Look up the address"}</button> <button type="button" class="link" data-type>${address ? "Change it" : "Type it in"}</button>`;
            line.querySelector("[data-look]")?.addEventListener("click", () => lookUpVenue());
            line.querySelector("[data-type]")?.addEventListener("click", () => {
                fields.classList.remove("hidden");
                showVenue();
                form.street.focus();
            });
        }
        function useVenue(x) {
            venue = { id: x.id ?? null, name: x.name, place: x.id ? {} : Object.fromEntries(PLACE.map((k) => [k, x[k] ?? null])) };
            form.venue.value = x.name;
            for (const k of venueFields) form[k].value = x[k] ?? "";
            d.$("[data-venue-results]").classList.add("hidden");
            showVenue();
        }
        form.venue.addEventListener("input", () => {
            if (!same(form.venue.value, venue.name)) {
                const known = venues.filter((x) => same(x.name, form.venue.value));
                venue = known.length === 1 ? { id: known[0].id, name: known[0].name, place: {} } : { id: null, name: form.venue.value, place: {} };
            }
            showVenue();
        });
        combo(form.venue, {
            own: (q) => matching(venues, q, (x) => x.name).map((x) => ({ label: x.name, hint: x.city ?? "", venue: x })),
            onPick: (item) => useVenue(item.venue),
        });
        form.venue.addEventListener("entered", () => !venue.id && lookUpVenue());

        // OpenStreetMap, only when asked: it doesn't allow a search on every key
        // quietly: only an exact match is used by itself. settled: there's an address already, so don't ask which it is
        async function lookUpVenue({ quietly = false, settled = false } = {}) {
            const name = form.venue.value.trim();
            if (!name) return form.venue.focus();
            const box = d.$("[data-venue-results]");
            box.classList.toggle("hidden", settled);
            box.innerHTML = `<p class="fill-small pulse">Looking up its address…</p>`;
            const city = form.city.value.trim();
            const mine = () => same(form.venue.value, name) && !venue.id; // it's still about this place
            try {
                const found = await api("GET", `/api/lookup/venues?q=${encodeURIComponent([name, name.toLowerCase().includes(city.toLowerCase()) ? "" : city].filter(Boolean).join(", "))}`);
                if (!mine()) return box.classList.add("hidden");
                // the show's own venue, found by its name: no need to ask
                const exact = quietly && found.filter((x) => same(x.name, name) && (!city || same(x.city, city)));
                if (exact?.length === 1) return useVenue(exact[0]);
                if (quietly && (settled || !found.length)) return box.classList.add("hidden");
                box.innerHTML = found.length
                    ? `<p class="fill-small">Which of these is it?</p><ul class="pick-list">${found.slice(0, 5).map((x, i) => `<li><button type="button" data-i="${i}"><strong>${esc(x.name)}</strong><span>${esc([Gigs.address(x), x.capacity ? `holds ${x.capacity.toLocaleString("en-GB")}` : ""].filter(Boolean).join(", "))}</span></button></li>`).join("")}</ul>`
                    : `<p class="fill-small">Nothing by that name on the map. Add the city to it, or type the address in.</p>`;
                box.querySelectorAll("[data-i]").forEach((b) => (b.onclick = () => useVenue(found[Number(b.dataset.i)])));
            } catch (e) {
                box.innerHTML = `<p class="fill-small status-bad">${esc(e.message)}</p>`;
            }
        }
        function venueValue() {
            const name = form.venue.value.trim();
            if (!name) return null;
            if (venue.id) return { id: venue.id };
            return { id: null, name, ...Object.fromEntries(venueFields.map((k) => [k, text(form[k].value)])), ...Object.fromEntries(PLACE.map((k) => [k, venue.place[k] ?? null])) };
        }

        // ---------- tour and festival ----------

        const tours = unique(all.map((r) => r.tour?.name)), festivals = unique(all.map((r) => r.festival?.name));
        combo(form.tour, { own: (q) => matching(tours, q).map((label) => ({ label })), onPick: () => tourHint("") });
        combo(form.festival, { own: (q) => matching(festivals, q).map((label) => ({ label })) });
        const setTour = (name) => {
            // the site's own spelling of it, so it's the same tour and keeps its logo ("A Work Of Art", not "… Tour 2025")
            const plain = (s) => s.toLowerCase().replace(/\b(the|world|tour|\d{4})\b/g, "").replace(/[^\p{L}\p{N}]+/gu, " ").trim();
            form.tour.value = tours.find((t) => same(t, name)) ?? (plain(name) && tours.find((t) => plain(t) === plain(name))) ?? name;
            tourHint("");
        };
        function tourHint(html) {
            const el = d.$("[data-tour-hint]");
            el.innerHTML = html;
            el.classList.toggle("hidden", !html);
        }
        form.tour.addEventListener("input", () => tourHint(""));
        // setlist.fm doesn't name every night's tour. The shows around it may say; a one-off isn't on the tour, so it's only offered
        async function askTour(band, date) {
            const found = await api("GET", `/api/lookup/tour?band=${encodeURIComponent(band)}&date=${date}`).catch(() => null);
            if (form.tour.value.trim() || day("date") !== date) return;
            if (!found?.tour) return tourHint("setlist.fm has no tour name for this one.");
            tourHint(`setlist.fm doesn't say. The shows around it were on ${esc(found.tour)}. <button type="button" class="link" data-use-tour>Use that</button>`);
            d.$("[data-use-tour]").onclick = () => {
                setTour(found.tour);
                refreshShape();
            };
        }

        // ---------- "Who did you see?": the band's shows, and the one you pick fills in the ticket ----------

        const ask = d.$("[data-ask]"), askBand = d.$("[data-ask-band]"), results = d.$("[data-ask-results]");
        const askYear = d.$("[data-ask-year]"), askCity = d.$("[data-ask-city]");
        let shows = [], similar = [], typedName = null, asked = 0, place = home?.code ?? "", askThumb = null;
        const askLead = () => (askBand.value.trim() ? { name: askBand.value.trim(), photo: askThumb && same(askThumb.for, askBand.value) ? askThumb.url : null } : null);
        // what's been played is on setlist.fm, and what's coming up on Ticketmaster; each needs the site to have its key
        const PLAYED = { name: "setlist.fm", site: "https://www.setlist.fm/", path: "shows", more: "Show earlier ones", on: false };
        const COMING = { name: "Ticketmaster", site: "https://www.ticketmaster.co.uk/", path: "upcoming", on: false };
        const sourceNow = () => (isPast() ? PLAYED : COMING);
        let source = sourceNow();
        function showFind() {
            const el = d.$("[data-find]"), from = sourceNow();
            el.textContent = isNew ? `Look for the night on ${from.name}` : `Fill it in from ${from.name}`;
            el.classList.toggle("hidden", !from.on || !d.$("[data-from]").classList.contains("hidden"));
        }
        Promise.all([Gigs.setlistsOn(), Gigs.comingUpOn()]).then(([played, coming]) => {
            PLAYED.on = played;
            COMING.on = coming;
            showFind();
            if (ask.classList.contains("hidden")) return;
            if (source === PLAYED && !played) byHand();
            else askFirst();
        });

        function showAsk(on) {
            if (on) {
                source = sourceNow();
                d.$("[data-ask-question]").textContent = source === PLAYED ? "Who did you see?" : "Who are you going to see?";
            }
            ask.classList.toggle("hidden", !on);
            form.classList.toggle("hidden", on);
            container.classList.toggle("is-asking", on);
            redrawTicket();
            container.closest(".panel, .modal-scroll")?.scrollTo?.({ top: 0 });
            if (on) askBand.focus({ preventScroll: true });
        }
        const askWhy = (words, button) => {
            d.$("[data-ask-why]").textContent = words;
            d.$("[data-by-hand]").textContent = button;
        };
        function askFirst() {
            d.$("[data-ask-go]").textContent = source.on ? "Find" : "Next";
            if (!isNew) askWhy("", "Back to the form");
            else if (source.on) askWhy("Next, you pick the night from their shows, or", "fill it in yourself");
            else askWhy("", "Fill it in yourself");
        }

        combo(askBand, {
            own: bandItems,
            more: moreBands,
            onPick(item) {
                askThumb = item.thumb ? { for: item.label, url: item.thumb } : null;
                chosenBand();
            },
        });
        askBand.addEventListener("input", () => {
            fit(askBand, 20);
            asked++; // somebody else, then: the last one's shows go, and so does an answer still on its way
            d.$("[data-ask-found]").classList.add("hidden");
            askFirst();
        });
        askBand.addEventListener("entered", () => askBand.value.trim() && chosenBand());
        d.$("[data-ask-go]").onclick = () => (askBand.value.trim() ? chosenBand() : askBand.focus());
        // the list of bands closes when the box is left, and what's under it moves up: not before the click has landed
        ask.addEventListener("mousedown", (e) => e.target.closest("button") && e.preventDefault());
        async function chosenBand(insteadOf = null) {
            const name = askBand.value.trim();
            typedName = insteadOf;
            askBand.blur();
            redrawTicket();
            if (!askLead().photo && !knownBand(name)?.photoUrl)
                moreBands(name).then((l) => l.find((x) => same(x.label, name)), () => null).then((hit) => {
                    if (!hit?.thumb) return;
                    askThumb = { for: name, url: hit.thumb };
                    redrawTicket();
                });
            if (!source.on) return byHand();
            similar = [];
            askYear.value = askCity.value = "";
            setPlace(home?.code ?? "");
            findShows();
        }
        function setPlace(code) {
            place = code;
            d.$$("[data-place]").forEach((b) => b.setAttribute("aria-pressed", String(b.dataset.place === code)));
        }
        d.$$("[data-place]").forEach((b) => (b.onclick = () => {
            setPlace(b.dataset.place);
            findShows();
        }));
        let narrowing = null;
        for (const el of [askYear, askCity]) el.addEventListener("input", () => {
            clearTimeout(narrowing);
            if (el === askYear && askYear.value && !/^\d{4}$/.test(askYear.value)) return; // still typing it
            narrowing = setTimeout(findShows, 450);
        });

        async function findShows(page = 1) {
            const band = askBand.value.trim(), mine = ++asked;
            if (!band) return;
            d.$("[data-ask-found]").classList.remove("hidden");
            container.classList.add("has-found");
            if (page === 1) results.innerHTML = `<p class="muted pulse">Looking for their shows…</p>`;
            const params = new URLSearchParams({ band, page: String(page) });
            if (place) params.set("country", place);
            if (askYear.value) params.set("year", askYear.value);
            if (askCity.value.trim()) params.set("city", askCity.value.trim());
            try {
                const found = await api("GET", `/api/lookup/${source.path}?${params}`);
                if (mine !== asked) return;
                shows = page === 1 ? found?.shows ?? [] : [...shows, ...found.shows];
                similar = unique([...similar, ...(found?.similar ?? [])]);
                for (const s of shows) s.from ??= source;
                if (!shows.length && place && !askYear.value && !askCity.value) {
                    setPlace(""); // nothing there: everywhere, then
                    return findShows();
                }
                // nobody by exactly that name, and only one that's close: theirs, without asking (once: they may have none either)
                if (!shows.length && similar.length === 1 && !typedName && !askYear.value && !askCity.value) {
                    askBand.value = similar[0];
                    return chosenBand(band);
                }
                drawShows(!!found?.more, page);
            } catch (e) {
                if (mine === asked) results.innerHTML = `<p class="status-bad">${esc(e.message)}</p>`;
            }
        }
        const OTHER_NIGHT = `<li class="show-other"><button type="button" data-fill><span class="show-date">${icon("M10 4v12M4 10h12")}</span><span class="show-where"><strong>My night isn't here</strong> <span>Fill in the date and venue yourself</span></span></button></li>`;
        const seenAlready = (s) => all.find((r) => r !== row && r.acts.some((a) => same(a.band.name, s.band) && (a.day ?? r.date) === s.date));
        function drawShows(more, page) {
            askWhy("", isNew ? "" : "Back to the form");
            if (!shows.length) return drawNothing();
            const today = Gigs.today();
            let year = null;
            results.innerHTML = `${typedName ? `<p>${source.name} has “${esc(typedName)}” as this:</p>` : ""}<ul class="show-list">${shows.map((s, i) => {
                const head = s.date.slice(0, 4) !== year ? `<li class="show-year">${(year = s.date.slice(0, 4))}</li>` : "";
                const mine = seenAlready(s), note = mine ? "In your diary" : s.festival ?? s.tour ?? (source === PLAYED && s.date >= today ? "Coming up" : "");
                return `${head}<li><button type="button" data-i="${i}"${mine ? ' class="is-mine"' : ""}><span class="show-date">${esc(Gigs.shortDate(s.date).replace(/ \d{4}$/, ""))}</span><span class="show-where"><strong>${esc(s.venue ?? "Venue not known")}</strong> <span>${esc([s.city, place ? "" : s.country].filter(Boolean).join(", "))}</span></span><span class="show-tour">${esc(note)}</span></button></li>`;
            }).join("")}${isNew ? OTHER_NIGHT : ""}</ul>${more ? `<button type="button" class="link" data-more>${source.more}</button>` : ""}<p class="setlist-credit">From <a class="link" href="${source.site}" target="_blank" rel="noopener">${source.name}</a></p>`;
            results.querySelectorAll("[data-i]").forEach((b) => (b.onclick = () => useShow(shows[Number(b.dataset.i)])));
            results.querySelector("[data-fill]")?.addEventListener("click", byHand);
            results.querySelector("[data-more]")?.addEventListener("click", (e) => {
                e.target.textContent = "Looking…";
                findShows(page + 1);
            });
        }

        // not under that name, or not at all: plenty of nights aren't on there, so typing it in is the way on
        function drawNothing() {
            const narrowed = askYear.value || askCity.value || place;
            askWhy("", isNew ? "" : "Back to the form");
            results.innerHTML = `
                <p>${source.name} has nothing ${source === COMING ? "on sale " : ""}for ${esc(askBand.value.trim())}${narrowed ? " there or then" : source === COMING ? " right now" : ""}.${similar.length ? " Did you mean:" : narrowed ? " Try Everywhere, or another year." : ""}</p>
                ${similar.length ? `<ul class="ask-similar">${similar.map((name) => `<li><button type="button" class="link" data-similar="${esc(name)}">${esc(name)}</button></li>`).join("")}</ul>` : ""}
                ${isNew ? `<ul class="show-list">${OTHER_NIGHT.replace("My night isn't here", "Add it anyway")}</ul>` : ""}`;
            results.querySelector("[data-fill]")?.addEventListener("click", byHand);
            results.querySelectorAll("[data-similar]").forEach((b) => (b.onclick = () => {
                askBand.value = b.dataset.similar;
                chosenBand();
            }));
        }

        // the ticket, with whoever was typed already on it
        function byHand() {
            const band = askLead();
            askBand.blur();
            if (band && isNew) {
                const first = acts().find((a) => a.role === "Headliner") ?? acts()[0];
                if (!first.name || first.fromAsk) {
                    first.name = band.name;
                    first.thumb = band.photo;
                    first.fromAsk = true;
                }
                findPhotos();
            }
            fromLine("");
            showAsk(false);
            refreshShape();
            if (isNew) (leadAct() ? form.date : actRows.querySelector('[data-a="band"]')).focus({ preventScroll: true });
        }
        d.$("[data-by-hand]").onclick = byHand;
        d.$("[data-find]").onclick = () => {
            askBand.value = leadAct()?.name ?? askBand.value;
            showAsk(true);
            if (!askBand.value.trim()) return;
            const date = day("date");
            askYear.value = date?.slice(0, 4) ?? form.year.value;
            setPlace("");
            findShows();
        };

        const setDate = (name, iso) => {
            const [y, m, dd] = iso.split("-");
            form[name].value = `${dd}/${m}/${y}`;
            form[name].dispatchEvent(new Event("change", { bubbles: true }));
        };
        function fromLine(words) {
            const el = d.$("[data-from]");
            el.innerHTML = words ? `${words} <button type="button" class="link" data-again>Pick another night</button>` : "";
            el.classList.toggle("hidden", !words);
            showFind();
            el.querySelector("[data-again]")?.addEventListener("click", () => showAsk(true));
        }

        const setKind = (kind) => form.querySelector(`input[name="kind"][value="${kind}"]`).click();

        let filled = 0;
        async function useShow(s) {
            const mine = ++filled;
            d.error("");
            // whoever the last night picked brought along, unless you've said something about them
            acts().filter((a) => a.found && !a.rated).forEach((a) => a.li.remove());
            acts().filter((a) => !a.name).forEach((a) => a.li.remove());
            const inList = (name) => acts().find((a) => same(a.name, name));
            const put = (o, role) => {
                const was = inList(o.band), act = was ?? addAct({ name: knownBand(o.band)?.name ?? o.band, role, found: true, thumb: askThumb && same(askThumb.for, o.band) ? askThumb.url : null });
                if (o.setlistId) act.take({ musicBrainzId: o.musicBrainzId, setlistFmId: o.setlistId, setlistFmUrl: o.url });
                return { act, added: !was };
            };
            const coming = s.from === COMING;
            // Ticketmaster gives everyone at once, the headliner first
            const lead = coming ? s.lineUp.map((band, i) => put({ band }, i ? "Opener" : "Headliner").act)[0] : put(s, "Headliner").act;
            yearOnly = false;
            setDate("date", s.date);
            if (coming && isNew) setKind(s.festival ? "Festival" : "Concert");
            if (s.endDate) setDate("endDate", s.endDate);
            form.tour.value = "";
            tourHint("");
            if (s.tour) setTour(s.tour);
            if (s.festival) form.festival.value = festivals.find((f) => same(f, s.festival)) ?? s.festival;
            const known = knownVenue(s.venue, s.city);
            if (known) useVenue(known);
            else if (s.venue) {
                useVenue({ name: s.venue, street: s.street, city: s.city, postcode: s.postcode, country: s.country, countryCode: s.countryCode, latitude: s.latitude, longitude: s.longitude });
                lookUpVenue({ quietly: true, settled: !!s.street });
            }
            showAsk(false);
            refreshShape();
            if (coming) {
                fromLine(s.lineUp.length > 1 ? "From Ticketmaster. Take off anyone you won't see." : `From Ticketmaster. It doesn't list ${s.festival ? "the other bands" : "any support"}, so add them when you know.`);
                if (!s.tour && !s.festival) tourHint("Ticketmaster doesn't name a tour for this one.");
                return findPhotos();
            }
            fromLine("Looking for who else played…");
            try {
                const others = ((await api("GET", `/api/lookup/same-night?venueId=${encodeURIComponent(s.venueId)}&date=${s.date}`)) ?? []).filter((o) => !same(o.band, s.band) && !same(o.band, "Various Artists"));
                if (mine !== filled) return;
                const added = others.map((o) => ({ o, ...put(o, "Opener") }));
                // you may have asked for an opener: whoever played far longer was the headliner, and it was their tour.
                // Not with a whole day's bands, where the longest set says little
                const longest = added.filter((x) => x.added).sort((a, b) => b.o.songs - a.o.songs)[0];
                if (isNew && lead.found && s.songs && others.length <= 6 && longest?.o.songs >= 10 && longest.o.songs > s.songs * 1.3) {
                    longest.act.role = "Headliner";
                    lead.role = "Opener";
                    actRows.prepend(longest.act.li);
                    form.tour.value = "";
                    if (longest.o.tour) setTour(longest.o.tour);
                }
                fromLine(others.length ? "From setlist.fm. Take off anyone you missed." : "From setlist.fm. It doesn't list any openers, so add them if there were some.");
            } catch (e) {
                if (mine === filled) fromLine(`From setlist.fm, but not who else played: ${esc(e.message)}`);
            }
            refreshShape();
            findPhotos();
            if (!form.tour.value && leadAct()) askTour(leadAct().name, s.date);
        }

        // ---------- what it opens with ----------

        if (row) row.acts.forEach((a) => addAct(a));
        else {
            addAct({ role: "Headliner" });
            addAct({ role: "Opener" });
        }
        if (row?.venue) useVenue(row.venue);
        showAsk(isNew);
        askFirst();
        refreshShape();

        // ---------- saving ----------

        function body() {
            const past = isPast(), festival = isFestival(), days = festivalDays(), date = yearOnly ? null : day("date");
            return {
                kind: form.kind.value,
                name: text(form.name.value),
                year: date ? null : numOrNull(form.year.value),
                date: date ?? null,
                endDate: festival && date ? day("endDate") ?? null : null,
                venue: venueValue(),
                tour: festival ? null : text(form.tour.value),
                festival: festival ? text(form.festival.value) : null,
                ticketPrice: numOrNull(form.ticketPrice.value),
                currency: form.currency.value,
                rating: past ? numOrNull(form.rating.value) : null,
                companions: companions.peek(),
                notes: text(form.notes.value),
                acts: acts().map((a) => a.value(past, days)).filter(Boolean),
            };
        }

        d.$("[data-cancel]").onclick = () => onCancel?.();
        let savedRow = row; // once added, trying again after a failed picture changes that concert
        form.onsubmit = (e) => {
            e.preventDefault();
            companions.get();
            const problem = (el, message) => {
                el.focus();
                d.error(message);
            };
            if (!named().length) return problem(actRows.querySelector('[data-a="band"]'), `${isPast() ? "Who played?" : "Who's playing?"} Add at least one band.`);
            if (yearOnly) {
                if (!form.year.value) return problem(form.year, isPast() ? "Which year was it?" : "Which year is it?");
            } else {
                if (day("date") === undefined) return problem(form.date, "That date isn't one. Use dd/mm/yyyy.");
                if (isFestival() && day("endDate") === undefined) return problem(form.endDate, "The last day isn't a date. Use dd/mm/yyyy.");
                if (!day("date")) return problem(form.date, `${isPast() ? "When was it?" : "When is it?"} If you don't know the day, the year is enough: click “Only know the year?”.`);
            }
            const bad = [...form.querySelectorAll('input[type="number"]')].find((i) => !i.validity.valid && i.offsetParent);
            if (bad) return problem(bad, bad.name === "rating" || bad.dataset.a === "rating" ? "Ratings go from 0 to 11, in halves." : "That number doesn't look right.");
            busy(d, form.querySelector("button[type=submit]"), async () => {
                let saved = savedRow ? await api("PUT", `/api/concerts/${savedRow.id}`, body()) : await api("POST", "/api/concerts", body());
                savedRow = saved;
                try {
                    saved = (await poster.save(`/api/concerts/${saved.id}/poster`)) ?? saved;
                } catch (err) {
                    throw new Error(`The concert is saved, but not its poster: ${err.message}`);
                }
                const kind = eventKind(), event = saved[kind];
                try {
                    if (event) saved = { ...saved, [kind]: (await logo.save(`/api/${kind}s/${event.id}/logo`)) ?? event };
                } catch (err) {
                    throw new Error(`The concert is saved, but not the ${kind}'s logo: ${err.message}`);
                }
                markClean();
                poster.dispose();
                logo.dispose();
                await onSaved?.(Gigs.normalise(saved), isNew);
            });
        };

        // anything different from how it opened
        const snapshot = () => JSON.stringify([body(), form.date.value, form.endDate.value, poster.change(), logo.change()]);
        const initial = snapshot();
        let clean = false;
        const markClean = () => (clean = true);
        if (!isNew) {
            container.tabIndex = -1; // into the popup, without marking a field
            container.focus({ preventScroll: true });
        }
        return { isDirty: () => !clean && snapshot() !== initial, markClean };
    }

    window.ConcertForm = { mount, chipInput, combo };
})();
