// The form as a page of its own: /concerts/new (?upcoming, ?upcoming&band=Ghost) and /concerts/{id}/edit. Needs auth.js, gigs.js and concert-form.js.

(function () {
    const { esc } = Auth;
    const id = Number(location.pathname.match(/^\/concerts\/(\d+)\/edit/)?.[1]) || null;
    const root = document.getElementById("editorRoot");
    const heading = document.getElementById("pageTitle");
    let mounted = false;
    let form = null;

    // Leaving with unsaved changes asks first. Links on the page ask with the site's own dialog; closing the tab,
    // reloading or the browser's Back can only use the browser's.
    addEventListener("beforeunload", (e) => {
        if (!form?.isDirty()) return;
        e.preventDefault();
        e.returnValue = "";
    });
    document.addEventListener("click", async (e) => {
        const a = e.target.closest("a[href]");
        if (!a || !form?.isDirty() || a.target === "_blank" || !UI.plainClick(e) || new URL(a.href, location.href).origin !== location.origin) return;
        e.preventDefault();
        if (!(await Auth.confirmDiscard())) return;
        form.markClean();
        location.href = a.href;
    });

    const concerts = Gigs.loadAll();
    concerts.catch(() => {}); // told below, once it's needed
    function setHeading(words) {
        heading.textContent = words;
        document.title = `${words} | Concerts`;
    }
    setHeading(id ? "Edit concert" : "Add a concert");

    function message(html) {
        mounted = false;
        root.innerHTML = html;
    }

    async function render(me) {
        if (!me.canEdit) {
            const mfa = Auth.mustEnrolMfa();
            message(`
                <div class="empty">
                    <h2>${mfa ? "Set up 2FA first" : "Sign in to edit"}</h2>
                    <p class="muted">${mfa ? "You need two-factor authentication before you can make changes." : "Only editors can add or change concerts."}</p>
                    <button type="button" class="btn btn-primary" data-go>${mfa ? "Set up 2FA" : "Sign in"}</button>
                </div>`);
            root.querySelector("[data-go]").onclick = mfa ? Auth.openMfaSetup : Auth.openLogin;
            return;
        }
        if (mounted) return;
        let rows;
        try {
            rows = await concerts;
        } catch (e) {
            return message(`<p class="status-bad">Couldn't load the concerts: ${esc(e.message)}</p>`);
        }
        const row = id ? rows.find((r) => r.id === id) : null;
        if (id && !row) return message(`<div class="empty"><h2>That concert isn't here</h2><p class="muted">It may have been deleted.</p></div>`);
        if (row) {
            setHeading(`Edit ${row.title}`);
            const back = document.getElementById("backLink");
            back.href = Gigs.link(row);
            back.textContent = `Back to ${row.title}`;
        }
        mounted = true;
        const params = new URLSearchParams(location.search);
        form = ConcertForm.mount(root, row, {
            all: rows,
            list: params.has("upcoming") ? "upcoming" : "seen",
            band: params.get("band"),
            async onCancel() {
                if (form.isDirty() && !(await Auth.confirmDiscard())) return;
                form.markClean(); // asked already: not again on the way out
                if (history.length > 1 && document.referrer.startsWith(location.origin)) history.back();
                else location.href = row ? Gigs.link(row) : "/";
            },
            onSaved: (saved) => (location.href = Gigs.link(saved)),
        });
    }

    document.addEventListener("auth-changed", (e) => render(e.detail));
})();
