#!/usr/bin/env bash
# Prints a version's section of CHANGELOG.md without its heading; fails when there is none or it is empty.
# A candidate such as v0.2.0-rc1 uses the section of v0.2.0.
#   changelog-section.sh <tag>
set -euo pipefail

version="${1%%-*}"
section="$(awk -v version="$version" '
  /^## / { inside = ($2 == version); next }
  inside' "$(dirname "$0")/../../CHANGELOG.md")"
if [[ "$section" != *[![:space:]]* ]]; then
  echo "CHANGELOG.md has no text under \"## $version\"" >&2
  exit 1
fi
sed '/./,$!d' <<< "$section"
