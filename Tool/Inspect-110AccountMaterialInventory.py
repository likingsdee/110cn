#!/usr/bin/env python3
"""Read-only verification of the matched 110CN account material inventory path.

Usage: python Tool/Inspect-110AccountMaterialInventory.py <DNF.exe> [--output report.json]
The tool never starts or modifies the client and needs only Python's standard library.
"""

import argparse
import datetime
import hashlib
import json
from pathlib import Path
import struct


MATCHED_SHA256 = "E33229FD15B3E331AC95D8ADD33F40BD8AAEFA9392C4BFB5173E51DE164DE22B"


class Image:
    def __init__(self, path):
        self.data = path.read_bytes()
        pe = struct.unpack_from("<I", self.data, 0x3C)[0]
        if self.data[pe:pe + 4] != b"PE\0\0":
            raise ValueError("Input is not a PE image")
        machine, count = struct.unpack_from("<HH", self.data, pe + 4)
        optional_size = struct.unpack_from("<H", self.data, pe + 20)[0]
        optional = pe + 24
        if machine != 0x8664 or struct.unpack_from("<H", self.data, optional)[0] != 0x20B:
            raise ValueError("Expected an x64 PE32+ image")
        self.base = struct.unpack_from("<Q", self.data, optional + 24)[0]
        self.headers = struct.unpack_from("<I", self.data, optional + 60)[0]
        self.sections = []
        for index in range(count):
            section = optional + optional_size + index * 40
            virtual_size, rva, size, offset = struct.unpack_from("<IIII", self.data, section + 8)
            self.sections.append((rva, max(virtual_size, size), offset, size))

    def read(self, rva, size):
        if rva < self.headers and rva + size <= self.headers:
            return self.data[rva:rva + size]
        for start, extent, offset, raw_size in self.sections:
            if start <= rva and rva + size <= start + min(extent, raw_size):
                result = self.data[offset + rva - start:offset + rva - start + size]
                if len(result) == size:
                    return result
        raise ValueError(f"RVA 0x{rva:X} is not a complete file-backed interval")

    def utf16_tag(self, rva):
        # The matched 05A04740/05A043B0 decoder, evaluated over a copy.
        header = self.read(rva, 4)
        if header[:2] == b"\xa1\x2c":
            result = bytearray()
            for index in range(512):
                word = self.read(rva + 4 + index * 2, 2)
                if word == b"\0\0":
                    return result.decode("utf-16le")
                result.extend(word)
            raise ValueError("Unterminated plain tag")
        key = header[1] & 0xFE
        size = (int.from_bytes(header[2:4], "little") ^ ((key << 7) | key)) * 2
        if not 2 <= size <= 1024:
            raise ValueError("Encrypted tag exceeds the bounded read")
        source = self.read(rva + 4, size)
        seed = key | 0x9A714CA0
        result = bytearray()
        for index in range(size // 4):
            value = int.from_bytes(source[index * 4:index * 4 + 4], "little") ^ seed
            result.extend(value.to_bytes(4, "little"))
            seed = (seed * 0x1003F + value) & 0xFFFFFFFF
        for index in range(size // 4 * 4, size):
            value = source[index] ^ (seed & 0xFF)
            result.append(value)
            seed = (seed * 0x107 + value) & 0xFFFFFFFF
        return result.decode("utf-16le").split("\0", 1)[0]


def verify(path):
    image = Image(path)
    digest = hashlib.sha256(image.data).hexdigest().upper()
    checks = []

    def check(name, actual, expected, rva=None):
        checks.append({"Name": name, "Rva": None if rva is None else f"0x{rva:08X}",
                       "Actual": actual, "Expected": expected, "Passed": actual == expected})

    def raw(name, rva, expected):
        check(name, image.read(rva, len(bytes.fromhex(expected))).hex().upper(), expected.upper(), rva)

    def relative(name, rva, opcode, target):
        prefix = bytes.fromhex(opcode)
        actual = image.read(rva, len(prefix) + 4)
        raw(name + " opcode", rva, opcode)
        destination = rva + len(actual) + int.from_bytes(actual[-4:], "little", signed=True)
        check(name + " target", f"0x{destination:08X}", f"0x{target:08X}", rva)

    check("Matched client SHA256", digest, MATCHED_SHA256)
    check("Image base", hex(image.base), "0x140000000")
    for token, text_rva, register_rva, register_bytes, case, handler in [
        (0x5E29, 0x920F5A0, 0x5C6907D, "C785A81C0000295E0000", 0x5C6905D, 0x5C6BB84),
        (0x5F0B, 0x920F910, 0x5C69501, "C785B81D00000B5F0000", 0x5C694E1, 0x5C6B59C),
    ]:
        label = "[stack in account inventory]" if token == 0x5E29 else "[stack in account common item inventory]"
        check(f"Tag {token:04X}", image.utf16_tag(text_rva), label, text_rva)
        raw(f"Register {token:04X}", register_rva, register_bytes)
        index = token - 0x5E29
        dispatch = image.read(0x5C7C914 + index, 1)[0]
        target = int.from_bytes(image.read(0x5C7C8C0 + 4 * dispatch, 4), "little")
        check(f"Dispatch {token:04X}", f"0x{target:08X}", f"0x{case:08X}")
        relative(f"Ready handler {token:04X}", case + 7, "0F85", handler)
    relative("Read account-inventory argument", 0x5C6BB91, "E8", 0x5BF3970)
    raw("Account-inventory value equals one", 0x5C6BBA1, "83F8010F94C0")
    raw("Account-inventory template flag", 0x5C6BBA7, "41888424301A0000")
    raw("Common-inventory template flag", 0x5C6B59C, "41C684245A1A000001")
    raw("Read account-inventory flag", 0x3139785, "0FB680301A0000")
    raw("Read common-inventory flag", 0x1E64C65, "0FB6805A1A0000")
    raw("Get list44 argument", 0x3138880, "B92C000000")
    relative("Get list44", 0x3138885, "E9", 0x45ED240)
    raw("Get list45 argument", 0x1E64C40, "B92D000000")
    relative("Get list45", 0x1E64C45, "E9", 0x45ED240)
    relative("Count selects account flag", 0x467C254, "E8", 0x3139770)
    relative("Count switches to list44", 0x467C25D, "E8", 0x3138880)
    relative("Count selects common flag", 0x467C26E, "E8", 0x1E64C50)
    relative("Count switches to list45", 0x467C27E, "E8", 0x1E64C40)
    check("Shop account-inventory tag", image.utf16_tag(0x9347780), "[material account inventory type]", 0x9347780)
    raw("Shop parser zero register", 0x65BA2AB, "4533E4")
    raw("Shop resource inventory selector", 0x65BC719, "4589A728020000")
    raw("Copy shop selector", 0x3C00941, "418B862802000041898768090000")
    relative("Shop fallback count", 0x3C0690B, "E8", 0x467C1C0)
    raw("List44 constructor arguments: list44, capacity64", 0x45FC2AE, "BA2C000000448D4214")
    relative("Construct list44", 0x45FC2BA, "E8", 0x4670560)
    raw("Constructor retains capacity", 0x467057F, "418BF8")
    raw("Constructor forwards capacity", 0x46707C3, "448BC7")
    relative("Initialize inventory capacity", 0x46707CB, "E8", 0x4675FC0)
    raw("Initializer retains capacity", 0x4675FF2, "418BD8")
    raw("Store capacity at inventory+5C", 0x4675FFD, "89595C")
    relative("N13 reads U16 item count", 0x3FDDDC0, "E8", 0x5A235D0)
    relative("N13 resolves supplied inventory", 0x3FDDDCA, "E8", 0x45ED240)
    raw("N13 row size base", 0x3FDDEF1, "BF10010000")
    raw("N13 row size is 0x110-0x54=188", 0x3FDE037, "8D57AC")
    raw("N13 signed 16-bit destination slot", 0x3FDE1A1, "0FBF55C0")
    relative("N13 installs the row", 0x3FDE1A8, "E8", 0x4698680)
    raw("Install rejects slot>=capacity", 0x4698701, "443B765C0F8DE3030000")
    raw("Special slot policy only applies to list0", 0x1D70270, "85F67549")

    functions = []
    for name, start, end in [
        ("Shop material precheck", 0x3C06640, 0x3C069B5),
        ("CountMaterialsAcrossCargos", 0x467C1C0, 0x467C42B),
        ("CountInventoryTemplate scan including cold continuation", 0x467C8F0, 0x467CAA6),
        ("Stackable script registration and parser", 0x5C601E0, 0x5C7D128),
        ("Itemshop script parser", 0x65BA260, 0x65BCF3F),
        ("N13 full inventory consumer", 0x3FDDA00, 0x3FDE6FF),
        ("Inventory row installation", 0x4698680, 0x4698B11),
    ]:
        functions.append({"Name": name, "StartRva": f"0x{start:08X}", "EndRvaExclusive": f"0x{end:08X}",
                          "Sha256": hashlib.sha256(image.read(start, end - start)).hexdigest().upper()})
    return {"SchemaVersion": 1, "TimeUtc": datetime.datetime.now(datetime.timezone.utc).isoformat(),
            "Input": str(path.resolve()), "Bytes": len(image.data), "Sha256": digest,
            "ImageBase": hex(image.base), "Mode": "Static read-only byte and tag verification",
            "Verified": all(row["Passed"] for row in checks), "Checks": checks, "Functions": functions,
            "ClientUI": "NOT_OBSERVED"}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("client", type=Path)
    parser.add_argument("--output", type=Path, help="Write a new JSON evidence file; existing files are preserved")
    args = parser.parse_args()
    report = verify(args.client)
    result = json.dumps(report, ensure_ascii=False, indent=2)
    if args.output:
        with args.output.open("x", encoding="utf-8") as output:
            output.write(result + "\n")
    print(json.dumps({"Verified": report["Verified"], "Checks": len(report["Checks"]),
                      "Sha256": report["Sha256"], "Output": str(args.output) if args.output else None}))
    if not args.output:
        print(result)
    return 0 if report["Verified"] else 1


if __name__ == "__main__":
    raise SystemExit(main())
