"""在本服团本平衡版的希洛克及奥兹玛攻坚商店添加魔刹石兑换。"""
import argparse
from functools import lru_cache
import hashlib
import json
from pathlib import Path
import struct

from build import restore
from solo_mist import encode, pack
import wardrobe as w
from wardrobe import require

SOURCE = 'd92e2914018e3702e7e022338cd1d4cf0a4fd2ea681f13506352eba07a4b2a9a'
STONE = 3341
RATE = 5
OFFERS = (
    (100000334, 10316031, '紫英花瓣', 499911251, 'stackable/92001/92027.stk'),
    (100000372, 490021192, '混沌灵念', 499911252, 'stackable/92001/92028.stk'),
)


def build(args):
    require(not args.out.exists() and args.source.resolve().parent not in args.out.resolve().parents,
            '请在输入目录外指定全新输出目录')
    src = args.source.read_bytes()
    require(hashlib.sha256(src).hexdigest() == SOURCE, '需先构建本服团本平衡版本')
    env = restore.pvf.Client100Envelope(args.key.read_bytes(), args.profile)
    a = restore.pvf.Archive(src, env)
    del src
    a.string = lru_cache(150000)(a.string)
    paths = w.files(a, {'list', 'itemshop', 'stackable'})
    index = paths['list/stackable.lst']
    stack = w.id_map(a, index)
    equip = w.id_map(a, paths['list/equipment.lst'])
    shops = w.id_map(a, paths['list/itemshop.lst'])
    stone = w.values(a, paths[stack[STONE]])
    require(w.field(stone, 'value') == 5000000, '魔刹石回收基价变化')
    donor = paths[stack[490021644]]
    values = w.values(a, donor)
    require(w.block(values, 'etc') == [1, 490021193, 1000, 40]
            and w.field(values, 'attach type') == '[account]' and '[need material]' not in values, '礼盒模板变化')
    changes = {index: a.raw(index)}
    for shop, item, name, box, slot in OFFERS:
        require(box not in stack and box not in equip and slot not in stack.values()
                and a.row(paths[slot])[5] == 1, ('槽位被占用', box))
        tokens = list(struct.iter_unpack('<Bi', a.raw(donor)))
        tokens[values.index('[name]') + 1] = (6, a.append_string(f'魔刹石礼盒 ({RATE}个)'))
        tokens[values.index('[explain]') + 1] = (6, a.append_string(
            f'消耗1个{name}兑换。开启后获得{RATE}个魔刹石，可出售给NPC获得{RATE * 100}万金币。'))
        tokens[values.index('[icon]') + 2] = (0, stone[stone.index('[icon]') + 2])
        j = values.index('[etc]')
        tokens[j+2] = (0, STONE)
        tokens[j+4] = (0, RATE)
        tokens.extend(encode(a, ['need material', item, 1, '/need material']))
        changes[paths[slot]] = pack(tokens)
        changes[index] += pack(encode(a, [box, (slot,)]))

        idx = paths[shops[shop]]
        rows = w.values(a, idx)
        start, end = rows.index('[item list]'), rows.index('[/item list]')
        require(rows[start:end].count(item) == 1 and box not in rows, shop)
        pos = (rows.index(item, start, end) + 1) * 5
        raw = a.raw(idx)
        changes[idx] = raw[:pos] + pack([(0, box)]) + raw[pos:]
    require(len(changes) == 5, '兑换变更范围异常')
    names = restore.encoded_names(a)
    image = restore.assemble(a, changes, env, names)
    result = restore.pvf.Archive(image, env)
    restore.verify(a, result, changes, names)
    current = w.id_map(result, index)
    for shop, item, name, box, slot in OFFERS:
        page = w.values(result, paths[shops[shop]])
        offer = w.values(result, paths[current[box]])
        require(current[box] == slot and page.count(box) == 1 and page[page.index(item)+1] == box
                and w.block(offer, 'need material') == [item, 1] and w.block(offer, 'etc') == [1, STONE, 1000, RATE]
                and w.field(offer, 'name') == f'魔刹石礼盒 ({RATE}个)'
                and w.field(offer, 'explain') == f'消耗1个{name}兑换。开启后获得{RATE}个魔刹石，可出售给NPC获得{RATE * 100}万金币。', box)
    report = dict(sourceSHA256=SOURCE, sha256=hashlib.sha256(image).hexdigest(),
                  files=sorted(k for k, v in paths.items() if v in changes),
                  offers=OFFERS, reward=[STONE, RATE])
    args.out.mkdir(parents=True, exist_ok=False)
    (args.out / 'Script.pvf').write_bytes(image)
    (args.out / 'report.json').write_text(json.dumps(report, indent=2, ensure_ascii=False) + '\n', encoding='utf-8')
    print('verified', len(changes), report['sha256'])


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    for arg in ('source', 'key', 'profile', 'out'):
        parser.add_argument('--' + arg, type=Path, required=True)
    build(parser.parse_args())
