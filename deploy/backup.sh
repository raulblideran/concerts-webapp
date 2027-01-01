#!/usr/bin/env bash
# Nightly backup (runs as the "concerts" user): the database, keeping 30 days of it, and one copy of the photos, each
# copied once. A photo deleted on the site stays in the backup.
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

# After the database, so every photo it knows is there to copy. Each has a name of its own and never changes.
mkdir -p "$dest/photos"
# shellcheck disable=SC2016
podman unshare sh -euc '
    [ -d "$1/photos" ] || exit 0
    cd "$1/photos"; n=0
    for f in *.webp; do
        if [ ! -f "$f" ] || [ -f "$2/$f" ]; then continue; fi
        cp "$f" "$2/$f.part" && chmod 600 "$2/$f.part" && mv "$2/$f.part" "$2/$f"
        n=$((n + 1))
    done
    echo "$n new photo files backed up"' _ "$vol" "$dest/photos"
