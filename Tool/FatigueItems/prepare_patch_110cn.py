"""Prepare an offline, hash-bound 110CN Seria 1-gold unlimited 156 fatigue potion patch.

Never edits its inputs in place; generates a manifest consumed by ../Festival2021/patch_pvf.py.
"""
import argparse
import json
from pathlib import Path
import struct
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'Festival2021'))
import patch_pvf as pvf

PRODUCT = 490000031
PRODUCT_PATH = 'stackable/event/chn_event_20151203_newbie_support/chn_fatigue156_490000031.stk'
SHOP_PATH = 'itemshop/(r)equipmentshop7.shp'


def sections(tokens):
    starts = [i for i, (kind, _) in enumerate(tokens) if kind == 3]
    return [(str(tokens[start][1]).strip('[]'), start, end)
            for start, end in zip(starts, starts[1:] + [len(tokens)])]


def decode(archive, index):
    return [(kind, archive.string(value) if kind in (3, 6, 8) else value)
            for kind, value in struct.iter_unpack('<Bi', archive.raw(index))]


def specification(archive, path, index, tokens):
    original = archive.raw(index)

    def encode(pair):
        kind, value = pair
        if kind == 0:
            return {'type': 0, 'int': value}
        if kind in (3, 6, 8):
            return {'type': kind, 'string': value}
        return {'rawHex': struct.pack('<Bi', kind, value).hex()}

    return {
        'path': path,
        'expectedRawSha256': pvf.sha256(original),
        'tokenSplices': [{
            'at': 0,
            'deleteCount': len(original) // 5,
            'insert': [encode(pair) for pair in tokens],
        }],
    }


def rewrite_fatigue_product(tokens):
    fields = sections(tokens)
    actions = [tokens[start + 1:end] for name, start, end in fields if name == 'action type']
    if len(actions) != 1 or len(actions[0]) != 2 or actions[0][0] not in ((6, '[add fatigue]'), (8, '[add fatigue]')):
        raise ValueError('Expected one complete [add fatigue] action on 490000031')
    kind, amount = actions[0][1]
    if kind != 0 or amount != 156:
        raise ValueError(f'Expected 156 fatigue recovery on 490000031, got {amount}')
    if any(name in ('expiration date', 'usable period', 'daily delete item', 'fatiguetime monthly delete')
           for name, _, _ in fields):
        raise ValueError('Seria 156 fatigue product must not have acquisition expiry')

    output = []
    has_price = False
    for name, start, end in fields:
        values = tokens[start + 1:end]
        if name in ('total usable count', 'action usable place', '/action usable place'):
            continue
        if name == 'cool time':
            values = [(0, 0)]
        elif name == 'name':
            values = [(6, '抗疲劳秘药（156点，无次数限制）')]
        elif name == 'explain':
            values = [(6, '使用后恢复至156点疲劳值。不限使用次数，无冷却；城镇与赛丽亚房间内未满疲劳时均可使用。')]
        elif name == 'price':
            values = [(0, 1)]
            has_price = True
        output.extend([(3, '[' + name + ']')] + values)

    output.extend([
        (3, '[action usable place]'),
        (6, '[village]'),
        (6, '[seria room]'),
        (3, '[/action usable place]'),
    ])
    if not has_price:
        output.extend([(3, '[price]'), (0, 1)])
    return output


def rewrite_seria_shop_110cn(tokens):
    if tokens.count((0, PRODUCT)):
        raise ValueError('490000031 is already present in Seria shop')
    endings = [i for i, pair in enumerate(tokens) if pair == (3, '[/item list]')]
    if len(endings) < 1:
        raise ValueError('Expected at least one [/item list] in Seria shop')
    insert_at = endings[-1]
    return tokens[:insert_at] + [(0, PRODUCT)] + tokens[insert_at:]


def prepare(source: Path, sidecar: Path, profile: Path):
    envelope = pvf.Client100Envelope(sidecar.read_bytes(), profile)
    archive = pvf.Archive(source.read_bytes(), envelope)
    found = archive.find_targets({
        PRODUCT_PATH.casefold(): PRODUCT_PATH,
        SHOP_PATH.casefold(): SHOP_PATH,
    })
    prod_idx = found[PRODUCT_PATH.casefold()]
    shop_idx = found[SHOP_PATH.casefold()]
    replacements = [
        specification(archive, PRODUCT_PATH, prod_idx, rewrite_fatigue_product(decode(archive, prod_idx))),
        specification(archive, SHOP_PATH, shop_idx, rewrite_seria_shop_110cn(decode(archive, shop_idx))),
    ]
    return {
        'format': pvf.FORMAT,
        'sourceSha256': pvf.file_sha256(source),
        'replacements': replacements,
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--source', required=True, type=Path)
    parser.add_argument('--sidecar', required=True, type=Path)
    parser.add_argument('--profile', required=True, type=Path)
    parser.add_argument('--manifest', required=True, type=Path)
    args = parser.parse_args()
    manifest = prepare(args.source, args.sidecar, args.profile)
    args.manifest.parent.mkdir(parents=True, exist_ok=True)
    args.manifest.write_text(json.dumps(manifest, ensure_ascii=False, indent=2), encoding='utf8')
    print(json.dumps({
        'product': PRODUCT,
        'shop': SHOP_PATH,
        'manifest': str(args.manifest),
        'replacements': len(manifest['replacements']),
    }, ensure_ascii=False))


if __name__ == '__main__':
    main()
