#!/usr/bin/env python3
"""Prepare an offline, hash-bound PVF patch for the sacred amplify protection ticket (10007370).

Only updates the [explain] token of 10007370 while preserving every other token byte-for-byte.
Never edits its inputs and never embeds private decoding keys.
"""
from __future__ import annotations

import argparse
import json
from pathlib import Path
import struct
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'Festival2021'))
import patch_pvf as pvf

ITEM_ID = 10007370
EXPLAIN = (
    '持有该保护券， 增幅+10以上失败时， 装备不会被销毁， 且不会掉落增幅等级。 '
    '只有增幅失败时， 保护券才会消失。\n'
    '不适用于强化。 背包中同时持有普通增幅保护券时优先消耗本券。'
)
ALLOWED_FIELDS = {
    'name', 'explain', 'flavor text', 'grade', 'rarity',
    'usable job', '/usable job', 'attach type', 'minimum level',
    'weight', 'icon', 'icon mark', 'stackable type', 'move wav',
    'action type', '/action type', 'stack limit',
}


def decode(archive, index):
    return [(kind, archive.string(value) if kind in (3, 6, 8) else value)
            for kind, value in struct.iter_unpack('<Bi', archive.raw(index))]


def sections(tokens):
    starts = [i for i, (kind, _) in enumerate(tokens) if kind == 3]
    return [(str(tokens[start][1]).strip('[]'), start, end)
            for start, end in zip(starts, starts[1:] + [len(tokens)])]


def build_explain_splice(tokens, explain=EXPLAIN):
    if not isinstance(explain, str) or not explain.strip() or '\0' in explain:
        raise ValueError('Replacement explain text must be a non-empty string without NUL')
    fields = sections(tokens)
    if not fields or any(name not in ALLOWED_FIELDS for name, _, _ in fields):
        raise ValueError('Sacred amplify protection ticket contains unknown or unsupported fields')
    counts = {}
    for name, _, _ in fields:
        counts[name] = counts.get(name, 0) + 1
    for required in ('name', 'explain', 'attach type', 'stackable type', 'action type', '/action type'):
        if counts.get(required) != 1:
            raise ValueError(f'Sacred amplify protection ticket requires one [{required}] section')

    by_name = {name: tokens[start + 1:end] for name, start, end in fields}
    if by_name['attach type'] != [(6, '[free]')] and by_name['attach type'] != [(8, '[free]')]:
        raise ValueError('Sacred amplify protection ticket must retain [attach type] [free]')
    if by_name['stackable type'] not in ([(6, '[material]'), (0, 0)], [(8, '[material]'), (0, 0)]):
        raise ValueError('Sacred amplify protection ticket must retain [stackable type] [material] 0')
    if by_name['action type'] not in ([(6, '[amplify protect equipment]')], [(8, '[amplify protect equipment]')]):
        raise ValueError('Sacred amplify protection ticket must retain [action type] [amplify protect equipment]')

    explain_section = [(start, end) for name, start, end in fields if name == 'explain'][0]
    value_start, value_end = explain_section[0] + 1, explain_section[1]
    if value_end - value_start != 1 or tokens[value_start][0] not in (6, 8):
        raise ValueError('Sacred amplify protection ticket [explain] must contain one string token')
    return [{'at': value_start, 'deleteCount': 1, 'insert': [{'type': 6, 'string': explain}]}]


def prepare(source, sidecar, profile, explain=EXPLAIN):
    envelope = pvf.Client100Envelope(Path(sidecar).read_bytes(), profile)
    archive = pvf.Archive(Path(source).read_bytes(), envelope)
    index_path = 'list/stackable.lst'
    index = archive.find_targets({index_path: index_path})[index_path]
    rows = decode(archive, index)
    mapping = {rows[i][1]: rows[i + 1][1].replace('\\', '/')
               for i in range(0, len(rows) - 1, 2) if rows[i][0] == 0}
    target_path = mapping.get(ITEM_ID)
    if not target_path:
        raise ValueError(f'Missing stackable entry for item {ITEM_ID}')
    found = archive.find_targets({target_path.casefold(): target_path})
    target_index = found[target_path.casefold()]
    if archive.row(target_index)[5] != 1:
        raise ValueError(f'Target script {target_path} is not a type-1 script')
    original = archive.raw(target_index)
    tokens = decode(archive, target_index)
    splices = build_explain_splice(tokens, explain=explain)
    manifest = {
        'format': pvf.FORMAT,
        'sourceSha256': pvf.file_sha256(source),
        'replacements': [{
            'path': target_path,
            'expectedRawSha256': pvf.sha256(original),
            'tokenSplices': splices,
        }],
    }
    return manifest, target_path


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for field in ('source', 'sidecar', 'profile', 'manifest'):
        parser.add_argument('--' + field, required=True, type=Path)
    args = parser.parse_args()
    manifest, target_path = prepare(args.source, args.sidecar, args.profile)
    with args.manifest.open('x', encoding='utf8') as target:
        json.dump(manifest, target, ensure_ascii=False, indent=2)
    print(json.dumps({
        'itemId': ITEM_ID,
        'path': target_path,
        'manifest': str(args.manifest),
    }, ensure_ascii=False))


if __name__ == '__main__':
    main()
