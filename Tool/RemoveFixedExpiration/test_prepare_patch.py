#!/usr/bin/env python3
"""Unit tests for Tool/RemoveFixedExpiration/prepare_patch.py using synthetic encrypted PVF fixtures."""
from __future__ import annotations

import json
from pathlib import Path
import struct
import sys
import tempfile
import unittest
import zlib

from cryptography.hazmat.primitives import serialization
from cryptography.hazmat.primitives.asymmetric import padding, rsa

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'Festival2021'))
sys.path.insert(0, str(Path(__file__).resolve().parent))
import patch_pvf as pvf
import prepare_patch as tool


def _build_synthetic_pvf(workdir: Path, files: list[tuple[str, int, bytes]]) -> tuple[Path, Path, Path]:
    """Build a valid client100_sk_nkpi archive with paired sk.dat and profile JSON."""
    key = rsa.generate_private_key(public_exponent=65537, key_size=1024)
    pem = key.private_bytes(
        encoding=serialization.Encoding.PEM,
        format=serialization.PrivateFormat.PKCS8,
        encryption_algorithm=serialization.NoEncryption(),
    ).decode('ascii')
    master_key = bytes(range(32))
    region_key = bytes(range(32, 64))
    profile_path = workdir / 'profile.json'
    profile_path.write_text(json.dumps({'masterKey': master_key.hex(), 'rsaPem': pem}), encoding='utf-8')
    sidecar_path = workdir / 'sk.dat'
    sidecar_path.write_bytes(key.public_key().encrypt(region_key, padding.PKCS1v15()))

    # Build string pool (ASCII only for test fixture).
    ascii_pool = bytearray()
    offsets: dict[str, int] = {}

    def add_str(text: str) -> int:
        if text in offsets:
            return offsets[text]
        off = len(ascii_pool) * 2
        ascii_pool.extend(text.encode('ascii') + b'\x00')
        offsets[text] = off
        return off

    # Compile script tokens helper is called before this; here files already carry raw bytes or token specs.
    # For simplicity, caller passes raw bytes; we also populate directory/name strings here.
    table = bytearray()
    chunk0 = bytearray()
    chunk1 = bytearray()
    for idx, (rel, data_type, payload) in enumerate(files):
        parts = rel.rsplit('/', 1)
        directory, name = (parts[0], parts[1]) if len(parts) == 2 else ('', parts[0])
        name_off = add_str(name)
        dir_off = add_str(directory)
        group = 0 if idx % 2 == 0 else 1
        target_chunk = chunk0 if group == 0 else chunk1
        entry_off = len(target_chunk)
        target_chunk.extend(payload)
        table.extend(struct.pack('<6i', name_off, dir_off, group, entry_off, len(payload), data_type))

    # Build names block (stAs + stWs).
    stas_enc = pvf._crypt('stAs', zlib.compress(bytes(ascii_pool), 9), 0x269EC9)
    stws_enc = pvf._crypt('stWs', zlib.compress(b'\x00\x00', 9), 0x269EC9)
    names = (
        b'\x00' * 8
        + struct.pack('<I', len(stas_enc) ^ 0xE7ADF7EA) + b'\x00' * 4 + stas_enc
        + struct.pack('<I', len(stws_enc) ^ 0xB8DEA7AC) + b'\x00' * 4 + stws_enc
    )

    c0 = pvf._crypt('mAIn', zlib.compress(bytes(chunk0), 9))
    c1 = pvf._crypt('mAIn', zlib.compress(bytes(chunk1), 9))
    body = c0 + c1
    groups = struct.pack('<4i', len(c0), len(chunk0), len(body), len(chunk1))
    hash_block = b'\xAA' * 16

    # Pad body tail so total length >= PREFIX (0x2800).
    body_tail = b'\x00' * max(0, pvf.Client100Envelope.PREFIX + 1024 - (48 + len(table) + len(hash_block) + len(names) + len(groups) + len(body)))
    header = bytearray(48)
    header[:4] = b'nkpi'
    struct.pack_into('<i', header, 24, len(files))
    struct.pack_into('<i', header, 32, len(body) + len(body_tail))
    struct.pack_into('<i', header, 36, 2)
    struct.pack_into('<i', header, 40, len(hash_block))
    struct.pack_into('<i', header, 44, len(names))

    raw_archive = bytearray(pvf._crypt('iNfO', header))
    raw_archive.extend(table)
    raw_archive.extend(hash_block)
    raw_archive.extend(names)
    raw_archive.extend(pvf._crypt('Gidx', groups))
    raw_archive.extend(body)
    raw_archive.extend(body_tail)

    envelope = pvf.Client100Envelope(sidecar_path.read_bytes(), profile_path)
    envelope.apply_in_place(raw_archive, encrypt=True)
    source_path = workdir / 'Script.pvf'
    source_path.write_bytes(raw_archive)
    return source_path, sidecar_path, profile_path


