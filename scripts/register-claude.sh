#!/usr/bin/env bash
# Registers the library in Claude Code with the token from deploy/.env.
#   scripts/register-claude.sh [host]        host defaults to BIND_ADDRESS from deploy/.env
#   scripts/register-claude.sh --print [host] only prints the command
. "$(dirname "$0")/lib/common.sh"
require_env

print_only=0
if [ "${1:-}" = "--print" ]; then
  print_only=1
  shift
fi
host="${1:-$(local_host)}"
token="$(env_value LIBRARY_TOKEN)"
if [ -z "$token" ] || [ "$token" = "change-me-too" ]; then
  echo "LIBRARY_TOKEN in deploy/.env is not set" >&2
  exit 2
fi

if [ "$print_only" -eq 1 ]; then
  echo "claude mcp add --transport http library http://$host:8321/mcp --header \"Authorization: Bearer <LIBRARY_TOKEN from deploy/.env>\""
  exit 0
fi
claude mcp add --transport http library "http://$host:8321/mcp" --header "Authorization: Bearer $token"
