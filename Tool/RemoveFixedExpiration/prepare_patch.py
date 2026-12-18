#!/usr/bin/env python3
"""Offline tool to remove fixed-date expiration tags from a client100_sk_nkpi Script.pvf.

Removes ONLY fixed-date expiration sections from item scripts listed in
list/stackable.lst and list/equipment.lst:
  - [expiration date] (2 tokens: tag + yyyy-MM-dd HH:mm:ss string)
  - [fatiguetime monthly delete] (1 token: empty tag)

Preserves:
  - [usable period] (relative durations such as 3d/7d/30d avatars & rental weapons)
  - [daily delete item] / [weekly delete item]
  - [title expiry date] / [action expiration info]
  - All other tokens byte-for-byte, all string pools, hash block, entry count/order,
    and all untouched compressed body chunks.

Never modifies its inputs in place and never embeds private decoding keys.
"""
from __future__ import annotations

import argparse
from collections import defaultdict
import json
from pathlib import Path
import re
import struct
import sys
import zlib

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'Festival2021'))
import patch_pvf as pvf

FORMAT = 'remove-fixed-expiration-pvf-receipt/v1'
EXPIRATION_DATE_TAG = '[expiration date]'
MONTHLY_DELETE_TAG = '[fatiguetime monthly delete]'
TARGET_LISTS = ('list/stackable.lst', 'list/equipment.lst')
DATE_RE = re.compile(r'^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}$')


def decode_tokens(archive: pvf.Archive, raw: bytes) -> list[tuple[int, object]]:
    if len(raw) % 5 != 0:
        raise ValueError('type 1 script length is not a multiple of 5 bytes')
    return [
        (kind, archive.string(value) if kind in (3, 6, 8) else value)
        for kind, value in struct.iter_unpack('<Bi', raw)
    ]


def strip_fixed_expirations(raw: bytes, tokens: list[tuple[int, object]], path: str) -> tuple[bytes, dict[str, int]]:
    """Remove [expiration date] and [fatiguetime monthly delete] sections byte-accurately."""
    if len(raw) != len(tokens) * 5:
        raise ValueError(f'token count mismatch for {path}')

    starts = [i for i, (kind, _) in enumerate(tokens) if kind == 3]
    sections = [(str(tokens[start][1]), start, end)
                for start, end in zip(starts, starts[1:] + [len(tokens)])]

    removed = {EXPIRATION_DATE_TAG: 0, MONTHLY_DELETE_TAG: 0}
    ranges: list[tuple[int, int]] = []
    for tag, start, end in sections:
        if tag == EXPIRATION_DATE_TAG:
            if end - start != 2 or tokens[start + 1][0] not in (6, 8) or not DATE_RE.match(str(tokens[start + 1][1])):
                raise ValueError(f'unexpected [expiration date] grammar in {path}: {tokens[start:end]!r}')
            ranges.append((start, end))
            removed[EXPIRATION_DATE_TAG] += 1
        elif tag == MONTHLY_DELETE_TAG:
            if end - start != 1:
                raise ValueError(f'unexpected [fatiguetime monthly delete] grammar in {path}: {tokens[start:end]!r}')
            ranges.append((start, end))
            removed[MONTHLY_DELETE_TAG] += 1

    if not ranges:
        return raw, removed

    out = bytearray()
    cursor = 0
    for start, end in ranges:
        out.extend(raw[cursor * 5:start * 5])
        cursor = end
    out.extend(raw[cursor * 5:])
    return bytes(out), removed


def collect_item_paths(archive: pvf.Archive) -> dict[str, str]:
    """Return canonical_lower -> canonical_path for every script in stackable/equipment .lst."""
    list_indexes = archive.find_targets({path: path for path in TARGET_LISTS})
    paths: dict[str, str] = {}
    for list_path in TARGET_LISTS:
        idx = list_indexes[list_path]
        tokens = decode_tokens(archive, archive.raw(idx))
        for i in range(0, len(tokens) - 1, 2):
            if tokens[i][0] == 0 and tokens[i + 1][0] in (6, 8):
                rel = pvf.canonical_path(str(tokens[i + 1][1]))
                paths[rel.casefold()] = rel
    return paths