def _compile_fixture_tokens(tokens: list[tuple[int, object]], pool: bytearray, offsets: dict[str, int]) -> bytes:
    def add_str(text: str) -> int:
        if text not in offsets:
            offsets[text] = len(pool) * 2
            pool.extend(text.encode('ascii') + b'\x00')
        return offsets[text]

    out = bytearray()
    for kind, value in tokens:
        if kind in (3, 6, 8):
            out.extend(struct.pack('<Bi', kind, add_str(str(value))))
        else:
            out.extend(struct.pack('<Bi', kind, int(value)))
    return bytes(out)


class RemoveFixedExpirationTests(unittest.TestCase):
    def test_strip_fixed_expirations_removes_only_fixed_and_monthly(self):
        tokens = [
            (3, '[name]'), (6, 'Box'),
            (3, '[expiration date]'), (6, '2030-01-13 06:00:00'),
            (3, '[usable period]'), (0, 7),
            (3, '[daily delete item]'), (0, 1),
            (3, '[weekly delete item]'), (0, 4),
            (3, '[fatiguetime monthly delete]'),
            (3, '[title expiry date]'), (0, 1),
            (3, '[action expiration info]'), (6, '[unlimit]'),
            (3, '[stack limit]'), (0, 100),
        ]
        raw = b''.join(struct.pack('<Bi', k, i) for i, (k, _) in enumerate(tokens))
        stripped, removed = tool.strip_fixed_expirations(raw, tokens, 'stackable/test.stk')
        self.assertEqual(removed, {'[expiration date]': 1, '[fatiguetime monthly delete]': 1})
        self.assertEqual(len(stripped), len(raw) - 15)
        kept_indices = [struct.unpack_from('<Bi', stripped, off)[1] for off in range(0, len(stripped), 5)]
        self.assertEqual(kept_indices, [0, 1, 4, 5, 6, 7, 8, 9, 11, 12, 13, 14, 15, 16])

    def test_strip_rejects_malformed_expiration_date(self):
        tokens = [(3, '[expiration date]'), (6, 'not-a-date')]
        raw = b'\x03\x00\x00\x00\x00\x06\x01\x00\x00\x00'
        with self.assertRaises(ValueError):
            tool.strip_fixed_expirations(raw, tokens, 'stackable/bad.stk')

    def test_strip_rejects_nonempty_monthly_delete(self):
        tokens = [(3, '[fatiguetime monthly delete]'), (0, 1)]
        raw = b'\x03\x00\x00\x00\x00\x00\x01\x00\x00\x00'
        with self.assertRaises(ValueError):
            tool.strip_fixed_expirations(raw, tokens, 'stackable/bad_monthly.stk')

    def test_end_to_end_archive_patch_preserves_untouched_and_removes_fixed_tags(self):
        with tempfile.TemporaryDirectory() as tmp:
            work = Path(tmp)
            # Build shared string pool first by crafting a two-pass synthetic archive.
            # Pass strings directly into the archive pool by creating the archive through helper.
            key = rsa.generate_private_key(public_exponent=65537, key_size=1024)
            pem = key.private_bytes(
                encoding=serialization.Encoding.PEM,
                format=serialization.PrivateFormat.PKCS8,
                encryption_algorithm=serialization.NoEncryption(),
            ).decode('ascii')
            master_key = bytes(range(32))
            region_key = bytes(range(32, 64))
            profile_path = work / 'profile.json'
            profile_path.write_text(json.dumps({'masterKey': master_key.hex(), 'rsaPem': pem}), encoding='utf-8')
            sidecar_path = work / 'sk.dat'
            sidecar_path.write_bytes(key.public_key().encrypt(region_key, padding.PKCS1v15()))

            pool = bytearray()
            offsets: dict[str, int] = {}

            def add_str(text: str) -> int:
                if text not in offsets:
                    offsets[text] = len(pool) * 2
                    pool.extend(text.encode('ascii') + b'\x00')
                return offsets[text]

            def toks(items):
                return _compile_fixture_tokens(items, pool, offsets)

            entries = [
                ('list/stackable.lst', 1, toks([
                    (0, 10321125), (6, 'stackable/rune_box.stk'),
                    (0, 490709514), (6, 'stackable/event_box.stk'),
                    (0, 3001), (6, 'stackable/relative_box.stk'),
                ])),
                ('list/equipment.lst', 1, toks([
                    (0, 9001), (6, 'equipment/timed_title.equ'),
                ])),
                ('stackable/rune_box.stk', 1, toks([
                    (3, '[name]'), (6, 'RuneBox'),
                    (3, '[fatiguetime monthly delete]'),
                    (3, '[stack limit]'), (0, 100),
                ])),
                ('stackable/event_box.stk', 1, toks([
                    (3, '[name]'), (6, 'EventBox'),
                    (3, '[expiration date]'), (6, '2016-05-01 06:00:00'),
                    (3, '[stack limit]'), (0, 10),
                ])),
                ('stackable/relative_box.stk', 1, toks([
                    (3, '[name]'), (6, 'RelativeBox'),
                    (3, '[usable period]'), (0, 7),
                    (3, '[daily delete item]'), (0, 1),
                ])),
                ('equipment/timed_title.equ', 1, toks([
                    (3, '[name]'), (6, 'TimedTitle'),
                    (3, '[expiration date]'), (6, '2030-01-13 06:00:00'),
                    (3, '[title expiry date]'), (0, 1),
                ])),
                # Non-item script containing [expiration date] must remain untouched.
                ('etc/other.etc', 1, toks([
                    (3, '[expiration date]'), (6, '2030-11-11 06:00:00'),
                ])),
            ]

            table = bytearray()
            chunks = [bytearray(), bytearray()]
            for idx, (rel, dtype, payload) in enumerate(entries):
                directory, name = rel.rsplit('/', 1)
                group = 0 if idx < 4 else 1
                off = len(chunks[group])
                chunks[group].extend(payload)
                table.extend(struct.pack('<6i', add_str(name), add_str(directory), group, off, len(payload), dtype))

            stas_enc = pvf._crypt('stAs', zlib.compress(bytes(pool), 9), 0x269EC9)
            stws_enc = pvf._crypt('stWs', zlib.compress(b'\x00\x00', 9), 0x269EC9)
            names = (
                b'\x00' * 8
                + struct.pack('<I', len(stas_enc) ^ 0xE7ADF7EA) + b'\x00' * 4 + stas_enc
                + struct.pack('<I', len(stws_enc) ^ 0xB8DEA7AC) + b'\x00' * 4 + stws_enc
            )
            c0 = pvf._crypt('mAIn', zlib.compress(bytes(chunks[0]), 9))
            c1 = pvf._crypt('mAIn', zlib.compress(bytes(chunks[1]), 9))
            body = c0 + c1
            groups = struct.pack('<4i', len(c0), len(chunks[0]), len(body), len(chunks[1]))
            hash_block = b'\x55' * 16
            tail = b'\x00' * (pvf.Client100Envelope.PREFIX + 2048)

            header = bytearray(48)
            header[:4] = b'nkpi'
            struct.pack_into('<i', header, 24, len(entries))
            struct.pack_into('<i', header, 32, len(body) + len(tail))
            struct.pack_into('<i', header, 36, 2)
            struct.pack_into('<i', header, 40, len(hash_block))
            struct.pack_into('<i', header, 44, len(names))

            raw_archive = bytearray(pvf._crypt('iNfO', header))
            raw_archive.extend(table)
            raw_archive.extend(hash_block)
            raw_archive.extend(names)
            raw_archive.extend(pvf._crypt('Gidx', groups))
            raw_archive.extend(body)
            raw_archive.extend(tail)

            env = pvf.Client100Envelope(sidecar_path.read_bytes(), profile_path)
            env.apply_in_place(raw_archive, encrypt=True)
            source = work / 'Script.pvf'
            source.write_bytes(raw_archive)
            before_sha = pvf.file_sha256(source)

            output = work / 'Script.patched.pvf'
            receipt = work / 'receipt.json'
            report = tool.patch_remove_fixed_expirations(source, sidecar_path, profile_path, output, receipt)

            self.assertEqual(report['status'], 'PATCHED')
            self.assertEqual(report['changedItems'], 3)
            self.assertEqual(report['stackableChanged'], 2)
            self.assertEqual(report['equipmentChanged'], 1)
            self.assertEqual(report['removedExpirationDate'], 2)
            self.assertEqual(report['removedMonthlyDelete'], 1)
            self.assertEqual(pvf.file_sha256(source), before_sha)
            self.assertTrue(receipt.exists())

            patched = pvf.Archive(output.read_bytes(), env)
            idx_map = patched.find_targets({p: p for p, _, _ in entries})
            # Fixed tags removed
            rune_toks = tool.decode_tokens(patched, patched.raw(idx_map['stackable/rune_box.stk']))
            self.assertEqual(rune_toks, [(3, '[name]'), (6, 'RuneBox'), (3, '[stack limit]'), (0, 100)])
            event_toks = tool.decode_tokens(patched, patched.raw(idx_map['stackable/event_box.stk']))
            self.assertEqual(event_toks, [(3, '[name]'), (6, 'EventBox'), (3, '[stack limit]'), (0, 10)])
            title_toks = tool.decode_tokens(patched, patched.raw(idx_map['equipment/timed_title.equ']))
            self.assertEqual(title_toks, [(3, '[name]'), (6, 'TimedTitle'), (3, '[title expiry date]'), (0, 1)])
            # Relative / daily / non-item untouched
            rel_toks = tool.decode_tokens(patched, patched.raw(idx_map['stackable/relative_box.stk']))
            self.assertEqual(rel_toks, [(3, '[name]'), (6, 'RelativeBox'), (3, '[usable period]'), (0, 7), (3, '[daily delete item]'), (0, 1)])
            etc_toks = tool.decode_tokens(patched, patched.raw(idx_map['etc/other.etc']))
            self.assertEqual(etc_toks, [(3, '[expiration date]'), (6, '2030-11-11 06:00:00')])

            # Output overwrite is refused.
            with self.assertRaises(FileExistsError):
                tool.patch_remove_fixed_expirations(source, sidecar_path, profile_path, output)


if __name__ == '__main__':
    unittest.main()
