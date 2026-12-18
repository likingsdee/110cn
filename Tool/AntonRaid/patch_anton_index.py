#!/usr/bin/env python3
"""Generate and apply an idempotent Client100 PVF patch restoring Anton raid dungeon/map index registrations and blackvolcano.dgn room (0,1)->19206."""

import argparse
import hashlib
import json
import struct
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent / "Festival2021"))
import patch_pvf  # noqa: E402

ANTON_DUNGEONS = {
    210: "Dungeon/Anton/Phase1/close_blacksmoke.dgn",
    211: "Dungeon/Anton/Phase1/close_blacksmoke2.dgn",
    212: "Dungeon/Anton/Phase1/strongleg_high.dgn",
    213: "Dungeon/Anton/Phase1/strongleg_lower.dgn",
    214: "Dungeon/Anton/Phase1/strongleg_high2.dgn",
    215: "Dungeon/Anton/Phase1/strongleg_lower2.dgn",
    216: "Dungeon/Anton/Phase1/fleet_fire.dgn",
    218: "Dungeon/Anton/Phase2/energycut.dgn",
    219: "Dungeon/Anton/Phase2/blackvolcano.dgn",
    220: "Dungeon/Anton/Phase2/antonheart.dgn",
    221: "Dungeon/Anton/Phase2/hatchery1.dgn",
    222: "Dungeon/Anton/Phase2/hatchery2.dgn",
    223: "Dungeon/Anton/Phase2/hatchery3.dgn",
    224: "Dungeon/Anton/Phase2/hatchery4.dgn",
}

