#!/usr/bin/env python3
"""Generate independent synthetic protocol vectors from explicit field constants.

Python 3 + cryptography are needed only to regenerate AES vectors. The source
does not load client binaries, real profiles, resources or capture data. Static
.NET tests read the resulting JSON. Synthetic vectors do not prove client UI.
"""
import argparse
import hashlib
import json
from pathlib import Path
import struct
import zlib

from cryptography.hazmat.primitives.ciphers import Cipher, algorithms, modes

ORIGIN_COMMIT = "f5bb3c697cb341307aa13256646e22cabad8c9cc"
PUBLIC_KEY = "PUBLIC-TEST-KEY"

# Explicit public test specifications. All ordinary sequences are test values.
# Numeric IDs/coordinates below belong to regression layouts, not player data.
SYNTHETIC_BASE = [
    ("retry_pcap0152_C2S_op4.bin", "C2S", 1, 4, 4104, struct.pack("<H", 0), False),
    ("retry_pcap0770_C2S_op15.bin", "C2S", 1, 15, 4115, bytes(4), False),
    ("retry_pcap0778_S2C_op27.bin", "S2C", 0, 27, 4127, bytes(47), False),
    ("retry_pcap0854_C2S_op37.bin", "C2S", 1, 37, 4137, bytes(8), False),
    ("retry_pcap0856_S2C_op37.bin", "S2C", 1, 37, 4138, b"\x01", False),
    ("retry_pcap0244_S2C_op108.bin", "S2C", 0, 108, 0, bytes(3), True),
    ("public_S2C_op120_zero.bin", "S2C", 1, 120, 4120, bytes(2), False),
    ("synthetic_C2S_exit.bin", "C2S", 1, 3, 2013, b"\x00", False),
    ("synthetic_C2S_quest.bin", "C2S", 1, 31, 2031, struct.pack("<HH", 31, 2468), False),
    ("synthetic_S2C_quest_failure.bin", "S2C", 1, 31, 2032, bytes(2), False),
    ("synthetic_S2C_scene_complete.bin", "S2C", 0, 124, 2124, b"", False),
    ("synthetic_S2C_scene_index.bin", "S2C", 0, 376, 4376, bytes(3), False),
    ("synthetic_S2C_actor_remove.bin", "S2C", 0, 9, 2009, struct.pack("<HHH", 1, 9999, 55) + bytes(3) + b"\x03", False),
    ("synthetic_C2S_room_return.bin", "C2S", 1, 1418, 3418, b"", False),
    ("synthetic_C2S_room_return_retry.bin", "C2S", 1, 1418, 3419, b"", False),
    ("synthetic_S2C_room_return.bin", "S2C", 1, 1418, 4418, b"\x01" + struct.pack("<I", 0xFFFFFFFF), False),
    ("synthetic_S2C_area.bin", "S2C", 0, 23, 4023, struct.pack("<HIBHHBB", 55, 38, 2, 184, 333, 5, 0), False),
    ("synthetic_S2C_town.bin", "S2C", 0, 24, 4024, struct.pack("<BBHHHHBB", 38, 2, 1, 55, 184, 333, 5, 0), False),
    ("synthetic_C2S_motion.bin", "C2S", 1, 623, 3623, struct.pack("<HHBHBH", 449, 235, 4, 100, 3, 0) + bytes(3), False),
    ("synthetic_C2S_motion_eight.bin", "C2S", 1, 623, 3624, struct.pack("<HHBHBH", 451, 232, 8, 100, 3, 0) + bytes(3), False),
    ("synthetic_C2S_position_eight.bin", "C2S", 1, 35, 3035, struct.pack("<HHBH", 622, 195, 8, 100), False),
]



def sha(data):
    return hashlib.sha256(data).hexdigest().upper()


def crc(data):
    # Independent Python translation of the documented polynomial. No .NET
    # production code or production-generated frame is an expected-byte source.
    table = [0] * 256
    value = 1
    bit = 128
    while bit:
        value = 0x4DB89129 ^ (value >> 1) if value & 1 else value >> 1
        for i in range(0, 256, bit * 2):
            for j in range(bit):
                table[i + bit + j] = table[i + j] ^ value
        bit >>= 1
    value = 0xFFFFFFFF
    for byte in data:
        value = table[(value ^ byte) & 255] ^ (value >> 8)
    return (~value) & 0xFFFFFFFF


