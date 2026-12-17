#!/bin/sh
# Nightly pg_dump of the library database. Runs inside the pgvector image so pg_dump matches the server.
#   backup.sh loop   sleep until BACKUP_HOUR UTC every day, dump, prune (the compose service); a run missed while the
#                    machine was off is made up for at start
#   backup.sh once   dump and prune now (restore drill, or before a risky change)
set -eu

mode=${1:-loop}
hour=${BACKUP_HOUR:-3}
keep_days=${BACKUP_KEEP_DAYS:-14}
target=/backups

dump() {
    stamp=$(date -u +%Y%m%d-%H%M%S)
    file="$target/library-$stamp.dump"
    # Explicit, because set -e is off inside a function called with ||: a failed dump must neither look like a backup
    # nor let the pruning below delete the good ones.
    if ! pg_dump --host postgres --username library --dbname library --format custom --compress 6 --file "$file.part"; then
        rm -f "$file.part"
        return 1
    fi
    mv "$file.part" "$file" || return 1
    echo "backup: wrote $file ($(du -h "$file" | cut -f1))"
    find "$target" -name 'library-*.dump' -mtime +"$keep_days" -print -delete | sed 's/^/backup: pruned /'
}

if [ "$mode" = once ]; then
    dump
    exit 0
fi

next_run() {
    now=$(date -u +%s)
    next=$(date -u -d "$(date -u +%Y-%m-%d) $hour:00:00" +%s)
    if [ "$next" -le "$now" ]; then
        next=$((next + 86400))
    fi
}

# After a reboot Docker starts the containers without their depends_on order, so Postgres may still be starting.
wait_for_database() {
    tries=0
    until pg_isready --quiet --host postgres --username library --dbname library || [ "$tries" -ge 60 ]; do
        tries=$((tries + 1))
        sleep 5
    done
}

next_run
if [ -z "$(find "$target" -name 'library-*.dump' -newermt "@$((next - 86400))")" ]; then
    echo "backup: no dump since the last scheduled run, making one now"
    wait_for_database
    dump || echo "backup: FAILED, retrying at the next scheduled run"
fi

while :; do
    next_run
    echo "backup: next run at $(date -u -d @"$next" +%Y-%m-%dT%H:%M:%SZ)"
    sleep $((next - now))
    dump || echo "backup: FAILED, retrying tomorrow"
done
