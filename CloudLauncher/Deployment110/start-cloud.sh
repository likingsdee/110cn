#!/usr/bin/env bash
set -euo pipefail
base=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
set -a
source "$base/cloud.env"
set +a
export DOTNET_gcServer="${DOTNET_gcServer:-1}"
export DOTNET_GCHeapCount="${DOTNET_GCHeapCount:-4}"
# Avoid aggressive compacting Gen2 STW pauses on 4GB+ resident heap; keep 5.25GB hard limit safely below 6400M cgroup limit.
export DOTNET_GCConserveMemory="${DOTNET_GCConserveMemory:-0}"
game_heap_limit="${DOTNET_GCHeapHardLimit:-0x150000000}"
: "${S9A1_MYSQL_RUNTIME_CONNECTION:?请先在 cloud.env 中填写 S9A1_MYSQL_RUNTIME_CONNECTION}"
: "${S9A1_CLOUD_TUNNEL_KEY:?请先运行 bash configure-tls.sh <公网IP>}"
: "${S9A1_CLOUD_DIRECT_ADDRESS:?请先在 cloud.env 中填写 S9A1_CLOUD_DIRECT_ADDRESS}"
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
DOTNET_GCHeapHardLimit="$game_heap_limit" "$base/game/Serve100.Host" --root "$base/game" --bounded-console &
game_pid=$!
DOTNET_gcServer=0 DOTNET_GCConserveMemory=9 "$base/gateway/HF100.CloudGateway" --bounded-console &
gateway_pid=$!
echo 'DNF 110CN 原生直连云服已启动。按 Ctrl+C 优雅保存并停止；日志位于 game/runtime/ 与 gateway/runtime/。'
wait -n "$game_pid" "$gateway_pid"
