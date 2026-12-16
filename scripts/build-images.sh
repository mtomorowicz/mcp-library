#!/usr/bin/env bash
# Builds the two application images; --with-convert also rebuilds the conversion base image (pandoc, marker, pdftotext; about 1.7 GB, needed once per tool bump).
. "$(dirname "$0")/lib/common.sh"
require_env

if [ "${1:-}" = "--with-convert" ]; then
  docker build -f "$REPO_ROOT/tools/convert.Dockerfile" -t mcp-library/convert:local "$REPO_ROOT/tools"
elif ! docker image inspect mcp-library/convert:local >/dev/null 2>&1; then
  echo "the conversion base image mcp-library/convert:local does not exist yet; building it (once, about 1.7 GB)"
  docker build -f "$REPO_ROOT/tools/convert.Dockerfile" -t mcp-library/convert:local "$REPO_ROOT/tools"
fi

compose build library-mcp
compose --profile ingest build library-ingest
