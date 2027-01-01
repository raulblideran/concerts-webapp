// Service worker: makes the site installable, and keeps a copy of it all on the device for when there's no signal
// (or hardly any). Served by the /sw.js endpoint in Program.cs, which fills in the placeholders below, so every
// deploy produces a new worker.
//
// The installed app asks for the whole copy (js/pwa.js posts "save"); an ordinary browser tab only keeps what it
// has opened. Four caches:
//   concerts-<stamp>  pages, scripts, styles, pictures of the design: replaced by each deploy
//   offline-data      the concerts, bands and venues, and when they were saved
//   offline-images    posters, the bands' pictures and the small copies of your photos
//   offline-fonts     Google Fonts and the QR-code library
const VERSION = "{{stamp}}";
const DEV = "{{environment}}" === "Development";
const SHELL_FILES = "{{shell}}"; // the list itself, once served
const CACHE = `concerts-${VERSION}`;
const DATA = "offline-data";
const IMAGES = "offline-images";
const FONTS = "offline-fonts";
const OFFLINE_URL = "/offline.html";
const STATE = "/offline-state"; // in offline-data: { at, version, complete }, read by js/pwa.js

// Pages that work offline (and any band's, which is one page for them all). The form needs the network anyway.
const BAND = "/bands/0";
const PAGES = ["/", "/upcoming", "/bands", "/venues", "/gallery", "/stats", BAND];
const pageOf = (path) => (/^\/bands\/\d+$/.test(path) ? BAND : path === "/index.html" ? "/" : path.replace(/\.html$/, ""));
const EXTRAS = [OFFLINE_URL, "/manifest.webmanifest", "/favicon.svg", "/favicon-32.png", "/apple-touch-icon.png"];
// Read-only, anonymous data. Everything else under /api/ (sign-in, users, lookups, edits, set lists) always goes
// straight to the network and is never kept.
const API = ["/api/concerts", "/api/bands", "/api/venues", "/api/photos", "/api/lookup/status"];
const REQUIRED = new Set(["/api/concerts", "/api/bands"]); // without these there's no copy
const CDN_HOSTS = new Set(["fonts.googleapis.com", "fonts.gstatic.com", "cdnjs.cloudflare.com"]);
const WAIT_MS = 4000; // a weak signal: how long before the saved copy is shown instead
const WEAK_WAIT_MS = 1000; // the same, once it has just been that slow
const LATE_MS = 15000; // how much longer the real answer has to arrive for next time, so requests don't pile up
const AFTER_EDIT_MS = 60000; // after an edit, wait for the real answer, so the change never looks lost

const MATCH = { ignoreVary: true };
let weakUntil = 0;
let editedAt = 0;

self.addEventListener("install", (event) => {
    event.waitUntil(
        (async () => {
            const cache = await caches.open(CACHE);
            await cache.addAll([OFFLINE_URL, "/icons/icon-192.png", "/favicon.svg"]);
            // With a copy on this device, the new version is downloaded whole before it takes over: if the
            // connection drops, the old one stays, still working.
            const state = await readState();
            if (state) {
                await saveShell();
                await writeState({ ...state, version: VERSION });
            }
            await self.skipWaiting();
        })(),
    );
});

self.addEventListener("activate", (event) => {
    event.waitUntil(
        caches
            .keys()
            .then((keys) => Promise.all(keys.filter((k) => k.startsWith("concerts-") && k !== CACHE).map((k) => caches.delete(k))))
            .then(() => self.clients.claim()),
    );
});

// ---------- answering the pages ----------

