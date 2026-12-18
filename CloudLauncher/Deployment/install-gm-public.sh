#!/usr/bin/env bash
# Root-only Ubuntu/Debian installation. Never modifies/restarts the GM or game.
set -euo pipefail
umask 077
base=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
public_ip=${1:?Usage: bash install-gm-public.sh PUBLIC_IPV4}
python3 - "$public_ip" <<'PY'
import ipaddress, sys
assert str(ipaddress.IPv4Address(sys.argv[1])) == sys.argv[1]
PY
[[ $EUID -eq 0 ]] || { echo 'Run as root.' >&2; exit 1; }
config=/etc/dnf100-gm-public
unit=/etc/systemd/system/dnf100-gm-public.service
service=dnf100-gm-public.service
game_identity() {
    # daemon-reload may discard ExecStart's historical metadata without restarting
    # its process. Compare the actual service PID and its existing children instead.
    local main_pid gm_pid pid
    main_pid=$(systemctl show dnf100-cloud.service -p MainPID --value)
    [[ $main_pid =~ ^[1-9][0-9]*$ ]]
    systemctl show dnf100-cloud.service -p MainPID -p ActiveState
    ps --pid "$main_pid" --ppid "$main_pid" -o pid=,ppid=,lstart=,args=
    while read -r pid; do
        printf 'Executable %s: ' "$pid"
        readlink "/proc/$pid/exe"
    done < <(ps --pid "$main_pid" --ppid "$main_pid" -o pid=)
    # The GM may have its own independent lifecycle; pin its actual listener owner.
    gm_pid=$(ss -H -ltnp 'sport = :17871' | grep -o 'pid=[0-9]*' | cut -d= -f2 | sort -nu | paste -sd, -)
    [[ -n $gm_pid ]]
    ps --pid "$gm_pid" -o pid=,ppid=,lstart=,args=
    while IFS=, read -ra pids; do
        for pid in "${pids[@]}"; do
            printf 'GM executable %s: ' "$pid"
            readlink "/proc/$pid/exe"
        done
    done <<<"$gm_pid"
}
if [[ -e "$config" && ! -f "$config/managed-by-gm-public" ]]; then
    echo 'Refusing to replace an unmanaged configuration directory.' >&2; exit 1
fi
if [[ -e "$unit" ]] && ! grep -q 'DNF100 GM authenticated HTTPS reverse proxy' "$unit"; then
    echo 'Refusing to replace an unmanaged unit.' >&2; exit 1
fi
if ! systemctl is-active --quiet "$service" && ss -H -ltn 'sport = :443' | grep -q .; then
    echo 'Port 443 already belongs to another listener.' >&2; exit 1
fi
curl --fail --silent --max-time 10 -o /dev/null http://127.0.0.1:17871/
backup=/var/backups/dnf100-gm-public/$(date -u +%Y%m%dT%H%M%SZ)-$$
install -d -m 700 "$backup"
printf 'dnf100-gm-public-v1\n' >"$backup/managed-backup"
systemctl is-active "$service" >"$backup/previous-active" 2>/dev/null || true
systemctl is-enabled "$service" >"$backup/previous-enabled" 2>/dev/null || true
[[ ! -d "$config" ]] || cp -a "$config" "$backup/config"
[[ ! -e "$unit" ]] || cp -a "$unit" "$backup/service"
ss -ltnp >"$backup/listeners-before.txt"
game_identity >"$backup/game-before.txt"
modified=0
masked_native=0
on_failure() {
    result=$?
    trap - EXIT
    if [[ $masked_native == 1 ]]; then systemctl unmask --runtime nginx.service >/dev/null 2>&1 || true; fi
    if [[ $result != 0 && $modified == 1 ]]; then
        bash "$base/rollback-gm-public.sh" "$backup" >&2 || true
    fi
    if [[ $result != 0 ]]; then echo "Installation failed; evidence: $backup" >&2; fi
    exit "$result"
}
trap on_failure EXIT
if ! command -v nginx >/dev/null; then
    # Prevent the distribution service from opening port 80 during installation.
    systemctl mask --runtime nginx.service
    masked_native=1
    DEBIAN_FRONTEND=noninteractive NEEDRESTART_MODE=l apt-get update >"$backup/apt-update.log" 2>&1
    DEBIAN_FRONTEND=noninteractive NEEDRESTART_MODE=l apt-get install -y --no-install-recommends nginx openssl >"$backup/apt-install.log" 2>&1
    systemctl disable nginx.service >"$backup/native-nginx-disable.log" 2>&1
    systemctl unmask --runtime nginx.service
    masked_native=0
