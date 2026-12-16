#!/usr/bin/env bash
# The compose stack: scripts/stack.sh up|down|restart|status|logs [service ...]
. "$(dirname "$0")/lib/common.sh"
require_env

case "${1:-}" in
  up)      shift; compose up -d --wait "$@" ;;
  down)    shift; compose down "$@" ;;
  restart) shift; compose restart "$@" ;;
  status)  shift; compose ps "$@"; echo; "$REPO_ROOT/scripts/health.sh" || true ;;
  logs)    shift; compose logs -f --tail 200 "$@" ;;
  *)
    echo "usage: scripts/stack.sh up|down|restart|status|logs [service ...]" >&2
    echo "  overrides come from COMPOSE_OVERRIDES in deploy/.env" >&2
    exit 2 ;;
esac
