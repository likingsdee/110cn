#!/usr/bin/env bash
# Existing CentOS 7 nginx + an explicit, trusted Python 3 runtime wrapper.
# The game and GM units are observed only; this script never starts/stops them.
set -euo pipefail
set +x
umask 077
[[ $EUID -eq 0 ]] || { echo 'Run as root.' >&2; exit 1; }
base=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
public_ip=${1:?Usage: install-gm-public-centos7.sh IP PYTHON_HELPER GAME_UNIT GM_UNIT [HTTPS_PORT]}
python_helper=$(realpath -e -- "${2:?Supply the trusted Python 3 wrapper path}")
game_unit=${3:?Supply the actual running game unit}
gm_unit=${4:?Supply the actual running GM unit}
public_port=${5:-443}
[[ -f $python_helper && $game_unit =~ ^[a-zA-Z0-9_.@-]+\.service$ && $gm_unit =~ ^[a-zA-Z0-9_.@-]+\.service$ ]]
py() { bash "$python_helper" "$@"; }
py - "$public_ip" "$public_port" <<'PY'
import crypt, ipaddress, sys
assert str(ipaddress.IPv4Address(sys.argv[1])) == sys.argv[1]
assert sys.argv[2].isascii() and sys.argv[2].isdigit() and str(int(sys.argv[2])) == sys.argv[2]
assert 1024 <= int(sys.argv[2]) <= 65535 or sys.argv[2] == '443'
value = crypt.crypt('synthetic-capability-probe', crypt.mksalt(crypt.METHOD_SHA512))
assert value.startswith('$6$') and crypt.crypt('synthetic-capability-probe', value) == value
PY
[[ -x /usr/sbin/nginx ]]
getent passwd nginx >/dev/null
getent group nginx >/dev/null
[[ -S /dev/log ]]
config=/etc/dnf100-gm-public
unit=/etc/systemd/system/dnf100-gm-public.service
service=dnf100-gm-public.service
service_pid() { systemctl show "$1" -p MainPID | cut -d= -f2; }
identity() {
    local target main_pid pid gm_pid listener
    for target in "$game_unit" "$gm_unit"; do
        systemctl is-active --quiet "$target"
        main_pid=$(service_pid "$target")
        [[ $main_pid =~ ^[1-9][0-9]*$ ]]
        printf 'Unit: %s\n' "$target"
        systemctl show "$target" -p MainPID -p ActiveState
        ps --pid "$main_pid" --ppid "$main_pid" -o pid=,ppid=,lstart=,args=
        while read -r pid; do
            printf 'Executable %s: ' "$pid"
            readlink "/proc/$pid/exe"
            printf 'Root %s: ' "$pid"
            readlink "/proc/$pid/root"
        done < <(ps --pid "$main_pid" --ppid "$main_pid" -o pid=)
    done
    gm_pid=$(service_pid "$gm_unit")
    listener=$(ss -H -ltnp 'sport = :17871')
    [[ $listener == *"127.0.0.1:17871"* && $listener == *"pid=$gm_pid,"* ]]
    printf 'GM listener owner: %s\n' "$gm_pid"
}
[[ ! -e $config || -f $config/managed-by-gm-public ]] || { echo 'Unmanaged configuration exists.' >&2; exit 1; }
if [[ -e $unit ]] && ! grep -q 'DNF100 GM authenticated HTTPS reverse proxy' "$unit"; then
    echo 'Unmanaged proxy service exists.' >&2; exit 1
fi
if ! systemctl is-active --quiet "$service" && ss -H -ltn "sport = :$public_port" | grep -q .; then
    echo "Port $public_port belongs to another listener." >&2; exit 1
fi
curl --fail --silent --max-time 10 -o /dev/null http://127.0.0.1:17871/
backup=/var/backups/dnf100-gm-public/$(date -u +%Y%m%dT%H%M%SZ)-$$
install -d -m 700 "$backup"
printf 'dnf100-gm-public-v1\n' >"$backup/managed-backup"
systemctl is-active "$service" >"$backup/previous-active" 2>/dev/null || true
systemctl is-enabled "$service" >"$backup/previous-enabled" 2>/dev/null || true
[[ ! -d $config ]] || cp -a "$config" "$backup/config"
[[ ! -e $unit ]] || cp -a "$unit" "$backup/service"
ss -ltnp >"$backup/listeners-before.txt"
identity >"$backup/game-before.txt"
modified=0
on_failure() {
    result=$?
    trap - EXIT
    if [[ $result != 0 && $modified == 1 ]]; then
        bash "$base/rollback-gm-public.sh" "$backup" >&2 || true
    fi
    if [[ $result != 0 ]]; then echo "Installation failed; evidence: $backup" >&2; fi
    exit "$result"
}
trap on_failure EXIT
modified=1
install -d -o root -g nginx -m 750 "$config"
install -d -o nginx -g nginx -m 750 /var/lib/dnf100-gm-public
install -d -o nginx -g nginx -m 700 /var/lib/dnf100-gm-public/body /var/lib/dnf100-gm-public/proxy
printf 'dnf100-gm-public-v1\n' >"$config/managed-by-gm-public"
if [[ ! -f $config/credentials.json ]]; then
    # OpenSSL 1.0.2 has no req -addext: supply SAN through its standard config.
    cat >"$backup/certificate-request.cnf" <<EOF
