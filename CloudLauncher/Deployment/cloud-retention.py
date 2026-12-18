#!/usr/bin/env python3
"""Space guard and optional MySQL 8.4 retention for the configured test instance.

No backups, table mutations, raw binlog deletion, or automatic game restarts.
Run as root under the matching systemd timer, outside the MySQL chroot.
"""
import argparse
import json
import math
import os
from pathlib import Path
import subprocess
import time

PURGE_SQL = "SET SESSION time_zone='+00:00'; PURGE BINARY LOGS BEFORE NOW() - INTERVAL 21600 SECOND;"
SETTINGS_SQL = ('SELECT @@binlog_expire_logs_seconds,@@binlog_expire_logs_auto_purge,'
                '@@binlog_transaction_compression,@@binlog_transaction_compression_level_zstd,'
                '@@binlog_format,@@binlog_row_image,@@sync_binlog,'
                '@@innodb_flush_log_at_trx_commit,@@binlog_error_action;')
DURABILITY_SQL = 'SELECT @@sync_binlog,@@innodb_flush_log_at_trx_commit;'


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


def run(args, timeout=15):
    result = subprocess.run(args, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
                            timeout=timeout, check=False)
    require(result.returncode == 0, 'Command failed: ' + Path(args[0]).name)
    return result.stdout.decode('utf-8').strip()


def validate_identity(value, config):
    parts = value.split('\t')
    require(len(parts) == 7 and parts[0].startswith('8.4.') and parts[1:] == [
        '13306', config['server_uuid'], config['database_hex'],
        'foundation,local-entry,cloud-auth', 'Active', '1'], 'MySQL identity mismatch')


def validate_settings(value):
    require(value == '21600\t1\t1\t3\tROW\tFULL\t1\t1\tABORT_SERVER',
            'Retention/compression/durability settings drifted')


def pressure(free, inodes, previous, now):
    rate = 0
    if previous and 'time' in previous and 'free' in previous and 0 < now - previous['time'] <= 300:
        rate = max(0, previous['free'] - free) / (now - previous['time'])
    # 1 GiB covers >3 minutes at the observed pre-compression 203 MiB/min peak.
    reserve = int(1024**3 + rate * 180)
    return free < reserve or inodes < 2048, reserve


def rotation_due(previous, now):
    last = previous.get('last_rotation', 0)
    return last == 0 or now - last >= 300 or now < last


class Cloud:
    def __init__(self, config):
        self.config = config
        self.base = Path('/opt/dnf100-cloud')
        self.root = self.base / 'runtime'
        self.app = self.root / 'opt/dnf100'
        require(self.root.resolve() == self.root and self.app.resolve() == self.app,
                'Unexpected runtime/application symlink')

    def sql(self, query):
        return run(['chroot', str(self.root), 'mysql', '--no-defaults', '--no-login-paths',
                    '--protocol=SOCKET', '--socket=/run/mysqld/mysqld.sock', '--user=root',
                    '--batch', '--raw', '--skip-column-names', '--connect-timeout=5',
                    '--execute=' + query])

    def identity(self):
        validate_identity(self.sql('SELECT @@version,@@port,@@server_uuid,HEX(database_id),'
                                   'modules,phase,write_admission_opened '
                                   'FROM dnf100_cloud.s9a1_storage_state WHERE singleton=1;'), self.config)

    def usage(self):
        stat = os.statvfs(str(self.base))
        return stat.f_bavail * stat.f_frsize, stat.f_favail

    def stop_game(self):
        # Validate exact systemd unit, chroot, command and account before stopping.
        fields = dict(line.split('=', 1) for line in run([
            'systemctl', 'show', 'dnf100-cloud.service', '-p', 'FragmentPath', '-p', 'RootDirectory',
            '-p', 'ExecStart', '-p', 'User', '-p', 'ActiveState', '-p', 'MainPID']).splitlines())
        require(fields.get('FragmentPath') == '/etc/systemd/system/dnf100-cloud.service'
                and fields.get('RootDirectory') == str(self.root)
                and fields.get('User') == 'dnf100'
                and 'argv[]=/bin/bash /opt/dnf100/start-cloud.sh ;' in fields.get('ExecStart', ''),
                'Game service ownership mismatch')
        if fields.get('ActiveState') in ('active', 'activating'):
            pid = int(fields['MainPID'])
            require(pid > 1 and Path('/proc', str(pid), 'root').resolve() == self.root,
                    'Game process root mismatch')
            require(Path('/proc', str(pid), 'cmdline').read_bytes().split(b'\0')[:2]
                    == [b'/bin/bash', b'/opt/dnf100/start-cloud.sh'], 'Game process command mismatch')
            run(['systemctl', 'stop', 'dnf100-cloud.service'], timeout=100)
        state = run(['systemctl', 'show', 'dnf100-cloud.service', '-p', 'ActiveState', '-p', 'MainPID'])
        require('MainPID=0' in state and ('ActiveState=inactive' in state or 'ActiveState=failed' in state),
                'Game did not stop')


