#!/usr/bin/env python3
"""
110CN 协议与函数知识库极简秒查与增量回写工具 (query_110cn.py)

常用查询:
  python query_110cn.py 2068                       # 查 C2068 / ACK2068 / N2068 + 关联函数与流程
  python query_110cn.py N2294                      # 精确查指定方向协议
  python query_110cn.py --rva 0x11f41f0            # 查函数（兼容 VA 0x1411f41f0）及关联包/流程
  python query_110cn.py --search 血量               # 跨 packets / functions / flows 模糊搜
  python query_110cn.py --domain bakal_legion      # 按业务域浏览
  python query_110cn.py --missing [--domain ...]   # 查客户端存在但服务端未对接的 C2S 包
  python query_110cn.py --stats                    # 查看数据库总览统计

增量回写（写入 overrides/manual_updates.json 并自动快速入库）:
  python query_110cn.py --add-packet --opcode 2068 --direction C2S --name-cn "巴卡尔战报" ...
  python query_110cn.py --add-func   --rva 0x11f41f0 --name "..." --summary-cn "..." ...
  python query_110cn.py --add-flow   --flow-id "..." --title "..." --sequence "..." ...
"""

from __future__ import annotations

import argparse
import json
import re
import sqlite3
import sys
from pathlib import Path
from typing import Any

SCRIPT_DIR = Path(__file__).resolve().parent
DB_PATH = SCRIPT_DIR / "dnf110_knowledge.db"
MANUAL_OVERRIDES_PATH = SCRIPT_DIR / "overrides" / "manual_updates.json"
IMAGE_BASE = 0x140000000

CRYPTO_SLOT_NAMES = [
    "BigEndianXtea", "Cast5", "CustomByteKeyRc6", "Twofish256",
    "Aes128Ecb", "Skipjack", "Kasumi", "HalfInitBlowfish",
    "LittleEndianXtea", "TweakedAnubis", "Xor32", "Khazad",
    "Noekeon", "Multi2",
]


def norm_rva(val: str) -> str:
    s = val.strip().lower()
    if ".." in s:
        s = s.split("..", 1)[0].strip()
    v = int(s, 16) if s.startswith("0x") else int(s, 0)
    if v >= IMAGE_BASE:
        v -= IMAGE_BASE
    return hex(v)


def parse_json_list(raw: str | None) -> list[str]:
    if not raw:
        return []
    try:
        v = json.loads(raw)
        return v if isinstance(v, list) else [str(v)]
    except Exception:
        return [raw]


def connect_db() -> sqlite3.Connection:
    if not DB_PATH.exists():
        print(f"[ERR] 数据库不存在: {DB_PATH}\n请先运行: python build_knowledge_db.py", file=sys.stderr)
        sys.exit(1)
    conn = sqlite3.connect(str(DB_PATH))
    conn.row_factory = sqlite3.Row
    return conn


DIR_PREFIX = {"C2S": "C", "ACK": "ACK", "NOTI": "N"}


def fmt_tag(tr: str, d: str, op: int) -> str:
    return f"{'CH:' if tr == 'channel' else ''}{DIR_PREFIX.get(d, d)}{op}"


def fmt_packet_detail(row: sqlite3.Row) -> str:
    tr = row["transport"]
    d = row["direction"]
    op = row["opcode"]
    tag = fmt_tag(tr, d, op)
    slot_txt = "-"
    if row["crypto_slot"] is not None:
        s = int(row["crypto_slot"])
        sname = CRYPTO_SLOT_NAMES[s] if 0 <= s < len(CRYPTO_SLOT_NAMES) else "?"
        slot_txt = f"slot={s}({sname}, bs={row['block_size']}B)"
    rvas = parse_json_list(row["client_rvas"])
    ack_txt = {1: "是(1)", 0: "否(0)"}.get(row["expects_ack"], "-")

    lines = [
        f"=== [{tag}] (transport={tr}, dir={d}, op={op} / {hex(op)}) [{row['verified_level']}] ===",
        f"  名称(CN/EN): {row['name_cn'] or '-'}  |  {row['name_en'] or '-'}",
        f"  业务域/加密: domain={row['domain'] or '-'}  |  {slot_txt}  |  expects_ack={ack_txt}",
        f"  逻辑长度:    {row['logical_len'] or '-'}",
        f"  服务端状态:  {row['server_status'] or '-'}  |  handler={row['server_handler'] or '-'}",
        f"  客户端 RVA:  {', '.join(rvas) if rvas else '-'}",
    ]
    if row["wire_layout"]:
        wl = row["wire_layout"]
        lines.append(f"  线格式:      {wl if len(wl) <= 420 else wl[:420] + ' ...'}")
    if row["notes"]:
        lines.append(f"  备注:        {row['notes']}")
    if row["auto_clues"]:
        ac = row["auto_clues"]
        lines.append(f"  自动线索:    {ac if len(ac) <= 280 else ac[:280] + ' ...'}")
    if row["verified_source"]:
        lines.append(f"  来源:        {row['verified_source']}")
    return "\n".join(lines)


