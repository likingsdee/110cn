#!/usr/bin/env bash
set -euo pipefail
umask 077
[[ $EUID -eq 0 ]] || { echo 'Run as root.' >&2; exit 1; }
backup=$(realpath -e -- "${1:?Usage: bash rollback-gm-public.sh BACKUP_DIRECTORY}")
[[ $backup == /var/backups/dnf100-gm-public/* && -f "$backup/managed-backup" ]] || exit 1
[[ $(cat "$backup/managed-backup") == dnf100-gm-public-v1 ]] || exit 1
config=/etc/dnf100-gm-public
service=dnf100-gm-public.service
unit=/etc/systemd/system/dnf100-gm-public.service
[[ ! -d "$config" || -f "$config/managed-by-gm-public" ]] || exit 1
# Retain the failed/current candidate, including credentials, in the root-only backup.
if [[ -e "$backup/rolled-back" ]]; then echo 'This backup was already rolled back.' >&2; exit 1; fi
if [[ $(systemctl show "$service" -p LoadState | cut -d= -f2) != not-found ]]; then
    systemctl stop "$service"
    if systemctl is-active --quiet "$service"; then
        echo 'Proxy still active; refusing to replace its configuration.' >&2; exit 1
    fi
fi
systemctl disable "$service" >/dev/null 2>&1 || true
[[ ! -d "$config" ]] || mv "$config" "$backup/replaced-config"
[[ ! -f "$unit" ]] || mv "$unit" "$backup/replaced-service"
[[ ! -d "$backup/config" ]] || cp -a "$backup/config" "$config"
[[ ! -f "$backup/service" ]] || cp -a "$backup/service" "$unit"
systemctl daemon-reload
if grep -qx active "$backup/previous-active"; then systemctl start "$service"; fi
if grep -qx enabled "$backup/previous-enabled"; then systemctl enable "$service" >/dev/null 2>&1; fi
date -u +%FT%TZ >"$backup/rolled-back"
echo "Restored previous GM proxy configuration; preserved candidate: $backup"
