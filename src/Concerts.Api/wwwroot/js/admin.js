// Editing, on every page that lists concerts: the Add button, and Edit and Delete in a concert's popup. The page has
// window.App { list?, reload(), getAll(), add? }; add: { label, run }, a page's own Add button in place of the concert's.
// Needs auth.js, gigs.js, concert-popup.js and concert-form.js.

(function () {
    const { api, dialog, esc } = Auth;
    const NEW_URL = document.body.dataset.list === "upcoming" ? "/concerts/new?upcoming" : "/concerts/new";

    // The page's own rows are fresh again: show the concert as it is now, or say where it went
    async function afterSave(saved, message) {
        await App.reload();
        const fresh = App.getAll().find((r) => r.id === saved.id);
        if (!fresh) return;
        if (App.list && fresh.list !== App.list) {
            ConcertPopup.close();
            const { page, name } = Gigs.LISTS[fresh.list];
            return UI.showSuccess(`${message}. It's on ${name}.`, { label: "Show it", run: () => (location.href = `${page}?concert=${fresh.id}`) });
        }
        App.showInView?.(fresh);
        ConcertPopup.open(fresh);
        UI.showSuccess(message);
    }

    // the form in a dialog: a concert to edit, or null to add one. band: one that's coming up, with them on it
    function openForm(row, { band = null } = {}) {
        const d = dialog(row ? `Edit ${esc(row.title)}` : "Add a concert", "", { wide: true });
        const form = ConcertForm.mount(d.body, row, {
            all: App.getAll(),
            list: band ? "upcoming" : App.list,
            band,
            pageLink: row ? Gigs.editUrl(row.id) : band ? `/concerts/new?upcoming&band=${encodeURIComponent(band)}` : NEW_URL,
            onCancel: () => d.requestClose(),
            async onSaved(saved, isNew) {
                d.close();
                await afterSave(saved, isNew ? `Added ${saved.title}` : `Saved ${saved.title}`);
            },
        });
        d.guard(form.isDirty);
    }
    // a plain click opens the dialog; Ctrl, Shift or the middle button open the full page
    function formLink(a, row) {
        a.onclick = (e) => {
            if (!UI.plainClick(e)) return;
            e.preventDefault();
            openForm(row);
        };
    }

    async function remove(row) {
        const sure = await Auth.confirm({
            title: `Delete ${row.title}?`,
            message: `${Gigs.whenText(row)} goes for good, with its ratings, notes${row.photoCount ? `, poster and your ${UI.plural(row.photoCount, "photo")} of it` : " and poster"}. This can't be undone.`,
            confirmLabel: "Delete",
            danger: true,
        });
        if (!sure) return;
        try {
            await api("DELETE", `/api/concerts/${row.id}`);
            ConcertPopup.close();
            await App.reload();
            UI.showSuccess(`Deleted ${row.title}`);
        } catch (e) {
            UI.showError(e.message);
        }
    }

    document.addEventListener("auth-changed", (e) => {
        const controls = document.getElementById("adminControls");
        if (controls) {
            controls.innerHTML = "";
            if (e.detail.canEdit && window.App?.add) {
                controls.innerHTML = `<button type="button" class="btn btn-primary">${esc(App.add.label)}</button>`;
                controls.firstElementChild.onclick = App.add.run;
            } else if (e.detail.canEdit) {
                controls.innerHTML = `
                    <span class="split">
                        <a href="${NEW_URL}" class="btn btn-primary" data-add>Add a concert</a>
                        <a href="${NEW_URL}" class="btn btn-primary split-end" title="Add a concert on its own page" aria-label="Add a concert on its own page">↗</a>
                    </span>`;
                formLink(controls.querySelector("[data-add]"), null);
            } else if (Auth.mustEnrolMfa()) {
                controls.innerHTML = `<button type="button" class="btn btn-warn">Set up 2FA to edit</button>`;
                controls.firstElementChild.onclick = Auth.openMfaSetup;
            }
        }
        const open = window.ConcertPopup?.current();
        if (open) ConcertPopup.refresh(open); // signed in or out with a popup open
    });

    window.Admin = {
        openForm,
        onPopupOpened(row) {
            const bar = document.getElementById("modalAdminBar");
            if (!bar || !Auth.me.canEdit) return;
            const url = Gigs.editUrl(row.id);
            bar.className = "modal-actions";
            bar.innerHTML = `
                <span class="split">
                    <a href="${url}" data-edit class="btn">Edit</a>
                    <a href="${url}" class="btn split-end" title="Edit on its own page" aria-label="Edit on its own page">↗</a>
                </span>
                <button type="button" data-delete class="btn btn-danger">Delete</button>`;
            formLink(bar.querySelector("[data-edit]"), row);
            bar.querySelector("[data-delete]").onclick = () => remove(row);
        },
    };
})();
