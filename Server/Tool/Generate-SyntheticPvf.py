"""Independent, asset-free NKPI fixture. Uses only Python's standard library.

This is format exercise data, never a game PVF or recovered client key.
Do not substitute this fixture for the external actual-resource acceptance.
"""
import hashlib
import json
import pathlib
import struct
import zlib


def crypt(key, data, magic):
    k = [ord(c) for c in key]
    seed = (0x339E9711 * k[0] + 0x393 * (k[3] + 0x393 * (k[2] + 0x393 * k[1]))) & 0xFFFFFFFF
    result = bytearray(data)
    for offset in range(0, len(result), 4):
        first = (0x343FD * seed + magic) & 0xFFFFFFFF
        seed = (0x343FD * first + magic) & 0xFFFFFFFF
        mask = struct.pack('<I', (first & 0xFFFF0000) + (seed >> 16))
        for i in range(min(4, len(result) - offset)):
            result[offset + i] ^= mask[i]
    return bytes(result)


def string_pool(key, constant, raw):
    encrypted = crypt(key, zlib.compress(raw), 0x269EC9)
    return struct.pack('<II', len(encrypted) ^ constant, 0) + encrypted


body = b'NEXT_SYNTHETIC_PVF'
chunk = crypt('mAIn', zlib.compress(body), 0x269EC3)
names = bytes(8) + string_pool('stAs', 0xE7ADF7EA, b'probe.txt\0synthetic\0') + string_pool('stWs', 0xB8DEA7AC, b'\0\0')
header = bytearray(48)
struct.pack_into('<I', header, 0, 0x69706B6E)
struct.pack_into('<i', header, 24, 1)
struct.pack_into('<iiii', header, 32, len(chunk), 1, 0, len(names))
table = struct.pack('<iiiiii', 0, 20, 0, 0, len(body), 0)
group = crypt('Gidx', struct.pack('<ii', len(chunk), 0), 0x269EC3)
raw = crypt('iNfO', header, 0x269EC3) + table + names + group + chunk
record = dict(Origin='Synthetic', Generator='Tool/Generate-SyntheticPvf.py', Format='client100_nkpi',
              RawHex=raw.hex().upper(), Sha256=hashlib.sha256(raw).hexdigest().upper(),
              ResourcePath='synthetic/probe.txt', BodyHex=body.hex().upper(),
              BodySha256=hashlib.sha256(body).hexdigest().upper(), FileCount=1)
target = pathlib.Path(__file__).resolve().parents[1] / 'tests/Serve100.Tests/Fixtures/SyntheticPvf.json'
target.write_text(json.dumps(record, indent=2) + '\n', encoding='utf-8', newline='\n')
print(f'Synthetic resource fixture: {len(raw)} bytes')