def _rebuild_group(
    archive: pvf.Archive,
    group_id: int,
    group_entries: list[int],
    replacements: dict[int, bytes],
) -> tuple[bytes, dict[int, tuple[int, int]]]:
    """Rebuild one NKPI group chunk cleanly while preserving every untouched entry."""
    rows = [(idx, archive.row(idx)) for idx in group_entries]
    # Check whether original intervals in this group are strictly non-overlapping.
    ordered = sorted(rows, key=lambda item: (item[1][3], item[1][4], item[0]))
    non_overlapping = True
    prev_end = 0
    for _, row in ordered:
        offset, size = row[3], row[4]
        if offset < prev_end:
            non_overlapping = False
            break
        prev_end = offset + size

    # Ensure the original chunk is decompressed and cached.
    first_idx = group_entries[0]
    _ = archive.raw(first_idx)
    original_chunk = archive._chunks[group_id]

    new_chunk = bytearray()
    new_positions: dict[int, tuple[int, int]] = {}
    if non_overlapping:
        cursor = 0
        for idx, row in ordered:
            offset, size = row[3], row[4]
            if offset > cursor:
                new_chunk.extend(original_chunk[cursor:offset])
            payload = replacements[idx] if idx in replacements else original_chunk[offset:offset + size]
            new_offset = len(new_chunk)
            new_chunk.extend(payload)
            new_positions[idx] = (new_offset, len(payload))
            cursor = offset + size
        if cursor < len(original_chunk):
            new_chunk.extend(original_chunk[cursor:])
    else:
        # Shared or overlapping original intervals: pack deduplicated untouched spans and new payloads.
        untouched_map: dict[tuple[int, int], tuple[int, int]] = {}
        for idx, row in ordered:
            offset, size = row[3], row[4]
            if idx in replacements:
                payload = replacements[idx]
                new_offset = len(new_chunk)
                new_chunk.extend(payload)
                new_positions[idx] = (new_offset, len(payload))
            else:
                key = (offset, size)
                if key not in untouched_map:
                    new_offset = len(new_chunk)
                    new_chunk.extend(original_chunk[offset:offset + size])
                    untouched_map[key] = (new_offset, size)
                new_positions[idx] = untouched_map[key]

    return bytes(new_chunk), new_positions


