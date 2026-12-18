#!/usr/bin/env bash
set -euo pipefail
base=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
set -a
source "$base/cloud.env"
set +a
export DOTNET_gcServer=0
export DOTNET_GCConserveMemory=9
exec "$base/game/Serve100.Host" --gm-web --root "$base/game" --assets "$base/game/GmLegacyAssets" --catalog "$base/game/GmCatalog.json" --port "${S9A1_GM_WEB_PORT:-17871}"