def fmt_func_detail(row: sqlite3.Row) -> str:
    rel = parse_json_list(row["related_opcodes"])
    lines = [
        f"--- [FUNC {row['rva']} / VA {row['va']}] [{row['verified_level']}] ---",
        f"  名称/模块:   {row['name'] or '-'}  |  {row['class_or_module'] or '-'}  |  domain={row['domain'] or '-'}",
    ]
    if row["summary_cn"]:
        lines.append(f"  摘要:        {row['summary_cn']}")
    if rel:
        lines.append(f"  关联协议:    {', '.join(rel)}")
    if row["key_offsets"]:
        lines.append(f"  关键偏移:    {row['key_offsets']}")
    if row["verified_source"]:
        lines.append(f"  来源:        {row['verified_source']}")
    return "\n".join(lines)


def fmt_flow_detail(row: sqlite3.Row) -> str:
    ops = parse_json_list(row["related_opcodes"])
    rvas = parse_json_list(row["related_rvas"])
    lines = [
        f"*** [FLOW {row['flow_id']}] (domain={row['domain'] or '-'}) ***",
        f"  标题:        {row['title']}",
    ]
    if row["sequence_summary"]:
        lines.append(f"  时序/机制:   {row['sequence_summary']}")
    if row["pitfalls"]:
        lines.append(f"  关键避坑:    {row['pitfalls']}")
    if ops:
        lines.append(f"  关联协议:    {', '.join(ops)}")
    if rvas:
        lines.append(f"  关联 RVA:    {', '.join(rvas)}")
    if row["verified_source"]:
        lines.append(f"  来源:        {row['verified_source']}")
    return "\n".join(lines)


# ---------------------------------------------------------------------------
# 查询命令实现
# ---------------------------------------------------------------------------

