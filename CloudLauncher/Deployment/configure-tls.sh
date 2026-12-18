#!/usr/bin/env bash
set -euo pipefail
umask 077
base=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
cd "$base"
if [[ -e cloud.env || -e tls/gateway.pfx ]]; then
    echo 'Existing cloud.env or TLS certificate found. Keep the existing configuration.'
    exit 1
fi
command -v openssl >/dev/null
mkdir -p tls logs
cloud_ip=${1:-103.236.92.250}
if [[ ! "$cloud_ip" =~ ^[0-9]+\.[0-9]+\.[0-9]+\.[0-9]+$ ]]; then
    echo 'Supply the public IPv4 address.' >&2
    exit 1
fi
export HF100_GATEWAY_CERTIFICATE_PASSWORD
HF100_GATEWAY_CERTIFICATE_PASSWORD=$(openssl rand -hex 32)
tunnel_key=$(openssl rand -hex 32)
openssl req -x509 -newkey rsa:3072 -sha256 -days 365 -nodes \
    -keyout tls/gateway.key -out tls/gateway.crt \
    -subj "/CN=$cloud_ip" -addext "subjectAltName=IP:$cloud_ip"
openssl pkcs12 -export -out tls/gateway.pfx -inkey tls/gateway.key \
    -in tls/gateway.crt -passout env:HF100_GATEWAY_CERTIFICATE_PASSWORD
cat >cloud.env <<EOF
S9A1_CLOUD_ENABLED=true
S9A1_CLOUD_DIRECT_ENABLED=true
S9A1_CLOUD_DIRECT_ADDRESS='$cloud_ip'
S9A1_CLOUD_TUNNEL_KEY='$tunnel_key'
HF100_GATEWAY_CERTIFICATE='$base/tls/gateway.pfx'
HF100_GATEWAY_CERTIFICATE_PASSWORD='$HF100_GATEWAY_CERTIFICATE_PASSWORD'
HF100_GATEWAY_URLS='https://0.0.0.0:7443'
HF100_GATEWAY_GAME_ROOT='$base/game'
S9A1_MYSQL_RUNTIME_CONNECTION=''
S9A1_MYSQL_MAINTENANCE_CONNECTION=''
EOF
chmod 600 cloud.env tls/gateway.key tls/gateway.pfx
echo 'Created cloud.env and TLS certificate. Fill the MySQL settings before initialization.'
openssl x509 -in tls/gateway.crt -noout -fingerprint -sha256