def maintain(cloud, previous, now):
    free, inodes = cloud.usage()
    low, reserve = pressure(free, inodes, previous, now)
    stopped = False
    if low:
        # Preserve headroom even when MySQL itself is unavailable or purge fails.
        cloud.stop_game()
        stopped = True
    cloud.identity()
    binlog_enabled = cloud.config.get('binlog_enabled', True)
    require(type(binlog_enabled) is bool, 'binlog_enabled must be a boolean')
    flush_policy = cloud.config.get('innodb_flush_log_at_trx_commit', 1)
    require(type(flush_policy) is int and flush_policy in (1, 2),
            'innodb_flush_log_at_trx_commit must be integer 1 or 2')
    require(not binlog_enabled or flush_policy == 1,
            'Binlog retention requires synchronous durability')
    require(cloud.sql('SELECT @@log_bin;') == ('1' if binlog_enabled else '0'),
            'Configured binlog mode drifted')
    if binlog_enabled:
        validate_settings(cloud.sql(SETTINGS_SQL))
        cloud.sql(PURGE_SQL)
    else:
        require(cloud.sql(DURABILITY_SQL) == f'1\t{flush_policy}',
                'Configured durability settings drifted')
    free, inodes = cloud.usage()
    low, reserve = pressure(free, inodes, previous, now)
    if low and not stopped:
        cloud.stop_game()
        stopped = True
    rotated = previous.get('last_rotation', 0)
    if binlog_enabled and not low and rotation_due(previous, now):
        cloud.sql('FLUSH BINARY LOGS;')
        rotated = now
        previous['last_rotation'] = now
    free, inodes = cloud.usage()
    low, reserve = pressure(free, inodes, previous, now)
    if low and not stopped:
        cloud.stop_game()
        stopped = True
    return dict(time=now, free=free, free_inodes=inodes, reserve=reserve,
                innodb_flush_log_at_trx_commit=flush_policy,
                last_rotation=rotated, stopped_game=stopped, binlog_enabled=binlog_enabled,
                retention_seconds=21600 if binlog_enabled else None,
                logs=cloud.sql('SHOW BINARY LOGS;').splitlines() if binlog_enabled else None)


def cycle(cloud, state, now):
    try:
        previous = json.loads(state.read_text())
        require(isinstance(previous, dict), 'Invalid cached sample')
        for key in ('time', 'free', 'last_rotation'):
            value = previous.get(key, 0)
            require(isinstance(value, (int, float)) and math.isfinite(value) and value >= 0,
                    'Invalid cached sample')
        require('time' in previous and 'free' in previous, 'Incomplete cached sample')
    except (OSError, ValueError, RuntimeError):
        previous = {}
    result = None
    try:
        result = maintain(cloud, previous, now)
        return result
    finally:
        # SQL outages must not erase growth-rate samples and disable the guard.
        if result is None:
            free, inodes = cloud.usage()
            result = dict(time=now, free=free, free_inodes=inodes,
                          last_rotation=previous.get('last_rotation', 0), maintenance_failed=True)
        temporary = state.with_suffix('.tmp')
        temporary.write_text(json.dumps(result, sort_keys=True) + '\n')
        os.replace(temporary, state)


def main():
    import fcntl  # Linux only; pure policy tests also run on Windows.
    parser = argparse.ArgumentParser()
    parser.add_argument('--config', required=True)
    parser.add_argument('--state', required=True)
    args = parser.parse_args()
    config = json.loads(Path(args.config).read_text())
    state = Path(args.state)
    require(state.parent.is_dir(), 'State directory missing')
    with state.with_suffix('.lock').open('w') as lock:
        try:
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError:
            return
        result = cycle(Cloud(config), state, time.time())
        print(json.dumps(result, sort_keys=True))


if __name__ == '__main__':
    main()
