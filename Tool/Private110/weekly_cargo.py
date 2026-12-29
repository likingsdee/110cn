"""从本服四小龙版资源构建周奖励提示与个人金库首档。仅允许生成独立目录。"""
import argparse
import hashlib
import re
import struct
from pathlib import Path

from build import restore
import wardrobe as w

SOURCE = 'b7dd1462b85d5429042226ab3c7f8d683009d649befb4a808763eb27dfeceb00'
BAKAL = 'contents/2022/bakalraid/etc/bakal.etc'
PRE_BAKAL = 'contents/2022/machinerevolution/etc/machinerevolution.cos'
REWARD = 'etc/dungeonspecialreward.etc'


def encoded(tokens):
    return b''.join(struct.pack('<Bi', *row) for row in tokens)


def prepare(a, paths):
    changes = {}
    # 仅更新奖励上限。开战和团本的参与上限仍为 4。
    for name, label, new_limit in ((BAKAL, ['[WEEKLY REWARD COUNT]', 4], 2),
                                   (REWARD, ['[dungeon]', 100003325, 0, 1, 1, 10342200], 3)):
        idx = paths[name]
        values = w.values(a, idx)
        positions = [i for i, value in enumerate(values) if value == label[0] and values[i:i+len(label)] == label]
        w.require(len(positions) == 1, name)
        tokens = list(struct.iter_unpack('<Bi', a.raw(idx)))
        at = positions[0] + (1 if name == BAKAL else 3)
        w.require(tokens[at] == (0, label[at-positions[0]]), name + ' limit')
        tokens[at] = (0, new_limit)
        changes[idx] = encoded(tokens)
    idx = paths[PRE_BAKAL]
    body = a.raw(idx).decode('utf-16le')
    body, count = re.subn(r'(\[max weekly reward count\]\s+)4\b', r'\g<1>2', body, flags=re.I)
    w.require(count == 1 and re.search(r'\[max weekly play count\]\s+4\b', body, re.I), PRE_BAKAL)
    changes[idx] = body.encode('utf-16le')

    # 100063 已登记于禁止赠送表，缺少 [item etc] 中的立即扩容服务。
    idx = paths[w.SHOP]
    shop = w.values(a, idx)
    rows = list(w.groups(w.block(shop, 'item etc'), 9))
    w.require(shop.count(100063) == 1 and 100063 in w.block(shop, 'gift disallowance'), '100063')
    pos, = [i for i, row in enumerate(rows) if row == [100064, 57, 1, 0, 0, 120, '金库空间增加16格', 0, 0]]
    at = shop.index('[item etc]') + 1 + pos * 9
    tokens = list(struct.iter_unpack('<Bi', a.raw(idx)))
    row = tokens[at:at+9]
    row[0], row[1], row[5] = (0, 100063), (0, 50), (0, 1)
    tokens[at:at] = row
    changes[idx] = encoded(tokens)
    return changes


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for arg in ('source', 'key', 'profile', 'out'):
        parser.add_argument('--' + arg, type=Path, required=True)
    args = parser.parse_args()
    data = args.source.read_bytes()
    w.require(hashlib.sha256(data).hexdigest() == SOURCE, 'unexpected PVF')
    env = restore.pvf.Client100Envelope(args.key.read_bytes(), args.profile)
    a = restore.pvf.Archive(data, env)
    paths = w.files(a, {'etc', 'contents'})
    changes = prepare(a, paths)
    names = restore.encoded_names(a)
    image = restore.assemble(a, changes, env, names)
    result = restore.pvf.Archive(image, env)
    restore.verify(a, result, changes, names)
    rows = list(w.groups(w.block(w.values(result, paths[w.SHOP]), 'item etc'), 9))
    w.require([r for r in rows if r[0] == 100063] == [[100063, 50, 1, 0, 0, 1, '金库空间增加16格', 0, 0]], 'cargo first offer')
    w.require([r for r in rows if r[0] != 100063] == list(w.groups(w.block(w.values(a, paths[w.SHOP]), 'item etc'), 9)), 'other offers')
    args.out.mkdir(parents=True, exist_ok=False)
    (args.out / 'Script.pvf').write_bytes(image)
    print('verified', len(changes), hashlib.sha256(image).hexdigest())


if __name__ == '__main__':
    main()