def game(direction, cls, opcode, sequence, body, marker=False):
    head = 13 if direction == "C2S" else 16
    raw = bytearray(head + len(body))
    struct.pack_into("<BHI", raw, 0, cls, opcode, len(raw))
    struct.pack_into("<H", raw, 11, sequence)
    raw[head:] = body
    if marker:
        assert direction == "S2C" and cls == 0
        struct.pack_into("<I", raw, 7, 1)
        raw[11:16] = bytes(4) + b"\x01"
    else:
        struct.pack_into("<I", raw, 7, crc(raw[11:]))
    return bytes(raw)


def channel(direction, opcode, body):
    return struct.pack("<BBIIB", 0 if direction == "C2S" else 0x7C,
                       opcode, 11 + len(body), 0, 1) + body


def protect(plain):
    padded = plain + bytes((-len(plain)) % 16)
    aes = Cipher(algorithms.AES(PUBLIC_KEY.encode("ascii").ljust(16, b"\0")), modes.ECB()).encryptor()
    return zlib.compress(aes.update(padded) + aes.finalize()), padded


def tail(body):
    digest = hashlib.md5(body).digest()
    return bytes((digest[13] ^ digest[8] ^ digest[10] ^ digest[0] ^ 0x81,
                  digest[12] ^ digest[5] ^ digest[9] ^ digest[1] ^ 0x78,
                  digest[14] ^ digest[4] ^ digest[6] ^ digest[2] ^ 0x1A,
                  digest[15] ^ digest[7] ^ digest[11] ^ digest[3] ^ 0xBF))


def row(name, raw, direction, origin, transport="Game", provenance=None, expanded=None):
    head = 11 if transport == "Channel" else 13 if direction == "C2S" else 16
    item = {
        "Name": name, "Origin": origin, "Transport": transport, "Direction": direction,
        "Class": raw[0], "Opcode": raw[1] if transport == "Channel" else struct.unpack_from("<H", raw, 1)[0],
        "Sequence": 0 if transport == "Channel" else struct.unpack_from("<H", raw, 11)[0],
        "HeaderBytes": head, "TotalBytes": len(raw), "Compressed": transport == "Game" and direction == "S2C" and raw[15] == 1,
        "FrameHex": raw.hex().upper(), "BodyHex": raw[head:].hex().upper(), "RawSha256": sha(raw),
        "Provenance": provenance or {"Specification": "Synthetic test constants; no original capture payload copied"},
    }
    if expanded is not None:
        item["ExpandedBodyHex"] = expanded.hex().upper()
    return item


