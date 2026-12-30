// The add/edit form for a concert, shared by the popup form (js/admin.js) and the full page (js/edit-page.js): who
// played and how good they were, when and where, the tour or festival, the ticket and the poster. "Find the show"
// (setlist.fm, when the site has a key) and the venue search (OpenStreetMap) fill it in; every field can be typed too.
// Needs auth.js, gigs.js and datepicker.js.

(function () {
    const { api, busy, esc, CLS } = Auth;

    const numOrNull = (v) => (v === "" || v == null ? null : Number(v));
    const text = (v) => (v ?? "").trim() || null;
    const CURRENCIES = ["GBP", "EUR", "USD", "RON", "CHF", "DKK", "SEK", "NOK", "PLN", "CZK", "HUF", "CAD", "AUD", "JPY"];

    // Chips with a themed suggestion list (a native <datalist> popup can't be styled).
    function chipInput(container, initial, suggestions, listId) {
        const values = [...initial];
        container.className = "input chip-input";
        container.innerHTML = `<ul class="suggest hidden" id="${listId}" role="listbox"></ul>`;
        const list = container.querySelector(".suggest");
        const input = document.createElement("input");
        input.placeholder = "Type and press Enter";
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
    const same = (a, b) => (a ?? "").trim().toLowerCase() === (b ?? "").trim().toLowerCase();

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
    function pictureField(d, { key, saved, read, words, paste = false }) {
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

    // ---------- the form ----------

    /**
     * Renders the form into container.
     *   row        the concert to edit, or null to add one
     *   all        every concert: the bands, venues, tours and people it suggests
     *   list       "upcoming" when a new one is being added from the Upcoming page
     *   onSaved(saved, isNew), onCancel()
     *   pageLink   optional href shown as "Open as page"
     * Returns { isDirty, markClean }.
     */
    function mount(container, row, { all = [], list = "seen", onSaved, onCancel, pageLink } = {}) {
        const isNew = !row;
        const uid = Math.random().toString(36).slice(2, 8);
        // Field: a label tied to the first control in html (by name)
        const f = (label, html, { cls = "", hint = "" } = {}) => {
            const name = html.match(/name="(\w+)"/)?.[1];
            const id = name ? `cf-${uid}-${name}` : "";
            return `<div class="${cls}"><label class="label"${id ? ` for="${id}"` : ""}>${label}</label>${id ? html.replace(`name="${name}"`, `name="${name}" id="${id}"`) : html}${hint ? `<p class="field-hint">${hint}</p>` : ""}</div>`;
        };
        const v = (x) => (x == null ? "" : esc(x));
        const input = (name, value, attrs = "") => `<input name="${name}" class="input" value="${v(value)}" ${attrs}>`;

        // what the site already knows
        const bands = [...new Map(all.flatMap((r) => r.acts.map((a) => [a.band.id, a.band]))).values()].sort((a, b) => a.name.localeCompare(b.name));
        const venues = [...new Map(all.filter((r) => r.venue).map((r) => [r.venue.id, r.venue])).values()].sort((a, b) => a.name.localeCompare(b.name));
        const lastCurrency = [...all].sort((a, b) => b.id - a.id).find((r) => r.ticketPrice != null)?.currency ?? "GBP";
        const currency = row?.ticketPrice != null ? row.currency : row?.currency ?? lastCurrency;
        const festivalNow = row ? row.kind === "Festival" : false;

        container.innerHTML = `
            <div data-error class="${CLS.error}" role="alert"></div>
            <form class="editor" novalidate>
                <div class="editor-poster" data-poster-drop>
                    <div data-poster-slot class="poster-slot"></div>
                    <p class="cover-status" data-poster-status role="status"></p>
                    <label class="btn btn-small btn-block cover-attach">Choose a picture<input type="file" accept="image/*" class="sr-only" data-poster-file></label>
                    <div class="cover-link"><input type="url" class="input" data-poster-url placeholder="Or paste its link" aria-label="Link to a picture"><button type="button" class="btn btn-small" data-poster-fetch>Get</button></div>
                    <button type="button" class="btn btn-small btn-block hidden" data-poster-remove>Remove the poster</button>
                    <button type="button" class="btn btn-small btn-block hidden" data-poster-undo>Undo</button>
                </div>
                <div class="stack">
                    <fieldset class="kind-pick">
                        <legend class="sr-only">Concert or festival</legend>
                        <label><input type="radio" name="kind" value="Concert" ${festivalNow ? "" : "checked"}><span>Concert</span></label>
                        <label><input type="radio" name="kind" value="Festival" ${festivalNow ? "checked" : ""}><span>Festival</span></label>
                    </fieldset>
                    ${f("Festival", input("festival", row?.festival?.name, `maxlength="300" placeholder="Download, Mad Cool, Electric Castle…"`), { cls: "only-festival" })}

                    <fieldset class="lineup-edit">
                        <legend class="label" data-lineup-legend></legend>
                        <ol class="act-rows" data-acts></ol>
                        <div class="act-add">
                            <button type="button" class="btn btn-small" data-add-act></button>
                            <button type="button" class="btn btn-small hidden" data-find>Find the show on setlist.fm</button>
                        </div>
                        <div class="finder hidden" data-finder>
                            <div class="finder-ask">
                                <div><label class="label" for="cf-${uid}-fy">Year</label><input id="cf-${uid}-fy" class="input" type="number" min="1950" max="2200" data-find-year></div>
                                <div><label class="label" for="cf-${uid}-fc">City, if you know it</label><input id="cf-${uid}-fc" class="input" maxlength="100" data-find-city></div>
                                <button type="button" class="btn" data-find-go>Search</button>
                            </div>
                            <div data-find-results aria-live="polite"></div>
                        </div>
                    </fieldset>

                    <div class="row row-3 when-row">
                        ${f("Date", `<input name="date" data-date class="input" value="${v(row?.date)}">`)}
                        ${f("Last day", `<input name="endDate" data-date class="input" value="${v(row?.endDate)}">`, { cls: "only-festival" })}
                        ${f("Year, if that's all you know", input("year", row && !row.date ? row.year : "", `type="number" min="1950" max="2200" placeholder="2019"`), { cls: "only-dateless" })}
                    </div>

                    <div class="venue-edit">
                        ${f("Venue", `<div class="venue-ask">${input("venue", row?.venue?.name, `maxlength="200" placeholder="Name, and the city if it's a common one"`)}<button type="button" class="btn" data-venue-go>Look it up</button></div>`)}
                        <div class="venue-results hidden" data-venue-results aria-live="polite"></div>
                        <p class="venue-known hidden" data-venue-known></p>
                        <div class="row row-4 venue-fields" data-venue-fields>
                            ${f("Street", input("street", "", `maxlength="300"`))}
                            ${f("City", input("city", "", `maxlength="200"`))}
                            ${f("Postcode", input("postcode", "", `maxlength="20"`))}
                            ${f("Country", input("country", "", `maxlength="100"`))}
                        </div>
                    </div>

                    ${f("Tour", input("tour", row?.tour?.name, `maxlength="300"`), { cls: "only-concert" })}
                    <div class="logo-edit hidden" data-logo-drop>
                        <div data-logo-slot class="logo-slot"></div>
                        <div class="logo-tools">
                            <p class="cover-status" data-logo-status role="status"></p>
                            <label class="btn btn-small cover-attach">Choose a logo<input type="file" accept="image/*" class="sr-only" data-logo-file></label>
                            <div class="cover-link"><input type="url" class="input" data-logo-url placeholder="Or paste its link" aria-label="Link to a logo"><button type="button" class="btn btn-small" data-logo-fetch>Get</button></div>
                            <button type="button" class="btn btn-small hidden" data-logo-remove>Remove the logo</button>
                            <button type="button" class="btn btn-small hidden" data-logo-undo>Undo</button>
                        </div>
                    </div>

                    <div class="row row-3">
                        ${f("Ticket price", `<div class="price-ask"><input name="ticketPrice" type="number" min="0" step="0.01" class="input" value="${v(row?.ticketPrice)}" placeholder="0.00"><select name="currency" class="input" aria-label="Currency">${[...new Set([currency, ...CURRENCIES])].map((c) => `<option ${c === currency ? "selected" : ""}>${c}</option>`).join("")}</select></div>`)}
                        ${f("The whole night, out of 10", input("rating", row?.rating, `type="number" min="0" max="11" step="0.5" placeholder="?"`), { cls: "only-past", hint: "11 is for the best nights of your life." })}
                        <div><span class="label">Who with</span><div data-companions data-label="Add who you went with"></div></div>
                    </div>
                    ${f("Notes", `<textarea name="notes" rows="3" maxlength="4000" class="input" placeholder="What you'll want to remember">${v(row?.notes)}</textarea>`)}
                    ${f("Call it something else", input("name", row?.name, `maxlength="300" placeholder="Leave empty to use the ${festivalNow ? "festival's" : "headliner's"} name"`))}
                    <div class="actions">
                        ${pageLink ? `<a href="${esc(pageLink)}" class="btn push" title="Open this form on its own page">Open as page</a>` : ""}
                        <button type="button" data-cancel class="btn">Cancel</button>
                        <button type="submit" class="btn btn-primary">${isNew ? "Add concert" : "Save changes"}</button>
                    </div>
                </div>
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
        const companions = chipInput(d.$("[data-companions]"), row?.companions ?? [], unique(all.flatMap((r) => r.companions)), `companions-${uid}`);
        const isFestival = () => form.kind.value === "Festival";
        const poster = pictureField(d, {
            key: "poster",
            saved: () => row?.posterUrl ?? null,
            read: asPoster,
            words: { alt: "The poster", fresh: "Your new poster: it's kept when you save.", own: "Your own poster.", stand: "The headliner's photo stands in until you add a poster.", none: "Add the poster, or a photo of your ticket." },
            paste: true,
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
        const knownBand = (name) => bands.find((b) => same(b.name, name));
        const bandItems = (q) => matching(bands, q, (b) => b.name).map((b) => ({ label: b.name, image: b.photoUrl ?? "", band: b }));
        const moreBands = async (q) => (await api("GET", `/api/lookup/bands?q=${encodeURIComponent(q)}`)).map((b) => ({ label: b.name, image: b.thumbUrl ?? "", thumb: b.thumbUrl }));

        function addAct(a = {}, { focus = false } = {}) {
            const li = document.createElement("li");
            li.className = "act-row";
            const role = a.role ?? "Opener";
            li.innerHTML = `
                <span class="act-photo" data-photo></span>
                <input class="input" data-a="band" maxlength="200" value="${v(a.band?.name ?? a.name)}" placeholder="Band or artist" aria-label="Band or artist">
                <select class="input" data-a="role" aria-label="Headliner or not"><option value="Headliner" ${role === "Headliner" ? "selected" : ""}>Headliner</option><option value="Opener" ${role === "Opener" ? "selected" : ""}>Opener</option></select>
                <input class="input only-past" data-a="rating" type="number" min="0" max="11" step="0.5" value="${v(a.rating)}" placeholder="?/10" aria-label="Your rating out of 10">
                <span class="act-tools">
                    <button type="button" class="tool" data-up title="Move up" aria-label="Move up"><svg viewBox="0 0 20 20" aria-hidden="true"><path d="m5 12 5-5 5 5" /></svg></button>
                    <button type="button" class="tool" data-down title="Move down" aria-label="Move down"><svg viewBox="0 0 20 20" aria-hidden="true"><path d="m5 8 5 5 5-5" /></svg></button>
                    <button type="button" class="tool" data-remove title="Take off the line-up" aria-label="Take off the line-up"><svg viewBox="0 0 20 20" aria-hidden="true"><path d="m5 5 10 10M15 5 5 15" /></svg></button>
                </span>
                <span class="act-more">
                    <select class="input only-days" data-a="day" aria-label="Which day"></select>
                    <input class="input" data-a="notes" maxlength="2000" value="${v(a.notes)}" placeholder="Anything about their set" aria-label="Notes on their set">
                </span>`;
            const $a = (k) => li.querySelector(`[data-a="${k}"]`);
            let ids = { id: a.id ?? null, bandId: a.band?.id ?? null, for: a.band?.name ?? a.name ?? "", musicBrainzId: a.musicBrainzId ?? null, setlistFmId: a.setlistFmId ?? null, setlistFmUrl: a.setlistFmUrl ?? null };
            let thumb = null;
            const photo = () => {
                const name = $a("band").value;
                const url = knownBand(name)?.photoUrl ?? (thumb && same(thumb.for, name) ? thumb.url : null);
                li.querySelector("[data-photo]").innerHTML = url ? `<img src="${esc(url)}" alt="">` : name.trim() ? `<span aria-hidden="true">${esc(Gigs.initials(name.trim()))}</span>` : "";
                standIn();
            };
            li.act = {
                li,
                get name() { return $a("band").value.trim(); },
                get role() { return $a("role").value; },
                set role(r) {
                    $a("role").value = r;
                    $a("role").dispatchEvent(new Event("change"));
                },
                get photo() { return li.querySelector("[data-photo] img")?.src ?? null; },
                take(more) {
                    ids = { ...ids, ...more, for: this.name };
                },
                days(options) {
                    const select = $a("day"), was = select.value || a.day || "";
                    select.innerHTML = `<option value="">Which day?</option>${options.map((o) => `<option value="${o}" ${o === was ? "selected" : ""}>${esc(Gigs.weekday(o))} ${Number(o.slice(8))}</option>`).join("")}`;
                    if (!options.includes(was)) a.day = was || a.day; // the dates may still be being typed
                    select.dispatchEvent(new Event("change"));
                },
                // null for a row left empty. Another band in the box is another band: the old one's ids go
                value(past, festivalDays) {
                    const name = this.name;
                    if (!name) return null;
                    const keep = same(name, ids.for);
                    return {
                        id: keep ? ids.id : null,
                        bandId: keep && ids.bandId ? ids.bandId : knownBand(name)?.id ?? null,
                        band: name,
                        audioDbId: null,
                        musicBrainzId: keep ? ids.musicBrainzId : null,
                        role: this.role,
                        day: festivalDays ? $a("day").value || null : null,
                        rating: past ? numOrNull($a("rating").value) : null,
                        notes: text($a("notes").value),
                        setlistFmId: keep ? ids.setlistFmId : null,
                        setlistFmUrl: keep ? ids.setlistFmUrl : null,
                    };
                },
            };
            actRows.append(li);
            const box = $a("band");
            box.addEventListener("input", photo);
            combo(box, {
                own: bandItems,
                more: moreBands,
                onPick(item) {
                    thumb = item.thumb ? { for: item.label, url: item.thumb } : null;
                    photo();
                },
            });
            const move = (to, before) => {
                if (!to) return;
                actRows.insertBefore(before ? li : to, before ? to : li);
                standIn();
            };
            li.querySelector("[data-up]").onclick = () => move(li.previousElementSibling, true);
            li.querySelector("[data-down]").onclick = () => move(li.nextElementSibling, false);
            li.querySelector("[data-remove]").onclick = () => {
                const next = li.nextElementSibling ?? li.previousElementSibling;
                li.remove();
                if (!actRows.children.length) addAct({ role: "Headliner" });
                (next ?? actRows.firstElementChild)?.querySelector('[data-a="band"]')?.focus();
                standIn();
            };
            $a("role").addEventListener("change", () => standIn());
            photo();
            if (focus) box.focus();
            return li.act;
        }
        // the headliner's photo is the cover until there's a poster
        function standIn() {
            const list = acts().filter((a) => a.name);
            poster.standIn((list.find((a) => a.role === "Headliner") ?? list[0])?.photo);
        }
        d.$("[data-add-act]").onclick = () => {
            addAct({ role: "Opener" }, { focus: true });
            refreshShape();
        };

        // ---------- when, and what that changes in the form ----------

        const day = (name) => DatePicker.iso(form[name]);
        const isPast = () => {
            const date = day("date");
            return date ? (day("endDate") && isFestival() ? day("endDate") : date) < Gigs.today() : !(Number(form.year.value) > new Date().getFullYear());
        };
        function festivalDays() {
            const from = day("date"), to = day("endDate");
            if (!isFestival() || !from || !to || to <= from) return [];
            const days = [], [y, m, dd] = from.split("-").map(Number);
            for (let i = 0; i < 32; i++) {
                const iso = Gigs.isoOf(new Date(y, m - 1, dd + i));
                days.push(iso);
                if (iso >= to) break;
            }
            return days;
        }
        let shape = "", eventShown = eventNow()?.id;
        function refreshShape() {
            const festival = isFestival(), days = festivalDays();
            form.classList.toggle("is-festival", festival);
            form.classList.toggle("is-dated", !!form.date.value.trim());
            form.classList.toggle("is-ahead", !isPast()); // nothing to rate yet
            form.classList.toggle("has-days", days.length > 0);
            d.$("[data-lineup-legend]").textContent = festival ? "Who you saw" : "Line-up";
            d.$("[data-add-act]").textContent = festival ? "Add a band" : "Add an opener";
            const logoBox = d.$("[data-logo-drop]"), under = form[eventKind()].closest(festival ? ".only-festival" : ".only-concert");
            if (logoBox.previousElementSibling !== under) under.after(logoBox);
            logoBox.classList.toggle("hidden", !text(form[eventKind()].value));
            if (eventNow()?.id !== eventShown) {
                eventShown = eventNow()?.id;
                logo.moved();
            }
            const next = `${days.join()}|${actRows.children.length}`;
            if (next !== shape) acts().forEach((a) => a.days(days));
            shape = next;
        }
        for (const ev of ["input", "change"]) form.addEventListener(ev, refreshShape);

        // ---------- where ----------

        const venueFields = ["street", "city", "postcode", "country"];
        const PLACE = ["region", "countryCode", "latitude", "longitude", "website", "capacity", "osmType", "osmId", "wikidataId"];
        let venue = { id: null, name: "", place: {} }; // what the name in the box stands for: one of the site's, or a place looked up
        const knownVenue = (name, city) => venues.find((x) => same(x.name, name) && (!city || same(x.city, city)));
        function showVenue() {
            const known = venue.id ? venues.find((x) => x.id === venue.id) ?? row?.venue : null;
            d.$("[data-venue-known]").classList.toggle("hidden", !known);
            d.$("[data-venue-fields]").classList.toggle("hidden", !!known || !form.venue.value.trim());
            if (known) d.$("[data-venue-known]").textContent = Gigs.address(known) || "No address yet. You can add it on the Venues page.";
        }
        function useVenue(x) {
            venue = { id: x.id ?? null, name: x.name, place: x.id ? {} : Object.fromEntries(PLACE.map((k) => [k, x[k] ?? null])) };
            form.venue.value = x.name;
            for (const k of venueFields) form[k].value = x[k] ?? "";
            d.$("[data-venue-results]").classList.add("hidden");
            showVenue();
        }
        if (row?.venue) useVenue(row.venue);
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
        form.venue.addEventListener("entered", () => lookUpVenue());
        d.$("[data-venue-go]").onclick = () => lookUpVenue();

        // OpenStreetMap, only when asked: it doesn't allow a search on every key
        async function lookUpVenue({ quietly = false } = {}) {
            const name = form.venue.value.trim();
            if (!name) return form.venue.focus();
            const box = d.$("[data-venue-results]");
            box.classList.remove("hidden");
            box.innerHTML = `<p class="muted pulse">Looking it up…</p>`;
            const city = form.city.value.trim();
            try {
                const found = await api("GET", `/api/lookup/venues?q=${encodeURIComponent([name, name.toLowerCase().includes(city.toLowerCase()) ? "" : city].filter(Boolean).join(", "))}`);
                // the show's own venue, found by its name: no need to ask
                const exact = quietly && found.filter((x) => same(x.name, name) && (!city || same(x.city, city)));
                if (exact?.length === 1) return useVenue(exact[0]);
                box.innerHTML = found.length
                    ? `<ul class="pick-list">${found.map((x, i) => `<li><button type="button" data-i="${i}"><strong>${esc(x.name)}</strong><span>${esc([Gigs.address(x), x.capacity ? `holds ${x.capacity.toLocaleString("en-GB")}` : ""].filter(Boolean).join(", "))}</span></button></li>`).join("")}</ul>`
                    : `<p class="muted">Nothing by that name on the map. Add the city, or type the address below.</p>`;
                box.querySelectorAll("[data-i]").forEach((b) => (b.onclick = () => useVenue(found[Number(b.dataset.i)])));
            } catch (e) {
                box.innerHTML = `<p class="status-bad">${esc(e.message)}</p>`;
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
        combo(form.tour, { own: (q) => matching(tours, q).map((label) => ({ label })) });
        combo(form.festival, { own: (q) => matching(festivals, q).map((label) => ({ label })) });

        // ---------- find the show: setlist.fm fills in the date, the venue, the tour and who else played ----------

        const finder = d.$("[data-finder]"), results = d.$("[data-find-results]");
        const mainBand = () => (acts().find((a) => a.name && a.role === "Headliner") ?? acts().find((a) => a.name))?.name;
        Gigs.setlistsOn().then((on) => d.$("[data-find]").classList.toggle("hidden", !on));
        d.$("[data-find]").onclick = () => {
            if (!finder.classList.toggle("hidden")) {
                d.$("[data-find-year]").value ||= day("date")?.slice(0, 4) || form.year.value || new Date().getFullYear();
                mainBand() ? findShows() : actRows.querySelector('[data-a="band"]').focus();
                if (!mainBand()) results.innerHTML = `<p class="muted">Type the band's name first.</p>`;
            }
        };
        d.$("[data-find-go]").onclick = () => findShows();
        finder.addEventListener("keydown", (e) => {
            if (e.key !== "Enter" || !e.target.matches("input")) return;
            e.preventDefault();
            findShows();
        });
        let shows = [];
        async function findShows(page = 1) {
            const band = mainBand();
            if (!band) return (results.innerHTML = `<p class="status-bad">Type the band's name first.</p>`);
            const params = new URLSearchParams({ band, year: d.$("[data-find-year]").value, page });
            if (d.$("[data-find-city]").value.trim()) params.set("city", d.$("[data-find-city]").value.trim());
            if (page === 1) results.innerHTML = `<p class="muted pulse">Asking setlist.fm…</p>`;
            try {
                const found = await api("GET", `/api/lookup/shows?${params}`);
                shows = page === 1 ? found?.shows ?? [] : [...shows, ...found.shows];
                results.innerHTML = shows.length
                    ? `<ul class="pick-list">${shows.map((s, i) => `<li><button type="button" data-i="${i}"><strong>${esc(Gigs.longDate(s.date))}</strong><span>${esc([s.venue, s.city, s.country].filter(Boolean).join(", "))}${s.tour ? `<br>${esc(s.tour)}` : ""}</span></button></li>`).join("")}</ul>${found.more ? `<button type="button" class="btn btn-small" data-more>Show more</button>` : ""}<p class="setlist-credit">From <a class="link" href="https://www.setlist.fm/" target="_blank" rel="noopener">setlist.fm</a></p>`
                    : `<p class="muted">Nothing for ${esc(band)} that year. Check the spelling and the year, or fill it in yourself.</p>`;
                results.querySelectorAll("[data-i]").forEach((b) => (b.onclick = () => useShow(shows[Number(b.dataset.i)])));
                results.querySelector("[data-more]")?.addEventListener("click", () => findShows(page + 1));
            } catch (e) {
                results.innerHTML = `<p class="status-bad">${esc(e.message)}</p>`;
            }
        }
        const setDate = (name, iso) => {
            const [y, m, dd] = iso.split("-");
            form[name].value = `${dd}/${m}/${y}`;
            form[name].dispatchEvent(new Event("change", { bubbles: true }));
        };
        async function useShow(s) {
            setDate("date", s.date);
            if (s.tour) form.tour.value = s.tour;
            const act = acts().find((a) => same(a.name, s.band)) ?? acts().find((a) => a.name);
            act.take({ musicBrainzId: s.musicBrainzId, setlistFmId: s.setlistId, setlistFmUrl: s.url });
            const known = knownVenue(s.venue, s.city);
            if (known) useVenue(known);
            else {
                useVenue({ name: s.venue, city: s.city, country: s.country, countryCode: s.countryCode });
                lookUpVenue({ quietly: true });
            }
            results.innerHTML = `<p class="muted pulse">Looking for who else played…</p>`;
            try {
                const others = (await api("GET", `/api/lookup/same-night?venueId=${encodeURIComponent(s.venueId)}&date=${s.date}`)) ?? [];
                let added = 0;
                for (const o of others) {
                    if (same(o.band, s.band)) continue;
                    let row = acts().find((a) => same(a.name, o.band));
                    if (!row) {
                        // an empty row is filled before another is added
                        acts().filter((a) => !a.name).forEach((a) => a.li.remove());
                        row = addAct({ name: o.band, role: "Opener" });
                        added++;
                    }
                    row.take({ musicBrainzId: o.musicBrainzId, setlistFmId: o.setlistId, setlistFmUrl: o.url });
                }
                results.innerHTML = `<p class="muted">${added ? `Filled in, with ${UI.plural(added, "opener")}. Check the order and take off anyone you missed.` : "Filled in. Nobody has listed the openers, so add them yourself."}</p>`;
            } catch (e) {
                results.innerHTML = `<p class="status-bad">Filled in, but not the openers: ${esc(e.message)}</p>`;
            }
            refreshShape();
        }

        // ---------- the rows it opens with ----------

        if (row) row.acts.forEach((a) => addAct(a));
        else {
            addAct({ role: "Headliner" });
            addAct({ role: "Opener" });
        }
        refreshShape();

        // ---------- saving ----------

        function body() {
            const past = isPast(), festival = isFestival(), days = festivalDays();
            return {
                kind: form.kind.value,
                name: text(form.name.value),
                year: day("date") ? null : numOrNull(form.year.value),
                date: day("date") ?? null,
                endDate: festival ? day("endDate") ?? null : null,
                venue: venueValue(),
                tour: festival ? null : text(form.tour.value),
                festival: festival ? text(form.festival.value) : null,
                ticketPrice: numOrNull(form.ticketPrice.value),
                currency: form.currency.value,
                rating: past ? numOrNull(form.rating.value) : null,
                companions: companions.peek(),
                notes: text(form.notes.value),
                acts: acts().map((a) => a.value(past, days.length > 0)).filter(Boolean),
            };
        }

        d.$("[data-cancel]").onclick = () => onCancel?.();
        let savedRow = row; // once added, trying again after a failed picture changes that concert
        form.onsubmit = (e) => {
            e.preventDefault();
            companions.get();
            const problem = (name, message) => {
                form[name].focus();
                d.error(message);
            };
            if (day("date") === undefined) return problem("date", "That date isn't one. Use dd/mm/yyyy, or leave it empty and give the year.");
            if (isFestival() && day("endDate") === undefined) return problem("endDate", "The last day isn't a date. Use dd/mm/yyyy.");
            if (!day("date") && !form.year.value) return problem("date", "When was it? If you don't know the day, the year is enough.");
            const bad = [...form.querySelectorAll('input[type="number"]')].find((i) => !i.validity.valid && i.offsetParent);
            if (bad) {
                bad.focus();
                return d.error(bad.name === "rating" || bad.dataset.a === "rating" ? "Ratings go from 0 to 11, in halves." : "That number doesn't look right.");
            }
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
        (isNew ? actRows.querySelector('[data-a="band"]') : form.querySelector("input:checked")).focus({ preventScroll: true });
        return { isDirty: () => !clean && snapshot() !== initial, markClean };
    }

    window.ConcertForm = { mount, chipInput, combo };
})();
