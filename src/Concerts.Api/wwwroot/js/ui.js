// Small pieces every page shares: escaping, money, the View menu and the table view.

(function () {
    const esc = (v) =>
        String(v ?? "").replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;").replace(/"/g, "&quot;").replace(/'/g, "&#39;");

    // "£53.60", "€40.00"
    const formats = new Map();
    const money = (v, currency = "GBP") => {
        if (v == null) return "";
        if (!formats.has(currency)) {
            try {
                formats.set(currency, new Intl.NumberFormat("en-GB", { style: "currency", currency, currencyDisplay: "narrowSymbol" }));
            } catch {
                formats.set(currency, { format: (n) => `${Number(n).toFixed(2)} ${currency}` });
            }
        }
        return formats.get(currency).format(v);
    };
    const plural = (n, one, many = `${one}s`) => `${Number(n).toLocaleString("en-GB")} ${n === 1 ? one : many}`;

    // ---------- table view ----------
    // columns: [{ key, label, value: row => sortable value, html?: row => cell html, num?: true, wrap?: true }]
    // The row last opened stays highlighted (by its id, so it survives re-sorting and saving), to show where you were.
    function renderTable(container, { rows, columns, sort, onSort, onRow, caption }) {
        const marked = container.dataset.marked;
        const col = columns.find((c) => c.key === sort?.key);
        const sorted = col
            ? [...rows].sort((a, b) => {
                  const x = col.value(a), y = col.value(b);
                  const empty = (v) => v == null || v === "";
                  if (empty(x) !== empty(y)) return empty(x) ? 1 : -1; // blanks last either way
                  const c = typeof x === "number" && typeof y === "number" ? x - y : String(x).localeCompare(String(y));
                  return sort.dir === "desc" ? -c : c;
              })
            : rows;
        container.innerHTML = `
            <div class="data-table-wrap">
                <table class="data-table">
                    ${caption ? `<caption class="sr-only">${esc(caption)}</caption>` : ""}
                    <thead><tr>${columns
                        .map((c) => {
                            const on = c.key === sort?.key;
                            return `<th scope="col"${c.num ? ' class="num"' : ""} aria-sort="${on ? (sort.dir === "desc" ? "descending" : "ascending") : "none"}"><button type="button" data-sort-key="${c.key}">${esc(c.label)}<span aria-hidden="true">${on ? (sort.dir === "desc" ? " ▾" : " ▲") : ""}</span></button></th>`;
                        })
                        .join("")}</tr></thead>
                    <tbody>${sorted
                        .map(
                            (r, i) =>
                                `<tr tabindex="0" data-i="${i}"${r.id != null && String(r.id) === marked ? ' class="is-marked"' : ""}>${columns
                                    .map((c, k) => {
                                        const v = c.html ? c.html(r) : esc(c.value(r) ?? "");
                                        const cls = [c.num && "num", c.wrap && "wrap"].filter(Boolean).join(" ");
                                        return k === 0 ? `<th scope="row">${v}</th>` : `<td${cls ? ` class="${cls}"` : ""}>${v}</td>`;
                                    })
                                    .join("")}</tr>`,
                        )
                        .join("")}</tbody>
                </table>
            </div>`;
        container.querySelectorAll("[data-sort-key]").forEach((b) => {
            b.onclick = () => {
                const key = b.dataset.sortKey;
                onSort({ key, dir: sort?.key === key && sort.dir === "asc" ? "desc" : "asc" });
            };
        });
        container.querySelectorAll("tbody tr").forEach((tr) => {
            const open = () => {
                const row = sorted[Number(tr.dataset.i)];
                container.querySelectorAll("tbody tr.is-marked").forEach((m) => m.classList.remove("is-marked"));
                tr.classList.add("is-marked");
                if (row.id != null) container.dataset.marked = String(row.id);
                onRow?.(row, sorted);
            };
            tr.onclick = open;
            tr.onkeydown = (e) => {
                if (e.key === "Enter") open();
            };
        });
        return sorted;
    }

    const icon = (body) => `<svg class="view-icon" viewBox="0 0 20 20" fill="currentColor" aria-hidden="true">${body}</svg>`;
    const VIEW_ICONS = {
        stage: icon(`<path d="M1 3h18v9H1z"/><path d="M1 14h3v4H1zm5 0h3v4H6zm5 0h3v4h-3zm5 0h3v4h-3z"/>`),
        grid: icon(`<path d="M2 2h4v7H2zm6 0h4v7H8zm6 0h4v7h-4zM2 11h4v7H2zm6 0h4v7H8zm6 0h4v7h-4z"/>`),
        spines: icon(`<path d="M1 3h3v13H1zm4 0h2v13H5zm3 0h4v13H8zm5.5.6 2.6-.7 3.4 12.6-2.6.7zM1 17h18v1.5H1z"/>`),
        flow: icon(`<path d="M6.5 3h7v14h-7zM1 6l3.5-1v10L1 14zm18 0-3.5-1v10l3.5-1z"/>`),
        wall: icon(`<path d="M1 1h9v11H1zm10 0h4v5h-4zm5 0h3v5h-3zm-5 6h4v5h-4zm5 0h3v5h-3zM1 13h4v6H1zm5 0h4v6H6zm5 0h8v6h-8z"/>`),
        scenes: icon(`<path d="M1 3h8.5v6H1zm9.5 0H19v6h-8.5zM1 11h8.5v6H1zm9.5 0H19v6h-8.5z"/>`),
        table: icon(`<path d="M1 3h18v3H1zm0 4.5h18V9H1zm0 3h18V12H1zm0 3h18V15H1zm0 3h18V18H1z"/>`),
    };

    // The menu of a page's views ([[view, label], …], the first is its default).
    // The choice is remembered per page in this browser.
    function viewToggle(slot, onChange, { views, key }) {
        const fallback = views[0][0];
        const read = () => {
            try {
                return localStorage.getItem(key) ?? fallback;
            } catch {
                return fallback;
            }
        };
        let view = fallback;
        document.addEventListener("click", (e) => {
            if (e.target.isConnected && !slot.contains(e.target)) {
                slot.querySelector(".menu")?.classList.add("hidden");
                slot.querySelector("[data-view-button]")?.setAttribute("aria-expanded", "false");
            }
        });
        function render() {
            const chosen = read();
            view = views.some(([v]) => v === chosen) ? chosen : fallback;
            slot.innerHTML = `
                <div class="menu-wrap">
                    <button type="button" class="btn" data-view-button aria-haspopup="menu" aria-expanded="false">${VIEW_ICONS[view]}<span class="btn-prefix">View:</span> ${views.find(([v]) => v === view)[1]} <span class="caret" aria-hidden="true">▾</span></button>
                    <div class="menu view-menu hidden" role="menu" aria-label="View">
                        ${views.map(([v, name]) => `<button type="button" role="menuitemradio" aria-checked="${v === view}" data-view="${v}">${VIEW_ICONS[v]}${name}</button>`).join("")}
                    </div>
                </div>`;
            const button = slot.querySelector("[data-view-button]");
            const menu = slot.querySelector(".menu");
            const items = [...menu.children];
            const setOpen = (open) => {
                menu.classList.toggle("hidden", !open);
                button.setAttribute("aria-expanded", String(open));
                if (open) items.find((b) => b.dataset.view === view).focus();
            };
            button.onclick = () => setOpen(menu.classList.contains("hidden"));
            menu.onkeydown = (e) => {
                const i = items.indexOf(document.activeElement);
                if (e.key === "ArrowDown") items[(i + 1) % items.length].focus();
                else if (e.key === "ArrowUp") items[(i - 1 + items.length) % items.length].focus();
                else if (e.key === "Escape") {
                    setOpen(false);
                    button.focus();
                } else {
                    if (e.key === "Tab") setOpen(false);
                    return;
                }
                e.preventDefault();
                e.stopPropagation();
            };
            for (const b of items)
                b.onclick = () => {
                    try {
                        localStorage.setItem(key, b.dataset.view);
                    } catch {
                        // storage unavailable: the choice lasts until the page is closed
                    }
                    render();
                    slot.querySelector("[data-view-button]").focus();
                    onChange(view);
                };
        }
        render();
        return { get: () => view };
    }

    // The corner of a cover that opens it straight away, where a click on the cover only brings it forward (the
    // stage's strip and the flow). For the pointer only: from the keyboard, Enter already opens the current one.
    const coverOpen = `<span class="cover-open" title="Open details" aria-hidden="true"><svg viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M9.5 3H13v3.5M13 3 9 7M6.5 13H3V9.5M3 13l4-4"/></svg></span>`;

    // the page's own toasts (#error and #success, in the page)
    function toast(id, message, ms, action) {
        const el = document.getElementById(id);
        if (!el) return;
        el.textContent = message;
        if (action) {
            const button = document.createElement("button");
            button.type = "button";
            button.className = "toast-action";
            button.textContent = action.label;
            button.onclick = () => {
                el.classList.add("hidden");
                action.run();
            };
            el.append(" ", button);
        }
        el.classList.remove("hidden");
        clearTimeout(el._timer);
        el._timer = setTimeout(() => el.classList.add("hidden"), ms);
    }
    const showError = (message) => toast("error", message, 8000);
    // action: optional { label, run }, a button on the toast, which then stays up longer
    const showSuccess = (message, action) => toast("success", message, action ? 8000 : 3000, action);

    // .is-stuck on the toolbar (or the stats page's filters) while the page scrolls under it: only then is there a band behind it
    const bar = document.querySelector(".toolbar, .stats-filters");
    if (bar) {
        const mark = () => bar.classList.toggle("is-stuck", bar.getBoundingClientRect().top <= 0);
        addEventListener("scroll", mark, { passive: true });
        addEventListener("resize", mark);
        mark();
    }

    // a click with no modifier: the page handles it, anything else is the browser's (a new tab)
    const plainClick = (e) => e.button === 0 && !e.ctrlKey && !e.metaKey && !e.shiftKey && !e.altKey;

    window.UI = { esc, money, plural, renderTable, viewToggle, coverOpen, showError, showSuccess, plainClick };
})();