self.addEventListener("fetch", (event) => {
    const req = event.request;
    const url = new URL(req.url);
    const own = url.origin === location.origin;
    if (req.method !== "GET") {
        if (own && url.pathname.startsWith("/api/") && !url.pathname.startsWith("/api/auth/")) editedAt = Date.now();
        return;
    }

    if (req.mode === "navigate") {
        if (!own) return;
        const page = pageOf(url.pathname);
        if (PAGES.includes(page)) event.respondWith(networkFirst(event, CACHE, page, { keep: isThisVersion, fallback: OFFLINE_URL }));
        else if (!url.pathname.startsWith("/api/")) event.respondWith(fetch(req).catch(() => caches.match(OFFLINE_URL)));
        return;
    }

    if (!own) {
        if (CDN_HOSTS.has(url.hostname)) event.respondWith(font(req));
        return;
    }

    if (url.pathname.startsWith("/api/")) {
        const path = url.pathname.replace(/\/$/, "");
        if (/^\/api\/(bands\/\d+\/image\/\w+|concerts\/\d+\/poster|photos\/\d+\/small)$/.test(path)) event.respondWith(picture(event, url));
        else if (API.includes(path) && !url.search) event.respondWith(networkFirst(event, DATA, path));
        else {
            const saved = derived(path);
            if (saved) event.respondWith(networkOr(event, saved));
        }
        return;
    }
    // In development `dotnet watch` hot-reloads files without changing their ?v= stamp,
    // so never serve them from the cache there.
    if (DEV) event.respondWith(networkFirst(event, CACHE, req));
    else if (url.searchParams.has("v")) event.respondWith(versioned(req)); // versioned scripts/styles never change
    else event.respondWith(staleWhileRevalidate(req));
});

const isThisVersion = async (res) => (await res.text()).includes(VERSION);

// The network's answer, or the saved one when there's no connection, the server is down, or it's taking too long.
//   saved()     the saved answer, or undefined
//   arrived(p)  p: the network's answer, on its way
async function networkOr(event, saved, arrived = () => {}) {
    const stop = new AbortController();
    const network = fetch(event.request, { signal: stop.signal });
    arrived(network);
    event.waitUntil(network.catch(() => {}));
    const wait = Date.now() - editedAt < AFTER_EDIT_MS ? null : Date.now() < weakUntil ? WEAK_WAIT_MS : WAIT_MS;
    let res = null, error = null;
    try {
        res = await (wait === null ? network : Promise.race([network, new Promise((r) => setTimeout(r, wait, null))]));
        if (!res) weakUntil = Date.now() + 30000;
    } catch (e) {
        error = e;
    }
    if (res && res.status < 500) return res;
    const copy = await saved().catch(() => undefined);
    if (copy) {
        if (!res && !error) setTimeout(() => stop.abort(), LATE_MS);
        return copy;
    }
    if (error) throw error;
    return res ?? network; // nothing saved: it's worth waiting for
}

// The same, keeping the network's answer for next time, even one that comes too late.
//   keep(res)   false: don't keep this one
async function networkFirst(event, cacheName, key, { keep = async () => true, fallback } = {}) {
    let done;
    event.waitUntil(new Promise((r) => (done = r)));
    const store = (network) =>
        network
            .then(async (res) => {
                if (!res.ok) return;
                const copy = res.clone(); // before the page starts reading it
                if (await keep(copy.clone())) await (await caches.open(cacheName)).put(key, copy);
            })
            .catch(() => {})
            .finally(done);
    try {
        return await networkOr(event, async () => (await caches.open(cacheName)).match(key, MATCH), store);
    } catch (e) {
        const page = fallback && (await caches.match(fallback));
        if (page) return page;
        throw e;
    }
}

async function versioned(req) {
    const cache = await caches.open(CACHE);
    const cached = await cache.match(req, MATCH);
    if (cached) return cached;
    try {
        const res = await fetch(req);
        if (res.ok) cache.put(req, res.clone()).catch(() => {});
        return res;
    } catch (e) {
        // the page is from another deploy than this copy: its own version of the file is better than none
        const other = await cache.match(req, { ...MATCH, ignoreSearch: true });
        if (other) return other;
        throw e;
    }
}

