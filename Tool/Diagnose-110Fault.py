#!/usr/bin/env python3
"""110CN 秒级故障归因与 C2S 流量回放提取器（零第三方依赖，支持 Windows 本地与 Linux 云端）。

用法示例:
  1) 一键诊断本地默认运行环境（自动输出断线/协议拦截、业务拒绝榜、临终前最后 12 条 S2C/C2S 帧及 .cra 偏移）:
     python Tool/Diagnose-110Fault.py

  2) 诊断云端拉回的日志目录或指定 frames.jsonl:
     python Tool/Diagnose-110Fault.py --log-dir ./cloud-logs

  3) 将最近一次会话的 C2S 报文序列导出为 JSON 回放夹具:
     python Tool/Diagnose-110Fault.py --export-c2s ./replay_last_session.json
"""

from __future__ import annotations

import argparse
import collections
import datetime as dt
import json
import pathlib
import re
import sys
from typing import Any

DEFAULT_RUNTIME = pathlib.Path(r"C:\Games\110CN\analysis-20261123\startup-recovery\server-runtime-110")
DEFAULT_CLIENT_DIR = pathlib.Path(r"C:\Games\110CN\启动实验\client-bridge110-20261123")
DNF_IMAGE_BASE = 0x140000000


def find_frames_log(log_dir: pathlib.Path) -> pathlib.Path | None:
    candidates = [
        log_dir / "frames.jsonl",
        log_dir / "runtime" / "logs" / "frames.jsonl",
    ]
    for c in candidates:
        if c.is_file():
            return c
    found = sorted(log_dir.rglob("frames.jsonl"), key=lambda p: p.stat().st_mtime, reverse=True)
    return found[0] if found else None


def inspect_cra_files(client_dir: pathlib.Path) -> list[dict[str, Any]]:
    if not client_dir.is_dir():
        return []
    results: list[dict[str, Any]] = []
    for cra in sorted(client_dir.glob("*.cra"), key=lambda p: p.stat().st_mtime, reverse=True)[:5]:
        raw = cra.read_bytes()
        mtime = dt.datetime.fromtimestamp(cra.stat().st_mtime).isoformat(timespec="seconds")
        text = raw.decode("gb18030", errors="replace")
        addrs = [int(m, 16) for m in re.findall(r"0x([0-9a-fA-F]{8,16})", text)]
        rvas = [f"0x140000000+0x{a - DNF_IMAGE_BASE:X}" for a in addrs if DNF_IMAGE_BASE <= a < DNF_IMAGE_BASE + 0x10000000]
        results.append({
            "file": str(cra),
            "mtime": mtime,
            "size": len(raw),
            "rvas": rvas[:8],
            "preview": " ".join(text.split())[:200],
        })
    return results


def analyze_frames(frames_path: pathlib.Path, tail_count: int = 15) -> dict[str, Any]:
    unsupported: collections.Counter[tuple[Any, Any, Any]] = collections.Counter()
    protocol_faults: list[dict[str, Any]] = []
    rejected_business: collections.Counter[tuple[str, Any, str]] = collections.Counter()
    recent_wire: collections.deque[dict[str, Any]] = collections.deque(maxlen=tail_count)
    last_session_c2s: list[dict[str, Any]] = []

    with frames_path.open("r", encoding="utf-8", errors="replace") as fh:
        for line in fh:
            line = line.strip()
            if not line:
                continue
            try:
                row = json.loads(line)
            except json.JSONDecodeError:
                continue

            outcome = row.get("Outcome") or ""
            transport = row.get("Transport") or ""
            direction = row.get("Direction") or ""
            cls = row.get("Class")
            op = row.get("Opcode")
            seq = row.get("Sequence")
            plain_len = row.get("PlainBodyLength")
            if plain_len is None:
                plain_len = row.get("BodyLength") or row.get("Length") or 0
            plain_hex = str(row.get("PlainBodyHex") or row.get("BodyHex") or "")
            detail = str(row.get("Detail") or row.get("ParseError") or row.get("DecodeError") or "")

            if transport == "Game" and outcome == "Connected":
                last_session_c2s.clear()

            if transport == "Game" and direction == "ClientToServer" and outcome == "DispatchStarted":
                last_session_c2s.append({
                    "class": cls,
                    "opcode": op,
                    "sequence": seq,
                    "plainLength": plain_len,
                    "plainHex": plain_hex,
                })

            if transport == "Game" and outcome in ("DispatchStarted", "Sent", "RejectedProtocol", "RejectedProtocolGuarded", "UnsupportedOpcode", "Disconnected"):
                recent_wire.append({
                    "time": row.get("Time") or row.get("Timestamp") or "",
                    "dir": "C2S" if direction == "ClientToServer" else ("S2C" if direction == "ServerToClient" else direction),
                    "outcome": outcome,
                    "cls": cls,
                    "op": op,
                    "len": plain_len,
                    "hex": plain_hex[:64],
                    "detail": detail[:100],
                })

            if outcome == "UnsupportedOpcode":
                unsupported[(cls, op, plain_len)] += 1
            elif outcome in ("RejectedProtocol", "RejectedProtocolGuarded", "DecodeFailed", "ParseFailed", "DispatchFailed"):
                protocol_faults.append({
                    "time": row.get("Time") or "",
                    "outcome": outcome,
                    "cls": cls,
                    "op": op,
                    "len": plain_len,
                    "detail": detail[:120],
                    "hex": plain_hex[:80],
                })
            elif ("Rejected" in outcome or "Failed" in outcome) and outcome != "DispatchCompleted":
                rejected_business[(outcome, op, detail[:80])] += 1

    return {
        "frames_path": str(frames_path),
        "protocol_faults": protocol_faults[-20:],
        "unsupported_top": unsupported.most_common(20),
        "rejected_top": rejected_business.most_common(20),
        "recent_wire": list(recent_wire),
        "last_session_c2s": last_session_c2s,
    }


