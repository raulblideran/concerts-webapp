#!/usr/bin/env bash
# Manage the live site from your machine.
#
#   ./deploy/vps.sh install          first-time setup / re-apply config (copies deploy files + secrets, runs setup-server.sh)
#   ./deploy/vps.sh check            ask the app itself whether it's well, without going through Cloudflare
#   ./deploy/vps.sh status | logs [app|tunnel]
#   ./deploy/vps.sh update           pull & restart now (instead of waiting for the 2-minute auto-update)
#   ./deploy/vps.sh push-image       build the image locally and copy it to the server (no registry needed)
#   ./deploy/vps.sh create-user <name> [--role Admin|Editor]
#   ./deploy/vps.sh delete-user <name>
#   ./deploy/vps.sh seed             add the first concerts (Import/seed.json) that aren't there
#   ./deploy/vps.sh lookup-bands [--all]   look up bands, tours and festivals now
#   ./deploy/vps.sh backup           run a backup now and download it to ./backups/, with the photos you don't have yet
#   ./deploy/vps.sh ssh
#
#   ./deploy/vps.sh restore <backup.db>  replace the live database with a backup, and put back its photos (app restarts);
#                                        the photos come from the server's backup, or the "photos" folder beside the file
#   ./deploy/vps.sh reset-db             back up, then delete everything live: concerts, photos, users (app restarts empty)
#
# The server address comes from deploy/secrets/host (e.g. "raul@203.0.113.10"), or $VPS_HOST.
# Everything runs as the server's "concerts" user. The movies site has its own user, and its own copy of this script.
# shellcheck disable=SC2029  # the remote command lines are put together here on purpose
set -euo pipefail
DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
IMAGE=ghcr.io/raulblideran/concerts-webapp:latest

cmd="${1:-status}"; shift || true
case "$cmd" in
    install|check|status|logs|update|push-image|create-user|delete-user|seed|lookup-bands|backup|ssh|restore|reset-db) ;;
    *) sed -n '2,/^# shellcheck/{/^# shellcheck/!s/^# \{0,1\}//p}' "$0"; exit 1 ;;
esac

HOST_FILE="$DIR/secrets/host"
if [[ -n "${VPS_HOST:-}" ]]; then
    HOST="$VPS_HOST"
else
    [[ -f "$HOST_FILE" ]] || { echo "Put the server address in deploy/secrets/host, e.g. raul@1.2.3.4" >&2; exit 1; }
    HOST="$(tr -d '[:space:]' < "$HOST_FILE")"
fi

# What a shell of the "concerts" user needs to reach its own systemd and podman. Expanded on the server.
# shellcheck disable=SC2016
ENV_SETUP='cd ~; export XDG_RUNTIME_DIR=/run/user/$(id -u) DBUS_SESSION_BUS_ADDRESS=unix:path=/run/user/$(id -u)/bus'

# Run a script as the "concerts" user, its arguments as $1, $2…; what's piped in is the script's input.
script_as_concerts() {
    local line; printf -v line '%q ' bash -c "set -euo pipefail; $ENV_SETUP; $1" concerts "${@:2}"
    ssh "$HOST" "cd / && sudo -H -u concerts $line"
}
# Run one command as the "concerts" user.
# shellcheck disable=SC2016
as_concerts() { script_as_concerts '"$@"' "$@"; }
# Run one of the app's own commands (src/Concerts.Api/Cli.cs) next to the running site.
app_command() {
    as_concerts podman run --rm -i --read-only -v concerts-data:/data --env-file .config/concerts/app.env "$IMAGE" "$@"
}

