# concerts-webapp

The bands, concerts and festivals I've seen live, for **concerts.raulblideran.uk**. It's built like `movies-webapp`.

- **API:** ASP.NET Core 10 Minimal APIs, EF Core and SQLite.
- **Auth:** ASP.NET Core Identity with users, roles and TOTP two-factor.
- **Front end:** plain HTML, JS and CSS in `src/Concerts.Api/wwwroot`, with no build step.

The only thing your machine needs is **podman**. The .NET SDK lives in the dev container.

## Quick start

```bash
./dev.sh                                # build the image (first time), start the site → http://localhost:5090
./dev.sh create-user raul --role Admin  # create your account (asks for a password, 12+ characters)
./dev.sh seed                           # add the first two concerts
```

Then use **Sign in** in the top bar. The first time, you set up an authenticator app and get ten recovery codes to save.

Settings live in `.env.dev`, which is git-ignored and made from `.env.dev.example` on the first run. It's read when the
container starts, so after a change run `./dev.sh down` and `./dev.sh`.

| Variable | |
|---|---|
| `Lookup__SetlistFmKey` | your free key from [setlist.fm](https://www.setlist.fm/settings/api). Without it, a band's past shows and set lists are hidden and everything else works |
| `Auth__RequireMfa` | `true` (default): nobody can change anything until they've set up two-factor |

## dev.sh

| Command | |
|---|---|
| `./dev.sh` / `up` | `dotnet watch` in the pod `concerts-dev`; picks up changes to C#, HTML, CSS and JS |
| `./dev.sh test` | run the tests |
| `./dev.sh ef migrations add <Name>` | add a migration (applied when the app starts) |
| `./dev.sh seed` | add the concerts in `Import/seed.json`. Running it again only adds what's missing |
| `./dev.sh create-user <name> [--role Admin\|Editor]` | create a user |
| `./dev.sh lookup-bands [--all]` | look up the bands, tours and festivals that haven't been yet; with `--all`, every band again for newer pictures |
| `./dev.sh shell` / `./dev.sh dotnet …` | a shell, or any dotnet command, in the container |
| `./dev.sh rebuild` / `down` / `nuke` | rebuild the image; remove the pod; remove the pod **and** the database |

`concerts-data` is mounted at `/data` and holds `concerts.db`, your photos in `photos/` and the key ring for cookies
and two-factor. To look inside: `./dev.sh shell`, then `sqlite3 /data/concerts.db`.

## What's kept, and where it comes from

Everything you save is in our own database: concerts, acts, bands, tours, festivals, venues, prices and pictures. Your
own photos are files beside it. If one of these sites goes away, nothing you've saved does.

| Source | Gives | Key |
|---|---|---|
| [TheAudioDB](https://www.theaudiodb.com) | a band's genre, country, year formed and bio; a logo or picture when the ones below have none | none (their public one) |
| [Apple Music](https://music.apple.com) | a band's current photo, wide picture and logo, read from its public page | none |
| [Wikimedia Commons](https://commons.wikimedia.org) and [Wikidata](https://www.wikidata.org) | live photos, first the ones taken on a night you were there; drawn logos of bands, festivals and tours; and which band is which when two share a name | none |
| [Deezer](https://developers.deezer.com) | band names as you type, and a photo when Apple Music's is missing or only a logo | none |
| [OpenStreetMap](https://nominatim.org) | a venue's address, coordinates and website; the map | none |
| [Wikidata](https://www.wikidata.org) | a venue's capacity, where it has one | none |
| [setlist.fm](https://www.setlist.fm) | a band's past shows: date, venue, tour and who else played; set lists | free |
| a link you paste in Upcoming | the show on that page: date, venue, tour and support | none |

Pictures are copied into the database, shrunk to the size the site shows. **Choose pictures** on a band's page offers
every photo, wide picture and logo found, or takes your own file or link; what you choose is never replaced by a
lookup. Photos from Commons are credited to their photographer at the foot of the band's page, as their licences ask.

- **A tour's or festival's logo** is on every concert of it, in place of its name. Few have a free one to find, so the
  form has a place for yours under the Tour or Festival field: a file, or a link to one. See-through PNGs look best.
- A new band is looked up shortly after you save the concert. Pictures you chose yourself are never replaced.
- Set lists are fetched when you open a concert, credited to setlist.fm and kept in memory only, never in the database.
- Requests say they come from `concerts-webapp/1.0` and carry nothing about you.
- A venue saved without coordinates is looked for on OpenStreetMap in the background, so it's on the map too. It's only
  taken when its name and city leave no doubt; otherwise the Venues page says it isn't on the map yet.
- OpenStreetMap allows one search a second and none while you type, so the venue search runs on Enter or its button.

A concert is **upcoming** while its last day is today or later (UK time). The day after, it moves to Concerts by itself.

### Adding an upcoming concert

One box takes either of these, and you check the ticket it makes before adding it:

- **A few words:** `slipknot saturday 3 july wembley stadium`. With only a weekday, the calendar opens with those days
  marked. Without a year, it's the next one where the day and the date agree.
- **A link to the event.** The site reads the details a page publishes for search engines, or its title and description.
  A page with several shows lists them. Some sites refuse (Ticketmaster, See Tickets and Songkick do); then it uses what
  the link itself says, or asks you to type it.

No free service lists every upcoming show, so the site doesn't look for them by itself.

### Bands without a concert

**Add a band** on the Bands page keeps one you haven't seen, and **Want to see** puts it on a list of its own. Its page has
a search for dates, and **I've got a ticket**, which starts an upcoming concert with it. A band you added stays until you
remove it; any other goes when its last concert does.

## Gallery

Your own photos, which anyone can see: by show, one show at a time, or **Shuffle**, a wall that keeps changing.

- **Adding:** drop any number of photos or a folder on the page. Each is matched to a show by the date the camera wrote in
  it, or else by its file name; before 06:00 counts as the night before. You check the groups before anything is sent.
- **Bands at a festival:** choose whose set the photos are from as you add them, for a whole day's or for the ones you
  pick first. **Choose bands** on the festival's photos, or **Band** under a single one, does it later. The Gallery then
  shows them by band, with the festival's logo down the side.
- **Kept:** a WebP as big as the photo you gave, at quality 90 (about a quarter of a camera's JPEG), with copies 2560 and
  800 pixels long for the viewer and the grids. **The original file isn't kept**, so keep yours. What a camera writes
  into a photo, such as where it was taken, is removed.
- **Limits:** JPEG, PNG or WebP, up to 40 MB and 64 megapixels. An iPhone's HEIC works from the iPhone itself or from Safari.
- Deleting a concert deletes its photos. The same photo isn't added twice.

## Users and security

The same as `movies-webapp`.

- **Anyone can read the whole site without signing in**, including ticket prices, notes and who you went with. Link
  previews in chat apps leave those three out.
- **Roles.** An **Admin** manages concerts and users, an **Editor** only concerts. Changing anything needs two-factor.
- **No sign-up.** Admins add people from **Users** in the top bar, or with `create-user`.
- **Passwords** have at least 12 characters. Five wrong ones lock the account for 15 minutes, and signing in is limited
  to 10 tries a minute from one address.
- **Two-factor** uses an authenticator app, with ten one-time recovery codes. "Don't ask again on this device" lasts 30 days.
- **Cookies** are HttpOnly, `SameSite=Strict` and, outside development, Secure. Sessions are checked again every minute, so a
  lock or a reset applies almost at once.
- **Links to pictures** you paste are only fetched from the public internet, never from the server's own network.

## API

| | Who |
|---|---|
| `GET /api/concerts`, `/api/concerts/{id}`, `/api/concerts/{id}/poster` | anyone |
| `POST /api/concerts`, `PUT`/`DELETE /api/concerts/{id}` and its `/poster` | Editor |
| `GET /api/photos`, `/api/photos?concert={id}`, `/api/photos/{id}/{full\|screen\|small}` | anyone |
| `POST /api/concerts/{id}/photos` (one file), `PUT`/`DELETE /api/photos/{id}`, `PUT /api/photos/act` | Editor |
| `GET /api/bands`, `/api/bands/{id}`, `/api/bands/{id}/image/{photo\|logo\|art}` | anyone |
| `POST /api/bands`, `PUT /api/bands/{id}/want`, `DELETE /api/bands/{id}` (only one with no concerts) | Editor |
| `PUT /api/bands/{id}`, `POST …/lookup`, `GET …/pictures`, `PUT`/`DELETE …/image/{kind}`, `POST …/image/{kind}/choose` | Editor |
| `GET /api/tours/{id}/logo`, `/api/festivals/{id}/logo` | anyone |
| `PUT`/`DELETE` of the same two | Editor |
| `GET /api/venues` | anyone |
| `PUT /api/venues/{id}` | Editor |
| `GET /api/lookup/bands`, `/venues`, `/shows`, `/coming`, `/same-night` | Editor, 120 a minute |
| `GET /api/acts/{id}/setlist` | anyone |
| `GET /api/export.csv` | Editor |
| `/api/auth/*`, `/api/account/*` | signing in, and your own account |
| `/api/users/*` | Admin |

Saving a concert sends its whole line-up in order. An act with an `id` is changed, one without is added, and one left out is
removed. A band, tour, festival or venue is found by its id elsewhere or by name, and made if it's new, so a band you've
seen five times is one band.

## Layout

```
Containerfile, dev.sh           dev environment, and the image the server runs
deploy/                         the server: vps.sh (run from here), setup-server.sh, backups, quadlets, secrets/
src/Concerts.Api/
  Program.cs                    set-up, Identity, policies, rate limits, pages
  LinkPreview.cs                the og: tags chat apps read
  Cli.cs                        create-user, seed and lookup-bands
  Data/                         Concert and its acts, bands, tours, festivals, venues, pictures, photos, migrations
  Endpoints/                    concerts, photos, bands and venues, tours' and festivals' logos, lookups, auth, users
  Services/                     saving a concert, the clients for the sites above; PhotoStore.cs converts and keeps
                                photos; ComingShows.cs reads links (EventPages.cs) and words (ShowWords.cs)
  Import/                       seed.json and its logos, the CSV export
  wwwroot/
    partials/                   what the pages share: <!-- include topbar /bands -->
    index.html, upcoming.html   Concerts and Upcoming, both run by js/app.js
    bands, band, venues, stats  one script each, with the page's name
    js/gigs.js                  how a concert is shown: titles, dates, covers, posters
    js/concert-form.js          the add and edit form, in a popup or on its own page (edit.html)
    js/concert-popup.js         the concert, as a concert ticket; js/ticket-image.js draws it as a picture to share
    gallery.html                js/gallery.js, with js/photo-viewer.js, photo-upload.js and photo-bands.js; css/photos.css
    js/stage.js, js/views.js    the views; js/filters.js the filters; js/charts.js the charts
    js/auth.js                  signing in, two-factor, account and users
    js/theme.js, css/themes/    the themes
    sw.js, js/pwa.js            the installed app and its offline copy
tests/Concerts.Api.Tests/       the real app on an in-memory database, with a pretend internet
```

## Themes

**Front row** is the default, in `css/site.css`. **80s Rock**, **GTA VI**, **Ice Nine Kills**, **Download**,
**From Zero** (Linkin Park) and **Photo pit** (black and white) are each one file in `css/themes/`, an entry in
`js/theme.js` for the banner, and a background in `img/bg/` (GTA VI's is with its pictures).
A theme mostly sets the colours and lettering at the top of `site.css`. Its seven chart colours are checked for
colour-blind readers.

## Offline

Installed as an app, the site keeps a copy of itself on the device: every page but the forms, all concerts, bands and
venues, their pictures, and the small copies of your photos. It saves when opened, at most once an hour or after an edit, and with **Update now** in the
account menu. Changes, signing in, set lists and the map's streets need a connection. A browser tab only keeps what
it has opened.

## Production (concerts.raulblideran.uk)

Runs on the same VPS as `movies-webapp` (Rocky Linux 10), beside it and apart from it: a user, pod, database, backups
and Cloudflare Tunnel of its own. Nothing here touches the movies site. There are **no open web ports**: `cloudflared`
keeps an outbound tunnel open, and the tunnel's published route sends `concerts.raulblideran.uk` to
`http://localhost:8080`.

- **App user:** `concerts` (no sudo, no login shell) runs everything with rootless podman quadlets (`deploy/quadlet/`).
- **Pod:** the app and `cloudflared` share it, which is why the movies site's tunnel can't be used. The app's files are
  read-only, apart from the `concerts-data` volume, which holds the database, photos and key ring.
- **Updates:** GitHub Actions publishes `ghcr.io/raulblideran/concerts-webapp:latest` on every push to `main`, and
  `podman-auto-update` looks for it every 2 minutes. **A push is a deployment.**
- **Backups:** every night at about 04:00 to `/home/concerts/backups`, keeping 30 days of the database and one copy of
  every photo. Photos you delete on the site stay in the backup.

From this repo (the server address is in `deploy/secrets/host`):

```bash
./deploy/vps.sh status                      # services and timers
./deploy/vps.sh check                       # ask the app itself, without going through Cloudflare
./deploy/vps.sh logs [app|tunnel]
./deploy/vps.sh create-user <name> --role Admin
./deploy/vps.sh seed                        # add the first concerts that aren't there
./deploy/vps.sh lookup-bands [--all]        # look up bands, tours and festivals now
./deploy/vps.sh update                      # pull the latest image right now
./deploy/vps.sh push-image                  # deploy a local build, without GitHub
./deploy/vps.sh backup                      # back up and download to ./backups/, with the photos that aren't there yet
./deploy/vps.sh install                     # re-apply config after editing deploy/ or deploy/secrets/
./deploy/vps.sh restore <backup.db>         # replace the live database with a backup, and put back its photos
./deploy/vps.sh reset-db                    # back up, then wipe everything live (concerts, photos and users)
```

Secrets live in `deploy/secrets/` (git-ignored; see the `*.example` files):
- `host`: the server, e.g. `raul@203.0.113.10`
- `app.env`: the setlist.fm key
- `ghcr.env`: a **classic** GitHub token with only `read:packages`; the movies site's works. Without it, auto-update is
  off and you deploy with `push-image`.
- `cloudflared.env`: tunnel token. Until there's one, the site runs but can't be reached from outside.

### The first deployment

1. Create an empty private GitHub repository, `concerts-webapp`. Push `main`, and wait for the **build** workflow.
2. `./deploy/vps.sh install`, then `./deploy/vps.sh check`.
3. Either start afresh with `create-user <name> --role Admin` and `seed`, or take your local database along, with its
   concerts, ratings, pictures, photos, account and two-factor:
   ```bash
   podman exec concerts-dev-app sqlite3 /data/concerts.db ".backup '/tmp/local.db'"
   mkdir -p backups && podman cp concerts-dev-app:/tmp/local.db backups/local.db
   podman cp concerts-dev-app:/data/photos backups/   # if you've added any; restore looks for them beside the file
   ./deploy/vps.sh restore backups/local.db
   ```
4. In Cloudflare Zero Trust, under Networks → Tunnels, create a tunnel called `concerts`. Put its token in
   `deploy/secrets/cloudflared.env` and run `install` again.
5. Give the tunnel a published route: `concerts.raulblideran.uk` to `http://localhost:8080`.

On a new server, set it up with `movies-webapp`'s `build-cloud-init.sh` and `migrate.sh` first (SSH, firewall, updates),
then do steps 2 and 4 here and `restore` the newest backup.