def cmd_query_opcode(conn: sqlite3.Connection, token: str) -> None:
    tok = token.strip()
    transport_filter: str | None = None
    dir_filter: str | None = None
    if tok.lower().startswith("ch:"):
        transport_filter = "channel"
        tok = tok[3:]
    m = re.fullmatch(r"(?i)(c2s|ack|noti|c|n)?\s*(0x[0-9a-f]+|\d+)", tok)
    if not m:
        print(f"[ERR] 无法解析 Opcode 参数: {token}", file=sys.stderr)
        sys.exit(1)
    pref = (m.group(1) or "").upper()
    if pref in ("C", "C2S"):
        dir_filter = "C2S"
    elif pref == "ACK":
        dir_filter = "ACK"
    elif pref in ("N", "NOTI"):
        dir_filter = "NOTI"
    op = int(m.group(2), 0)

    sql = "SELECT * FROM packets WHERE opcode = ?"
    params: list[Any] = [op]
    if transport_filter:
        sql += " AND transport = ?"
        params.append(transport_filter)
    if dir_filter:
        sql += " AND direction = ?"
        params.append(dir_filter)
    sql += " ORDER BY transport, CASE direction WHEN 'C2S' THEN 0 WHEN 'ACK' THEN 1 ELSE 2 END"

    pkt_rows = conn.execute(sql, params).fetchall()
    if not pkt_rows:
        print(f"未找到 Opcode={op} 的协议记录。")
    else:
        for r in pkt_rows:
            print(fmt_packet_detail(r))
            print()

    # 收集关联 RVA 与关联协议标签
    rel_rvas: set[str] = set()
    for r in pkt_rows:
        rel_rvas.update(parse_json_list(r["client_rvas"]))

    op_tags = {f"C{op}", f"ACK{op}", f"N{op}", str(op)}
    if dir_filter == "C2S":
        op_tags = {f"C{op}"}
    elif dir_filter == "ACK":
        op_tags = {f"ACK{op}"}
    elif dir_filter == "NOTI":
        op_tags = {f"N{op}"}

    # 查找关联函数（RVA 直接命中 或 related_opcodes 精确包含）
    func_rows: list[sqlite3.Row] = []
    seen_frva: set[str] = set()
    if rel_rvas:
        ph = ",".join("?" for _ in rel_rvas)
        for fr in conn.execute(f"SELECT * FROM functions WHERE rva IN ({ph})", list(rel_rvas)).fetchall():
            seen_frva.add(fr["rva"])
            func_rows.append(fr)
    for fr in conn.execute("SELECT * FROM functions WHERE related_opcodes LIKE ?", (f"%{op}%",)).fetchall():
        if fr["rva"] in seen_frva:
            continue
        f_ops = set(parse_json_list(fr["related_opcodes"]))
        if f_ops & op_tags:
            seen_frva.add(fr["rva"])
            func_rows.append(fr)

    if func_rows:
        print(f">>> 关联函数 ({len(func_rows)} 条):")
        for fr in func_rows[:15]:
            print(fmt_func_detail(fr))
        if len(func_rows) > 15:
            print(f"  ... 还有 {len(func_rows) - 15} 条未展开")
        print()

    # 查找关联流程
    flow_rows: list[sqlite3.Row] = []
    for fl in conn.execute("SELECT * FROM flows").fetchall():
        fl_ops = set(parse_json_list(fl["related_opcodes"]))
        fl_rvas = set(parse_json_list(fl["related_rvas"]))
        if (fl_ops & op_tags) or (fl_rvas & rel_rvas):
            flow_rows.append(fl)
    if flow_rows:
        print(f">>> 关联流程 ({len(flow_rows)} 条):")
        for fl in flow_rows:
            print(fmt_flow_detail(fl))


def cmd_query_rva(conn: sqlite3.Connection, rva_str: str) -> None:
    rva = norm_rva(rva_str)
    fn = conn.execute("SELECT * FROM functions WHERE rva = ?", (rva,)).fetchone()
    if fn:
        print(fmt_func_detail(fn))
        print()
    else:
        print(f"functions 表中无精确记录: {rva} (VA {hex(IMAGE_BASE + int(rva, 16))})\n")

    # 查找 client_rvas 包含该 rva 的包
    pkts = conn.execute("SELECT * FROM packets WHERE client_rvas LIKE ?", (f'%"{rva}"%',)).fetchall()
    if pkts:
        print(f">>> 关联协议 ({len(pkts)} 条):")
        for r in pkts:
            print(fmt_packet_detail(r))
            print()

    # 如果函数有 related_opcodes 但上面未覆盖，补充展示
    if fn and not pkts:
        for tag in parse_json_list(fn["related_opcodes"]):
            m = re.fullmatch(r"(C|ACK|N)(\d+)", tag)
            if m:
                d = {"C": "C2S", "ACK": "ACK", "N": "NOTI"}[m.group(1)]
                for r in conn.execute(
                    "SELECT * FROM packets WHERE direction = ? AND opcode = ?", (d, int(m.group(2)))
                ).fetchall():
                    print(fmt_packet_detail(r))
                    print()

    flows = conn.execute("SELECT * FROM flows WHERE related_rvas LIKE ?", (f'%"{rva}"%',)).fetchall()
    if flows:
        print(f">>> 关联流程 ({len(flows)} 条):")
        for fl in flows:
            print(fmt_flow_detail(fl))


