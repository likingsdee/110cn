#!/usr/bin/env bash
set -euo pipefail
base=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
set -a
source "$base/cloud.env"
set +a
: "${S9A1_MYSQL_MAINTENANCE_CONNECTION:?请先在 cloud.env 中填写 S9A1_MYSQL_MAINTENANCE_CONNECTION}"
chmod +x "$base/game/Serve100.Host"
exec "$base/game/Serve100.Host" --root "$base/game" --initialize-cloud-database
