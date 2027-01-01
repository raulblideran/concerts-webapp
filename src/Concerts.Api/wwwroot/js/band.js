// A band's page (/bands/{id}): who they are, how often you've seen them and what you thought, and every concert they
// played for you. Editors can correct their details and choose their pictures here.

(function () {
    const { esc, plural } = UI;
    const { api } = Auth;
    const root = document.getElementById("bandRoot");
    const id = Number(location.pathname.match(/^\/bands\/(\d+)/)?.[1]);
    let band = null, concerts = [];

    const act = (c) => c.acts.find((a) => a.band.id === id);
    const theirs = () => concerts.filter((c) => act(c)).sort((a, b) => Gigs.sortDate(b).localeCompare(Gigs.sortDate(a)) || b.id - a.id);
    // your rating for their set; when they headlined and only the night was rated, that
    const scoreOf = (c) => act(c).rating ?? (act(c).role === "Headliner" && !Gigs.isFestival(c) ? c.rating : null);

    // ---------- the page ----------

    const HEART = `<svg class="want-heart" viewBox="0 0 20 20" aria-hidden="true"><path d="M10 17S2.5 12.4 2.5 7.2A4 4 0 0 1 10 5.3a4 4 0 0 1 7.5 1.9C17.5 12.4 10 17 10 17Z"/></svg>`;

    function gigHtml(c) {
        const a = act(c);
        const others = c.acts.filter((x) => x.band.id !== id);
        const with_ = Gigs.isFestival(c) ? c.title : a.role === "Headliner" ? (others.length ? `with ${Gigs.listText(others.map((x) => x.band.name))}` : "") : `opening for ${Gigs.listText(Gigs.headliners(c).map((x) => x.band.name))}`;
        return `
            <li><a class="gig" href="${Gigs.link(c)}" data-concert="${c.id}">
                <span class="gig-date"><strong>${c.date ? Number(c.date.slice(8)) : ""}</strong><span>${c.date ? esc(new Intl.DateTimeFormat("en-GB", { month: "short" }).format(new Date(`${c.date}T12:00`))) : ""}</span></span>
                <span class="gig-text">
                    <span class="gig-where">${esc(c.venue ? Gigs.placeText(c) : c.title)}</span>
                    ${c.tour || with_ ? `<span class="gig-line">${esc([a.role === "Headliner" ? c.tour?.name : "", with_].filter(Boolean).join(", "))}</span>` : ""}
                    ${a.notes ? `<span class="gig-note">${esc(a.notes)}</span>` : ""}
                </span>
                ${c.upcoming ? `<span class="countdown-chip">${esc(Gigs.countdownText(c))}</span>` : Gigs.ratingHtml(scoreOf(c), { what: "Their set" })}
            </a></li>`;
    }
    // by year, newest first: the year stands beside its concerts
    function gigsHtml(list) {
        const years = [...new Set(list.map((c) => c.year))];
        return years.map((y) => `<section class="gig-year"><h3>${y}</h3><ol class="gigs">${list.filter((c) => c.year === y).map(gigHtml).join("")}</ol></section>`).join("");
    }

    function render() {
        const list = theirs();
        const past = list.filter((c) => !c.upcoming), next = list.filter((c) => c.upcoming).reverse();
        const scores = past.map(scoreOf).filter((r) => r != null).map((r) => Math.min(10, r));
        const b = band;
        document.title = `${b.name} | Concerts`;
        const facts = [b.genres.join(", "), b.country && `from ${b.country}`, b.formedYear && `formed ${b.formedYear}`].filter(Boolean);
        const paras = (b.bio ?? "").split(/\n+/).map((x) => x.trim()).filter(Boolean);
        const first = past.at(-1);
        root.innerHTML = `
            <header class="band-hero${b.artUrl ? "" : " is-photo"}">
                <div class="band-art" aria-hidden="true">${b.artUrl || b.photoUrl ? `<img src="${esc(b.artUrl ?? b.photoUrl)}" alt="">` : ""}</div>
                <div class="band-intro">
                    <h1 class="stage-title${b.logoUrl ? " is-logo" : b.name.length > 16 ? " is-long" : ""}">${Gigs.logo(b) || `<span>${esc(b.name)}</span>`}</h1>
                    ${facts.length ? `<p class="band-facts">${facts.map((x) => `<span>${esc(x)}</span>`).join("")}</p>` : ""}
                    <dl class="person-figures">
                        <div><dt>Seen</dt><dd>${past.length ? (past.length === 1 ? "once" : `${past.length} times`) : "not yet"}</dd></div>
                        ${scores.length ? `<div><dt>Your average</dt><dd>${(scores.reduce((x, y) => x + y, 0) / scores.length).toFixed(1)}</dd></div>` : ""}
                        ${past.length > 1 && first ? `<div><dt>First time</dt><dd>${first.year}</dd></div>` : ""}
                        ${next.length ? `<div><dt>Next</dt><dd>${esc(Gigs.countdownText(next[0]))}</dd></div>` : ""}
                    </dl>
                    ${b.wantToSee || Auth.me.canEdit ? `<div class="stage-actions">
                        ${Auth.me.canEdit ? `<button type="button" class="btn want-button" data-want aria-pressed="${b.wantToSee}">${HEART}Want to see${past.length ? " again" : ""}</button>` : `<span class="want-note">${HEART}On the Want to see list</span>`}
                        ${Auth.me.canEdit && !next.length ? `<button type="button" class="btn" data-ticket>I've got a ticket</button>` : ""}
                        ${!next.length ? `<a class="btn" href="https://www.google.com/search?q=${encodeURIComponent(`${b.name} tour dates`)}" target="_blank" rel="noopener">Look for dates</a>` : ""}
                    </div>` : ""}
                    ${b.website || Auth.me.canEdit ? `<div class="stage-actions">
                        ${b.website ? `<a class="btn" href="${esc(b.website)}" target="_blank" rel="noopener">Their website</a>` : ""}
                        ${Auth.me.canEdit ? `<button type="button" class="btn" data-edit>Edit</button><button type="button" class="btn" data-pictures>Choose pictures</button>${list.length ? "" : `<button type="button" class="btn btn-danger" data-remove-band>Remove</button>`}` : ""}
                    </div>` : ""}
                </div>
            </header>
            <div class="band-body">
                <div>
                    ${next.length ? `<section class="person-section"><h2>Coming up</h2>${gigsHtml(next)}</section>` : ""}
                    <section class="person-section"><h2>${past.length === 1 ? "The time you saw them" : "Every time you've seen them"}</h2>${past.length ? gigsHtml(past) : `<p class="muted">You haven't seen them yet.</p>`}</section>
                </div>
                ${paras.length ? `
                <section class="band-bio"><h2>About them</h2>
                    <div class="band-bio-text${paras.join("").length > 700 ? " is-cut" : ""}">${paras.map((x) => `<p>${esc(x)}</p>`).join("")}</div>
                    ${paras.join("").length > 700 ? `<button type="button" class="link" data-more>Read all of it</button>` : ""}
                    ${b.audioDbId ? `<p class="faint band-credit">From <a class="link" href="https://www.theaudiodb.com/artist/${esc(b.audioDbId)}" target="_blank" rel="noopener">TheAudioDB</a></p>` : ""}
                </section>` : ""}
            </div>
            ${creditsHtml(b.credits)}`;
        root.querySelector("[data-more]")?.addEventListener("click", (e) => {
            root.querySelector(".band-bio-text").classList.remove("is-cut");
            e.currentTarget.remove();
        });
        root.querySelector("[data-edit]")?.addEventListener("click", editDetails);
        root.querySelector("[data-pictures]")?.addEventListener("click", choosePictures);
        root.querySelector("[data-want]")?.addEventListener("click", want);
        root.querySelector("[data-ticket]")?.addEventListener("click", () => Admin.openForm(null, { band: band.name }));
        root.querySelector("[data-remove-band]")?.addEventListener("click", removeBand);
    }

    async function want(e) {
        e.currentTarget.disabled = true;
        try {
            band = await api("PUT", `/api/bands/${id}/want`, { want: !band.wantToSee });
            UI.showSuccess(band.wantToSee ? `${band.name} is on your Want to see list` : `Took ${band.name} off your Want to see list`);
        } catch (error) {
            UI.showError(error.message);
        }
        render();
        root.querySelector("[data-want]")?.focus();
    }

    async function removeBand() {
        const sure = await Auth.confirm({ title: `Remove ${band.name}?`, message: "They go with their pictures and details. You can add them again any time.", confirmLabel: "Remove", danger: true });
        if (!sure) return;
        try {
            await api("DELETE", `/api/bands/${id}`);
            location.href = "/bands";
        } catch (error) {
            UI.showError(error.message);
        }
    }

    root.addEventListener("click", (e) => {
        const a = e.target.closest("[data-concert]");
        if (!a || !UI.plainClick(e)) return; // a new tab: the list page
        e.preventDefault();
        ConcertPopup.open(concerts.find((c) => c.id === Number(a.dataset.concert)));
    });

    // ---------- editing ----------

    function editDetails() {
        const b = band;
        const d = Auth.dialog(`Edit ${esc(b.name)}`, `
            <div data-error class="${Auth.CLS.error}" role="alert"></div>
            <form class="stack">
                <div class="row row-2">
                    <div><label class="label" for="b-name">Name</label><input id="b-name" name="name" class="input" maxlength="200" required value="${esc(b.name)}"></div>
                    <div><span class="label">Genres</span><div data-genres data-label="Add a genre"></div></div>
                    <div><label class="label" for="b-country">From</label><input id="b-country" name="country" class="input" maxlength="200" value="${esc(b.country ?? "")}"></div>
                    <div><label class="label" for="b-year">Formed in</label><input id="b-year" name="formedYear" type="number" min="1900" max="2200" class="input" value="${b.formedYear ?? ""}"></div>
                </div>
                <div><label class="label" for="b-web">Website</label><input id="b-web" name="website" class="input" maxlength="500" value="${esc(b.website ?? "")}" placeholder="https://"></div>
                <div><label class="label" for="b-bio">About them</label><textarea id="b-bio" name="bio" rows="8" maxlength="8000" class="input">${esc(b.bio ?? "")}</textarea></div>
                <div class="actions">
                    <button type="button" class="btn push" data-lookup title="Fills in whatever is empty, and fetches newer pictures">Look them up again</button>
                    <button type="button" class="btn" data-cancel>Cancel</button>
                    <button type="submit" class="btn btn-primary">Save changes</button>
                </div>
            </form>`, { wide: true });
        const form = d.$("form");
        const genres = ConcertForm.chipInput(d.$("[data-genres]"), b.genres, [...new Set(concerts.flatMap((c) => c.acts.flatMap((a) => a.band.genres)))].sort(), "band-genres");
        const snapshot = () => JSON.stringify([[...new FormData(form)], genres.peek()]);
        const before = snapshot();
        d.guard(() => snapshot() !== before);
        d.$("[data-cancel]").onclick = () => d.requestClose();
        const text = (n) => form[n].value.trim() || null;
        form.onsubmit = (e) => {
            e.preventDefault();
            Auth.busy(d, form.querySelector("[type=submit]"), async () => {
                band = await api("PUT", `/api/bands/${id}`, { name: text("name"), genres: genres.get(), country: text("country"), formedYear: Number(form.formedYear.value) || null, bio: text("bio"), website: text("website") });
                d.close();
                await App.reload();
                UI.showSuccess(`Saved ${band.name}`);
            });
        };
        d.$("[data-lookup]").onclick = (e) =>
            Auth.busy(d, e.currentTarget, async () => {
                band = await api("POST", `/api/bands/${id}/lookup`);
                d.close();
                await App.reload();
                UI.showSuccess(`Looked ${band.name} up again`);
            });
    }

    const KINDS = [["art", "Wide picture", "Fills the stage and this page."], ["photo", "Photo", "The cover of their concerts."], ["logo", "Logo", "Stands in for their name on the stage, on covers and in line-ups."]];
    const PICTURE_WORDS = { art: "Wide picture", photo: "Photo", logo: "Logo" };
    // who took them, for the ones whose licence asks for it to be said
    const creditsHtml = (credits) =>
        !credits.length ? "" : `<p class="faint band-credit">${credits.map((c) => `${PICTURE_WORDS[c.kind.toLowerCase()]}: ${c.url ? `<a class="link" href="${esc(c.url)}" target="_blank" rel="noopener">${esc(c.text)}</a>` : esc(c.text)}`).join(". ")}.</p>`;

    // Pick one that was found, choose a file, or paste a link. Each choice is saved at once.
    function choosePictures() {
        const d = Auth.dialog(`Pictures of ${esc(band.name)}`, `<div data-error class="${Auth.CLS.error}" role="alert"></div><div data-kinds></div>`, { wide: true });
        let offered = null;
        const url = (kind) => band[`${kind}Url`];
        const nights = new Set(theirs().map((c) => c.date));
        const choiceHtml = (kind, label, p, i) => {
            const mine = p.taken && nights.has(p.taken);
            const day = p.taken ? Gigs.shortDate(p.taken) : "";
            const words = [p.site, day].filter(Boolean).join(", ");
            return `
                <div class="picture-choice is-${kind}">
                    <button type="button" class="picture-option is-${kind}" data-from="${i}" aria-label="Use this ${label.toLowerCase()}, from ${esc(words)}${mine ? ", a night you were there" : ""}"><img src="${esc(p.small)}" alt="" loading="lazy" data-full="${esc(p.url)}"></button>
                    <span>${mine ? "<strong>You were there</strong> " : ""}${esc((kind !== "logo" && day) || p.site)}</span>
                </div>`;
        };
        function draw() {
            d.$("[data-kinds]").innerHTML = KINDS.map(([kind, label, note]) => `
                <section class="pictures" data-kind="${kind}">
                    <div class="pictures-now is-${kind}">${kind === "logo" && url(kind) ? Gigs.logo(band) : url(kind) ? `<img src="${esc(url(kind))}" alt="Their ${label.toLowerCase()} now">` : `<span class="faint">None yet</span>`}</div>
                    <div class="pictures-text is-${kind}">
                        <h3>${label}</h3><p class="faint">${note}</p>
                        <div class="picture-options">${offered === null ? `<p class="muted pulse">Looking for pictures…</p>` : offered[kind]?.length ? offered[kind].map((p, i) => choiceHtml(kind, label, p, i)).join("") : `<p class="muted">None found. Choose a file or paste a link instead.</p>`}</div>
                        <div class="picture-own">
                            <label class="btn btn-small cover-attach">Choose a file<input type="file" accept="image/*" class="sr-only" data-file></label>
                            <input type="url" class="input" data-link placeholder="Or paste a picture's link" aria-label="Link to a ${label.toLowerCase()}"><button type="button" class="btn btn-small" data-get>Get</button>
                            ${url(kind) ? `<button type="button" class="btn btn-small" data-remove>Remove</button>` : ""}
                        </div>
                    </div>
                </section>`).join("");
            // their small versions, or the whole picture when there isn't one
            d.$$("[data-full]").forEach((img) => (img.onerror = () => {
                img.onerror = null;
                img.src = img.dataset.full;
            }));
        }
        const save = (button, kind, send) =>
            Auth.busy(d, button, async () => {
                band = await send();
                draw();
                await App.reload();
            });
        const own = (kind, blob) => api("PUT", `/api/bands/${id}/image/${kind}`, blob);
        async function fetched(link) {
            const resp = await fetch(`/api/concerts/picture-from?url=${encodeURIComponent(link)}`, { credentials: "same-origin" });
            if (resp.ok) return resp.blob();
            const data = await resp.json().catch(() => null);
            throw new Error(Object.values(data?.errors ?? {}).flat()[0] ?? data?.detail ?? `Couldn't fetch that picture (${resp.status}).`);
        }
        d.body.addEventListener("click", (e) => {
            const kind = e.target.closest("[data-kind]")?.dataset.kind;
            const from = e.target.closest("[data-from]"), get = e.target.closest("[data-get]"), remove = e.target.closest("[data-remove]");
            if (from) {
                const { url, credit, page } = offered[kind][Number(from.dataset.from)];
                save(from, kind, () => api("POST", `/api/bands/${id}/image/${kind}/choose`, { url, credit, page }));
            }
            else if (get) {
                const link = get.previousElementSibling.value.trim();
                if (link) save(get, kind, async () => own(kind, await fetched(link)));
            } else if (remove)
                Auth.busy(d, remove, async () => {
                    band = await api("DELETE", `/api/bands/${id}/image/${kind}`);
                    draw();
                    await App.reload();
                });
        });
        d.body.addEventListener("change", (e) => {
            const file = e.target.closest("[data-file]")?.files[0];
            if (file) save(e.target, e.target.closest("[data-kind]").dataset.kind, () => own(e.target.closest("[data-kind]").dataset.kind, file));
        });
        draw();
        api("GET", `/api/bands/${id}/pictures`).then((x) => {
            offered = x;
            if (!x.complete) d.error("One of the picture sites isn't answering, so there may be more later.");
        }, (e) => {
            offered = {};
            d.error(e.message);
        }).then(draw);
    }

    // ---------- loading ----------

    async function load() {
        const [resp, list] = await Promise.all([fetch(`/api/bands/${id}`, { cache: "no-store" }), Gigs.loadAll()]);
        if (resp.status === 404) throw new Error("They may have been taken off every concert.");
        if (!resp.ok) throw new Error(`HTTP ${resp.status}`);
        band = await resp.json();
        concerts = list;
        render();
        awaitPictures();
    }

    // one just added is still being looked up: its pictures come in by themselves, a few seconds later
    let polls = 0, poll = null;
    function awaitPictures() {
        clearTimeout(poll);
        if (band.synced || polls++ > 12) return;
        poll = setTimeout(() => (document.hidden || document.querySelector(".overlay:not(.hidden)") ? awaitPictures() : App.reload()), 4000);
    }
    ConcertPopup.configure({ rows: theirs });
    window.App = {
        getAll: () => concerts,
        reload: () => load().catch((e) => ((root.innerHTML = `<div class="empty"><h1>That band isn't here</h1><p class="muted">${esc(e.message)}</p><a class="btn" href="/bands">All bands</a></div>`))),
    };
    document.addEventListener("auth-changed", () => band && render()); // the edit buttons
    App.reload();
})();
