#!/usr/bin/env bash
# Asks the MCP server's open health endpoint; prints the JSON and exits non-zero when any dependency is down.
. "$(dirname "$0")/lib/common.sh"
host="${1:-$(local_host)}"
curl -fsS "http://$host:8321/healthz" && echo
