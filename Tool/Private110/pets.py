"""在个人传送版上新增宠物货架和智智体彩组合奖。95 的商城词元导出只用于参考价格。"""
import argparse
from collections import Counter
import hashlib
import json
from pathlib import Path
import re
import struct

from build import restore, TICKET, TICKET_TEXT
import wardrobe as w

SOURCE = 'fb45f8cb9cb8477e5a93b967a9d898880076493b0082e4ee836446493393654e'
FIRST = 960000


def products(archive, paths, reference):
    prices = {row[6].strip(): row[5] for row in w.groups(w.block(reference, 'creature'), 9)
              if row[0] >= 957300 and row[5] in (980, 2980)}
    w.require(set(prices.values()) == {980, 2980}, 'unexpected reference prices')
    names = {}
    for line in archive.raw(paths['string/equipment.chn.str']).decode('utf-16-le').splitlines():
        key, _, value = line.partition('>')
        names[key.strip()] = value.strip()
    species = w.id_map(archive, paths['list/creature.lst'])
    items = w.id_map(archive, paths['list/equipment.lst'])
    shop = w.values(archive, paths[w.SHOP])
    existing = set()
    for _, item, *_ in w.groups(w.block(shop, 'creature'), 9):
        if item in items and items[item] in paths:
            existing.add(w.field(w.values(archive, paths[items[item]]), 'output index'))
    selected, excluded = {}, []
    # 同名优先保留本版较新的常驻款。只接受客户端已登记的成品及对应物种。
    for item, path in sorted(items.items(), reverse=True):
        if 'creature' not in path or path not in paths:
            continue
        data = w.values(archive, paths[path])
        if w.field(data, 'equipment type') != '[creature]' or w.field(data, 'sub type') != 0:
            continue
        key = str(w.field(data, 'name')).split('::')[-1].rstrip('>')
        name = names.get(key, '').strip()
        kind = w.field(data, 'creature species')
        if item in existing:
            reason = '原有宠物蛋'
        elif species.get(kind) not in paths or not archive.raw(paths[species[kind]]) or not w.field(data, 'icon'):
            reason = '资源缺失'
        elif not re.search('[一-龥]', name) or re.search(r'测试|暂定|确认|到期|删除|期限|体验|[0-9]+天|租赁|专用|不可用|小时|[<>\x60\r\n]', name):
            reason = '名称或期限'
        elif any(data.count(tag) > 1 for tag in ('[attach type]', '[usable job]', '[minimum level]')):
            reason = '重复声明'
        elif (w.field(data, 'attach type') != '[trade]' or w.field(data, 'minimum level', 1) != 1
              or any(isinstance(x, str) and re.search(r'^\[.*(expir|usable period|required skill|required job skill|package|contract)', x) for x in data)):
            reason = '特殊限制'
        elif name in selected:
            reason = '重名'
        else:
            selected[name] = (item, prices.get(name, 980))
            continue
        excluded.append([item, name, reason])
    rows = [[FIRST + i, item, 1, 0, 0, price, name, 0, 0]
            for i, (name, (item, price)) in enumerate(selected.items())]
    w.require(0 < len(rows) <= 2000 and not {r[0] for r in rows}.intersection(shop), 'reserved SKU conflict')
    return rows, excluded


def patch(a, paths, rows):
    def tokens(index):
        return list(struct.iter_unpack('<Bi', a.raw(index)))

    def encode(pairs):
        return b''.join(struct.pack('<Bi', *pair) for pair in pairs)

    shop = paths[w.SHOP]
    body = tokens(shop)
    for section, extra in [('creature', rows), ('btn control', [[row[0], 0, 1, 0] for row in rows])]:
        end, = [j for j, (k, v) in enumerate(body) if k == 3 and a.string(v) == '[/' + section + ']']
        body[end:end] = [(0, x) if isinstance(x, int) else (6, a.append_string(x)) for r in extra for x in r]
    ticket = paths[w.id_map(a, paths[w.LIST])[TICKET]]
    values = w.values(a, ticket)
    prize, = [j for j, v in enumerate(values) if v == 10342931 and values[j:j+3] == [10342931, 600, 20]]
    text = values.index('[explain]') + 1
    w.require('清澈的迷雾晶体 (3锁定) 20 个' in values[text], 'unexpected ticket')
    updated = tokens(ticket)
    updated[text] = (6, a.append_string(TICKET_TEXT))
    updated[prize+2] = (0, 5)
    return {shop: encode(body), ticket: encode(updated)}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for arg in ('source', 'reference', 'key', 'profile', 'out'):
        parser.add_argument('--' + arg, type=Path, required=True)
    args = parser.parse_args()
    data = args.source.read_bytes()
    w.require(hashlib.sha256(data).hexdigest() == SOURCE, 'unexpected PVF')
    env = restore.pvf.Client100Envelope(args.key.read_bytes(), args.profile)
    a = restore.pvf.Archive(data, env)
    paths = w.files(a, {'list', 'equipment', 'creature', 'stackable', 'string', 'etc'})
    rows, excluded = products(a, paths, json.loads(args.reference.read_text(encoding='utf-8-sig')))
    changes = patch(a, paths, rows)
    names = restore.encoded_names(a)
    image = restore.assemble(a, changes, env, names)
    result = restore.pvf.Archive(image, env)
    restore.verify(a, result, changes, names)
    check = list(w.groups(w.block(w.values(result, paths[w.SHOP]), 'creature'), 9))
    w.require(check[-len(rows):] == rows, 'pet round-trip')
    info = dict(before=SOURCE, after=hashlib.sha256(image).hexdigest(), prices=Counter(r[5] for r in rows),
                reasons=Counter(r[2] for r in excluded))
    args.out.mkdir(parents=True, exist_ok=False)
    (args.out / 'Script.pvf').write_bytes(image)
    (args.out / 'pets.json').write_text(json.dumps(dict(**info, products=rows, excluded=excluded),
                                                   ensure_ascii=False, indent=2), encoding='utf-8')
    print(json.dumps(info, ensure_ascii=False))


if __name__ == '__main__':
    main()
