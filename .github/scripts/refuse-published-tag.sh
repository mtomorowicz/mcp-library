#!/usr/bin/env bash
# Stops a release whose version is already on the registry: a published tag is never moved.
# Fails as well when the registry gives no clear answer, because "could not ask" is not "not there".
#   refuse-published-tag.sh <version> <image>...
set -euo pipefail

version="$1"
shift

for image in "$@"; do
  reference="$image:$version"
  for attempt in 1 2 3; do
    if answer="$(docker buildx imagetools inspect "$reference" 2>&1)"; then
      echo "::error::$reference is already published; use a new version"
      exit 1
    fi
    # What a registry says about a tag, or a whole image, that it does not have.
    if grep -qiE 'not found|manifest unknown|name unknown' <<< "$answer"; then
      echo "$reference is free"
      continue 2
    fi
    echo "no clear answer about $reference (try $attempt): $answer" >&2
    sleep "${RETRY_SECONDS:-10}"
  done
  echo "::error::could not find out whether $reference is published; nothing was built or pushed"
  exit 1
done