async function staleWhileRevalidate(req) {
    const cache = await caches.open(CACHE);
    const cached = await cache.match(req, MATCH);
    const network = fetch(req).then((res) => {
        if (res.ok) cache.put(req, res.clone()).catch(() => {});
        return res;
    });
    if (!cached) return network;
    network.catch(() => {});
    return cached;
}

// Asked for with CORS: an answer the browser hides from us counts for megabytes against the site's storage.
const cors = (url, init) => fetch(url, { mode: "cors", credentials: "omit", ...init });

async function font(req) {
    const cache = await caches.open(FONTS);
    const cached = await cache.match(req.url, MATCH);
    if (cached) return cached;
    const res = await cors(req.url).catch(() => fetch(req));
    if (res.ok) cache.put(req.url, res.clone()).catch(() => {});
    return res;
}

// A picture's address changes with the picture (?v=), so the saved one is always the right one.
async function picture(event, url) {
    const cached = await (await caches.open(IMAGES)).match(url.href, MATCH);
    if (cached) return cached;
    // not left hanging (see LATE_MS): the page draws something instead
    const stop = new AbortController();
    const timer = setTimeout(() => stop.abort(), WAIT_MS + LATE_MS);
    return fetch(event.request, { signal: stop.signal }).finally(() => clearTimeout(timer));
}

// ---------- answers worked out from what's saved ----------

async function savedJson(path) {
    const res = await (await caches.open(DATA)).match(path, MATCH);
    return res && res.json();
}

const json = (value, headers = {}) => new Response(JSON.stringify(value), { headers: { "Content-Type": "application/json; charset=utf-8", ...headers } });
const notFound = () => new Response("{}", { status: 404, headers: { "Content-Type": "application/json" } });

// What answers this address from the saved data, or null when nothing can: one concert or one band, out of all of them
function derived(path) {
    const m = path.match(/^(\/api\/(?:concerts|bands))\/(\d+)$/);
    return m && (async () => {
        const all = await savedJson(m[1]);
        const one = all?.find((x) => x.id === Number(m[2]));
        return all && (one ? json(one) : notFound());
    });
}

// ---------- saving it all ----------

let saving = null;
self.addEventListener("message", (event) => {
    if (event.data?.type !== "save") return;
    saving ??= save()
        .catch((e) => {
            console.warn("Couldn't finish the offline copy", e);
            return tell({ failed: true });
        })
        .finally(() => (saving = null));
    event.waitUntil(saving);
});

async function tell(message) {
    for (const client of await self.clients.matchAll({ includeUncontrolled: true })) client.postMessage({ type: "offline", ...message });
}

async function readState() {
    return savedJson(STATE);
}
async function writeState(state) {
    await (await caches.open(DATA)).put(STATE, json(state));
}

// The data first (it's small, and what matters most in a queue outside), then the pages, then the pictures. Whatever is
// already here isn't fetched again, so one that was cut off carries on from there.
async function save() {
    await tell({ done: 0, total: 0 });
    const data = await saveData();
    const at = new Date().toISOString();
    const before = await readState();
    await writeState({ at, version: before?.version ?? null, complete: false });
    await tell({ done: 0, total: 0 });
    await saveShell();
    await writeState({ at, version: VERSION, complete: false });
    const missing = await savePictures(data);
    await writeState({ at, version: VERSION, complete: true, missing });
    await tell({ finished: true });
}

async function fetchOk(url, init = {}) {
    const res = await fetch(url, { signal: AbortSignal.timeout(60000), ...init });
    if (!res.ok) throw new Error(`HTTP ${res.status} for ${url}`);
    return res;
}

