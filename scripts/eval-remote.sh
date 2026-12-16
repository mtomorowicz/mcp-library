#!/usr/bin/env bash
# Runs the retrieval evaluation from this workstation against a server's stack (its Postgres port must be reachable: PG_BIND_ADDRESS there).
#   scripts/eval-remote.sh <server> [eval options]     for example: scripts/eval-remote.sh 10.0.0.5 --ablations
# Reads PG_PASSWORD and LIBRARY_DATA_ROOT (where eval/queries.json lives) from this machine's deploy/.env.
. "$(dirname "$0")/lib/common.sh"
require_env

server="${1:?usage: scripts/eval-remote.sh <server> [eval options]}"
shift
password="$(env_value PG_PASSWORD)"
data_root="$(env_value LIBRARY_DATA_ROOT /data/library)"

Library__DataRoot="$data_root" \
PG_CONNECTION="Host=$server;Port=5433;Database=library;Username=library;Password=$password" \
Models__EmbedUrl="http://$server:8081" \
Models__RerankUrl="http://$server:8082" \
Logging__LogLevel__Default=Warning \
dotnet run --project "$REPO_ROOT/src/Library.Ingest" -c Release -- eval "$@"