def patch_remove_fixed_expirations(
    source_path: Path,
    sidecar_path: Path,
    profile_path: Path,
    output_path: Path,
    receipt_path: Path | None = None,
) -> dict:
    source, sidecar, profile = (Path(v).resolve() for v in (source_path, sidecar_path, profile_path))
    inputs = {source, sidecar, profile}
    if len(inputs) != 3:
        raise ValueError('source, sk.dat and profile must be different input files')
    output = pvf._new_output(output_path, inputs)
    receipt = pvf._new_output(receipt_path, inputs | {output}) if receipt_path else None
    identities = {path: pvf._identity(path) for path in inputs}

    original = source.read_bytes()
    actual_source_sha = pvf.sha256(original)
    envelope = pvf.Client100Envelope(sidecar.read_bytes(), profile)
    archive = pvf.Archive(original, envelope)

    item_paths = collect_item_paths(archive)
    # Locate all table rows and map item paths to entry indexes.
    group_members: dict[int, list[int]] = defaultdict(list)
    path_to_index: dict[str, int] = {}
    for idx, row in enumerate(struct.iter_unpack('<6i', archive.table)):
        group_members[row[2]].append(idx)
        try:
            name, directory = archive.string(row[0]), archive.string(row[1])
        except (ValueError, UnicodeError):
            continue
        rel = ((directory + '/' if directory else '') + name).replace('\\', '/')
        key = rel.casefold()
        if key in item_paths:
            if key in path_to_index:
                raise ValueError('duplicate archive target path: ' + item_paths[key])
            path_to_index[key] = idx

    replacements: dict[int, bytes] = {}
    affected_groups: set[int] = set()
    total_exp_date = 0
    total_monthly = 0
    scanned_items = 0
    stackable_changed = 0
    equipment_changed = 0
    samples: list[dict] = []

    for key in sorted(path_to_index):
        idx = path_to_index[key]
        row = archive.row(idx)
        if row[5] != 1:
            continue
        scanned_items += 1
        old = archive.raw(idx)
        tokens = decode_tokens(archive, old)
        new, removed = strip_fixed_expirations(old, tokens, item_paths[key])
        if new != old:
            replacements[idx] = new
            affected_groups.add(row[2])
            total_exp_date += removed[EXPIRATION_DATE_TAG]
            total_monthly += removed[MONTHLY_DELETE_TAG]
            if key.startswith('stackable/'):
                stackable_changed += 1
            elif key.startswith('equipment/'):
                equipment_changed += 1
            if len(samples) < 20:
                samples.append({
                    'path': item_paths[key],
                    'beforeRawSha256': pvf.sha256(old),
                    'afterRawSha256': pvf.sha256(new),
                    'beforeBytes': len(old),
                    'afterBytes': len(new),
                    'removed': removed,
                })

    if replacements:
        new_body = bytearray()
        new_groups: list[tuple[int, int]] = []
        expected_in_affected: dict[int, bytes] = {}

        for group_id in range(archive.group_count):
            start = archive.groups[group_id - 1][0] if group_id else 0
            end, expanded_size = archive.groups[group_id]
            if group_id not in affected_groups:
                raw_chunk = memoryview(archive.data)[archive.body_start + start:archive.body_start + end]
                new_body.extend(raw_chunk)
                new_groups.append((len(new_body), expanded_size))
                continue

            entries = group_members[group_id]
            for entry_idx in entries:
                expected_in_affected[entry_idx] = (
                    replacements[entry_idx] if entry_idx in replacements else archive.raw(entry_idx)
                )
            rebuilt_expanded, new_positions = _rebuild_group(archive, group_id, entries, replacements)
            pvf._integer(len(rebuilt_expanded), 'rebuilt chunk expanded size')
            for entry_idx, (new_offset, new_size) in new_positions.items():
                struct.pack_into('<3i', archive.table, entry_idx * 24 + 8, group_id, new_offset, new_size)
            compressed = pvf._crypt('mAIn', zlib.compress(rebuilt_expanded, 9))
            new_body.extend(compressed)
            new_groups.append((len(new_body), len(rebuilt_expanded)))

        tail = memoryview(archive.data)[archive.body_start + archive.body_end:]
        new_body_end = len(new_body)
        new_body_size = new_body_end + len(tail)
        pvf._integer(new_body_end, 'candidate body end')
        pvf._integer(new_body_size, 'candidate body size')
        new_group_bytes = b''.join(struct.pack('<2i', g_end, g_exp) for g_end, g_exp in new_groups)

        struct.pack_into('<i', archive.header, 32, new_body_size)
        candidate = bytearray(pvf._crypt('iNfO', archive.header))
        candidate.extend(archive.table)
        candidate.extend(archive.hash_block)
        candidate.extend(archive.names)
        candidate.extend(pvf._crypt('Gidx', new_group_bytes))
        candidate.extend(new_body)
        candidate.extend(tail)
        envelope.apply_in_place(candidate, encrypt=True)

        # Full verification on the completed encrypted candidate archive.
        verification = pvf.Archive(candidate, envelope)
        if (verification.hash_block != archive.hash_block
                or verification.count != archive.count
                or verification.names != archive.names):
            raise ValueError('candidate directory, hash or string-pool preservation failed')
        for entry_idx, expected_raw in expected_in_affected.items():
            if verification.raw(entry_idx) != expected_raw:
                raise ValueError(f'candidate raw readback mismatch at entry {entry_idx}')
        result_bytes = bytes(candidate)
    else:
        result_bytes = original

    if any(pvf._identity(path) != identities[path] for path in inputs) or pvf.file_sha256(source) != actual_source_sha:
        raise ValueError('source inputs changed while building candidate; no output published')

    report = {
        'format': FORMAT,
        'status': 'PATCHED' if replacements else 'NO_CHANGE',
        'sourceSha256': actual_source_sha,
        'candidateSha256': pvf.sha256(result_bytes),
        'sourceBytes': len(original),
        'candidateBytes': len(result_bytes),
        'sidecarSha256': pvf.file_sha256(sidecar),
        'profileSha256': pvf.file_sha256(profile),
        'scannedItems': scanned_items,
        'changedItems': len(replacements),
        'stackableChanged': stackable_changed,
        'equipmentChanged': equipment_changed,
        'removedExpirationDate': total_exp_date,
        'removedMonthlyDelete': total_monthly,
        'affectedGroups': len(affected_groups),
        'totalGroups': archive.group_count,
        'compressionZlibVersion': zlib.ZLIB_RUNTIME_VERSION,
        'samples': samples,
    }
    pvf._publish_new(output, result_bytes)
    if receipt:
        pvf._publish_new(receipt, (json.dumps(report, ensure_ascii=False, indent=2) + '\n').encode('utf-8'))
    return report


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ('source', 'sidecar', 'profile', 'output'):
        parser.add_argument('--' + name, required=True, type=Path)
    parser.add_argument('--receipt', type=Path)
    args = parser.parse_args(argv)
    try:
        report = patch_remove_fixed_expirations(
            args.source, args.sidecar, args.profile, args.output, args.receipt
        )
        print(json.dumps({
            'status': report['status'],
            'sourceBytes': report['sourceBytes'],
            'candidateBytes': report['candidateBytes'],
            'scannedItems': report['scannedItems'],
            'changedItems': report['changedItems'],
            'removedExpirationDate': report['removedExpirationDate'],
            'removedMonthlyDelete': report['removedMonthlyDelete'],
            'candidateSha256': report['candidateSha256'],
        }, ensure_ascii=False))
        return 0
    except (ValueError, FileExistsError) as error:
        print('PVF patch rejected: ' + str(error) + '; no source was written.', file=sys.stderr)
        return 2
    except (OSError, KeyError, TypeError, struct.error):
        print('PVF patch rejected: check input identity, paths and paired envelope files; no source was written.', file=sys.stderr)
        return 2


if __name__ == '__main__':
    raise SystemExit(main())
