#!/usr/bin/env bash
# Runs deploy/backup/backup.sh against a pg_dump that is a script, in a folder of its own.
# Needs GNU date, find and touch, as the image the service runs in has them.
#   test-backup.sh
set -euo pipefail

script="$(cd "$(dirname "$0")/../../deploy/backup" && pwd)/backup.sh"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

mkdir "$work/bin"
cat > "$work/bin/pg_dump" <<'EOF'
#!/bin/sh
# --file <path> is the last pair of arguments backup.sh passes.
for argument in "$@"; do file=$argument; done
head -c "${FAKE_BYTES:-100}" /dev/zero > "$file"
if [ -n "${FAKE_SLEEP:-}" ]; then sleep "$FAKE_SLEEP"; fi
if [ -n "${FAKE_FAIL_ONCE:-}" ] && [ -e "$FAKE_FAIL_ONCE" ]; then rm "$FAKE_FAIL_ONCE"; exit 1; fi
exit "${FAKE_EXIT:-0}"
EOF
printf '#!/bin/sh\nexit 0\n' > "$work/bin/pg_isready"
chmod +x "$work/bin/pg_dump" "$work/bin/pg_isready"
export PATH="$work/bin:$PATH"

failed=0
fail() { echo "FAIL $scenario: $1" >&2; failed=1; }

# start <name>: an empty backup folder for one scenario.
start() {
  scenario="$1"
  export BACKUP_DIR="$work/$scenario"
  mkdir "$BACKUP_DIR"
  unset FAKE_BYTES FAKE_SLEEP FAKE_FAIL_ONCE FAKE_EXIT BACKUP_KEEP_MIN BACKUP_KEEP_DAYS BACKUP_RETRY_MINUTES
}

# old <number> <days> <bytes>: a dump made that many days ago.
old() {
  local file="$BACKUP_DIR/library-2020010$1-000000.dump"
  head -c "$3" /dev/zero > "$file"
  touch -d "$2 days ago" "$file"
}

dumps() { find "$BACKUP_DIR" -name 'library-*.dump' | wc -l | tr -d ' '; }
parts() { find "$BACKUP_DIR" -name '*.part' | wc -l | tr -d ' '; }
expect() { [ "$2" = "$3" ] || fail "$1: expected $3, got $2"; }

start "a dump is written and nothing else is left"
sh "$script" once > "$work/out" || fail "exit code $?"
expect dumps "$(dumps)" 1
expect parts "$(parts)" 0
grep -q "backup: wrote $BACKUP_DIR/library-" "$work/out" || fail "no line about the dump"

start "a failed dump is no backup and prunes nothing"
old 1 40 100
FAKE_EXIT=1 sh "$script" once > "$work/out" && fail "exit code 0"
expect dumps "$(dumps)" 1
expect parts "$(parts)" 0

start "old dumps go, but the newest three stay whatever their age"
for n in 1 2 3 4 5; do old "$n" $((50 - n)) 100; done
sh "$script" once > "$work/out" || fail "exit code $?"
expect dumps "$(dumps)" 3
[ -e "$BACKUP_DIR/library-20200105-000000.dump" ] && [ -e "$BACKUP_DIR/library-20200104-000000.dump" ] || fail "the two newest old dumps are gone"
expect "pruned lines" "$(grep -c 'backup: pruned' "$work/out")" 3

start "dumps younger than the limit all stay"
for n in 1 2 3 4 5; do old "$n" "$n" 100; done
sh "$script" once > "$work/out" || fail "exit code $?"
expect dumps "$(dumps)" 6

start "the limits are settings"
for n in 1 2 3 4 5; do old "$n" $((10 - n)) 100; done
BACKUP_KEEP_DAYS=6 BACKUP_KEEP_MIN=1 sh "$script" once > "$work/out" || fail "exit code $?"
# 9, 8 and 7 days old go; 6 and 5 days old are not older than six days.
expect dumps "$(dumps)" 3

start "a dump far smaller than an earlier one prunes nothing"
for n in 1 2 3 4 5; do old "$n" $((50 - n)) 1000; done
FAKE_BYTES=10 sh "$script" once > "$work/out" || fail "exit code $?"
expect dumps "$(dumps)" 6
grep -q "WARNING .* less than half the size" "$work/out" || fail "no warning"

start "a part left by a killed run is removed, one being written is not"
head -c 10 /dev/zero > "$BACKUP_DIR/library-20200101-000000.dump.part"
touch -d "2 days ago" "$BACKUP_DIR/library-20200101-000000.dump.part"
head -c 10 /dev/zero > "$BACKUP_DIR/library-20200102-000000.dump.part"
sh "$script" once > "$work/out" || fail "exit code $?"
expect parts "$(parts)" 1
[ -e "$BACKUP_DIR/library-20200102-000000.dump.part" ] || fail "the fresh part is gone"

start "stopping the service ends it at once and leaves no half dump"
FAKE_SLEEP=60 sh "$script" loop > "$work/out" 2>&1 &
service=$!
for _ in $(seq 1 100); do [ "$(parts)" = 1 ] && break; sleep 0.1; done
expect "parts while dumping" "$(parts)" 1
began=$(date +%s)
kill -TERM "$service"
code=0
wait "$service" || code=$?
expect "exit code" "$code" 143
[ $(($(date +%s) - began)) -lt 10 ] || fail "took longer than Docker waits"
expect parts "$(parts)" 0
expect dumps "$(dumps)" 0

start "a failed run is tried again without waiting for tomorrow"
touch "$work/fail-once"
FAKE_FAIL_ONCE="$work/fail-once" BACKUP_RETRY_MINUTES=0 sh "$script" loop > "$work/out" 2>&1 &
service=$!
for _ in $(seq 1 100); do grep -q "next run at" "$work/out" && break; sleep 0.1; done
kill -TERM "$service"
wait "$service" || true
grep -q "no dump since the last scheduled run" "$work/out" || fail "the missed run was not made up for"
grep -q "FAILED, trying again in 0 minutes" "$work/out" || fail "no second try"
expect dumps "$(dumps)" 1
expect parts "$(parts)" 0

start "with a dump since the last scheduled run the service only waits"
head -c 100 /dev/zero > "$BACKUP_DIR/library-20200101-000000.dump"
sh "$script" loop > "$work/out" 2>&1 &
service=$!
for _ in $(seq 1 100); do grep -q "next run at" "$work/out" && break; sleep 0.1; done
kill -TERM "$service"
wait "$service" || true
grep -q "making one now" "$work/out" && fail "made a dump that was not due"
expect dumps "$(dumps)" 1

if [ "$failed" = 0 ]; then echo "backup.sh: all scenarios passed"; fi
exit "$failed"