def cmd_search(conn: sqlite3.Connection, kw: str, limit: int) -> None:
    like = f"%{kw}%"
    pkts = conn.execute(
        """
        SELECT * FROM packets
        WHERE name_cn LIKE ? OR name_en LIKE ? OR notes LIKE ?
           OR wire_layout LIKE ? OR auto_clues LIKE ? OR server_handler LIKE ? OR domain LIKE ?
        ORDER BY CASE verified_level WHEN 'curated' THEN 0 WHEN 'index_asset' THEN 1 ELSE 2 END,
                 transport, opcode
        LIMIT ?
        """,
        (like,) * 7 + (limit,),
    ).fetchall()
    funcs = conn.execute(
        """
        SELECT * FROM functions
        WHERE name LIKE ? OR class_or_module LIKE ? OR summary_cn LIKE ?
           OR key_offsets LIKE ? OR related_opcodes LIKE ? OR domain LIKE ?
        ORDER BY CASE verified_level WHEN 'curated' THEN 0 WHEN 'index_asset' THEN 1 ELSE 2 END, rva
        LIMIT ?
        """,
        (like,) * 6 + (limit,),
    ).fetchall()
    flows = conn.execute(
        """
        SELECT * FROM flows
        WHERE flow_id LIKE ? OR title LIKE ? OR sequence_summary LIKE ?
           OR pitfalls LIKE ? OR related_opcodes LIKE ? OR domain LIKE ?
        ORDER BY flow_id
        LIMIT ?
        """,
        (like,) * 6 + (limit,),
    ).fetchall()

    print(f"=== 模糊搜索 '{kw}': packets={len(pkts)}, functions={len(funcs)}, flows={len(flows)} ===\n")
    if pkts:
        print(f"[Packets ({len(pkts)})]")
        for r in pkts:
            tag = fmt_tag(r["transport"], r["direction"], r["opcode"])
            print(
                f"  {tag:10s} [{r['verified_level']:11s}] [{r['domain'] or '-':16s}] "
                f"srv={r['server_status'] or '-':11s} len={str(r['logical_len'] or '-')[:18]:18s} "
                f"{r['name_cn'] or ''} | {r['name_en'] or ''}"
            )
            if r["notes"] and kw.lower() in r["notes"].lower():
                print(f"             备注: {r['notes'][:140]}")
            elif r["wire_layout"] and kw.lower() in r["wire_layout"].lower():
                print(f"             线格式: {r['wire_layout'][:140]}")
        print()
    if funcs:
        print(f"[Functions ({len(funcs)})]")
        for fr in funcs:
            print(
                f"  {fr['rva']:10s} [{fr['verified_level']:11s}] [{fr['domain'] or '-':16s}] "
                f"{fr['name'] or '-'}  --  {(fr['summary_cn'] or '')[:100]}"
            )
        print()
    if flows:
        print(f"[Flows ({len(flows)})]")
        for fl in flows:
            print(fmt_flow_detail(fl))


def cmd_domain(conn: sqlite3.Connection, domain: str, limit: int) -> None:
    pkts = conn.execute(
        """
        SELECT * FROM packets WHERE domain = ?
        ORDER BY CASE verified_level WHEN 'curated' THEN 0 WHEN 'index_asset' THEN 1 ELSE 2 END,
                 transport, opcode, CASE direction WHEN 'C2S' THEN 0 WHEN 'ACK' THEN 1 ELSE 2 END
        """,
        (domain,),
    ).fetchall()
    funcs = conn.execute("SELECT * FROM functions WHERE domain = ? ORDER BY rva", (domain,)).fetchall()
    flows = conn.execute("SELECT * FROM flows WHERE domain = ? ORDER BY flow_id", (domain,)).fetchall()

    print(f"=== Domain '{domain}': packets={len(pkts)}, functions={len(funcs)}, flows={len(flows)} ===\n")
    shown = pkts if limit <= 0 else pkts[:limit]
    for r in shown:
        tag = fmt_tag(r["transport"], r["direction"], r["opcode"])
        rvas = parse_json_list(r["client_rvas"])
        rva0 = rvas[0] if rvas else "-"
        print(
            f"  {tag:10s} [{r['verified_level']:11s}] srv={r['server_status'] or '-':11s} "
            f"len={str(r['logical_len'] or '-')[:14]:14s} rva={rva0:10s} "
            f"{r['name_cn'] or ''} | {r['name_en'] or ''}"
        )
    if limit > 0 and len(pkts) > limit:
        print(f"  ... 共 {len(pkts)} 条，使用 --limit 0 查看全部")

    if funcs:
        print(f"\n[Functions ({len(funcs)})]")
        for fr in (funcs if limit <= 0 else funcs[:20]):
            print(f"  {fr['rva']:10s} {fr['name'] or '-':42s} {(fr['summary_cn'] or '')[:90]}")
    if flows:
        print(f"\n[Flows ({len(flows)})]")
        for fl in flows:
            print(f"  {fl['flow_id']:32s} {fl['title']}")