def fixture():
    samples = []
    for name, direction, cls, opcode, sequence, body, marker in SYNTHETIC_BASE:
        expanded = body if marker else None
        raw = game(direction, cls, opcode, sequence, zlib.compress(body, level=0) if marker else body, marker)
        samples.append(row(name, raw, direction, "Synthetic", expanded=expanded))

    move = struct.pack("<BH I I B H I I I B B", 0, 21, 0, 1, 3, 18, 0, 0, 0xFFFFFFFF, 1, 2)
    enter = struct.pack("<IBHBBHIBIB", 42, 2, 0x1234, 0x12, 0x34, 0xFFFF, 0x55667788, 0xAB, 84, 1)
    expanded = struct.pack("<I", 30000) + bytes(30000)
    for name, direction, cls, opcode, body, expanded_body in [
        ("retry_pcap0692_C2S_op19.bin", "C2S", 1, 19, move, None),
        ("retry_pcap0792_C2S_op16.bin", "C2S", 1, 16, enter, None),
        ("retry_pcap0224_S2C_op356.bin", "S2C", 0, 356, zlib.compress(expanded), expanded),
    ]:
        samples.append(row(name, game(direction, cls, opcode, 0, body, expanded_body is not None), direction,
                           "Synthetic", expanded=expanded_body))

    key_body = struct.pack("<I", 0) + PUBLIC_KEY.encode("ascii").ljust(32, b"\0")
    samples.append(row("public_channel_S2C_op12.bin", channel("S2C", 12, key_body), "S2C", "Synthetic", "Channel"))
    # Neither name is a real channel, nor address a real endpoint. Only confirmed
    # field widths and zlib-after-AES ordering are exercised.
    channel_plain = (struct.pack("<III", 1, 0, 1) + b"PUBLIC-CHANNEL".ljust(20, b"\0") +
                     struct.pack("<II", 500, 0) + b"LOCAL-ONLY".ljust(16, b"\0") + struct.pack("<I", 0))
    script_plain = b"PUBLIC_SYNTHETIC_CHANNEL_PAYLOAD\n"
    for name, opcode, plain in [("public_channel_S2C_op18.bin", 18, channel_plain),
                                ("public_channel_S2C_op10.bin", 10, script_plain)]:
        protected, padded = protect(plain)
        item = row(name, channel("S2C", opcode, protected), "S2C", "Synthetic", "Channel")
        item["ProtectedPlaintextHex"] = padded.hex().upper()
        item["ProtectedPlaintextSha256"] = sha(padded)
        samples.append(item)
    samples.append(row("public_channel_C2S_op9.bin", channel("C2S", 9, b""), "C2S", "Synthetic", "Channel"))
    for name, cls, opcode, body in [("public_S2C_failure_u8.bin", 1, 4, b"\x00\x07"),
                                   ("public_S2C_selector37.bin", 0, 27, bytes(37))]:
        samples.append(row(name, game("S2C", cls, opcode, 0, body), "S2C", "Synthetic"))
    for cls, opcode in [(1, 692), (0, 358), (0, 359), (0, 376), (0, 1378), (1, 356)]:
        samples.append(row(f"public_S2C_class{cls}_op{opcode}.bin", game("S2C", cls, opcode, 0, b"\x01"), "S2C", "Synthetic"))
    samples.append(row("public_C2S_enter25.bin", game("C2S", 1, 16, 0, enter + struct.pack("<I", 0xA1B2C3D4)), "C2S", "Synthetic"))

    verification = []
    opcodes = [28, 29, 38, 39, 46, 142, 260, 280, 283, 293, 294, 333, 337, 366, 29, 28, 366, 29]
    lengths = [1, 2, 3, 7, 8, 16, 31, 32, 63, 64, 127, 128, 199, 255, 256, 399, 400, 7]
    for index, (opcode, length) in enumerate(zip(opcodes, lengths)):
        business = bytes((index * 17 + offset * 7) & 255 for offset in range(length))
        name = f"public_C2S_tail_{index:02}.bin"
        item = row(name, game("C2S", 1, opcode, index, business + tail(business)), "C2S", "Synthetic")
        item["VerificationBusinessBytes"] = length
        item["VerificationTailHex"] = tail(business).hex().upper()
        samples.append(item)
        verification.append(name)
    return {
        "SchemaVersion": 2, "FrameworkOriginCommit": ORIGIN_COMMIT,
        "Scope": "Independent synthetic protocol vectors from declared public field specifications; no original frames or client assets",
        "Captures": [],
        "SyntheticChannelKey": PUBLIC_KEY, "Samples": samples, "VerificationSamples": verification,
        "ExpectedCounts": {"Total": len(samples), "RealMinimal": 0, "DerivedSanitized": 0,
                           "Synthetic": len(samples), "GameCompressed": 2, "Channel": 4},
    }


def encode(value):
    return (json.dumps(value, ensure_ascii=False, indent=2) + "\n").encode("utf-8")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check", action="store_true", help="Verify checked-in fixture bytes; do not write")
    parser.add_argument("--output", type=Path, default=Path(__file__).resolve().parents[1] / "tests/Serve100.Tests/Fixtures/PublicSamples.json")
    args = parser.parse_args()
    value = fixture()
    expected = encode(value)
    if args.check:
        assert args.output.read_bytes() == expected, "Public fixture generation differs; inspect before replacing"
        print("PublicSamples.json matches independent generation")
    else:
        args.output.parent.mkdir(parents=True, exist_ok=True)
        args.output.write_bytes(expected)
        print("Wrote public fixture bytes only: " + str(args.output))


if __name__ == "__main__":
    main()
