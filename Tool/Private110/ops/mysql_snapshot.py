#!/usr/bin/env python3
"""Online InnoDB snapshot for one private 110CN schema. No application writes."""
import fcntl
import gzip
import hashlib
import os
from pathlib import Path
import re
import select
import subprocess
import sys
import tempfile
import time

KEEP = 4


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


def mysql_group(container):
    pid = int(subprocess.check_output(["docker", "inspect", "-f", "{{.State.Pid}}", container]))
    require(pid > 0, "MySQL is not running")
    group = next(row[3:] for row in Path(f"/proc/{pid}/cgroup").read_text().splitlines() if row.startswith("0::/"))
    return Path("/sys/fs/cgroup") / group.lstrip("/")


def check_headroom(group, starting=False, meminfo=Path("/proc/meminfo")):
    # File cache is normally reclaimable. Anonymous pages, tmpfs and kernel memory need headroom.
    stats = {k: int(v) for k, v in (row.split() for row in (group / "memory.stat").read_text().splitlines())}
    maximum = (group / "memory.max").read_text().strip()
    available = int(next(row.split()[1] for row in meminfo.read_text().splitlines() if row.startswith("MemAvailable:")))
    require(available >= (512 if starting else 320) * 1024, "snapshot deferred: low host memory")
    if maximum != "max":
        remaining = int(maximum) - stats["anon"] - stats["kernel"] - stats["shmem"]
        require(remaining >= (160 if starting else 96) * 1024**2, "snapshot deferred: low MySQL memory")


def dump_blocks(proc, group):
    # Bound the time spent waiting for a slow SELECT. Closing the docker exec pipe on
    # abort stops this export, without signalling the database or rotating snapshots.
    deadline = 0
    try:
        while True:
            if time.monotonic() >= deadline:
                check_headroom(group)
                deadline = time.monotonic() + 0.20
            if not select.select([proc.stdout], [], [], 0.20)[0]:
                continue
            block = os.read(proc.stdout.fileno(), 1024 * 1024)
            if not block:
                return
            yield block
    finally:
        proc.stdout.close()


def digest(path):
    with path.open("rb") as f:
        return hashlib.file_digest(f, "sha256").hexdigest()


def inventory(command):
    # Reject DDL drift and non-transactional tables instead of rotating a good dump.
    sql = """SELECT CONCAT('T:',TABLE_NAME,':',IFNULL(ENGINE,'')) FROM information_schema.tables
             WHERE TABLE_SCHEMA=DATABASE()
             UNION ALL SELECT CONCAT('R:',TRIGGER_NAME) FROM information_schema.triggers
             WHERE TRIGGER_SCHEMA=DATABASE() ORDER BY 1"""
    rows = subprocess.check_output(command + ["-NB", "-e", sql], text=True).splitlines()
    tables = [r for r in rows if r.startswith("T:")]
    require(tables and all(t.endswith(":InnoDB") for t in tables), "expected InnoDB tables")
    return rows


def validate(path, objects):
    tables, triggers, position, end = set(), set(), False, False
    with gzip.open(path, "rb") as stream:
        for line in stream:
            if line.startswith(b"CREATE TABLE `"):
                tables.add("T:" + line.split(b"`")[1].decode() + ":InnoDB")
            elif line.startswith(b"/*!50003 CREATE"):
                found = re.search(rb"\bTRIGGER\s+`([^`]+)`", line)
                if found:
                    triggers.add("R:" + found[1].decode())
            elif line.startswith(b"-- CHANGE REPLICATION SOURCE TO "):
                position = b"SOURCE_LOG_FILE=" in line and b"SOURCE_LOG_POS=" in line
            elif line.startswith(b"-- Dump completed"):
                end = True
    require(position and end and tables | triggers == set(objects),
            f"incomplete dump: tables={len(tables)} triggers={len(triggers)} position={position} end={end}")


def rotate(root, schema):
    pattern = re.compile(re.escape(schema) + r"-\d{8}T\d{6}Z-([a-f0-9]{64})\.sql\.gz")
    files = sorted((p for p in root.iterdir() if pattern.fullmatch(p.name)), reverse=True)
    if len(files) <= KEEP:
        return
    for p in files:
        require(p.is_file() and not p.is_symlink(), "unexpected snapshot path")
    for p in files[:KEEP]:
        require(digest(p) == pattern.fullmatch(p.name)[1], "retained snapshot checksum mismatch")
    for p in files[KEEP:]:
        p.unlink()


def snapshot(container, schema, defaults, root):
    require(re.fullmatch(r"[a-zA-Z0-9_]+", schema), "invalid schema")
    require(root.is_absolute() and root.resolve() == root and root.stat().st_uid == os.geteuid()
            and not root.stat().st_mode & 0o077, "expected private backup directory")
    docker = ["docker", "exec", "-u", "root", container]
    config = "--defaults-extra-file=" + defaults
    mysql = docker + ["mysql", config, schema]
    dump = docker + ["mysqldump", config, "--single-transaction", "--source-data=2",
                     "--quick", "--order-by-primary", "--hex-blob", "--no-tablespaces",
                     "--set-gtid-purged=OFF", "--routines", "--events", "--triggers",
                     "--max-allowed-packet=512M", "--databases", schema]
    with (root / ".lock").open("a") as lock:
        fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        group = mysql_group(container)
        check_headroom(group, starting=True)
        before = inventory(mysql)
        stamp = time.strftime("%Y%m%dT%H%M%SZ", time.gmtime())
        with tempfile.TemporaryDirectory(dir=root) as tmp:
            archive = Path(tmp) / "snapshot.gz"
            with archive.open("xb") as out, subprocess.Popen(dump, stdout=subprocess.PIPE) as proc:
                with gzip.GzipFile(fileobj=out, mode="wb", compresslevel=2) as gz:
                    for block in dump_blocks(proc, group):
                        gz.write(block)
                require(proc.wait() == 0, "mysqldump failed")
                out.flush()
                os.fsync(out.fileno())
            validate(archive, before)
            require(before == inventory(mysql), "schema changed while exporting")
            sha = digest(archive)
            target = root / f"{schema}-{stamp}-{sha}.sql.gz"
            os.link(archive, target)
        d = os.open(root, os.O_DIRECTORY)
        try:
            os.fsync(d)
            rotate(root, schema)
            os.fsync(d)
        finally:
            os.close(d)
        print(f"snapshot OK {stamp} objects={len(before)} bytes={target.stat().st_size} sha256={sha}")


if __name__ == "__main__":
    os.umask(0o077)
    if len(sys.argv) != 5:
        sys.exit("usage: mysql_snapshot.py CONTAINER SCHEMA CONTAINER_DEFAULTS_FILE PRIVATE_DIRECTORY")
    snapshot(*sys.argv[1:4], Path(sys.argv[4]))
