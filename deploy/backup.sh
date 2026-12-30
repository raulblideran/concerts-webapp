#!/usr/bin/env bash
# Nightly consistent SQLite backup of the concerts DB (runs as the "concerts" user). Keeps 30 days.
set -euo pipefail
umask 077
dest="$HOME/backups"
mkdir -p "$dest"
vol="$(podman volume inspect concerts-data --format '{{.Mountpoint}}')"
file="$dest/concerts-$(date +%F-%H%M).db"
# The DB is owned by the container's user; `podman unshare` enters the same user namespace to read it.
# Written beside the last one and then moved, so a backup that fails halfway doesn't spoil a good one.
podman unshare sqlite3 "file:$vol/concerts.db?mode=rw" ".backup '$file.part'"
chmod 600 "$file.part" # it has password hashes in it, and podman unshare has a umask of its own
mv "$file.part" "$file"
find "$dest" -name 'concerts-*.db' -mtime +30 -delete
echo "Backed up to $file"
