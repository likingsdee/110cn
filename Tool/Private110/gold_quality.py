"""在宠物版商城的普通品级调整箱旁追加一款黄金品级调整箱。"""
import argparse
import hashlib
import struct
from pathlib import Path

from build import restore
import wardrobe as w

SOURCE = 'c0b81dc4cff82dde203b1753376b910724faa06e6b6bca59df3cea50128e9318'
SKU, BOX, PRICE = 961000, 490013699, 1500


def patch(a, shop):
    values = w.values(a, shop)
    w.require(SKU not in values and BOX not in values, 'duplicate commodity or box')
    tokens = list(struct.iter_unpack('<Bi', a.raw(shop)))
    # 复用单个普通箱的数量文本和购买方式，不新增词条或改动原有道具。
    start = values.index('[item]') + 1
    rows = list(w.groups(w.block(values, 'item'), 9))
    pos = next(i for i, row in enumerate(rows) if row[0] == 100018)
    w.require(rows[pos] == [100018, 15, 1, 0, 0, 150, '1个', 0, 0]
              and [r[:3] for r in rows[pos:pos+4]] ==
              [[100018, 15, 1], [100019, 15, 10], [100020, 15, 30], [100021, 15, 50]],
              'unexpected quality box rows')
    at = start + pos * 9
    row = tokens[at:at+9]
    row[0], row[1], row[5] = (0, SKU), (0, BOX), (0, PRICE)
    control = list(w.groups(w.block(values, 'btn control'), 4))
    w.require([100018, 0, 1, 1] in control and 100018 in w.block(values, 'gift disallowance'),
              'unexpected purchase controls')
    edits = {at + 36: row, values.index('[/btn control]'): [(0, SKU), (0, 0), (0, 1), (0, 1)],
             values.index('[/gift disallowance]'): [(0, SKU)]}
    for offset in sorted(edits, reverse=True):
        tokens[offset:offset] = edits[offset]
    return {shop: b''.join(struct.pack('<Bi', *pair) for pair in tokens)}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for arg in ('source', 'key', 'profile', 'out'):
        parser.add_argument('--' + arg, type=Path, required=True)
    args = parser.parse_args()
    data = args.source.read_bytes()
    w.require(hashlib.sha256(data).hexdigest() == SOURCE, 'unexpected PVF')
    env = restore.pvf.Client100Envelope(args.key.read_bytes(), args.profile)
    a = restore.pvf.Archive(data, env)
    paths = w.files(a, {'list', 'stackable', 'etc'})
    box = paths[w.id_map(a, paths[w.LIST])[BOX]]
    w.require(w.block(w.values(a, box), 'action type') == ['[fixed probability kaleido]', 100, 100],
              'unexpected quality range')
    shop = paths[w.SHOP]
    changes = patch(a, shop)
    names = restore.encoded_names(a)
    image = restore.assemble(a, changes, env, names)
    result = restore.pvf.Archive(image, env)
    restore.verify(a, result, changes, names)
    after = w.values(result, shop)
    w.require(after.count(SKU) == 3 and after.count(BOX) == 1 and result.raw(box) == a.raw(box),
              'unexpected gold box edit')
    for section, row in [('item', [SKU, BOX, 1, 0, 0, PRICE, '1个', 0, 0]),
                         ('btn control', [SKU, 0, 1, 1]), ('gift disallowance', [SKU])]:
        w.require(row in w.groups(w.block(after, section), len(row)), 'round-trip ' + section)
    args.out.mkdir(parents=True, exist_ok=False)
    (args.out / 'Script.pvf').write_bytes(image)
    print(SKU, BOX, PRICE, hashlib.sha256(image).hexdigest())


if __name__ == '__main__':
    main()
