"""给 110CN 赛丽亚新增常驻徽章交换页。只生成副本，不修改源文件。"""
import argparse
import hashlib
import struct
from functools import cache
from pathlib import Path

from build import SHOP, restore
import wardrobe as w

SOURCE = '6bb1d7511e6f4ccc4b18d2ee8cfcab1cf688012ca49f5cb6b4791a1747f610e7'
STONE = 3341
TITLE = '徽章'
# 新商品 ID、账号绑定自选盒模板、魔刹石单价。独立 ID 避免覆盖活动来源的限购和期限。
OFFERS = ((499952001, 490034071, 20), (499952002, 490714161, 10), (499952003, 490714160, 2))


def build(a):
    paths = w.files(a, {'itemshop', 'list', 'stackable', 'equipment'})
    items = w.id_map(a, paths[w.LIST])
    reserved = set(items) | set(w.id_map(a, paths['list/equipment.lst']))
    assigned = set(items.values())
    free = iter(p for p in sorted(paths) if p.startswith('stackable/9') and p.endswith('.stk')
                and p not in assigned and a.row(paths[p])[5] == 1)
    changes = {}

    def tokens(p):
        return list(struct.iter_unpack('<Bi', a.raw(paths[p])))

    def save(p, rows):
        changes[paths[p]] = b''.join(struct.pack('<Bi', *row) for row in rows)

    @cache
    def text(s):
        return 6, a.append_string(s)

    @cache
    def tag(s):
        return 3, a.append_string('[' + s + ']')

    index = tokens(w.LIST)
    page = w.values(a, paths[SHOP])
    w.require(TITLE not in page and page.count('[/sell info]') == 1, '徽章货架已存在或商店格式变化')
    w.require(w.field(w.values(a, paths[items[STONE]]), 'stackable type') == '[material]', '魔刹石模板不符')
    for sku, base, price in OFFERS:
        w.require(sku not in reserved and sku not in page, sku)
        reserved.add(sku)
        original = w.values(a, paths[items[base]])
        w.require(w.field(original, 'stackable type') == '[booster selection]'
                  and w.field(original, 'attach type') == '[account]'
                  and w.field(original, 'booster selection num') == 1
                  and original.count('[expiration date]') == 1
                  and not set(original).intersection({'[need material]', '[price]', '[value]', '[purchase limit]',
                                                     '[usable period]', '[stack limit]'}), base)
        rows = tokens(items[base])
        if '[item category]' in original:
            pos = original.index('[item category]')
            w.require(original[pos:] == ['[item category]', 'event', '[/item category]'], base)
            del rows[pos:]
        pos = original.index('[expiration date]')
        del rows[pos:pos+2]
        rows.extend([tag('stack limit'), (0, 1000), tag('value'), (0, 0),
                     tag('need material'), (0, STONE), (0, price), tag('/need material')])
        path = next(free)
        save(path, rows)
        index.extend([(0, sku), text(path)])
    save(w.LIST, index)
    shop = tokens(SHOP)
    pos = page.index('[/sell info]')
    shop[pos:pos] = [tag('tab'), text(TITLE), tag('item list'), *((0, sku) for sku, _, _ in OFFERS),
                     tag('/item list'), tag('/tab')]
    save(SHOP, shop)
    return changes


def check(original, output):
    paths = w.files(output, {'list', 'stackable', 'itemshop'})
    items = w.id_map(output, paths[w.LIST])
    shop = w.values(output, paths[SHOP])
    old = w.values(original, paths[SHOP])
    pos = old.index('[/sell info]')
    tab = ['[tab]', TITLE, '[item list]', *(sku for sku, _, _ in OFFERS), '[/item list]', '[/tab]']
    w.require(shop == old[:pos] + tab + old[pos:], '其他货架发生变化')
    for sku, base, price in OFFERS:
        box = w.values(output, paths[items[sku]])
        source = w.values(original, paths[items[base]])
        w.require(w.block(box, 'need material') == [STONE, price] and box.count('[need material]') == 1
                  and not set(box).intersection({'[price]', '[expiration date]', '[purchase limit]'})
                  and w.field(box, 'value') == 0 and w.field(box, 'stack limit') == 1000, sku)
        start, end = '[booster category num]', '[/action usable place]'
        w.require(box[box.index(start):box.index(end)+1] == source[source.index(start):source.index(end)+1], sku)


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    for key in ('source', 'key', 'profile', 'out'):
        ap.add_argument('--' + key, required=True, type=Path)
    args = ap.parse_args()
    data = args.source.read_bytes()
    w.require(hashlib.sha256(data).hexdigest() == SOURCE and not args.out.exists(), '核对输入版本和输出目录')
    env = restore.pvf.Client100Envelope(args.key.read_bytes(), args.profile)
    original = restore.pvf.Archive(data, env)
    changes = build(original)
    names = restore.encoded_names(original)
    image = restore.assemble(original, changes, env, names)
    output = restore.pvf.Archive(image, env)
    restore.verify(original, output, changes, names)
    check(original, output)
    args.out.mkdir(parents=True, exist_ok=False)
    (args.out / 'Script.pvf').write_bytes(image)
    print('verified', len(changes), hashlib.sha256(image).hexdigest())


if __name__ == '__main__':
    main()
