#!/usr/bin/env bash
# Unpacks a deploy archive into an empty folder and resolves every compose file combination it supports.
# Fails when a file that a service mounts is missing, or an application image does not carry the release version.
# Needs docker compose and jq.
#   verify-deploy-archive.sh <archive> <version>
set -euo pipefail

archive="$(cd "$(dirname "$1")" && pwd)/$(basename "$1")"
version="$2"
unset LIBRARY_VERSION COMPOSE_FILE COMPOSE_PROFILES

(cd "$(dirname "$archive")" && sha256sum --check SHA256SUMS)

folder="$(mktemp -d)"
trap 'rm -rf "$folder"' EXIT
tar -xzf "$archive" -C "$folder"
cd "$folder"
# Compose prints Windows paths on Windows.
root="$(pwd -W 2>/dev/null || pwd)"

if [ -e .env ]; then echo "the archive contains a .env" >&2; exit 1; fi
while IFS= read -r -d '' file; do
  if [ "$(tr -cd '\r' < "$file" | wc -c)" -ne 0 ]; then echo "Windows line endings in $file" >&2; exit 1; fi
done < <(find . -type f -print0)
cp example.env .env
# Docker makes the data root on the first start; outside the folder it is not taken for a file the archive lacks.
export LIBRARY_DATA_ROOT=/data/library

failed=0
check() {
  local label="$1" config path wrong
  config="$(docker compose --profile '*' config --format json)"

  while IFS= read -r path; do
    path="${path//\\//}"
    if [[ "$path" == "$root"/* && ! -e "$path" ]]; then
      echo "FAIL $label: mounted file is not in the archive: ${path#"$root"/}" >&2
      failed=1
    fi
  done < <(jq -r '.services[].volumes[]? | select(.type == "bind") | .source' <<< "$config" | tr -d '\r')

  wrong="$(jq -r --arg v "$version" '
    .services | to_entries[]
    | select((.value.image | test("/library-(mcp|ingest|web):")) and (.value.image | endswith(":" + $v) | not)
        or (.value.labels["mcp-library.release"] // $v) != $v
        or .value.build != null)
    | .key' <<< "$config" | tr -d '\r')"
  if [ -n "$wrong" ]; then
    echo "FAIL $label: not pinned to $version, or built from source: $wrong" >&2
    failed=1
  fi
  echo "checked $label"
}

check "example.env as shipped"
for override in docker-compose.*.yml; do
  COMPOSE_FILE="docker-compose.yml,$override" check "docker-compose.yml + $override"
done
exit "$failed"
