// A concert's ticket as a picture to send: the headliner's photo with their logo, when and where, the special guests and
// the set list, then the punched line and the stub with your rating and the barcode, in the current theme's colours,
// lettering and background. The size of a phone story. It never carries what the ticket cost, your notes or who you
// went with. Opened by the Share button in the popup (js/concert-popup.js), whose look it borrows. Needs auth.js and
// gigs.js.

(function () {
    const W = 1080, H = 1920;
    const TICKET_W = 900, MOST_H = 1760, STUB_H = 214;
    const PAD = 54, HOLE = 7, HOLE_GAP = 30;
    const SITE = "concerts.raulblideran.uk";

    // ---------- the barcode ----------

    // A real one, of the kind printed on tickets (Interleaved 2 of 5): the date and the concert's number here. Digits
    // go in pairs, the first in the bars and the second in the gaps between them, each with two wide out of five.
    // Scanners only read it dark on light, as on a golden stub; on a dark ticket it's there for the look.
    const WIDE = ["00110", "10001", "01001", "11000", "00101", "10100", "01100", "00011", "10010", "01010"];
    function barcode(row) {
        const number = (row.date ?? `${row.year}-00-00`).replaceAll("-", "") + String(row.id).padStart(4, "0").slice(-4);
        const widths = [1, 1, 1, 1];
        for (let i = 0; i < number.length; i += 2)
            for (let k = 0; k < 5; k++) for (const digit of [number[i], number[i + 1]]) widths.push(WIDE[digit][k] === "1" ? 3 : 1);
        widths.push(3, 1, 1);
        const bars = [];
        let x = 0;
        widths.forEach((w, i) => {
            if (i % 2 === 0) bars.push([x, w]);
            x += w;
        });
        return { number: number.replace(/(\d{4})(?=\d)/g, "$1 "), bars, width: x };
    }

    // ---------- the theme, read off the open popup ----------

    function readTheme() {
        const panel = document.getElementById("modalPanel");
        const main = panel.querySelector(".ticket-main");
        // a token as a plain colour (some are color-mix(), which only an element's own colour resolves)
        const probe = main.appendChild(document.createElement("span"));
        const color = (token) => {
            probe.style.color = `var(${token})`;
            return getComputedStyle(probe).color;
        };
        const colors = Object.fromEntries(
            ["surface", "bg", "ink", "ink-2", "accent", "gold", "gold-ink"].map((t) => [t, color(`--${t}`)]),
        );
        probe.remove();

        const title = getComputedStyle(document.getElementById("modalTitle"));
        const stretch = parseFloat(title.fontStretch) || 100;
        const tracking = parseFloat(title.letterSpacing) / parseFloat(title.fontSize);
        const paper = getComputedStyle(panel);
        const backdrop = getComputedStyle(document.body, "::before").backgroundImage;
        return {
            colors,
            paper: /^rgba\(.*, 0\)$|^transparent$/.test(paper.backgroundColor) ? colors.surface : paper.backgroundColor,
            backdrop: backdrop.match(/url\("?([^")]+)"?\)/)?.[1],
            body: getComputedStyle(document.body).fontFamily,
            display: {
                family: title.fontFamily,
                weight: title.fontWeight,
                style: title.fontStyle === "normal" ? "" : "italic ",
                // a canvas only takes the named widths
                stretch: stretch <= 68 ? "extra-condensed " : stretch <= 80 ? "condensed " : "",
                upper: title.textTransform === "uppercase",
                tracking: tracking || 0,
            },
        };
    }

    // ---------- drawing ----------

    async function loadImage(url) {
        const resp = await fetch(url);
        if (!resp.ok) throw new Error(`${resp.status} for ${url}`);
        return createImageBitmap(await resp.blob());
    }

    // like object-fit: cover
    function drawCover(ctx, img, x, y, w, h) {
        const scale = Math.max(w / img.width, h / img.height);
        const sw = w / scale, sh = h / scale;
        ctx.drawImage(img, (img.width - sw) / 2, (img.height - sh) / 2, sw, sh, x, y, w, h);
    }

    const setTracking = (ctx, em, size) => {
        if ("letterSpacing" in ctx) ctx.letterSpacing = `${(em * size).toFixed(2)}px`;
    };

    function ellipsize(ctx, text, max) {
        if (ctx.measureText(text).width <= max) return text;
        while (text && ctx.measureText(`${text}…`).width > max) text = text.slice(0, -1);
        return `${text.trimEnd()}…`;
    }

    function wrap(ctx, text, max) {
        const lines = [];
        let line = "";
        for (const word of text.split(/\s+/)) {
            const longer = line ? `${line} ${word}` : word;
            if (!line || ctx.measureText(longer).width <= max) line = longer;
            else {
                lines.push(line);
                line = word;
            }
        }
        return [...lines, line];
    }

    // The name as big as it fits: a short one on one big line, then two lines, three once it's small
    function fitName(ctx, name, font, maxW, maxH) {
        let size = 148, lines;
        for (; ; size -= 4) {
            ctx.font = font(size);
            setTracking(ctx, font.tracking, size);
            lines = wrap(ctx, name, maxW);
            const fits = lines.length <= (size > 92 ? 1 : size > 56 ? 2 : 3) && lines.length * size * 1.08 <= maxH && lines.every((l) => ctx.measureText(l).width <= maxW);
            if (fits || size <= 44) break;
        }
        if (lines.length > 3) lines = [...lines.slice(0, 2), lines.slice(2).join(" ")];
        return { size, lines: lines.map((l) => ellipsize(ctx, l, maxW)) };
    }

    // cut to its outline, with a row of holes punched across it where the stub tears off
    function ticketShape(ctx, w, h, tear) {
        const shape = new Path2D();
        shape.roundRect(0, 0, w, h, 8);
        const holes = Math.floor(w / HOLE_GAP);
        const from = (w - (holes - 1) * HOLE_GAP) / 2;
        for (let i = 0; i < holes; i++) {
            shape.moveTo(from + i * HOLE_GAP + HOLE, tear);
            shape.arc(from + i * HOLE_GAP, tear, HOLE, 0, Math.PI * 2);
        }
        ctx.clip(shape, "evenodd");
    }

    // a logo drawn in black is turned white, as on the pages
    function whitened(img) {
        const c = document.createElement("canvas");
        [c.width, c.height] = [img.width, img.height];
        const g = c.getContext("2d");
        g.drawImage(img, 0, 0);
        g.globalCompositeOperation = "source-in";
        g.fillStyle = "#fff";
        g.fillRect(0, 0, c.width, c.height);
        return c;
    }

    function drawTicket(row, theme, { photo, logo, event, eventLogo, set }) {
        const { colors: c, display } = theme;
        const inner = TICKET_W - PAD * 2;
        const displayFont = (size) => `${display.style}${display.weight} ${display.stretch}${size}px ${display.family}`;
        displayFont.tracking = display.tracking;
        const bodyFont = (size, weight = 400) => `${weight} ${size}px ${theme.body}`;
        const cased = (t) => (display.upper ? t.toUpperCase() : t);
        const atMost = (ctx, lines, most, w) => (lines.length > most ? [...lines.slice(0, most - 1), lines.slice(most - 1).join(" ")] : lines).map((l) => ellipsize(ctx, l, w));

        // What's under the photo, measured first and drawn after, so the photo can take all the room that's left
        const measure = document.createElement("canvas").getContext("2d");
        const blocks = [];
        const add = (height, draw) => blocks.push({ height, draw });

        // over the photo's foot: the logo, or the name in lettering. A poster of your own says it already.
        let title = null;
        if (logo) {
            const area = 330 * 330, shape = logo.width / logo.height;
            const w = Math.min(Math.sqrt(area * shape), inner, 330 * shape);
            title = { height: w / shape, draw: (ctx, y) => ctx.drawImage(logo, PAD, y, w, w / shape) };
        } else {
            const name = fitName(measure, cased(row.title), displayFont, inner, 320);
            setTracking(measure, 0, 1); // what's measured next isn't in this lettering
            title = {
                height: name.lines.length * name.size * 1.04,
                draw(ctx, y) {
                    ctx.font = displayFont(name.size);
                    setTracking(ctx, display.tracking, name.size);
                    ctx.fillStyle = c.ink;
                    name.lines.forEach((l, i) => ctx.fillText(l, PAD, y + name.size * (0.84 + i * 1.04)));
                    setTracking(ctx, 0, 1);
                },
            };
        }
        const onPhoto = photo && !row.posterUrl;
        if (!onPhoto) add(title.height + 44, (ctx, y) => title.draw(ctx, y + 44));

        if (eventLogo) {
            const shape = eventLogo.width / eventLogo.height;
            const w = Math.min(190 * Math.sqrt(shape), 110 * shape, inner);
            add(w / shape + 40, (ctx, y) => ctx.drawImage(eventLogo, PAD, y + 34, w, w / shape));
        } else if (event) {
            measure.font = bodyFont(31, 600);
            const lines = atMost(measure, wrap(measure, event.name, inner), 2, inner);
            add(lines.length * 40 + 24, (ctx, y) => {
                ctx.font = bodyFont(31, 600);
                ctx.fillStyle = c.ink;
                lines.forEach((l, i) => ctx.fillText(l, PAD, y + 48 + i * 40));
            });
        }

        // when and where, side by side
        const label = (ctx, text, x, y) => {
            ctx.font = bodyFont(25);
            ctx.fillStyle = c["ink-2"];
            ctx.fillText(text, x, y);
        };
        const oneDay = row.date && (!row.endDate || row.endDate === row.date);
        const half = (inner - 40) / 2;
        measure.font = bodyFont(35, 700);
        const when = atMost(measure, wrap(measure, Gigs.whenText(row), row.venue ? half : inner), 2, row.venue ? half : inner);
        const where = row.venue ? atMost(measure, wrap(measure, Gigs.placeText(row), half), 3, half) : [];
        add(64 + Math.max(when.length, where.length) * 42 + 10, (ctx, y) => {
            [[oneDay ? Gigs.weekday(row.date) : row.date ? "Dates" : "Year", when, PAD], ["Venue", where, PAD + half + 40]].forEach(([head, lines, x]) => {
                if (!lines.length) return;
                label(ctx, head, x, y + 50);
                ctx.font = bodyFont(35, 700);
                ctx.fillStyle = c.ink;
                lines.forEach((l, i) => ctx.fillText(l, x, y + 92 + i * 42));
            });
        });

        const others = Gigs.bill(row).map((a) => a.band.name);
        if (others.length) {
            measure.font = bodyFont(35, 700);
            // a long bill ends in "and 5 more"
            let lines = [];
            for (let n = others.length; n > 0; n--) {
                lines = wrap(measure, Gigs.listText(n < others.length ? [...others.slice(0, n), `${others.length - n} more`] : others), inner);
                if (lines.length <= 3) break;
            }
            lines = atMost(measure, lines, 3, inner);
            add(64 + lines.length * 42 + 10, (ctx, y) => {
                label(ctx, Gigs.isFestival(row) ? (row.upcoming ? "Who's playing" : "Bands seen") : others.length > 1 ? "With special guests" : "With special guest", PAD, y + 50);
                ctx.font = bodyFont(35, 700);
                ctx.fillStyle = c.ink;
                lines.forEach((l, i) => ctx.fillText(l, PAD, y + 92 + i * 42));
            });
        }

        // the songs in two columns, without what was played from tape
        const songs = (set?.songs ?? []).filter((x) => !x.tape && x.name).map((x) => x.name);
        if (songs.length) {
            const MOST = 28;
            const shown = songs.length > MOST ? [...songs.slice(0, MOST - 1), `and ${songs.length - MOST + 1} more`] : songs;
            const rows = Math.ceil(shown.length / 2);
            add(64 + rows * 35 + 10, (ctx, y) => {
                label(ctx, "Set list, from setlist.fm", PAD, y + 50);
                ctx.font = bodyFont(26);
                ctx.fillStyle = c.ink;
                shown.forEach((name, i) => ctx.fillText(ellipsize(ctx, name, half), PAD + (i < rows ? 0 : half + 40), y + 90 + (i % rows) * 35));
            });
        }

        const words = blocks.reduce((sum, b) => sum + b.height, 0) + 44;
        const photoH = photo ? Math.round(Math.min(1060, MOST_H - STUB_H - words)) : 0;
        const tear = photoH + words;
        const canvas = document.createElement("canvas");
        canvas.width = TICKET_W;
        canvas.height = tear + STUB_H;
        const ctx = canvas.getContext("2d");
        ctx.imageSmoothingQuality = "high";
        ctx.textBaseline = "alphabetic";
        ticketShape(ctx, TICKET_W, canvas.height, tear);
        ctx.fillStyle = theme.paper;
        ctx.fillRect(0, 0, TICKET_W, canvas.height);

        if (photo) {
            // heads are near the top of a photo, so that's the end to keep
            const scale = Math.max(TICKET_W / photo.width, photoH / photo.height);
            const sw = TICKET_W / scale, sh = photoH / scale;
            ctx.drawImage(photo, (photo.width - sw) / 2, (photo.height - sh) * 0.1, sw, sh, 0, 0, TICKET_W, photoH);
        }
        if (onPhoto) {
            const clear = theme.paper.replace(/^rgba?\(([^,]+,[^,]+,[^,)]+).*$/, "rgba($1, 0)");
            const from = photoH - title.height - 190;
            const fade = ctx.createLinearGradient(0, from, 0, photoH);
            fade.addColorStop(0, clear);
            fade.addColorStop(0.55, theme.paper.replace(/^rgba?\(([^,]+,[^,]+,[^,)]+).*$/, "rgba($1, 0.72)"));
            fade.addColorStop(1, theme.paper);
            ctx.fillStyle = fade;
            ctx.fillRect(0, from, TICKET_W, photoH - from + 1);
            title.draw(ctx, photoH - title.height - 6);
        }
        let y = photoH;
        for (const b of blocks) {
            b.draw(ctx, y);
            y += b.height;
        }

        // ---- the stub: a golden one for an 11 ----
        const golden = !row.upcoming && row.rating > 10;
        const ink = golden ? c["gold-ink"] : c.ink;
        if (golden) {
            const sheen = ctx.createLinearGradient(0, tear, TICKET_W, canvas.height);
            sheen.addColorStop(0, "#fff1b8");
            sheen.addColorStop(0.45, c.gold);
            sheen.addColorStop(1, "#c98a12");
            ctx.fillStyle = sheen;
            ctx.fillRect(0, tear, TICKET_W, STUB_H);
        }
        const code = barcode(row);
        const unit = 3.4;
        ctx.fillStyle = ink;
        for (const [x, w] of code.bars) ctx.fillRect(PAD + x * unit, tear + 44, w * unit, 92);
        ctx.font = bodyFont(22);
        ctx.fillText(code.number, PAD, tear + 168);
        ctx.textAlign = "right";
        const right = TICKET_W - PAD;
        let siteY = tear + 168;
        if (row.upcoming) {
            ctx.font = displayFont(54);
            setTracking(ctx, display.tracking, 54);
            ctx.fillStyle = c.accent;
            ctx.fillText(cased("Coming up"), right, tear + 112);
        } else if (row.rating != null) {
            ctx.fillStyle = golden ? ink : c.accent;
            ctx.font = displayFont(40);
            const outOf = ctx.measureText("/10").width;
            ctx.fillText("/10", right, tear + 126);
            ctx.font = displayFont(116);
            ctx.fillText(String(row.rating), right - outOf - 8, tear + 126);
        } else siteY = tear + 100;
        setTracking(ctx, 0, 1);
        ctx.font = bodyFont(22);
        ctx.fillStyle = ink;
        ctx.fillText(SITE, right, siteY);
        return canvas;
    }

    // The whole picture, as a PNG blob. set: the headliner's set list, or a promise of it. posterMissing says its
    // picture couldn't be fetched.
    async function make(row, set = null) {
        const theme = readTheme();
        const d = theme.display;
        const picture = row.posterUrl ?? Gigs.lead(row)?.photoUrl;
        const mark = !row.posterUrl ? Gigs.titled(row)?.logoUrl : null;
        const event = row.tour ?? (row.name ? row.festival : null);
        const loadLogo = (url) => (url ? loadImage(url).then((img) => (Gigs.logoIsDark(url) ? whitened(img) : img)).catch(() => null) : null);
        const [poster, backdrop, logo, eventLogo, songs] = await Promise.all([
            picture ? loadImage(picture).catch(() => null) : null,
            theme.backdrop ? loadImage(theme.backdrop).catch(() => null) : null,
            loadLogo(mark),
            loadLogo(event?.logoUrl),
            Promise.resolve(set).catch(() => null),
            // the lettering has to be there before a canvas can use it
            document.fonts.load(`${d.style}${d.weight} ${d.stretch}60px ${d.family}`, row.title).catch(() => {}),
            document.fonts.load(`400 30px ${theme.body}`).catch(() => {}),
            document.fonts.load(`600 30px ${theme.body}`).catch(() => {}),
            document.fonts.load(`700 30px ${theme.body}`).catch(() => {}),
        ]);

        const canvas = document.createElement("canvas");
        canvas.width = W;
        canvas.height = H;
        const ctx = canvas.getContext("2d");
        ctx.fillStyle = theme.colors.bg;
        ctx.fillRect(0, 0, W, H);
        if (backdrop) {
            ctx.imageSmoothingQuality = "high";
            drawCover(ctx, backdrop, 0, 0, W, H);
        }
        const ticket = drawTicket(row, theme, { photo: poster, logo, event, eventLogo, set: songs });
        ctx.shadowColor = "rgba(0, 0, 0, 0.45)";
        ctx.shadowBlur = 60;
        ctx.shadowOffsetY = 18;
        ctx.drawImage(ticket, (W - TICKET_W) / 2, Math.round((H - ticket.height) / 2));

        const blob = await new Promise((resolve) => canvas.toBlob(resolve, "image/png"));
        if (!blob) throw new Error("the browser couldn't save the picture");
        return { blob, posterMissing: !!picture && !poster };
    }

    // ---------- the dialog ----------

    const fileName = (row) =>
        `${[row.title, row.year].filter(Boolean).join(" ").normalize("NFD").replace(/\p{M}/gu, "").toLowerCase().replace(/[^\p{L}\p{N}]+/gu, "-").replace(/^-|-$/g, "") || "ticket"}.png`;

    async function open(row, set) {
        const link = new URL(Gigs.link(row), location.origin).href;
        let url = null, closed = false;
        const d = Auth.dialog(
            "Share this ticket",
            `<div class="share-ticket">
                <div class="share-picture" data-picture aria-live="polite"><p class="muted pulse">Printing the ticket…</p></div>
                <div class="share-side">
                    <p class="muted" data-note hidden></p>
                    <button type="button" class="btn btn-primary" data-share hidden>Share</button>
                    <a class="btn" data-save hidden>Save picture</a>
                    <button type="button" class="btn" data-copy>Copy link</button>
                </div>
            </div>`,
            {
                onClose: () => {
                    closed = true;
                    if (url) URL.revokeObjectURL(url);
                },
            },
        );
        d.root.classList.add("share-dialog");
        const note = (text) => {
            d.$("[data-note]").textContent = text;
            d.$("[data-note]").hidden = false;
        };
        d.$("[data-copy]").onclick = async () => {
            try {
                await navigator.clipboard.writeText(link);
                Auth.showSuccess("Link copied");
            } catch {
                note(link); // no clipboard here: the link itself, to copy by hand
            }
        };

        let made;
        try {
            made = await make(row, set);
        } catch (e) {
            console.error("Couldn't make the ticket", e);
            if (!closed) d.$("[data-picture]").innerHTML = `<p class="muted">The picture couldn't be made. The link still works.</p>`;
            return;
        }
        if (closed) return;
        url = URL.createObjectURL(made.blob);
        const img = new Image(W, H);
        img.src = url;
        img.alt = `Ticket for ${row.title}`;
        d.$("[data-picture]").replaceChildren(img);
        if (made.posterMissing) note("The picture couldn't be loaded, so the ticket is without it.");

        const save = d.$("[data-save]");
        save.href = url;
        save.download = fileName(row);
        save.hidden = false;

        const file = new File([made.blob], fileName(row), { type: "image/png" });
        if (navigator.canShare?.({ files: [file] })) {
            const share = d.$("[data-share]");
            share.hidden = false;
            share.onclick = async () => {
                try {
                    await navigator.share({ files: [file], text: `${row.title}\n${link}` });
                } catch (e) {
                    if (e.name !== "AbortError") Auth.showError("Couldn't share it. Save the picture instead.");
                }
            };
        }
    }

    window.TicketImage = { open, make, barcode };
})();