case "$cmd" in
    install)
        for f in app.env ghcr.env; do
            [[ -f "$DIR/secrets/$f" ]] || { echo "Missing deploy/secrets/$f (see deploy/secrets/$f.example)" >&2; exit 1; }
        done
        files=(quadlet secrets/app.env secrets/ghcr.env backup.sh concerts-backup.service concerts-backup.timer
            podman-auto-update.timer.conf setup-server.sh)
        [[ ! -f "$DIR/secrets/cloudflared.env" ]] || files+=(secrets/cloudflared.env)
        tmp="$(ssh "$HOST" mktemp -d)"
        # it holds the secrets: gone afterwards, whatever happens
        # shellcheck disable=SC2064
        trap "ssh '$HOST' 'rm -rf $tmp'" EXIT
        tar -C "$DIR" -czf - "${files[@]}" | ssh "$HOST" "tar -C $tmp -xzf -"
        ssh "$HOST" "sudo bash $tmp/setup-server.sh $tmp"
        ;;
    check)
        # from inside the pod's network, where cloudflared is
        # shellcheck disable=SC2016
        script_as_concerts '
            pid="$(podman inspect concerts-app --format "{{.State.Pid}}")"
            for i in $(seq 1 20); do
                if answer="$(podman unshare nsenter -t "$pid" -n curl -fsS -m 5 http://localhost:8080/healthz 2>&1)"; then
                    echo "The app answers: $answer"; exit 0
                fi
                sleep 1
            done
            echo "The app isn'\''t answering: $answer" >&2; exit 1'
        ;;
    status)
        as_concerts systemctl --user --no-pager status concerts-app.service cloudflared.service podman-auto-update.timer concerts-backup.timer 2>&1 \
            | grep -E "●|○|×|Active:|Trigger:|could not be found" || true
        ;;
    logs)
        unit=concerts-app; [[ "${1:-app}" == tunnel ]] && unit=cloudflared
        as_concerts journalctl --user -u "$unit" -n 100 --no-pager
        ;;
    update)
        as_concerts podman auto-update
        ;;
    push-image)
        cd "$DIR/.."
        podman build --target runtime -t "$IMAGE" -f Containerfile .
        podman save "$IMAGE" | gzip -1 | script_as_concerts 'gunzip | podman load'
        as_concerts systemctl --user restart concerts-app.service
        echo "Deployed local build."
        ;;
    create-user)
        : "${1:?usage: create-user <name> [--role Admin|Editor]}"
        # The password is read from your terminal and piped over SSH (never stored or put on a command line).
        read -rsp "Password for $1: " pw; echo
        read -rsp "Again: " again; echo
        [[ "$pw" == "$again" ]] || { echo "Those two aren't the same." >&2; exit 1; }
        printf '%s\n' "$pw" | app_command create-user "$@"
        ;;
    delete-user)
        name="${1:?usage: delete-user <name>}"
        [[ "$name" =~ ^[A-Za-z0-9._@+-]+$ ]] || { echo "Unexpected characters in username" >&2; exit 1; }
        read -rp "Delete user '$name' from the live site? [y/N] " ok
        [[ "$ok" == [yY] ]] || exit 1
        # Identity's tables cascade from AspNetUsers (roles, tokens, recovery codes, logins).
        # shellcheck disable=SC2016
        script_as_concerts 'podman unshare sqlite3 "$(podman volume inspect concerts-data --format "{{.Mountpoint}}")/concerts.db"' \
            <<< "PRAGMA foreign_keys=ON; DELETE FROM AspNetUsers WHERE NormalizedUserName = upper('$name'); SELECT changes() || ' user(s) deleted';"
        ;;
    seed)
        app_command seed
        ;;
    lookup-bands)
        app_command lookup-bands "$@"
        ;;
    backup)
        as_concerts .local/bin/concerts-backup
        umask 077 # it has the users' password hashes in it
        mkdir -p "$DIR/../backups"
        # shellcheck disable=SC2016
        latest="$(script_as_concerts 'ls -1t backups/concerts-*.db | head -1')"
        latest="${latest##*/}"
        as_concerts cat "backups/$latest" > "$DIR/../backups/$latest"
        echo "Downloaded backups/$latest"

        # the photos that aren't here yet; into a folder of their own first, so none is left half downloaded
        photos="$DIR/../backups/photos"; mkdir -p "$photos"
        # shellcheck disable=SC2016
        missing="$(LC_ALL=C comm -23 <(script_as_concerts '[ -d backups/photos ] || exit 0; cd backups/photos; find . -maxdepth 1 -name "*.webp" -printf "%f\n"' | LC_ALL=C sort) \
            <(find "$photos" -maxdepth 1 -name '*.webp' -printf '%f\n' | LC_ALL=C sort))"
        if [[ -n "$missing" ]]; then
            part="$(mktemp -d "$photos/.part-XXXXXX")"
            # shellcheck disable=SC2064
            trap "rm -rf '$part'" EXIT
            script_as_concerts 'tar -C backups/photos -cf - -T -' <<< "$missing" | tar -C "$part" -xf -
            find "$part" -name '*.webp' -exec mv -t "$photos" {} +
            echo "Downloaded $(wc -l <<< "$missing") new photo files to backups/photos"
        fi
        ;;
    restore)
        file="${1:?usage: restore <backup.db>}"
        [[ "$(head -c 15 "$file")" == "SQLite format 3" ]] || { echo "$file is not a SQLite database" >&2; exit 1; }
        # the photos it has that the server doesn't, neither on the site nor in its backup
        photos="$(cd "$(dirname "$file")" && pwd)/photos"
        keys="$(sqlite3 "file:$file?mode=ro" 'SELECT "Key" FROM Photos' 2>/dev/null || true)" # an older backup has none
        if [[ -n "$keys" && -d "$photos" ]]; then
            # shellcheck disable=SC2016
            there="$(script_as_concerts '
                vol="$(podman volume inspect concerts-data --format "{{.Mountpoint}}")"
                podman unshare sh -c "ls \"\$1/photos\" \"\$2\" 2>/dev/null || true" _ "$vol" ~/backups/photos')"
            here="$(LC_ALL=C comm -12 <(while read -r k; do printf '%s\n' "$k"-{full,screen,small}.webp; done <<< "$keys" | LC_ALL=C sort) \
                <(find "$photos" -maxdepth 1 -name '*.webp' -printf '%f\n' | LC_ALL=C sort))"
            missing="$(LC_ALL=C comm -23 <(printf '%s' "${here:+$here$'\n'}") <(LC_ALL=C sort -u <<< "$there"))"
            if [[ -n "$missing" ]]; then
                echo "Sending $(wc -l <<< "$missing") photo files…"
                tar -C "$photos" -cf - -T - <<< "$missing" | script_as_concerts 'umask 077; mkdir -p backups/photos; tar -C backups/photos -xf -'
            fi
        fi
        script_as_concerts 'umask 077; cat > restore.db' < "$file"
        # The app runs as the image's "app" user (uid 1654); podman unshare maps uids the same way the container does.
        # shellcheck disable=SC2016
        script_as_concerts '
            trap "rm -f ~/restore.db" EXIT
            n="$(sqlite3 restore.db "PRAGMA quick_check; SELECT count(*) FROM Concerts")" || { echo "That isn'\''t a backup of this site, or it'\''s damaged." >&2; exit 1; }
            [[ "$n" == ok* ]] || { echo "That backup is damaged: $n" >&2; exit 1; }
            systemctl --user stop concerts-app.service
            vol="$(podman volume inspect concerts-data --format "{{.Mountpoint}}")"
            podman unshare sh -c "
                cd \"\$1\" && { [ ! -f concerts.db ] || sqlite3 concerts.db \".backup before-restore.db\"; }
                rm -f concerts.db concerts.db-wal concerts.db-shm && cp \"\$2\" concerts.db && chown 1654:1654 concerts.db" _ "$vol" ~/restore.db
            # its photos, where they are no longer on the site
            lost="$({ sqlite3 restore.db "SELECT \"Key\" FROM Photos" 2>/dev/null || true; } | podman unshare sh -c "
                mkdir -p \"\$1/photos\"; lost=0
                while read -r k; do
                    [ -f \"\$1/photos/\$k-full.webp\" ] || for f in \"\$2/\$k\"-*.webp; do [ ! -f \"\$f\" ] || cp \"\$f\" \"\$1/photos/\"; done
                    [ -f \"\$1/photos/\$k-full.webp\" ] || lost=\$((lost + 1))
                done
                chown -R 1654:1654 \"\$1/photos\"; echo \$lost" _ "$vol" ~/backups/photos)"
            systemctl --user start concerts-app.service
            [[ "$lost" == 0 ]] || echo "$lost of its photos are in neither backup, so they stay missing." >&2
            echo "Restored, with ${n#ok?} concerts. The database it replaced is before-restore.db in the concerts-data volume."'
        ;;
    reset-db)
        read -rp "Delete ALL live data (concerts, bands, pictures, your photos, users)? A backup is taken first. Type 'reset' to go on: " ok
        [[ "$ok" == reset ]] || exit 1
        "$0" backup
        # The app makes an empty database when it starts.
        # shellcheck disable=SC2016
        script_as_concerts '
            systemctl --user stop concerts-app.service
            vol="$(podman volume inspect concerts-data --format "{{.Mountpoint}}")"
            podman unshare sh -c "rm -f \"\$1/concerts.db\" \"\$1/concerts.db-wal\" \"\$1/concerts.db-shm\"; rm -rf \"\$1/photos\"" _ "$vol"
            systemctl --user start concerts-app.service'
        echo "Live database reset. Next: create-user, seed."
        ;;
    ssh)
        exec ssh "$HOST"
        ;;
esac