[req]
distinguished_name = dn
prompt = no
x509_extensions = server_ext
[dn]
CN = $public_ip
[server_ext]
subjectAltName = IP:$public_ip
basicConstraints = critical,CA:FALSE
keyUsage = critical,digitalSignature,keyEncipherment
extendedKeyUsage = serverAuth
EOF
    openssl req -x509 -newkey rsa:3072 -sha256 -days 365 -nodes \
        -config "$backup/certificate-request.cnf" -keyout "$config/server.key" \
        -out "$config/server.crt" >"$backup/certificate-generation.log" 2>&1
    py - "$config" "$public_ip" <<'PY'
import crypt, hashlib, json, pathlib, secrets, ssl, sys
root, ip = pathlib.Path(sys.argv[1]), sys.argv[2]
password = secrets.token_hex(24)
digest = crypt.crypt(password, crypt.mksalt(crypt.METHOD_SHA512))
assert digest.startswith('$6$') and crypt.crypt(password, digest) == digest
(root / 'htpasswd').write_text('gmadmin:' + digest + '\n', encoding='ascii')
der = ssl.PEM_cert_to_DER_cert((root / 'server.crt').read_text())
(root / 'credentials.json').write_text(json.dumps(dict(url='https://' + ip + '/', username='gmadmin',
    password=password, certificateSha256=hashlib.sha256(der).hexdigest().upper()), indent=2) + '\n', encoding='utf-8')
PY
fi
# Validate an existing or new certificate without OpenSSL 1.0.2's missing -checkip.
py - "$config/server.crt" "$public_ip" >"$backup/certificate-ip-check.txt" <<'PY'
import ssl, sys
assert ('IP Address', sys.argv[2]) in ssl._ssl._test_decode_cert(sys.argv[1]).get('subjectAltName', ())
print('Public IPv4 SAN verified')
PY
py - "$base/gm-public-nginx.conf.in" "$config/nginx.conf.new" "$public_ip" "$public_port" "$config/credentials.json" <<'PY'
import json, pathlib, sys
ip, port = sys.argv[3:5]
authority = ip if port == '443' else ip + ':' + port
origin = 'https://' + authority
text = pathlib.Path(sys.argv[1]).read_text().replace('@@PUBLIC_IP@@', sys.argv[3])
text = text.replace('@@NGINX_USER@@', 'nginx').replace('@@TLS_PROTOCOLS@@', 'TLSv1.2')
text = text.replace('@@PUBLIC_PORT@@', port).replace('@@PUBLIC_ORIGIN@@', origin)
hosts = [ip, ip + ':443'] if port == '443' else [authority]
text = text.replace('@@HOST_ENTRIES@@', '\n'.join('        "' + host + '" 1;' for host in hosts))
pathlib.Path(sys.argv[2]).write_text(text, encoding='utf-8')
credentials_path = pathlib.Path(sys.argv[5])
credentials = json.loads(credentials_path.read_text())
credentials['url'] = origin + '/'
credentials_path.write_text(json.dumps(credentials, indent=2) + '\n', encoding='utf-8')
PY
chown root:nginx "$config/htpasswd" "$config/server.crt" "$config/nginx.conf.new"
chmod 640 "$config/htpasswd"
chmod 644 "$config/server.crt" "$config/nginx.conf.new"
chmod 600 "$config/credentials.json" "$config/server.key"
mv -f "$config/nginx.conf.new" "$config/nginx.conf"
install -m 644 "$base/dnf100-gm-public-centos7.service" "$unit"
systemd-analyze verify "$unit" >"$backup/systemd-unit-check.txt" 2>&1
systemctl daemon-reload
install -d -m 755 /run/dnf100-gm-public
/usr/sbin/nginx -t -p "$config/" -c nginx.conf >"$backup/nginx-config-check.txt" 2>&1
if systemctl is-active --quiet "$service"; then systemctl reload "$service"; else systemctl start "$service"; fi
systemctl enable "$service" >"$backup/service-enable.log" 2>&1
py "$base/probe-gm-public.py" --credentials "$config/credentials.json" --certificate "$config/server.crt" --connect-ip 127.0.0.1 >"$backup/probe-loopback.json"
ss -ltnp >"$backup/listeners-after.txt"
identity >"$backup/game-after.txt"
cmp "$backup/game-before.txt" "$backup/game-after.txt"
printf 'Installed authenticated HTTPS GM (TLS 1.2). Credentials: %s/credentials.json\nBackup: %s\n' "$config" "$backup"
openssl x509 -in "$config/server.crt" -noout -fingerprint -sha256 -dates
