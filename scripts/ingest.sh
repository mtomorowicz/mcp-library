#!/usr/bin/env bash
# One ingest CLI command inside the library-ingest container (pandoc, marker and pdftotext bundled; GPU for marker):
#   scripts/ingest.sh convert [--dry-run] [path]   scripts/ingest.sh index [--book slug]   scripts/ingest.sh status
#   scripts/ingest.sh generate-index   scripts/ingest.sh search "question"   scripts/ingest.sh eval   scripts/ingest.sh usage --since 2026-01-01
. "$(dirname "$0")/lib/common.sh"
require_env

if [ $# -eq 0 ]; then
  compose_run --profile ingest run --rm library-ingest --help
  exit 2
fi

compose_run --profile ingest run --rm library-ingest "$@"
