# Shared by every script in scripts/: finds the repository, reads deploy/.env and builds the compose command line.
# COMPOSE_FILE in deploy/.env lists the compose files; Compose resolves them against deploy/, so it runs there.
set -euo pipefail

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
DEPLOY_DIR="$REPO_ROOT/deploy"
ENV_FILE="$DEPLOY_DIR/.env"

require_env() {
  if [ ! -f "$ENV_FILE" ]; then
    echo "deploy/.env is missing: copy deploy/example.env to deploy/.env and fill it in" >&2
    exit 2
  fi
  if [ -n "$(env_value COMPOSE_OVERRIDES)" ]; then
    echo "deploy/.env still sets COMPOSE_OVERRIDES: list the files in COMPOSE_FILE instead, see deploy/example.env" >&2
    exit 2
  fi
}

# env_value KEY [default]: the last KEY=value line of deploy/.env, without quotes.
env_value() {
  local value=""
  if [ -f "$ENV_FILE" ]; then
    value="$(sed -n "s/^$1=//p" "$ENV_FILE" | tail -n 1 | sed -e 's/^"//' -e 's/"$//')"
  fi
  printf '%s' "${value:-${2:-}}"
}

compose() {
  (cd "$DEPLOY_DIR" && docker compose "$@")
}

# compose run for a one-off container; without a terminal on stdin (ssh batch, cron) compose must not allocate a TTY.
compose_run() {
  if [ -t 0 ]; then
    compose "$@"
  else
    local profile=()
    if [ "${1:-}" = "--profile" ]; then
      profile=("$1" "$2")
      shift 2
    fi
    compose "${profile[@]}" run -T "${@:2}"
  fi
}

# The address a client on this machine uses to reach the stack: BIND_ADDRESS, or loopback when it listens everywhere.
local_host() {
  local bind
  bind="$(env_value BIND_ADDRESS 127.0.0.1)"
  if [ "$bind" = "0.0.0.0" ]; then
    printf '127.0.0.1'
  else
    printf '%s' "$bind"
  fi
}
