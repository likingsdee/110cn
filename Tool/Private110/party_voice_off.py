"""Build an offline 110CN client with party and raid voice room joins disabled.

Use a copy of the final Battle Mage release. No live files are replaced here.
"""
from argparse import ArgumentParser
from hashlib import sha256
from pathlib import Path
from struct import pack

SOURCE = "F9F16D350D7D98E4E912880D8694D5EFE9E95F21E5F6E70F41E3A87813AA9365"
# In this release .text RVA and file offset coincide.
JOIN = 0x2B27B00
SELECT_ROOM = JOIN + 0x3B
LEAVE_FUNCTION = JOIN + 0x34C
SELECT = bytes.fromhex("80bc24f801000001")
# Keep the real prologue and common epilogue. Skip both room builders, the
# cached room assignment and SDK request (including retries) together.
SKIP = b"\xe9" + pack("<i", LEAVE_FUNCTION - SELECT_ROOM - 5) + b"\x90" * 3


def build(data: bytes) -> bytes:
    if sha256(data).hexdigest().upper() != SOURCE:
        raise ValueError("Unexpected client build")
    if (data[SELECT_ROOM:SELECT_ROOM + len(SELECT)] != SELECT
            or data[LEAVE_FUNCTION:LEAVE_FUNCTION + 8] != bytes.fromhex("488b8c2470010000")
            or data[JOIN + 0x19B:JOIN + 0x1A2] != bytes.fromhex("41ff9190040000")):
        raise ValueError("Unexpected voice function")
    result = bytearray(data)
    result[SELECT_ROOM:SELECT_ROOM + len(SELECT)] = SKIP
    return bytes(result)


if __name__ == "__main__":
    parser = ArgumentParser(description=__doc__)
    parser.add_argument("source", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    candidate = build(args.source.read_bytes())
    with args.output.open("xb") as stream:
        stream.write(candidate)
    print(len(candidate), sha256(candidate).hexdigest().upper())
