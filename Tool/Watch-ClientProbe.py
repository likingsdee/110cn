#!/usr/bin/env python3
"""Minimal loopback TCP hex probe for observing unknown client wire frames.

Listens only on 127.0.0.1 on the specified ports, records every incoming chunk
with timestamp, peer address, byte length, hex dump, and printable ASCII view,
and appends structured records to a JSONL file.
"""

from __future__ import annotations

import argparse
import datetime as dt
import json
import pathlib
import selectors
import socket
import sys
import threading
import time
from typing import Iterable


def format_ascii(data: bytes) -> str:
    return "".join(chr(b) if 32 <= b <= 126 else "." for b in data)


def format_hex_lines(data: bytes, width: int = 16) -> list[str]:
    lines: list[str] = []
    for offset in range(0, len(data), width):
        chunk = data[offset : offset + width]
        hex_part = " ".join(f"{b:02X}" for b in chunk).ljust(width * 3 - 1)
        lines.append(f"  {offset:04X}: {hex_part}  |{format_ascii(chunk)}|")
    return lines


def parse_ports(raw: str) -> list[int]:
    ports: list[int] = []
    for item in raw.split(","):
        text = item.strip()
        if not text:
            continue
        port = int(text)
        if not (1 <= port <= 65535):
            raise ValueError(f"Invalid port: {port}")
        if port not in ports:
            ports.append(port)
    if not ports:
        raise ValueError("At least one port is required.")
    return ports


def run_probe(
    ports: Iterable[int],
    log_path: pathlib.Path,
    timeout_seconds: float | None = None,
    max_packets: int | None = None,
    ready_event: threading.Event | None = None,
) -> int:
    log_path.parent.mkdir(parents=True, exist_ok=True)
    sel = selectors.DefaultSelector()
    listeners: list[socket.socket] = []
    peers: dict[socket.socket, tuple[int, str]] = {}
    packet_count = 0
    started = time.monotonic()

    def write_record(record: dict) -> None:
        with log_path.open("a", encoding="utf-8") as fh:
            fh.write(json.dumps(record, ensure_ascii=False) + "\n")

    try:
        for port in ports:
            srv = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
            srv.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
            srv.bind(("127.0.0.1", port))
            srv.listen(8)
            srv.setblocking(False)
            sel.register(srv, selectors.EVENT_READ, ("accept", port))
            listeners.append(srv)
            print(f"[PROBE] Listening on 127.0.0.1:{port}", flush=True)

        print(f"[PROBE] Output log: {log_path}", flush=True)
        if ready_event is not None:
            ready_event.set()

        while True:
            if timeout_seconds is not None and (time.monotonic() - started) >= timeout_seconds:
                print("[PROBE] Timeout reached, exiting cleanly.", flush=True)
                break
            if max_packets is not None and packet_count >= max_packets:
                print(f"[PROBE] Captured {packet_count} packet(s), exiting cleanly.", flush=True)
                break

            events = sel.select(timeout=0.25)
            for key, _ in events:
                kind, port = key.data
                sock: socket.socket = key.fileobj  # type: ignore[assignment]
                if kind == "accept":
                    try:
                        conn, addr = sock.accept()
                    except OSError:
                        continue
                    conn.setblocking(False)
                    peer = f"{addr[0]}:{addr[1]}"
                    peers[conn] = (port, peer)
                    sel.register(conn, selectors.EVENT_READ, ("recv", port))
                    ts = dt.datetime.now(dt.timezone.utc).isoformat()
                    print(f"[{ts}] [port={port}] CONNECT from {peer}", flush=True)
                    write_record({"ts": ts, "event": "connect", "port": port, "peer": peer})
                else:
                    local_port, peer = peers[sock]
                    try:
                        data = sock.recv(65536)
                    except OSError as exc:
                        data = b""
                        err = str(exc)
                    else:
                        err = ""
                    ts = dt.datetime.now(dt.timezone.utc).isoformat()
                    if not data:
                        print(f"[{ts}] [port={local_port}] CLOSE {peer} {err}".rstrip(), flush=True)
                        write_record({"ts": ts, "event": "close", "port": local_port, "peer": peer, "error": err})
                        sel.unregister(sock)
                        peers.pop(sock, None)
                        sock.close()
                        continue

                    packet_count += 1
                    hex_str = data.hex().upper()
                    print(f"[{ts}] [port={local_port}] C2S {len(data)} bytes from {peer}", flush=True)
                    for line in format_hex_lines(data):
                        print(line, flush=True)
                    write_record(
                        {
                            "ts": ts,
                            "event": "c2s",
                            "port": local_port,
                            "peer": peer,
                            "length": len(data),
                            "hex": hex_str,
                            "ascii": format_ascii(data),
                        }
                    )
                    if max_packets is not None and packet_count >= max_packets:
                        break
        return 0
    except KeyboardInterrupt:
        print("\n[PROBE] Stopped by user.", flush=True)
        return 0
    finally:
        for sock in list(peers.keys()):
            try:
                sel.unregister(sock)
            except Exception:
                pass
            sock.close()
        for srv in listeners:
            try:
                sel.unregister(srv)
            except Exception:
                pass
            srv.close()
        sel.close()


