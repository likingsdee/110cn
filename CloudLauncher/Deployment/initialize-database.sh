#!/usr/bin/env bash
set -euo pipefail
base=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
set -a
source "$base/cloud.env"
set +a
: "${S9A1_MYSQL_MAINTENANCE_CONNECTION:?Fill the maintenance connection in cloud.env}"
chmod +x "$base/game/Serve100.Host"
exec "$base/game/Serve100.Host" --root "$base/game" --initialize-cloud-database
