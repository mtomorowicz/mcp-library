#!/bin/sh
# Nightly pg_dump of the library database. Runs inside the pgvector image so pg_dump matches the server.
#   backup.sh loop   sleep until BACKUP_HOUR UTC every day, dump, prune (the compose service)
#   backup.sh once   dump and prune now (restore drill, or before a risky change)
set -eu

mode=${1:-loop}
hour=${BACKUP_HOUR:-3}
keep_days=${BACKUP_KEEP_DAYS:-14}
target=/backups

dump() {
    stamp=$(date -u +%Y%m%d-%H%M%S)
    file="$target/library-$stamp.dump"
    pg_dump --host postgres --username library --dbname library --format custom --compress 6 --file "$file.part"
    mv "$file.part" "$file"
    echo "backup: wrote $file ($(du -h "$file" | cut -f1))"
    find "$target" -name 'library-*.dump' -mtime +"$keep_days" -print -delete | sed 's/^/backup: pruned /'
}

if [ "$mode" = once ]; then
    dump
    exit 0
fi

while :; do
    now=$(date -u +%s)
    next=$(date -u -d "$(date -u +%Y-%m-%d) $hour:00:00" +%s)
    if [ "$next" -le "$now" ]; then
        next=$((next + 86400))
    fi
    echo "backup: next run at $(date -u -d @"$next" +%Y-%m-%dT%H:%M:%SZ)"
    sleep $((next - now))
    dump || echo "backup: FAILED, retrying tomorrow"
done
