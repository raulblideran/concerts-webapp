#!/usr/bin/env bash
# Server setup for the concerts site; run it again to re-apply the config. On the VPS as root:
#   sudo bash setup-server.sh <dir-with-deploy-files>      (./deploy/vps.sh install does this)
# Expects in <dir>: quadlet/*, backup.sh, concerts-backup.{service,timer}, podman-auto-update.timer.conf, and
# secrets/{app.env,ghcr.env}. secrets/cloudflared.env can wait: without a token the site runs with no tunnel.
#
# Everything belongs to the "concerts" user. The movies site on the same server has a user of its own and isn't touched.
# The server itself (SSH, firewall, updates) was set up by movies-webapp's provision.sh.
set -euo pipefail
SRC="${1:?usage: setup-server.sh <deploy-dir>}"
SRC="$(cd "$SRC" && pwd)"
cd /
U=concerts
IMAGE=ghcr.io/raulblideran/concerts-webapp:latest

for tool in podman sqlite3 curl; do
    command -v "$tool" >/dev/null || { echo "$tool isn't installed (sudo dnf install podman sqlite curl)" >&2; exit 1; }
done
if ! id "$U" &>/dev/null; then
    useradd --create-home --shell /sbin/nologin "$U"
    echo "Created user $U"
fi
# Rootless podman needs a range of ids for the user; useradd gives it one.
grep -q "^$U:" /etc/subuid || { echo "$U has no range in /etc/subuid, which rootless podman needs" >&2; exit 1; }
loginctl enable-linger "$U"
UID_N="$(id -u "$U")"
HOME_D="$(getent passwd "$U" | cut -d: -f6)"
as_u() { sudo -H -u "$U" XDG_RUNTIME_DIR="/run/user/$UID_N" DBUS_SESSION_BUS_ADDRESS="unix:path=/run/user/$UID_N/bus" "$@"; }

# Wait for the user's systemd instance (started by linger).
for _ in $(seq 1 30); do [[ -S "/run/user/$UID_N/bus" ]] && break; sleep 1; done

UNITS="$HOME_D/.config/containers/systemd"
install -d -o "$U" -g "$U" -m 700 "$HOME_D/.config" "$HOME_D/.config/concerts" "$HOME_D/.config/containers" "$UNITS" \
    "$HOME_D/.config/systemd" "$HOME_D/.config/systemd/user" "$HOME_D/.config/systemd/user/podman-auto-update.timer.d" \
    "$HOME_D/.local" "$HOME_D/.local/bin" "$HOME_D/backups"

# Registry login for the private image (token needs read:packages). Stored in the user's config dir so it survives reboots.
# shellcheck disable=SC1091
source "$SRC/secrets/ghcr.env"
if [[ -n "${GHCR_TOKEN:-}" ]]; then
    printf '%s' "$GHCR_TOKEN" | as_u podman login ghcr.io --username "$GHCR_USER" --password-stdin \
        --authfile "$HOME_D/.config/containers/auth.json"
    # before anything stops, so the site is only down for a moment
    as_u podman pull -q "$IMAGE" || echo "Couldn't pull $IMAGE. Has GitHub finished building it?" >&2
else
    echo "No GHCR_TOKEN: skipping registry login (load images with ./deploy/vps.sh push-image)."
fi

# Stop everything, then start the pod before its containers. Restarting both containers at once
# empties the pod, podman stops it, and the containers' restarts then fail ("dependency").
as_u systemctl --user stop cloudflared.service concerts-app.service concerts-pod.service 2>/dev/null || true

install -o "$U" -g "$U" -m 644 "$SRC"/quadlet/* "$UNITS/"
install -o "$U" -g "$U" -m 600 "$SRC/secrets/app.env" "$HOME_D/.config/concerts/"
install -o "$U" -g "$U" -m 755 "$SRC/backup.sh" "$HOME_D/.local/bin/concerts-backup"
install -o "$U" -g "$U" -m 644 "$SRC/concerts-backup.service" "$SRC/concerts-backup.timer" "$HOME_D/.config/systemd/user/"
install -o "$U" -g "$U" -m 644 "$SRC/podman-auto-update.timer.conf" "$HOME_D/.config/systemd/user/podman-auto-update.timer.d/override.conf"

services=()
if as_u podman image exists "$IMAGE"; then
    services+=(concerts-app.service)
else
    echo "The app isn't on the server yet: push to GitHub and run this again, or run ./deploy/vps.sh push-image"
fi
if grep -q '^TUNNEL_TOKEN=.' "$SRC/secrets/cloudflared.env" 2>/dev/null; then
    install -o "$U" -g "$U" -m 600 "$SRC/secrets/cloudflared.env" "$HOME_D/.config/concerts/"
    services+=(cloudflared.service)
else
    # with its file there it would start at every boot, and fail
    rm -f "$UNITS/cloudflared.container"
    echo "No TUNNEL_TOKEN yet: the site runs, but can't be reached from outside. Add it to deploy/secrets/cloudflared.env and run this again."
fi

as_u systemctl --user daemon-reload
as_u systemctl --user enable --now podman-auto-update.timer concerts-backup.timer
as_u systemctl --user start concerts-pod.service
[[ ${#services[@]} -eq 0 ]] || as_u systemctl --user start "${services[@]}"
sleep 5
[[ ${#services[@]} -eq 0 ]] || as_u systemctl --user --no-pager status "${services[@]}" | grep -E "●|Active:" || true
echo "Setup complete."