def cmd_missing(conn: sqlite3.Connection, domain: str | None, limit: int) -> None:
    sql = "SELECT * FROM packets WHERE direction = 'C2S' AND server_status = 'missing'"
    params: list[Any] = []
    if domain:
        sql += " AND domain = ?"
        params.append(domain)
    sql += " ORDER BY CASE verified_level WHEN 'curated' THEN 0 WHEN 'index_asset' THEN 1 ELSE 2 END, opcode"
    rows = conn.execute(sql, params).fetchall()
    print(f"=== 服务端未对接 (missing) C2S 协议{f' [domain={domain}]' if domain else ''}: 共 {len(rows)} 条 ===\n")
    shown = rows if limit <= 0 else rows[:limit]
    for r in shown:
        rvas = parse_json_list(r["client_rvas"])
        rva0 = rvas[0] if rvas else "-"
        ack = "ACK" if r["expects_ack"] == 1 else "   "
        cn = f" ({r['name_cn']})" if r["name_cn"] else ""
        print(
            f"  C{r['opcode']:<5d} {ack} [{r['domain'] or '-':16s}] slot={str(r['crypto_slot']):>2s} "
            f"rva={rva0:10s} {r['name_en'] or '-'}{cn}"
        )
    if limit > 0 and len(rows) > limit:
        print(f"\n  ... 仅展示前 {limit} 条，共 {len(rows)} 条，可用 --limit 0 或 --domain <域> 过滤")


def cmd_stats(conn: sqlite3.Connection) -> None:
    print("=== 110CN 知识库统计 ===")
    for r in conn.execute("SELECT key, value FROM meta ORDER BY key").fetchall():
        print(f"  {r['key']:24s}: {r['value']}")


# ---------------------------------------------------------------------------
# 增量回写到 overrides/manual_updates.json 并自动入库
# ---------------------------------------------------------------------------

def load_manual_doc() -> dict[str, Any]:
    if MANUAL_OVERRIDES_PATH.exists():
        return json.loads(MANUAL_OVERRIDES_PATH.read_text(encoding="utf-8"))
    return {"domain": "manual_updates", "packets": [], "functions": [], "flows": []}


def save_manual_doc(doc: dict[str, Any], rebuild: bool) -> None:
    MANUAL_OVERRIDES_PATH.parent.mkdir(parents=True, exist_ok=True)
    MANUAL_OVERRIDES_PATH.write_text(
        json.dumps(doc, ensure_ascii=False, indent=2) + "\n", encoding="utf-8", newline="\n"
    )
    print(f"[OK] 已写入 {MANUAL_OVERRIDES_PATH}")
    if rebuild:
        sys.path.insert(0, str(SCRIPT_DIR))
        import build_knowledge_db

        build_knowledge_db.build_all(use_cache=True, quiet=False)


def split_csv(val: str | None) -> list[str]:
    if not val:
        return []
    return [x.strip() for x in val.split(",") if x.strip()]


