#!/usr/bin/env bash
# Adds books to the shelf: copies the given files or folders into <data root>/raw, then convert, index, generate-index, status.
#   scripts/add-books.sh [--dry-run] [file-or-folder ...]
# With no paths it processes what is already in raw/. --dry-run only reports what convert would do.
. "$(dirname "$0")/lib/common.sh"
require_env

dry_run=0
if [ "${1:-}" = "--dry-run" ]; then
  dry_run=1
  shift
fi

data_root="$(env_value LIBRARY_DATA_ROOT /data/library)"
if [ $# -gt 0 ]; then
  mkdir -p "$data_root/raw"
  for source in "$@"; do
    if [ -d "$source" ]; then
      find "$source" -maxdepth 1 -type f \( -iname '*.epub' -o -iname '*.pdf' \) -exec cp -n {} "$data_root/raw/" \;
    else
      cp -n "$source" "$data_root/raw/"
    fi
  done
fi

if [ "$dry_run" -eq 1 ]; then
  compose_run --profile ingest run --rm library-ingest convert --dry-run
  exit 0
fi

compose_run --profile ingest run --rm library-ingest convert
compose_run --profile ingest run --rm library-ingest index
if [ -n "$(env_value LITELLM_URL)" ]; then
  compose_run --profile ingest run --rm library-ingest generate-index
else
  echo "LITELLM_URL is not set in deploy/.env; skipping generate-index (summaries and tags)"
fi
compose_run --profile ingest run --rm library-ingest status