fi
command -v openssl >/dev/null
getent group www-data >/dev/null
modified=1
install -d -o root -g www-data -m 750 "$config"
install -d -o www-data -g www-data -m 750 /var/lib/dnf100-gm-public
install -d -o www-data -g www-data -m 700 /var/lib/dnf100-gm-public/body /var/lib/dnf100-gm-public/proxy
printf 'dnf100-gm-public-v1\n' >"$config/managed-by-gm-public"
if [[ ! -f "$config/credentials.json" ]]; then
    openssl req -x509 -newkey rsa:3072 -sha256 -days 365 -nodes \
        -keyout "$config/server.key" -out "$config/server.crt" \
        -subj "/CN=$public_ip" -addext "subjectAltName=IP:$public_ip" >"$backup/certificate-generation.log" 2>&1
    python3 - "$config" "$public_ip" <<'PY'
import hashlib, json, pathlib, secrets, ssl, subprocess, sys
root, ip = pathlib.Path(sys.argv[1]), sys.argv[2]
password = secrets.token_hex(24)
digest = subprocess.run(['openssl', 'passwd', '-6', '-stdin'], input=password + '\n',
                        text=True, capture_output=True, check=True).stdout.strip()
(root / 'htpasswd').write_text('gmadmin:' + digest + '\n', encoding='ascii')
der = ssl.PEM_cert_to_DER_cert((root / 'server.crt').read_text())
fingerprint = hashlib.sha256(der).hexdigest().upper()
(root / 'credentials.json').write_text(json.dumps(dict(url='https://' + ip + '/', username='gmadmin',
    password=password, certificateSha256=fingerprint), indent=2) + '\n', encoding='utf-8')
PY
fi
openssl x509 -in "$config/server.crt" -noout -checkip "$public_ip" >"$backup/certificate-ip-check.txt"
python3 - "$base/gm-public-nginx.conf.in" "$config/nginx.conf.new" "$public_ip" <<'PY'
import pathlib, sys
text = pathlib.Path(sys.argv[1]).read_text().replace('@@PUBLIC_IP@@', sys.argv[3])
text = text.replace('@@NGINX_USER@@', 'www-data').replace('@@TLS_PROTOCOLS@@', 'TLSv1.2 TLSv1.3')
text = text.replace('@@PUBLIC_PORT@@', '443').replace('@@PUBLIC_ORIGIN@@', 'https://' + sys.argv[3])
text = text.replace('@@HOST_ENTRIES@@', '        "' + sys.argv[3] + '" 1;\n        "' + sys.argv[3] + ':443" 1;')
pathlib.Path(sys.argv[2]).write_text(text, encoding='utf-8')
PY
chown root:www-data "$config/htpasswd" "$config/server.crt" "$config/nginx.conf.new"
chmod 640 "$config/htpasswd"
chmod 644 "$config/server.crt" "$config/nginx.conf.new"
chmod 600 "$config/credentials.json" "$config/server.key"
mv -f "$config/nginx.conf.new" "$config/nginx.conf"
install -m 644 "$base/dnf100-gm-public.service" "$unit"
systemctl daemon-reload
install -d -m 755 /run/dnf100-gm-public
/usr/sbin/nginx -t -p "$config/" -c nginx.conf >"$backup/nginx-config-check.txt" 2>&1
if systemctl is-active --quiet "$service"; then systemctl reload "$service"; else systemctl start "$service"; fi
systemctl enable "$service" >"$backup/service-enable.log" 2>&1
python3 "$base/probe-gm-public.py" --credentials "$config/credentials.json" --certificate "$config/server.crt" --connect-ip 127.0.0.1 >"$backup/probe-loopback.json"
ss -ltnp >"$backup/listeners-after.txt"
game_identity >"$backup/game-after.txt"
cmp "$backup/game-before.txt" "$backup/game-after.txt"
printf 'Installed authenticated HTTPS GM. Credentials: %s/credentials.json\nBackup: %s\n' "$config" "$backup"
openssl x509 -in "$config/server.crt" -noout -fingerprint -sha256 -dates
