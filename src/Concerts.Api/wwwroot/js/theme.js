// Theme picker shared by every page. The default look lives in css/site.css; each other theme is
// one file in css/themes/ plus the banner's artwork below. The choice is remembered per browser.
// An inline script in each page's <head> loads the saved theme's stylesheet before first paint.

(function () {
    const KEY = "theme";
    const DEFAULT = "default"; // each page's <head> script knows it too
    const v = document.documentElement.dataset.assetVersion || "";

    // GTA VI: the Vice City logo, and panels like the ones on the series' covers, each with an official screenshot.
    // Six at a time, shuffled on every load; pos keeps the subject in a tall, narrow panel. (css: .vi-*)
    const LEONIDA = [
        ["jason-and-lucia-01", "58% 30%"], ["jason-and-lucia-03", "36% 50%"], ["jason-and-lucia-08", "42% 50%"], ["jason-and-lucia-09", "56% 40%"],
        ["jason-and-lucia-11", "62% 40%"], ["vice-city-08", "42% 40%"], ["vice-city-11", "24% 40%"], ["vice-city-17", "50% 60%"], ["vice-city-19", "14% 40%"],
        ["vice-city-24", "50% 60%"], ["vice-city-27", "62% 40%"], ["leonida-keys-01", "70% 60%"], ["leonida-keys-06", "62% 40%"],
        ["mount-kalaga-national-park-02", "48% 40%"], ["grassrivers-04", "58% 40%"],
    ];
    const panels = () => {
        // the logo covers the first panels, so those are always places, not faces
        const shuffled = LEONIDA.map((p) => [Math.random(), p]).sort((a, b) => a[0] - b[0]).map(([, p]) => p);
        const people = shuffled.filter(([file]) => file.startsWith("jason")), places = shuffled.filter(([file]) => !file.startsWith("jason"));
        const deck = [places[0], places[1], people[0], people[1], places[2], people[2]];
        return `<div class="vi-panels">${deck.map(([file, pos]) => `<span><img src="/img/gta-vi/${file}.webp" style="object-position:${pos}" alt="" decoding="async"></span>`).join("")}</div>`;
    };
    const UNSPLASH = `Photo from <a class="link" href="https://unsplash.com/" target="_blank" rel="noopener">Unsplash</a>`;
    const live = (name, ...pos) => pos.map((p, i) => ({ src: `/img/live/${name}-${i + 1}.webp`, pos: p, credit: UNSPLASH }));
    const AUDIODB = `Photo via <a class="link" href="https://www.theaudiodb.com/" target="_blank" rel="noopener">TheAudioDB</a>`;

    const FROM_ZERO = `Artwork from Linkin Park's <a class="link" href="https://www.linkinpark.com/" target="_blank" rel="noopener">From Zero</a>`;
    const villaPark = (shot) => `Guns N' Roses at Villa Park, 23 June 2025, by <a class="link" href="https://commons.wikimedia.org/wiki/File:${shot}_Guns_N%27_Roses_-_Villa_Park_2025.jpg" target="_blank" rel="noopener">syamaner</a>, <a class="link" href="https://creativecommons.org/licenses/by-sa/4.0/" target="_blank" rel="noopener">CC BY-SA 4.0</a>, turned black and white`;

    const THEMES = [
        {
            id: DEFAULT,
            name: "Front row",
            note: "Gold light, smoke and hands up",
            swatch: "linear-gradient(135deg,#f5b52e 50%,#3a2409 50%)",
            thumbStyle: "background:url(/img/live/front-row-1.webp) 50% 74%/190% auto",
            color: "#0a0704",
            tagline: "Every band, every night",
            art: "",
            photos: live("front-row", "50% 73%", "50% 57%"),
        },
        {
            id: "80s-rock",
            name: "80s Rock",
            note: "The Sunset Strip: leather, chrome and red light",
            swatch: "linear-gradient(135deg,#f4f4f4,#8d9097 45%,#c8102e 46%)",
            color: "#0c0809",
            tagline: "Loud, late and front row",
            art: `<div class="rk-amps"></div>`,
            photos: [],
        },
        {
            id: "gta-vi",
            name: "GTA VI",
            note: "Vice City, Leonida",
            swatch: "linear-gradient(150deg,#4058d6,#7d43cf 30%,#f4618a 62%,#ffc46b)",
            thumb: "/img/gta-vi/logo.webp",
            color: "#1d0b33",
            tagline: "Only in Leonida",
            art: () => `${panels()}<img class="vi-logo" src="/img/gta-vi/logo.webp" alt="">`,
            credit: `Logo and screenshots from <a class="link" href="https://www.rockstargames.com/VI" target="_blank" rel="noopener">Grand Theft Auto VI</a> © Rockstar Games`,
            photos: [],
        },
        {
            id: "ice-nine-kills",
            name: "Ice Nine Kills",
            note: "The Silver Scream, front row",
            swatch: "linear-gradient(135deg,#e9dfc6 50%,#a3121a 50%)",
            thumb: "/img/ice-nine-kills/logo.webp",
            color: "#0a0605",
            tagline: "Welcome to Horrorwood",
            art: `<img class="ink-logo" src="/img/ice-nine-kills/logo.webp" alt="">`,
            photos: [
                { src: "/img/ice-nine-kills/scream.webp", pos: "50% 26%", credit: AUDIODB },
                { src: "/img/ice-nine-kills/barber.webp", pos: "50% 30%", credit: AUDIODB },
            ],
        },
        {
            id: "download",
            name: "Download",
            note: "Donington 2026: black rock over molten orange",
            swatch: "linear-gradient(135deg,#1c1a1b 48%,#ff7a1f 50%,#ffcb45)",
            thumbStyle: "background:url(/img/download/lava.webp) 44% 60%/420% auto",
            color: "#0b0a0a",
            tagline: "Donington Park, the home of rock",
            art: `<div class="dl-lava"></div><img class="dl-logo" src="/img/download/logo.webp" alt="">`,
            credit: `Logo from <a class="link" href="https://downloadfestival.co.uk/" target="_blank" rel="noopener">Download Festival</a> 2026`,
            photos: [],
        },
        {
            id: "from-zero",
            name: "From Zero",
            note: "Linkin Park: orchid paint in petrol water",
            swatch: "linear-gradient(135deg,#f094de 50%,#0f4a50 50%)",
            thumbStyle: "background:url(/img/from-zero/emblem.webp) 50% 40%/150% auto",
            color: "#050f11",
            tagline: "Loud, then quiet, then loud",
            art: "",
            photos: [
                { src: "/img/from-zero/emblem.webp", pos: "50% 42%", credit: FROM_ZERO },
                { src: "/img/from-zero/paint.webp", pos: "50% 56%", credit: FROM_ZERO },
            ],
        },
        {
            id: "photo-pit",
            name: "Photo pit",
            note: "Black and white prints, marked up in red",
            swatch: "linear-gradient(135deg,#f6f6f6 50%,#1a1a1a 50%)",
            thumbStyle: "background:url(/img/photo-pit/villa-park-2.webp) 50% 30%/180% auto",
            color: "#0a0a0a",
            tagline: "First three songs, no flash",
            art: "",
            photos: [
                { src: "/img/photo-pit/villa-park-1.webp", pos: "50% 62%", credit: villaPark("DSC2062") },
                { src: "/img/photo-pit/villa-park-2.webp", pos: "50% 30%", credit: villaPark("DSC2017") },
                { src: "/img/photo-pit/villa-park-3.webp", pos: "50% 58%", credit: villaPark("DSC1844") },
            ],
        },
    ];

    const byId = (id) => THEMES.find((t) => t.id === id);

    function saved() {
        const fromUrl = byId(new URLSearchParams(location.search).get(KEY));
        if (fromUrl) return fromUrl.id;
        try {
            return byId(localStorage.getItem(KEY))?.id ?? DEFAULT;
        } catch {
            return DEFAULT;
        }
    }

    let current = saved();

    function applyArt(theme) {
        const photo = theme.photos[Math.floor(Math.random() * theme.photos.length)];
        const photoHtml = !photo ? "" : `<img class="hero-photo" src="${photo.src}"${photo.srcset ? ` srcset="${photo.srcset}" sizes="100vw"` : ""}${photo.pos ? ` style="object-position:${photo.pos}"` : ""} alt="" decoding="async"><div class="hero-shade"></div>`;
        document.querySelectorAll(".hero-art").forEach((el) => (el.innerHTML = photoHtml + (typeof theme.art === "function" ? theme.art() : theme.art)));
        const tagline = document.getElementById("heroTagline");
        if (tagline) tagline.textContent = theme.tagline;
        const credit = document.getElementById("photoCredit");
        if (credit)
            credit.innerHTML = photo?.credit ?? theme.credit ?? "";
        document.querySelector('meta[name="theme-color"]')?.setAttribute("content", theme.color);
    }

    function apply(id) {
        const theme = byId(id) ?? THEMES[0];
        current = theme.id;
        try {
            localStorage.setItem(KEY, theme.id);
        } catch {
            // storage unavailable: the theme lasts until the page is closed
        }

        let link = document.getElementById("themeCss");
        if (theme.id === DEFAULT) {
            link?.remove();
            delete document.documentElement.dataset.theme;
        } else {
            if (!link) {
                link = document.createElement("link");
                link.rel = "stylesheet";
                link.id = "themeCss";
                document.head.appendChild(link);
            }
            const href = `/css/themes/${theme.id}.css${v ? `?v=${v}` : ""}`;
            if (link.getAttribute("href") !== href) link.setAttribute("href", href);
            document.documentElement.dataset.theme = theme.id;
        }
        applyArt(theme);
        renderPicker();
    }

    // ---------- picker ----------

    function renderPicker() {
        const slot = document.getElementById("themeSlot");
        if (!slot) return;
        const theme = byId(current);
        slot.innerHTML = `
            <div class="theme-picker">
                <button type="button" class="theme-button" aria-haspopup="menu" aria-expanded="false" data-theme-button>
                    <span class="swatch" style="background:${theme.swatch}"></span>
                    <span><span class="sr-only">Theme: </span>${theme.name}</span>
                </button>
                <div class="theme-menu hidden" role="menu" aria-label="Theme">
                    ${THEMES.map(
                        (t) => `
                        <button type="button" role="menuitemradio" aria-checked="${t.id === current}" data-theme-id="${t.id}">
                            ${t.thumb ? `<img class="theme-thumb${t.thumb ? " is-logo" : ""}" src="${t.thumb}" alt="" loading="lazy">` : `<span class="theme-thumb" style="${t.thumbStyle ?? `background:${t.swatch}`}"></span>`}
                            <span><span class="theme-name">${t.name}</span><span class="theme-note">${t.note}</span></span>
                        </button>`,
                    ).join("")}
                </div>
            </div>`;

        const button = slot.querySelector("[data-theme-button]");
        const menu = slot.querySelector(".theme-menu");
        const items = [...menu.querySelectorAll("[data-theme-id]")];
        const setOpen = (open) => {
            menu.classList.toggle("hidden", !open);
            button.setAttribute("aria-expanded", String(open));
            if (open) (items.find((i) => i.getAttribute("aria-checked") === "true") ?? items[0]).focus();
        };

        button.onclick = (e) => {
            e.stopPropagation();
            setOpen(menu.classList.contains("hidden"));
        };
        items.forEach((item) => {
            item.onclick = () => {
                apply(item.dataset.themeId);
                document.querySelector("[data-theme-button]")?.focus();
            };
        });
        menu.addEventListener("keydown", (e) => {
            const i = items.indexOf(document.activeElement);
            if (e.key === "ArrowDown") items[(i + 1) % items.length].focus();
            else if (e.key === "ArrowUp") items[(i - 1 + items.length) % items.length].focus();
            else if (e.key === "Escape") {
                setOpen(false);
                button.focus();
            } else return;
            e.preventDefault();
            e.stopPropagation();
        });
    }

    document.addEventListener("click", (e) => {
        const slot = document.getElementById("themeSlot");
        const menu = slot?.querySelector(".theme-menu");
        if (menu && !slot.contains(e.target) && !menu.classList.contains("hidden")) {
            menu.classList.add("hidden");
            slot.querySelector("[data-theme-button]")?.setAttribute("aria-expanded", "false");
        }
    });

    // a saved theme that's no longer offered: the page's head has already asked for it, so go back to the default
    if ((document.documentElement.dataset.theme ?? DEFAULT) !== current) apply(current);
    else {
        applyArt(byId(current));
        renderPicker();
    }

    window.Theme = { list: THEMES, get current() { return current; }, apply };
})();
