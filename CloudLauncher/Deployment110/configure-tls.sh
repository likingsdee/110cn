#!/usr/bin/env bash
set -euo pipefail
umask 077
base=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
cd "$base"
if [[ -e cloud.env || -e tls/gateway.pfx ]]; then
    echo '已存在 cloud.env 或 TLS 证书，保留现有配置不覆盖。'
    exit 1
fi
command -v openssl >/dev/null || { echo '请先安装 openssl。' >&2; exit 1; }
mkdir -p tls logs client-updates
cloud_ip=${1:-}
if [[ ! "$cloud_ip" =~ ^[0-9]+\.[0-9]+\.[0-9]+\.[0-9]+$ ]]; then
    echo "用法: bash configure-tls.sh <云服务器公网IPv4>" >&2
    exit 1
fi
export HF100_GATEWAY_CERTIFICATE_PASSWORD
HF100_GATEWAY_CERTIFICATE_PASSWORD=$(openssl rand -hex 32)
tunnel_key=$(openssl rand -hex 32)
openssl req -x509 -newkey rsa:3072 -sha256 -days 3650 -nodes \
    -keyout tls/gateway.key -out tls/gateway.crt \
    -subj "/CN=$cloud_ip" -addext "subjectAltName=IP:$cloud_ip"
openssl pkcs12 -export -out tls/gateway.pfx -inkey tls/gateway.key \
    -in tls/gateway.crt -passout env:HF100_GATEWAY_CERTIFICATE_PASSWORD
cat >cloud.env <<EOF
S9A1_CLOUD_ENABLED=true
S9A1_CLOUD_DIRECT_ENABLED=true
S9A1_CLOUD_DIRECT_ADDRESS='$cloud_ip'
S9A1_CLOUD_TUNNEL_KEY='$tunnel_key'
HF100_GATEWAY_CLIENT110=true
HF100_GATEWAY_CHANNEL_PORT=28001
HF100_GATEWAY_CERTIFICATE='$base/tls/gateway.pfx'
HF100_GATEWAY_CERTIFICATE_PASSWORD='$HF100_GATEWAY_CERTIFICATE_PASSWORD'
HF100_GATEWAY_URLS='https://0.0.0.0:7443'
HF100_GATEWAY_GAME_ROOT='$base/game'
HF100_CLIENT_UPDATE_HTTP_PORT=7080
S9A1_MYSQL_RUNTIME_CONNECTION=''
S9A1_MYSQL_MAINTENANCE_CONNECTION=''
EOF
chmod 600 cloud.env tls/gateway.key tls/gateway.pfx
echo '已生成 cloud.env 与 TLS 证书。请填写 cloud.env 中的 MySQL 连接串后再运行 bash initialize-database.sh。'
echo '=== 登录器证书 SHA-256 指纹（完整复制粘贴到登录器“服务器设置”） ==='
openssl x509 -in tls/gateway.crt -noout -fingerprint -sha256