def cmd_add_packet(args: argparse.Namespace) -> None:
    if args.opcode is None:
        print("[ERR] --add-packet 必须指定 --opcode", file=sys.stderr)
        sys.exit(1)
    doc = load_manual_doc()
    tr = (args.transport or "game").lower()
    direction = (args.direction or "C2S").upper()
    op = int(args.opcode)

    entry: dict[str, Any] = {"transport": tr, "direction": direction, "opcode": op}
    for attr, key in [
        ("name_cn", "name_cn"),
        ("name_en", "name_en"),
        ("domain", "domain"),
        ("logical_len", "logical_len"),
        ("server_status", "server_status"),
        ("server_handler", "server_handler"),
        ("wire_layout", "wire_layout"),
        ("notes", "notes"),
        ("verified_source", "verified_source"),
    ]:
        v = getattr(args, attr, None)
        if v is not None:
            entry[key] = v
    if args.expects_ack is not None:
        entry["expects_ack"] = int(args.expects_ack)
    if args.rvas:
        entry["client_rvas"] = [norm_rva(x) for x in split_csv(args.rvas)]

    pkts: list[dict[str, Any]] = doc.setdefault("packets", [])
    for idx, old in enumerate(pkts):
        if (
            (old.get("transport") or "game").lower() == tr
            and (old.get("direction") or "C2S").upper() == direction
            and int(old.get("opcode", -1)) == op
        ):
            merged = dict(old)
            if "client_rvas" in entry:
                merged["client_rvas"] = sorted(set((old.get("client_rvas") or []) + entry["client_rvas"]))
            for k, v in entry.items():
                if k != "client_rvas":
                    merged[k] = v
            pkts[idx] = merged
            break
    else:
        pkts.append(entry)
    save_manual_doc(doc, rebuild=not args.no_rebuild)


def cmd_add_func(args: argparse.Namespace) -> None:
    if not args.rva:
        print("[ERR] --add-func 必须指定 --rva", file=sys.stderr)
        sys.exit(1)
    doc = load_manual_doc()
    rva = norm_rva(args.rva)
    entry: dict[str, Any] = {"rva": rva}
    for attr, key in [
        ("name", "name"),
        ("class_or_module", "class_or_module"),
        ("domain", "domain"),
        ("summary_cn", "summary_cn"),
        ("key_offsets", "key_offsets"),
        ("verified_source", "verified_source"),
    ]:
        v = getattr(args, attr, None)
        if v is not None:
            entry[key] = v
    if args.related_opcodes:
        entry["related_opcodes"] = split_csv(args.related_opcodes)

    funcs: list[dict[str, Any]] = doc.setdefault("functions", [])
    for idx, old in enumerate(funcs):
        if old.get("rva") and norm_rva(old["rva"]) == rva:
            merged = dict(old)
            if "related_opcodes" in entry:
                merged["related_opcodes"] = sorted(set((old.get("related_opcodes") or []) + entry["related_opcodes"]))
            for k, v in entry.items():
                if k != "related_opcodes":
                    merged[k] = v
            funcs[idx] = merged
            break
    else:
        funcs.append(entry)
    save_manual_doc(doc, rebuild=not args.no_rebuild)


def cmd_add_flow(args: argparse.Namespace) -> None:
    if not args.flow_id:
        print("[ERR] --add-flow 必须指定 --flow-id", file=sys.stderr)
        sys.exit(1)
    doc = load_manual_doc()
    fid = args.flow_id.strip()
    entry: dict[str, Any] = {"flow_id": fid}
    for attr, key in [
        ("domain", "domain"),
        ("title", "title"),
        ("sequence", "sequence_summary"),
        ("pitfalls", "pitfalls"),
        ("verified_source", "verified_source"),
    ]:
        v = getattr(args, attr, None)
        if v is not None:
            entry[key] = v
    if args.related_opcodes:
        entry["related_opcodes"] = split_csv(args.related_opcodes)
    if args.related_rvas:
        entry["related_rvas"] = [norm_rva(x) for x in split_csv(args.related_rvas)]

    flows: list[dict[str, Any]] = doc.setdefault("flows", [])
    for idx, old in enumerate(flows):
        if old.get("flow_id") == fid:
            merged = dict(old)
            merged.update(entry)
            flows[idx] = merged
            break
    else:
        flows.append(entry)
    save_manual_doc(doc, rebuild=not args.no_rebuild)


# ---------------------------------------------------------------------------
# CLI 入口
# ---------------------------------------------------------------------------

