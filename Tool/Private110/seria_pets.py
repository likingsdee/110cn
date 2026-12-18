"""生成本地 110 宝珠和宠物礼包候选。仅输出到不存在的新目录。"""
import argparse
import hashlib
import json
import struct
from pathlib import Path

from build import SHOP, restore
import wardrobe as w

SOURCE = '462c3408cba5e637b67ec6902e10f54ae40f4e3aebd5a9fdc83a71e57c5c70fe'
BOXED = {960163: 400990856, **{s: 100330665 - (s - 960572) for s in range(960572, 960614)}}
PET_BASE = 499950000
BEAD_BASE = 499951000


def build(a):
    paths = w.files(a, {'etc', 'itemshop', 'list', 'stackable', 'equipment', 'string'})
    changes = {}

    def tokens(path):
        return list(struct.iter_unpack('<Bi', a.raw(paths[path])))

    def save(path, rows):
        changes[paths[path]] = b''.join(struct.pack('<Bi', *r) for r in rows)

    from functools import cache

    @cache
    def value(n):
        return (0, n) if isinstance(n, int) else (6, a.append_string(n))

    @cache
    def tag(key):
        return 3, a.append_string('[' + key + ']')

    items = w.id_map(a, paths[w.LIST])
    equipment = w.id_map(a, paths['list/equipment.lst'])
    assigned = set(items.values())
    reserved = set(items) | set(equipment)
    free = iter(p for p in sorted(paths) if p.startswith('stackable/9') and p.endswith('.stk')
                and p not in assigned and a.row(paths[p])[5] == 1)
    index = tokens(w.LIST)

    def add(item, rows):
        path = next(free)
        w.require(item not in reserved and paths[path] not in changes, (item, path))
        reserved.add(item)
        save(path, rows)
        index.extend([value(item), value(path)])

    # 原活动中的自选礼盒和子宝珠均有期限。独立出售完整成品，沿用原卡片、图标和说明。
    src = [490714355, 490714356, 490714357, 490714358, 490714359, 490714299, 490714303]
    src.extend(w.block(w.values(a, paths[items[490714387]]), 'stackable')[::2])
    w.require(len(src) == len(set(src)) and 11 <= len(src) <= 14, src)
    shop = tokens(SHOP)
    pos = shop.index((0, 2660672)) + 1
    w.require(a.string(shop[pos][1]) == '[/item list]', '成长便利标签已变动')
    beads = {}
    for n, old in enumerate(src):
        body = tokens(items[old])
        decoded = w.values(a, paths[items[old]])
        card = w.field(decoded, 'monster card id')
        w.require(card and w.field(decoded, 'stackable type') == '[enchant waste]', old)
        w.require(not any(s in decoded for s in ('[purchase limit]', '[need material]')), old)
        omit = {i+j for i, name in enumerate(decoded) if name in ('[expiration date]', '[price]', '[value]') for j in (0, 1)}
        result = [row for i, row in enumerate(body) if i not in omit]
        attach = next(i for i,(k,v) in enumerate(result) if k == 3 and a.string(v) == '[attach type]')
        result[attach+1] = value('[trade]')
        item = BEAD_BASE + n
        add(item, result + [tag('price'), value(1), tag('value'), value(0)])
        shop.insert(pos+n, value(item))
        beads[item] = (old, card)
    # 7421 是客户端 C206 和服务端共同识别的时装镶孔生成器，保留其原有目标限制。
    drill = w.values(a, paths[items[7421]])
    w.require('[price]' not in drill and '[value]' not in drill and w.block(drill, 'action type') == ['[add avatar socket]', 2]
              and value(7421) not in shop, '请复核时装开孔道具或原货架')
    save(items[7421], tokens(items[7421]) + [tag('price'), value(1), tag('value'), value(0)])
    shop.insert(pos + len(beads), value(7421))
    save(SHOP, shop)

    cash = tokens(w.SHOP)
    labels = w.values(a, paths[w.SHOP])
    start = labels.index('[creature]') + 1
    end = labels.index('[/creature]', start)
    pets, direct, keep, boxes = {}, {}, [], []
    for i in range(start, end, 9):
        sku, pet, qty, r1, r2, price, name, flag, tail = labels[i:i+9]
        if sku not in BOXED:
            w.require('战争' not in str(name), sku)
            keep.extend(cash[i:i+9])
            if 960000 <= sku < 960691:
                direct[sku] = labels[i:i+9]
            continue
        w.require(pet == BOXED[sku] and '战争' in name and price == 980, sku)
        w.require((qty, r1, r2, flag, tail) == (1, 0, 0, 0, 0) and price in (980, 2980) and sku not in pets, sku)
        original = w.values(a, paths[equipment[pet]])
        w.require(w.field(original, 'equipment type') == '[creature]' and w.field(original, 'sub type') == 0, pet)
        item = PET_BASE + sku - 960000
        # 用本版已有礼盒图标，避免购买时客户端在宠物栏直接解析成体。
        box = [tag('name'), value(name + '宠物礼盒'), tag('explain'), value('开启后，获得1只' + name + '。请预留1个宠物栏空位。'),
               tag('grade'), value(1), tag('rarity'), value(2), tag('usable job'), value('[all]'), tag('/usable job'),
               tag('attach type'), value('[trade]'), tag('minimum level'), value(1),
               tag('icon'), value('Item/stackable/cash_cn_2.img'), value(1055),
               tag('stackable type'), value('[booster selection]'), value(0), tag('move wav'), value('BONE_TOUCH'),
               tag('booster category num'), value(0), tag('booster selection num'), value(0),
               tag('booster select category'), value(0), value(0), tag('creature'), value(pet), value(1),
               tag('/creature'), tag('/booster select category'), tag('booster category name'), value('宠物'),
               tag('/booster category name'), tag('stack limit'), value(1000), tag('value'), value(0)]
        add(item, box)
        # 成体只作为开盒奖励。道具页和搜索均解析普通礼盒，原宠物行不再保留。
        boxes.extend(map(value, [sku, item, 1, 0, 0, price, '1个', 0, 0]))
        pets[sku] = (item, pet, price)
    w.require(pets.keys() == BOXED.keys() and len(direct) == 648, '宠物商品不完整')
    cash[start:end] = keep
    stop, = [i for i, (kind, v) in enumerate(cash) if kind == 3 and a.string(v) == '[/item]']
    cash[stop:stop] = boxes
    save(w.LIST, index)
    save(w.SHOP, cash)
    return changes, beads, pets, direct


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    for arg in ('source', 'key', 'profile', 'out'):
        ap.add_argument('--' + arg, type=Path, required=True)
    args = ap.parse_args()
    data = args.source.read_bytes()
    w.require(hashlib.sha256(data).hexdigest() == SOURCE and not args.out.exists(), '请核对输入版本和输出目录')
    env = restore.pvf.Client100Envelope(args.key.read_bytes(), args.profile)
    a = restore.pvf.Archive(data, env)
    changes, beads, pets, direct = build(a)
    names = restore.encoded_names(a)
    image = restore.assemble(a, changes, env, names)
    other = restore.pvf.Archive(image, env)
    restore.verify(a, other, changes, names)
    paths = w.files(other, {'etc', 'itemshop', 'list', 'stackable'})
    ids = w.id_map(other, paths[w.LIST])
    shelf = w.values(other, paths[SHOP])
    drill = w.values(other, paths[ids[7421]])
    w.require(shelf.count(7421) == 1 and w.field(drill, 'price') == 1
              and w.block(drill, 'action type') == ['[add avatar socket]', 2], '开孔校验失败')
    for item, (_, card) in beads.items():
        v = w.values(other, paths[ids[item]])
        w.require(shelf.count(item) == 1 and w.field(v, 'price') == 1 and w.field(v, 'value') == 0
                  and w.field(v, 'monster card id') == card and '[expiration date]' not in v, item)
    store = w.values(other, paths[w.SHOP])
    prev = w.values(a, paths[w.SHOP])
    unchanged = [v for row in w.groups(w.block(prev, 'creature'), 9) if row[0] not in BOXED for v in row]
    w.require(w.block(store, 'creature') == unchanged, '原直购货架有变化')
    w.require(w.block(store, 'btn control') == w.block(prev, 'btn control'), '商城按钮变化')
    offers = list(w.groups(w.block(store, 'item'), 9))
    rows = {row[0]: row for row in offers}
    w.require(len(rows) == len(offers) and not rows.keys() & direct.keys(), '商城编号冲突')
    for sku, (item, pet, price) in pets.items():
        w.require(rows[sku][1] == item and rows[sku][5] == price
                  and w.block(w.values(other, paths[ids[item]]), 'creature') == [pet, 1], sku)
    args.out.mkdir(parents=True, exist_ok=False)
    (args.out / 'Script.pvf').write_bytes(image)
    info = dict(before=SOURCE, after=hashlib.sha256(image).hexdigest(), changed=len(changes), direct=len(direct))
    (args.out / 'report.json').write_text(json.dumps(dict(**info, beads=beads, pets=pets), indent=2), encoding='utf8')
    print(info, len(beads), len(pets))


if __name__ == '__main__':
    main()