def self_test() -> int:
    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as tmp:
        tmp.bind(("127.0.0.1", 0))
        test_port = tmp.getsockname()[1]

    tmp_log = pathlib.Path(__file__).resolve().parent.parent / "Server" / "runtime" / "logs" / "probe-selftest.jsonl"
    if tmp_log.exists():
        tmp_log.unlink()

    ready = threading.Event()
    result_holder: list[int] = []

    def server_thread() -> None:
        rc = run_probe([test_port], tmp_log, timeout_seconds=5.0, max_packets=1, ready_event=ready)
        result_holder.append(rc)

    t = threading.Thread(target=server_thread, daemon=True)
    t.start()
    if not ready.wait(timeout=3.0):
        print("SELF_TEST FAILED: probe did not bind in time", file=sys.stderr)
        return 1

    sample = bytes.fromhex("00010F000000000000000131313043")
    with socket.create_connection(("127.0.0.1", test_port), timeout=2.0) as client:
        client.sendall(sample)
    t.join(timeout=5.0)

    if not tmp_log.exists():
        print("SELF_TEST FAILED: log file not written", file=sys.stderr)
        return 1

    lines = [json.loads(line) for line in tmp_log.read_text(encoding="utf-8").splitlines() if line.strip()]
    tmp_log.unlink(missing_ok=True)
    c2s_records = [r for r in lines if r.get("event") == "c2s"]
    if len(c2s_records) != 1 or c2s_records[0]["hex"] != sample.hex().upper():
        print(f"SELF_TEST FAILED: unexpected records {lines}", file=sys.stderr)
        return 1

    print(f"SELF_TEST PASS: captured {len(sample)} bytes on 127.0.0.1:{test_port}")
    return 0


def main(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(description="Loopback TCP hex packet probe for 110CN protocol capture.")
    parser.add_argument("--ports", default="17001,17019", help="Comma-separated loopback ports (default: 17001,17019)")
    parser.add_argument(
        "--log",
        default=str(pathlib.Path(__file__).resolve().parent.parent / "Server" / "runtime" / "logs" / "probe-110cn.jsonl"),
        help="Path to output JSONL capture log",
    )
    parser.add_argument("--timeout", type=float, default=None, help="Optional auto-exit timeout in seconds")
    parser.add_argument("--max-packets", type=int, default=None, help="Optional stop after N packets")
    parser.add_argument("--self-test", action="store_true", help="Run loopback self-test and exit")
    args = parser.parse_args(argv)

    if args.self_test:
        return self_test()
    return run_probe(parse_ports(args.ports), pathlib.Path(args.log), args.timeout, args.max_packets)


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:]))
