#!/usr/bin/env bash
# Dumps the database now, into <data root>/backups, the same way the nightly backup service does.
. "$(dirname "$0")/lib/common.sh"
require_env
compose_run run --rm backup once
