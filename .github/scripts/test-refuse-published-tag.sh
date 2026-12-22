#!/usr/bin/env bash
# Runs refuse-published-tag.sh against a docker that is a script.
#   test-refuse-published-tag.sh
set -euo pipefail

script="$(cd "$(dirname "$0")" && pwd)/refuse-published-tag.sh"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

# Answers from the files in $ANSWERS, one per call: the first line is the exit code, the rest is what docker prints.
mkdir "$work/bin"
cat > "$work/bin/docker" <<'FAKE'
#!/bin/sh
echo "$*" >> "$ANSWERS/calls"
next=$(ls "$ANSWERS" | grep -v calls | sort | head -n 1)
code=$(head -n 1 "$ANSWERS/$next")
tail -n +2 "$ANSWERS/$next" >&2
rm "$ANSWERS/$next"
exit "$code"
FAKE
chmod +x "$work/bin/docker"
export PATH="$work/bin:$PATH" RETRY_SECONDS=0

failed=0
# scenario <name> <expected exit code> <expected calls> <answer>...
scenario() {
  local name="$1" expected="$2" calls="$3" code=0 n=0
  shift 3
  export ANSWERS="$work/$name"
  mkdir "$ANSWERS"
  for answer in "$@"; do n=$((n + 1)); printf '%b\n' "$answer" > "$ANSWERS/$n"; done
  : > "$ANSWERS/calls"
  bash "$script" v1.2.3 ghcr.io/owner/one ghcr.io/owner/two > "$work/out" 2>&1 || code=$?
  if [ "$code" != "$expected" ]; then echo "FAIL $name: exit code $code, expected $expected" >&2; cat "$work/out" >&2; failed=1; fi
  if [ "$(wc -l < "$ANSWERS/calls" | tr -d ' ')" != "$calls" ]; then echo "FAIL $name: $(wc -l < "$ANSWERS/calls") calls, expected $calls" >&2; failed=1; fi
}

missing='1\nERROR: ghcr.io/owner/one:v1.2.3: not found'
unknown='1\nERROR: unexpected status from HEAD request: 404 manifest unknown'
there='0\nName: ghcr.io/owner/one:v1.2.3'
timeout='1\nERROR: failed to do request: dial tcp: i/o timeout'
denied='1\nERROR: unexpected status from HEAD request: 403 denied'

scenario "both tags are free" 0 2 "$missing" "$unknown"
grep -q "buildx imagetools inspect ghcr.io/owner/two:v1.2.3" "$ANSWERS/calls" || { echo "FAIL the second image was not asked about" >&2; failed=1; }
scenario "the first is published" 1 1 "$there"
grep -q "::error::ghcr.io/owner/one:v1.2.3 is already published" "$work/out" || { echo "FAIL no reason given" >&2; failed=1; }
scenario "the second is published" 1 2 "$missing" "$there"
scenario "a registry that does not answer is not a free tag" 1 3 "$timeout" "$timeout" "$timeout"
grep -q "could not find out whether ghcr.io/owner/one:v1.2.3 is published" "$work/out" || { echo "FAIL no reason given" >&2; failed=1; }
scenario "neither is a refused sign-in" 1 3 "$denied" "$denied" "$denied"
scenario "one lost answer is asked again" 0 3 "$timeout" "$missing" "$missing"
scenario "published is found after a lost answer too" 1 2 "$timeout" "$there"

if [ "$failed" = 0 ]; then echo "refuse-published-tag.sh: all scenarios passed"; fi
exit "$failed"