def main() -> None:
    parser = argparse.ArgumentParser(description="110CN 协议与函数知识库秒查与回写工具")
    parser.add_argument("target", nargs="?", help="直接输入 Opcode（如 2068, C2068, ACK2068, N2294, ch:11）")

    # 查询参数
    parser.add_argument("--rva", help="按函数 RVA 或 VA 查询（如 0x11f41f0 或 0x1411f41f0）")
    parser.add_argument("--search", "-s", help="跨 packets/functions/flows 模糊全文搜索")
    parser.add_argument("--domain", "-d", help="按业务域列出（或配合 --missing 过滤 / --add-* 指定域）")
    parser.add_argument("--missing", action="store_true", help="列出客户端存在但服务端未对接的 C2S 包")
    parser.add_argument("--stats", action="store_true", help="显示数据库统计信息")
    parser.add_argument("--limit", type=int, default=60, help="列表输出条数上限（0 表示不限，默认 60）")

    # 回写参数
    parser.add_argument("--add-packet", action="store_true", help="增量回写协议到 overrides/manual_updates.json")
    parser.add_argument("--add-func", action="store_true", help="增量回写函数到 overrides/manual_updates.json")
    parser.add_argument("--add-flow", action="store_true", help="增量回写流程到 overrides/manual_updates.json")
    parser.add_argument("--no-rebuild", action="store_true", help="回写后不自动重跑入库")

    parser.add_argument("--opcode", type=int, help="协议号 (--add-packet)")
    parser.add_argument("--direction", default="C2S", help="方向 C2S/ACK/NOTI (--add-packet)")
    parser.add_argument("--transport", default="game", help="传输层 game/channel (--add-packet)")
    parser.add_argument("--name-cn", help="中文名称 (--add-packet)")
    parser.add_argument("--name-en", help="英文名称 (--add-packet)")
    parser.add_argument("--logical-len", help="逻辑长度规则 (--add-packet)")
    parser.add_argument("--expects-ack", type=int, choices=[0, 1], help="是否期待 ACK (--add-packet)")
    parser.add_argument("--rvas", help="逗号分隔的客户端 RVA (--add-packet)")
    parser.add_argument("--server-status", help="implemented/silent/missing (--add-packet)")
    parser.add_argument("--server-handler", help="服务端处理类/方法 (--add-packet)")
    parser.add_argument("--wire-layout", help="线格式描述 (--add-packet)")
    parser.add_argument("--notes", help="备注 (--add-packet)")
    parser.add_argument("--verified-source", help="验证来源 (--add-*)")

    parser.add_argument("--name", help="函数名 (--add-func)")
    parser.add_argument("--class-or-module", help="所属类或模块 (--add-func)")
    parser.add_argument("--summary-cn", help="中文摘要 (--add-func)")
    parser.add_argument("--related-opcodes", help="逗号分隔的关联包如 C2061,N2294 (--add-func/--add-flow)")
    parser.add_argument("--key-offsets", help="关键结构体偏移 (--add-func)")

    parser.add_argument("--flow-id", help="流程 ID (--add-flow)")
    parser.add_argument("--title", help="流程标题 (--add-flow)")
    parser.add_argument("--sequence", help="时序摘要 (--add-flow)")
    parser.add_argument("--pitfalls", help="避坑要点 (--add-flow)")
    parser.add_argument("--related-rvas", help="逗号分隔的关联 RVA (--add-flow)")

    args = parser.parse_args()

    if args.add_packet:
        cmd_add_packet(args)
        return
    if args.add_func:
        cmd_add_func(args)
        return
    if args.add_flow:
        cmd_add_flow(args)
        return

    conn = connect_db()
    try:
        if args.stats:
            cmd_stats(conn)
        elif args.rva:
            cmd_query_rva(conn, args.rva)
        elif args.search:
            cmd_search(conn, args.search, args.limit)
        elif args.missing:
            cmd_missing(conn, args.domain, args.limit)
        elif args.domain:
            cmd_domain(conn, args.domain, args.limit)
        elif args.target:
            cmd_query_opcode(conn, args.target)
        else:
            parser.print_help()
    finally:
        conn.close()


if __name__ == "__main__":
    main()
