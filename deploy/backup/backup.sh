#!/bin/sh
# Nightly pg_dump of the library database. Runs inside the pgvector image so pg_dump matches the server.
#   backup.sh loop   sleep until BACKUP_HOUR UTC every day, dump, prune (the compose service); a run missed while the
#                    machine was off is made up for at start, and a failed one is tried again every BACKUP_RETRY_MINUTES
#   backup.sh once   dump and prune now (restore drill, or before a risky change)
set -eu

mode=${1:-loop}
hour=${BACKUP_HOUR:-3}
keep_days=${BACKUP_KEEP_DAYS:-14}
keep_min=${BACKUP_KEEP_MIN:-3}
retry_minutes=${BACKUP_RETRY_MINUTES:-30}
target=${BACKUP_DIR:-/backups}

part=""
child=""

# As process 1 a shell ignores the signal Docker stops a container with, and would be killed ten seconds later with
# half a dump on the disk. A trap only runs between commands, so whatever takes long runs in the background.
stop() {
    if [ -n "$child" ]; then
        kill "$child" 2>/dev/null || true
    fi
    if [ -n "$part" ]; then
        rm -f "$part"
    fi
    exit 143
}
trap stop TERM INT

pause() {
    sleep "$1" &
    child=$!
    wait "$child" || true
    child=""
}

size_of() {
    wc -c < "$1" | tr -d ' '
}

# Every function below is called with || or inside a condition, where set -e is off: each failure is handled by hand.

prune() {
    new=$1
    new_size=$(size_of "$new")
    largest=0
    for old in "$target"/library-*.dump; do
        if [ -e "$old" ] && [ "$old" != "$new" ]; then
            old_size=$(size_of "$old")
            if [ "$old_size" -gt "$largest" ]; then
                largest=$old_size
            fi
        fi
    done

    # A database that lost its books still dumps without an error. Pruning by age alone would then replace every
    # real dump with an empty one within BACKUP_KEEP_DAYS.
    if [ $((new_size * 2)) -lt "$largest" ]; then
        echo "backup: WARNING $new is less than half the size of an earlier dump; nothing is pruned. Check the database, then delete the dumps you no longer need."
        return 0
    fi

    # The name carries the time, so the names sort by age. The newest BACKUP_KEEP_MIN stay whatever their age: after
    # a month off, tonight's dump is not the only one left.
    ls -1 "$target" | grep -E '^library-[0-9]{8}-[0-9]{6}\.dump$' | sort -r | tail -n +$((keep_min + 1)) | while read -r name; do
        if [ -n "$(find "$target/$name" -mtime +"$keep_days")" ]; then
            rm -f "$target/$name"
            echo "backup: pruned $target/$name"
        fi
    done
}

dump() {
    # Left by a run that was killed; a day is longer than any dump takes, so it is not the one being written by
    # `backup.sh once` next to the service.
    find "$target" -name 'library-*.dump.part' -mmin +1440 -delete

    stamp=$(date -u +%Y%m%d-%H%M%S)
    file="$target/library-$stamp.dump"
    part="$file.part"
    pg_dump --host postgres --username library --dbname library --format custom --compress 6 --file "$part" &
    child=$!
    # A failed dump must neither look like a backup nor let the pruning below delete the good ones.
    if ! wait "$child"; then
        child=""
        rm -f "$part"
        part=""
        return 1
    fi
    child=""
    if ! mv "$part" "$file"; then
        rm -f "$part"
        part=""
        return 1
    fi
    part=""
    echo "backup: wrote $file ($(du -h "$file" | cut -f1))"
    prune "$file"
}

if [ "$mode" = once ]; then
    dump || exit 1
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
        pause 5
    done
}

# A database that is restarting is back in minutes; waiting for tomorrow would leave a day without a dump.
dump_with_retries() {
    until dump; do
        next_run
        if [ $((now + retry_minutes * 60)) -ge "$next" ]; then
            echo "backup: FAILED, the next try is the scheduled run"
            return 0
        fi
        echo "backup: FAILED, trying again in $retry_minutes minutes"
        pause $((retry_minutes * 60))
    done
}

next_run
if [ -z "$(find "$target" -name 'library-*.dump' -newermt "@$((next - 86400))")" ]; then
    echo "backup: no dump since the last scheduled run, making one now"
    wait_for_database
    dump_with_retries
fi

while :; do
    next_run
    echo "backup: next run at $(date -u -d @"$next" +%Y-%m-%dT%H:%M:%SZ)"
    pause $((next - now))
    dump_with_retries
done