async function saveData() {
    const answers = await Promise.all(
        API.map(async (path) => {
            try {
                const res = await fetchOk(path, { cache: "no-store" });
                return [path, new Response(await res.blob(), { headers: res.headers })]; // all of it, before any is kept
            } catch (e) {
                if (REQUIRED.has(path)) throw e;
                return [path, null]; // the last one saved stays
            }
        }),
    );
    const cache = await caches.open(DATA);
    for (const [path, res] of answers) if (res) await cache.put(path, res);
    const [concerts, bands, photos] = await Promise.all(["/api/concerts", "/api/bands", "/api/photos"].map(savedJson));
    return { concerts, bands, photos: photos ?? [] };
}

async function saveShell() {
    const cache = await caches.open(CACHE);
    const have = new Set((await cache.keys()).map((r) => r.url));
    const urls = [...PAGES, ...EXTRAS, ...SHELL_FILES].filter((u) => !have.has(new URL(u, location.origin).href));
    await pool(urls, 6, async (url) => {
        const res = await fetchOk(url);
        if (PAGES.includes(url) && !(await isThisVersion(res.clone()))) throw new Error(`${url} is from another version`);
        await cache.put(url, res);
    });
    await saveFonts(cache).catch((e) => console.warn("Not every font was saved", e)); // the system's stand in
}

// The fonts the pages and themes ask for: Google's stylesheets, and the Latin files in them
async function saveFonts(shell) {
    const sheets = new Set();
    for (const url of ["/", ...SHELL_FILES.filter((f) => f.startsWith("/css/"))]) {
        const text = (await (await shell.match(url, MATCH))?.text()) ?? "";
        for (const [u] of text.matchAll(/https:\/\/(?:fonts\.googleapis\.com\/css2|cdnjs\.cloudflare\.com\/)[^"')\s]+/g)) sheets.add(u.replaceAll("&amp;", "&"));
    }
    const cache = await caches.open(FONTS);
    const keep = async (url) => {
        const cached = await cache.match(url, MATCH);
        if (cached) return cached;
        const res = await cors(url, { signal: AbortSignal.timeout(60000) });
        if (!res.ok) throw new Error(`HTTP ${res.status} for ${url}`);
        await cache.put(url, res.clone());
        return res;
    };
    const files = new Set();
    await pool([...sheets], 4, async (url) => {
        const css = await (await keep(url)).text();
        for (const [, file] of css.matchAll(/\/\* latin(?:-ext)? \*\/[^}]*?url\((https:[^)]+)\)/g)) files.add(file);
    });
    await pool([...files], 6, keep);
}

// Every poster, band picture and photo, and none that nothing uses any more. Returns how many couldn't be had.
async function savePictures({ concerts, bands, photos }) {
    const wanted = new Set();
    const add = (address) => address && wanted.add(new URL(address, location.origin).href);
    for (const c of concerts) add(c.posterUrl);
    for (const b of bands) [b.photoUrl, b.logoUrl, b.artUrl].forEach(add);
    for (const p of photos) add(`/api/photos/${p.id}/small?v=${p.v}`); // as js/gigs.js makes it; the big ones would fill the phone

    const cache = await caches.open(IMAGES);
    const have = new Set((await cache.keys()).map((r) => r.url));
    for (const url of have) if (!wanted.has(url)) await cache.delete(url);
    const todo = [...wanted].filter((u) => !have.has(u));
    const total = todo.length;
    let done = 0, missing = 0;
    await pool(todo, 6, async (url) => {
        const res = await fetch(url, { signal: AbortSignal.timeout(60000) }); // a dropped connection: carry on next time
        if (res.ok) await cache.put(url, res);
        else missing++; // gone: the page has something to draw instead
        done++;
        if (done % 5 === 0 || done === total) await tell({ done, total });
    });
    return missing;
}

// fn on each, a few at a time. Stops at the first that fails.
async function pool(list, size, fn) {
    const queue = [...list];
    let failed = false;
    await Promise.all(
        Array.from({ length: size }, async () => {
            while (queue.length && !failed) {
                try {
                    await fn(queue.shift());
                } catch (e) {
                    failed = true;
                    throw e;
                }
            }
        }),
    );
}