ANTON_MAPS = {
    17181: "Map/221_hatchery1/17181(0,0)boss.map",
    17182: "Map/221_hatchery1/17182(1,0)named.map",
    17183: "Map/221_hatchery1/17183(3,0)start.map",
    17184: "Map/222_hatchery2/17184(0,0)boss.map",
    17185: "Map/222_hatchery2/17185(0,1)named.map",
    17186: "Map/222_hatchery2/17186(0,3)start.map",
    17187: "Map/223_hatchery3/17187(0,0)start.map",
    17188: "Map/223_hatchery3/17188(2,0)named.map",
    17189: "Map/223_hatchery3/17189(3,0)boss.map",
    17190: "Map/224_hatchery4/17190(0,0)start.map",
    17191: "Map/224_hatchery4/17191(0,2)named.map",
    17192: "Map/224_hatchery4/17192(0,3)boss.map",
    17193: "Map/220_antonheart/17193(0,0)start.map",
    17194: "Map/220_antonheart/17194(1,0)boss.map",
    17400: "Map/221_hatchery1/17400(2,0)normal.map",
    17401: "Map/222_hatchery2/17401(0,2)normal.map",
    17402: "Map/223_hatchery3/17402(1,0)normal.map",
    17403: "Map/224_hatchery4/17403(0,1)normal.map",
    19100: "Map/218_energycut/19100(0,0)n.map",
    19101: "Map/218_energycut/19101(1,0)n.map",
    19102: "Map/218_energycut/19102(2,0)n.map",
    19103: "Map/218_energycut/19103(3,0)n.map",
    19104: "Map/218_energycut/19104(0,1)n.map",
    19105: "Map/218_energycut/19105(1,1)n.map",
    19106: "Map/218_energycut/19106(2,1)n.map",
    19107: "Map/218_energycut/19107(3,1)n.map",
    19109: "Map/218_energycut/19109(1,2)n.map",
    19110: "Map/218_energycut/19110(2,2)n.map",
    19112: "Map/218_energycut/19112(0,3)n.map",
    19113: "Map/218_energycut/19113(1,3)n.map",
    19114: "Map/218_energycut/19114(2,3)n.map",
    19115: "Map/218_energycut/19115(3,3)n.map",
    19116: "Map/218_energycut/19116(0,4)n.map",
    19117: "Map/218_energycut/19117(1,4)n.map",
    19118: "Map/218_energycut/19118(2,4)n.map",
    19119: "Map/218_energycut/19119(3,4)n.map",
    19120: "Map/218_energycut/19120(0,2)b.map",
    19123: "Map/218_energycut/19123(3,2)s.map",
    19200: "Map/219_blackvolcano/19200(0,0)b.map",
    19201: "Map/219_blackvolcano/19201(1,0)n.map",
    19202: "Map/219_blackvolcano/19202(2,0)n.map",
    19203: "Map/219_blackvolcano/19203(3,0)n.map",
    19204: "Map/219_blackvolcano/19204(4,0)n.map",
    19205: "Map/219_blackvolcano/19205(5,0)n.map",
    19206: "Map/219_blackvolcano/19206(6,0)s.map",
    32200: "Map/210_close_blacksmoke/(0,0)32200_start.map",
    32201: "Map/210_close_blacksmoke/(2,0)32201_normal.map",
    32202: "Map/210_close_blacksmoke/(1,0)32202_normal.map",
    32204: "Map/210_close_blacksmoke/(4,0)32204_boss.map",
    32205: "Map/211_close_blacksmoke2/(0,0)32205_start.map",
    32206: "Map/211_close_blacksmoke2/(2,0)32206_normal.map",
    32207: "Map/211_close_blacksmoke2/(1,0)32207_normal.map",
    32208: "Map/211_close_blacksmoke2/(3,0)32208_boss.map",
    32220: "Map/212_strongleg_high/(0,0)32220_start.map",
    32221: "Map/212_strongleg_high/(1,0)32221_normal.map",
    32222: "Map/212_strongleg_high/(2,0)32222_boss.map",
    32223: "Map/212_strongleg_high/(3,0)32223_start.map",
    32230: "Map/213_strongleg_lower/(0,0)32230_normal.map",
    32232: "Map/213_strongleg_lower/(2,0)32232_normal.map",
    32233: "Map/213_strongleg_lower/(0,1)32233_normal.map",
    32235: "Map/213_strongleg_lower/(0,2)32235_start.map",
    32236: "Map/213_strongleg_lower/(2,2)32236_boss.map",
    32240: "Map/214_strongleg_high2/(0,0)32240_start.map",
    32241: "Map/214_strongleg_high2/(1,0)32241_normal.map",
    32242: "Map/214_strongleg_high2/(2,0)32242_boss.map",
    32243: "Map/214_strongleg_high2/(3,0)32243_start.map",
    32250: "Map/215_strongleg_lower2/(0,0)32250_normal.map",
    32252: "Map/215_strongleg_lower2/(2,0)32252_normal.map",
    32253: "Map/215_strongleg_lower2/(0,1)32253_normal.map",
    32255: "Map/215_strongleg_lower2/(0,2)32255_start.map",
    32256: "Map/215_strongleg_lower2/(2,2)32256_boss.map",
    32260: "Map/216_fleet_fire/(0,1)32260_start.map",
    32261: "Map/216_fleet_fire/(0,0)32261_boss.map",
}


def _read_string(archive, tp, val):
    if tp not in (3, 6, 7, 8):
        return None
    wide = val & 1
    off = (val & ~1) if wide else (val >> 1)
    pool = archive.pools[wide].raw
    delim = b"\0\0" if wide else b"\0"
    end = pool.find(delim, off)
    while wide and end >= 0 and (end - off) % 2:
        end = pool.find(delim, end + 1)
    if end < 0:
        return None
    return pool[off:end].decode("utf-16le" if wide else "gb18030", errors="replace")


def _parse_tokens(raw):
    return [struct.unpack_from("<Bi", raw, off) for off in range(0, len(raw), 5)]