def main() -> int:
    parser = argparse.ArgumentParser(description="110CN 秒级故障归因与 C2S 流量回放提取器")
    parser.add_argument("--log-dir", type=pathlib.Path, default=DEFAULT_RUNTIME, help="服务端运行目录或日志目录")
    parser.add_argument("--frames", type=pathlib.Path, default=None, help="直接指定 frames.jsonl 路径")
    parser.add_argument("--client-dir", type=pathlib.Path, default=DEFAULT_CLIENT_DIR, help="客户端目录（用于扫描 .cra 崩溃文件）")
    parser.add_argument("--tail", type=int, default=15, help="显示最近多少条双向收发报文（默认 15）")
    parser.add_argument("--export-c2s", type=pathlib.Path, default=None, help="导出最近一次会话 C2S 序列到 JSON 文件")
    args = parser.parse_args()

    frames_path = args.frames or find_frames_log(args.log_dir)
    if frames_path is None or not frames_path.is_file():
        print(f"[!] 未找到 frames.jsonl（搜索路径: {args.log_dir}）", file=sys.stderr)
        return 1

    report = analyze_frames(frames_path, tail_count=args.tail)
    cras = inspect_cra_files(args.client_dir)

    print("=" * 78)
    print(f" 110CN 故障快速归因报告 | 帧日志: {report['frames_path']}")
    print("=" * 78)

    print("\n[1] 协议级异常 / 防断线护栏拦截记录（最近 20 条）:")
    if not report["protocol_faults"]:
        print("  (无协议断线或解码异常)")
    for f in report["protocol_faults"]:
        print(f"  - [{f['outcome']}] c={f['cls']} op={f['op']} len={f['len']} | {f['detail']} | hex={f['hex']}")

    print("\n[2] 未注册 Opcode 统计（Top 20）:")
    if not report["unsupported_top"]:
        print("  (0 条未注册 Opcode)")
    for (cls, op, plen), cnt in report["unsupported_top"]:
        print(f"  - class={cls} op={op} plainLen={plen}: {cnt} 次")

    print("\n[3] 业务层拒绝 / 失败排行（Top 20）:")
    if not report["rejected_top"]:
        print("  (无业务层拒绝记录)")
    for (outcome, op, detail), cnt in report["rejected_top"]:
        print(f"  - {cnt:4d}x | op={str(op):4s} | {outcome}: {detail}")

    print(f"\n[4] 临终遗言：末尾最后 {len(report['recent_wire'])} 条双向报文轨迹（定位客户端闪退必看最后 3 条 S2C）:")
    for w in report["recent_wire"]:
        print(f"  {w['dir']:3s} c={w['cls']} op={str(w['op']):4s} len={w['len']:5d} [{w['outcome']:23s}] hex={w['hex']} {w['detail']}")

    if cras:
        print("\n[5] 客户端 .cra 崩溃文件摘要:")
        for c in cras:
            print(f"  - {c['file']} (时间={c['mtime']}, 大小={c['size']}B) RVAs={c['rvas']} | {c['preview']}")

    if args.export_c2s is not None:
        args.export_c2s.parent.mkdir(parents=True, exist_ok=True)
        payload = {
            "source": str(frames_path),
            "exportedAt": dt.datetime.now(dt.timezone.utc).isoformat(),
            "frameCount": len(report["last_session_c2s"]),
            "c2sFrames": report["last_session_c2s"],
        }
        args.export_c2s.write_text(json.dumps(payload, indent=2, ensure_ascii=False), encoding="utf-8")
        print(f"\n[+] 已导出最近一次会话 C2S 序列（共 {len(report['last_session_c2s'])} 帧）-> {args.export_c2s}")

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
