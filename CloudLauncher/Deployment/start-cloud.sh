#!/usr/bin/env bash
set -euo pipefail
base=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
set -a
source "$base/cloud.env"
set +a
export DOTNET_gcServer=0
export DOTNET_GCConserveMemory=9
: "${S9A1_MYSQL_RUNTIME_CONNECTION:?Fill the runtime connection in cloud.env}"
: "${S9A1_CLOUD_TUNNEL_KEY:?Run configure-tls.sh}"
mkdir -p "$base/logs"
chmod +x "$base/game/Serve100.Host" "$base/gateway/HF100.CloudGateway"
game_pid=''
gateway_pid=''
stop_children() {
    trap - INT TERM EXIT
    if [[ -n "$gateway_pid" ]]; then
        kill -TERM "$gateway_pid" 2>/dev/null || true
        wait "$gateway_pid" 2>/dev/null || true
    fi
    if [[ -n "$game_pid" ]]; then
        kill -TERM "$game_pid" 2>/dev/null || true
        wait "$game_pid" 2>/dev/null || true
    fi
}
trap 'stop_children; exit 0' INT TERM
trap stop_children EXIT
"$base/game/Serve100.Host" --root "$base/game" --bounded-console &
game_pid=$!
"$base/gateway/HF100.CloudGateway" --bounded-console &
gateway_pid=$!
echo 'Cloud processes started. Press Ctrl+C to save and stop. Bounded console logs are under game/runtime/ and gateway/runtime/.'
wait -n "$game_pid" "$gateway_pid"