def build_manifest(source: Path, sidecar: Path, profile: Path) -> dict:
    raw_source = source.read_bytes()
    source_sha = hashlib.sha256(raw_source).hexdigest()
    envelope = patch_pvf.Client100Envelope(sidecar.read_bytes(), str(profile))
    archive = patch_pvf.Archive(raw_source, envelope)

    targets = {
        "list/dungeon.lst": "list/dungeon.lst",
        "list/map.lst": "list/map.lst",
        "dungeon/anton/phase2/blackvolcano.dgn": "dungeon/anton/phase2/blackvolcano.dgn",
    }
    indexes = archive.find_targets({k.casefold(): v for k, v in targets.items()})
    replacements = []

    for list_path, entries in (("list/dungeon.lst", ANTON_DUNGEONS), ("list/map.lst", ANTON_MAPS)):
        idx = indexes[list_path.casefold()]
        raw = archive.raw(idx)
        toks = _parse_tokens(raw)
        existing = {toks[i][1] for i in range(0, len(toks), 2) if toks[i][0] == 0}
        missing = [(entry_id, p) for entry_id, p in sorted(entries.items()) if entry_id not in existing]
        inserts = []
        for entry_id, rel_path in missing:
            inserts.append({"type": 0, "int": entry_id})
            inserts.append({"type": 6, "string": rel_path})
        replacements.append({
            "path": list_path,
            "expectedRawSha256": hashlib.sha256(raw).hexdigest(),
            "tokenSplices": [{"at": len(toks), "deleteCount": 0, "insert": inserts}] if inserts else [],
        })

    bv_path = "dungeon/anton/phase2/blackvolcano.dgn"
    bv_raw = archive.raw(indexes[bv_path.casefold()])
    bv_toks = _parse_tokens(bv_raw)
    spec_at = next(
        (i for i, (tp, val) in enumerate(bv_toks) if _read_string(archive, tp, val) == "[map specification]"),
        None,
    )
    if spec_at is None:
        raise ValueError("blackvolcano.dgn lacks [map specification]")
    has_start_cell = False
    map_token_hex = None
    j = spec_at + 1
    while j + 3 < len(bv_toks):
        tp, val = bv_toks[j]
        label = _read_string(archive, tp, val)
        if label == "[/map specification]":
            break
        if label == "map":
            map_token_hex = bv_raw[j * 5:(j + 1) * 5].hex()
            if bv_toks[j + 1] == (0, 0) and bv_toks[j + 2] == (0, 1):
                has_start_cell = True
        j += 4
    if not map_token_hex:
        raise ValueError("blackvolcano.dgn lacks an existing 'map' token")
    bv_splices = []
    if not has_start_cell:
        bv_splices.append({
            "at": spec_at + 1,
            "deleteCount": 0,
            "insert": [
                {"rawHex": map_token_hex},
                {"type": 0, "int": 0},
                {"type": 0, "int": 1},
                {"type": 0, "int": 19206},
            ],
        })
    replacements.append({
        "path": bv_path,
        "expectedRawSha256": hashlib.sha256(bv_raw).hexdigest(),
        "tokenSplices": bv_splices,
    })

    return {
        "format": patch_pvf.FORMAT,
        "sourceSha256": source_sha,
        "replacements": replacements,
    }


def main(argv=None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--source", required=True, type=Path)
    parser.add_argument("--sidecar", required=True, type=Path)
    parser.add_argument("--profile", required=True, type=Path)
    parser.add_argument("--output", required=True, type=Path)
    parser.add_argument("--receipt", type=Path)
    args = parser.parse_args(argv)
    manifest = build_manifest(args.source, args.sidecar, args.profile)
    report = patch_pvf.patch_archive(args.source, args.sidecar, args.profile, manifest, args.output, args.receipt)
    print(json.dumps({
        "status": report["status"],
        "candidateSha256": report["candidateSha256"],
        "candidateBytes": report["candidateBytes"],
        "changed": sum(row["changed"] for row in report["replacements"]),
    }, ensure_ascii=False))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
