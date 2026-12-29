#!/usr/bin/env bash
# Wipes and reseeds the dev Postgres with the development auto-registration account.
#
# WARNING: This deletes all rows from the public core_* application tables
# before creating the 'MedinillaTest-Core' account.
#
# The account is only for development auto-registration: it is used when
# Provisioning:AutoRegisterAccountName is set (development settings) and an
# unknown charger that got past the gateway boots. Provision production chargers
# through the gRPC ProvisioningService instead.
#
# Usage:
#   ./dev/seed.sh
#   ./dev/seed.sh my-postgres   # override container name
#
# Requires: docker, and the dev Postgres container running
#   (docker compose -f dev/docker-compose.yml up -d postgres).

set -euo pipefail

CONTAINER="${1:-medinilla-postgres}"
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
SQL_FILE="$SCRIPT_DIR/seed.sql"

if ! command -v docker >/dev/null 2>&1; then
    echo "docker is required but not found in PATH" >&2
    exit 1
fi

if ! docker container inspect "$CONTAINER" >/dev/null 2>&1; then
    echo "container '$CONTAINER' is not running. Start it with:" >&2
    echo "  docker compose -f dev/docker-compose.yml up -d postgres" >&2
    exit 1
fi

echo "Applying $SQL_FILE to $CONTAINER..."
docker exec -i "$CONTAINER" \
    psql -U medinilla -d medinilla -v ON_ERROR_STOP=1 < "$SQL_FILE"

echo
echo "Seed complete. 'MedinillaTest-Core' is ready for development auto-registration."
