// The concerts, as every page uses them: loading, who headlined, dates and places in words, and how a concert's cover
// is drawn. A concert is one row from /api/concerts, with .list saying which page it belongs on: "seen" (/) or
// "upcoming" (/upcoming, until the day after). Needs ui.js.

(function () {
    const { esc } = UI;
    const LISTS = {
        seen: { page: "/", name: "Concerts" },
        upcoming: { page: "/upcoming", name: "Upcoming" },
    };

    const normalise = (row) => ({ ...row, list: row.upcoming ? "upcoming" : "seen" });

    async function loadAll() {
        const resp = await fetch("/api/concerts", { cache: "no-store" });
        if (!resp.ok) throw new Error(`HTTP ${resp.status}`);
        return (await resp.json()).map(normalise);
    }

    // ---------- who played ----------

    const isFestival = (row) => row.kind === "Festival";
    const headliners = (row) => row.acts.filter((a) => a.role === "Headliner");
    // everyone else, in the order they're listed
    const openers = (row) => row.acts.filter((a) => a.role !== "Headliner");
    // who a list names beside the concert's title: the openers, or everyone at a festival, its headliners first
    const bill = (row) => (isFestival(row) ? [...headliners(row), ...openers(row)] : openers(row));
    // Whose name the title is, so their logo can stand for it: the only headliner, or the festival (its title has the
    // year). Null when the concert has a name of its own or two headliners.
    const titled = (row) => {
        const heads = headliners(row);
        if (row.name) return null;
        if (isFestival(row)) return row.festival && { name: row.title, logoUrl: row.festival.logoUrl };
        return heads.length === 1 && row.title === heads[0].band.name ? heads[0].band : null;
    };
    // the band whose pictures stand for the concert
    const lead = (row) => (headliners(row)[0] ?? row.acts[0])?.band ?? null;

    // ---------- when ----------

    const parts = (iso) => iso.split("-").map(Number);
    const local = (iso) => {
        const [y, m, d] = parts(iso);
        return new Date(y, m - 1, d);
    };
    const pad = (n) => String(n).padStart(2, "0");
    const isoOf = (d) => `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;
    const today = () => isoOf(new Date());
    const longFmt = new Intl.DateTimeFormat("en-GB", { day: "numeric", month: "long", year: "numeric" });
    const shortFmt = new Intl.DateTimeFormat("en-GB", { day: "numeric", month: "short", year: "numeric" });
    const weekdayFmt = new Intl.DateTimeFormat("en-GB", { weekday: "long" });
    const longDate = (iso) => (iso ? longFmt.format(local(iso)) : "");
    const shortDate = (iso) => (iso ? shortFmt.format(local(iso)) : "");
    const weekday = (iso) => (iso ? weekdayFmt.format(local(iso)) : "");
    // "13 to 15 June 2025", "30 May to 1 June 2025"
    function range(from, to, fmt, month) {
        const [y1, m1, d1] = parts(from), [y2, m2] = parts(to);
        if (y1 !== y2) return `${fmt.format(local(from))} to ${fmt.format(local(to))}`;
        const start = m1 === m2 ? String(d1) : `${d1} ${new Intl.DateTimeFormat("en-GB", { month }).format(local(from))}`;
        return `${start} to ${fmt.format(local(to))}`;
    }
    const whenText = (row) => (!row.date ? String(row.year) : row.endDate && row.endDate !== row.date ? range(row.date, row.endDate, longFmt, "long") : longDate(row.date));
    const whenShort = (row) => (!row.date ? String(row.year) : row.endDate && row.endDate !== row.date ? range(row.date, row.endDate, shortFmt, "short") : shortDate(row.date));
    // for sorting: a concert with only its year goes before that year's dated ones
    const sortDate = (row) => row.date ?? `${row.year}-00-00`;
    const daysUntil = (iso) => Math.round((Date.UTC(...((p) => [p[0], p[1] - 1, p[2]])(parts(iso))) - Date.UTC(...((p) => [p[0], p[1] - 1, p[2]])(parts(today())))) / 864e5);
    // ["Tonight", ""], ["12", "days to go"], ["5", "months to go"]: the figure and its words
    function countdown(row) {
        if (!row.date) return [String(row.year), "no date yet"];
        const days = daysUntil(row.date);
        if (days < 0) return ["On now", row.endDate ? `until ${shortDate(row.endDate)}` : ""];
        if (days === 0) return ["Tonight", ""];
        if (days === 1) return ["Tomorrow", ""];
        if (days < 100) return [String(days), "days to go"];
        return [String(Math.round(days / 30.44)), "months to go"];
    }
    const countdownText = (row) => countdown(row).filter(Boolean).join(" ");

    // ---------- where ----------

    // "Motorpoint Arena Nottingham, Nottingham": the city once, when the venue's name already has it
    const placeText = (row) => {
        const v = row.venue;
        return !v ? "" : v.city && !v.name.toLowerCase().includes(v.city.toLowerCase()) ? `${v.name}, ${v.city}` : v.name;
    };
    const address = (v) => [v.street, v.city, v.postcode, v.country].filter(Boolean).join(", ");
    const mapUrl = (v) => `https://www.google.com/maps/search/?api=1&query=${encodeURIComponent([v.name, address(v)].filter(Boolean).join(", "))}`;

    // ---------- pictures ----------

    const picture = (url) => `<img src="${esc(url)}" alt="" loading="lazy" draggable="false">`;
    const initials = (name) => name.replace(/^the /i, "").split(/\s+/).map((w) => w[0]).slice(0, 2).join("").toUpperCase();

    // A concert's cover: your own poster, or one made of the headliner's photo with their logo (or name) and the date
    // on it, or for a band with no photo a poster of plain lettering. The lettering scales with the cover
    // (css/concerts.css .gig-cover), so it's the same in a strip or on the wall. of: whose logo can stand for name.
    function made(name, band, date, of = band) {
        // never breaks a word: the longest one sets how big the lettering can be
        const longest = Math.max(...name.split(/[\s-]+/).map((w) => w.length));
        const mark = of ? logo(of, "gig-cover-logo") : "";
        const foot = `<span class="gig-cover-foot">${mark || `<span class="gig-cover-name${name.length > 18 ? " is-long" : ""}" style="--n:${longest}">${esc(name)}</span>`}${date ? `<span class="gig-cover-date">${esc(date)}</span>` : ""}</span>`;
        if (band?.photoUrl) return `<span class="gig-cover${mark ? " has-logo" : ""}">${picture(band.photoUrl)}${foot}</span>`;
        let hash = 0;
        for (const ch of name) hash = (hash * 31 + ch.charCodeAt(0)) % 997;
        return `<span class="gig-cover is-type is-type-${hash % 3}">${foot}</span>`;
    }
    const cover = (row) =>
        row.posterUrl ? picture(row.posterUrl) : made(isFestival(row) && row.festival ? row.festival.name : row.title, lead(row), !row.date || isFestival(row) ? String(row.year) : shortDate(row.date), titled(row));
    const bandCover = (band) => made(band.name, band);

    // The logo of a band, a tour or a festival, for a dark page. Some are drawn in black: those are turned white (they're
    // our own copies, so the page can look at their pixels).
    const dark = new Map(); // url → bool
    function logo(band, cls = "") {
        if (!band?.logoUrl) return "";
        return `<img class="band-logo ${cls}${dark.get(band.logoUrl) ? " is-dark" : ""}" src="${esc(band.logoUrl)}" alt="${esc(band.name)}" data-band-logo>`;
    }
    function checkLogo(img) {
        const url = img.getAttribute("src");
        // its shape, so a round logo and a long one can take up the same room (css/concerts.css .act-name, .modal-title)
        if (img.naturalHeight) img.style.setProperty("--shape", (img.naturalWidth / img.naturalHeight).toFixed(3));
        if (dark.has(url)) return;
        const c = document.createElement("canvas");
        [c.width, c.height] = [64, 32];
        const g = c.getContext("2d", { willReadFrequently: true });
        g.drawImage(img, 0, 0, 64, 32);
        const px = g.getImageData(0, 0, 64, 32).data;
        let sum = 0, weight = 0, bright = 0;
        for (let i = 0; i < px.length; i += 4) {
            // its brightest channel: a strong purple reads on black, a dark grey doesn't
            const light = Math.max(px[i], px[i + 1], px[i + 2]);
            sum += light * px[i + 3];
            weight += px[i + 3];
            if (light > 200) bright += px[i + 3];
        }
        // white letters on a black shape are fine as they are: turned white, they'd be a blank block
        dark.set(url, weight > 0 && sum / weight < 90 && bright / weight < 0.12);
        img.classList.toggle("is-dark", dark.get(url));
    }
    const logoIsDark = (url) => !!dark.get(url);
    document.addEventListener("load", (e) => e.target.matches?.("[data-band-logo]") && checkLogo(e.target), true);

    // ---------- ratings and money ----------

    // 0 to 10, and 11 for the best nights of your life
    function ratingHtml(rating, { large = false, what = "" } = {}) {
        if (rating == null) return "";
        return `<span class="rating${rating > 10 ? " rating-gold" : ""}${large ? " rating-large" : ""}" style="--rating:${rating}" title="${what ? `${esc(what)}: r` : "R"}ated ${rating} out of 10">${rating}<small>/10</small></span>`;
    }
    const price = (row) => (row.ticketPrice == null ? "" : row.ticketPrice === 0 ? "Free" : UI.money(row.ticketPrice, row.currency));
    // "Ana", "Ana and Mihai", "Ana, Mihai and Dan"
    const listText = (names) => (names.length < 2 ? names.join("") : `${names.slice(0, -1).join(", ")} and ${names.at(-1)}`);

    // whether set lists can be asked for (js/concert-popup.js, js/concert-form.js), asked once
    let status = null;
    const keys = () => (status ??= fetch("/api/lookup/status").then((r) => (r.ok ? r.json() : null)).catch(() => null));
    const setlistsOn = async () => !!(await keys())?.setlistFm;

    // ---------- your photos ----------

    const dayBefore = (day) => {
        const [y, m, d] = parts(day);
        return isoOf(new Date(y, m - 1, d - 1));
    };
    // the night a time belongs to: until six in the morning it's still the day before
    const nightOf = (when) => (!when ? null : when.length > 10 && Number(when.slice(11, 13)) < 6 ? dayBefore(when.slice(0, 10)) : when.slice(0, 10));
    // whose set a photo is from, at a festival, where that's been said
    const actOf = (p, row) => (row && isFestival(row) && row.acts.find((a) => a.id === p.actId)) || null;
    // which day of it: the band's own, or else when it was taken
    const photoDay = (p, row) => actOf(p, row)?.day ?? nightOf(p.takenAt) ?? "";
    const photoTitle = (p, row) => (actOf(p, row) ? `${actOf(p, row).band.name} at ${row.title}` : row.title);

    window.Gigs = {
        LISTS, normalise, loadAll, isFestival, headliners, openers, bill, titled, lead, today, isoOf, longDate, shortDate, weekday,
        whenText, whenShort, sortDate, countdown, countdownText, daysUntil, placeText, address, mapUrl,
        cover, bandCover, logo, logoIsDark, initials, ratingHtml, price, listText, setlistsOn,
        editUrl: (id) => `/concerts/${id}/edit`,
        // one of your photos: full, screen (up to 2560 pixels) or small (800)
        dayBefore, nightOf, actOf, photoDay, photoTitle,
        photoUrl: (p, size) => `/api/photos/${p.id}/${size}?v=${p.v}`,
        bandUrl: (id) => `/bands/${id}`,
        // where a concert opens: its page, with its popup open
        link: (row) => `${LISTS[row.list].page}?concert=${row.id}`,
    };
})();
