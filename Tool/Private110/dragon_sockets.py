"""赛丽亚龙袍补孔券与带孔新手礼盒。只输出到新目录，不覆盖输入。"""
import argparse
import hashlib
import json
import struct
from pathlib import Path

from build import SHOP, restore
import wardrobe as w

TICKET = 499951100
GIFT = 490029275
STARTER = 499911006
NAME = '神器装扮补孔券'
TEXT = ('在城镇使用， 为装扮背包中未上锁且尚无徽章孔的神器装扮补齐原有孔位。'
        '一次处理全部符合条件的8个常规部位， 不处理穿戴中、皮肤、光环和武器装扮。'
        '已有孔位和徽章不变。没有符合条件的装扮时不消耗。')


def with_sockets(a, paths, items, equipment):
    old = w.values(a, paths[items[GIFT]])
    result = list(struct.iter_unpack('<Bi', a.raw(paths[items[GIFT]])))
    starts = [i for i, x in enumerate(old) if x == '[avatar]']
    w.require(len(starts) == 17, '职业数已变化')
    models = {}
    for start in starts:
        end = old.index('[/avatar]', start + 1)
        w.require(end - start == 33, '装扮套装数量已变化')
        parts = set()
        for i in range(start + 1, end, 4):
            item = old[i]
            w.require(old[i+1:i+4] == [1, 3, 0] and result[i+2] == (0, 3), item)
            resource = w.values(a, paths[equipment[item]])
            slot = w.field(resource, 'equipment type')
            data = w.block(resource, 'avatar type select')
            sockets = 3 if slot in ('[coat avatar]', '[pants avatar]') else 2
            w.require(w.field(resource, 'grade') == 4 and w.field(resource, 'rarity') == 3
                      and len(data) == 28 + sockets and data[20] == 0 and data[21] == 0
                      and data[27] == sockets and all(str(x).endswith(' socket]') for x in data[28:]), item)
            parts.add(slot)
            result[i+2] = (0, 4)
            models[item] = data[28:]
        w.require(parts == {f'[{x} avatar]' for x in ('hat','hair','face','breast','coat','waist','pants','shoes')}, parts)
    w.require(len(models) == 120, '请核对黑暗武士和缔造者共用的装扮模板')
    return result, models


def build(a):
    paths = w.files(a, {'list','stackable','equipment','itemshop','etc'})
    items = w.id_map(a, paths[w.LIST])
    equipment = w.id_map(a, paths['list/equipment.lst'])
    w.require(TICKET not in items and TICKET not in equipment and GIFT in w.values(a, paths[items[STARTER]]),
              '请核对新手礼盒和券编号')
    existing = set(items.values())
    path = next(p for p in sorted(paths) if p.startswith('stackable/9') and p.endswith('.stk')
                and p not in existing and a.row(paths[p])[5] == 1)
    def val(x):
        return (0, x) if isinstance(x, int) else (6, a.append_string(x))

    def tag(x):
        return 3, a.append_string('['+x+']')

    def rows(p):
        return list(struct.iter_unpack('<Bi', a.raw(paths[p])))

    shop = rows(SHOP)
    w.require(shop.count(val(7421)) == 1 and val(TICKET) not in shop, '原镶孔生成器货架不匹配')
    shop.insert(shop.index(val(7421))+1, val(TICKET))
    ticket = [tag('name'), val(NAME), tag('explain'), val(TEXT), tag('grade'), val(1), tag('rarity'), val(2),
              tag('usable job'), val('[all]'), tag('/usable job'), tag('attach type'), val('[free]'),
              tag('minimum level'), val(1), tag('weight'), val(1), tag('icon'), val('Item/stackable/consumption.img'),
              val(313), tag('stackable type'), val('[waste]'), val(0), tag('move wav'), val('BONE_TOUCH'),
              tag('stack limit'), val(10), tag('price'), val(1), tag('value'), val(0)]
    gift, models = with_sockets(a, paths, items, equipment)
    updates = {path:ticket, w.LIST:rows(w.LIST)+[val(TICKET),val(path)], SHOP:shop, items[GIFT]:gift}
    changes = {paths[p]:b''.join(struct.pack('<Bi', *r) for r in tokens) for p,tokens in updates.items()}
    return changes, models


def delist(a):
    # Keep the item template for outstanding tickets. Only remove the NPC shop row.
    paths = w.files(a, {'list', 'stackable', 'equipment', 'itemshop', 'etc'})
    items = w.id_map(a, paths[w.LIST])
    equipment = w.id_map(a, paths['list/equipment.lst'])
    w.require(w.field(w.values(a, paths[items[TICKET]]), 'name') == NAME, '补孔券编号不匹配')
    shop = w.values(a, paths[SHOP])
    w.require(shop.count(TICKET) == shop.count(7421) == 1 and shop.index(TICKET) == shop.index(7421) + 1,
              '补孔券所在货架已变化')
    pos = shop.index(TICKET) * 5
    raw = a.raw(paths[SHOP])
    w.require(raw[pos:pos+5] == struct.pack('<Bi', 0, TICKET), '补孔券格式不匹配')
    gift = w.values(a, paths[items[GIFT]])
    w.require(GIFT in w.values(a, paths[items[STARTER]]) and gift.count('[avatar]') == 17, '透明龙袍礼盒已变化')
    models = {}
    slots = ('hat', 'hair', 'face', 'coat', 'pants', 'shoes', 'breast', 'waist')
    for start in (i for i, v in enumerate(gift) if v == '[avatar]'):
        w.require(gift.index('[/avatar]', start+1) == start+33, '套装数量不匹配')
        used = set()
        for i in range(start+1, start+33, 4):
            item = gift[i]
            idx = paths[equipment[item]]
            resource = w.values(a, idx)
            part = slots.index(w.field(resource, 'equipment type')[1:-8])
            data = w.block(resource, 'avatar type select')
            n = 3 if part in (3, 4) else 2
            w.require(gift[i+1:i+4] == [1,4,0] and w.field(resource, 'grade') == 4
                      and w.field(resource, 'rarity') == 3 and len(data) == 28+n
                      and data[27] == n and data[20:22] == [0,0], item)
            labels = {'[A socket]':1, '[B socket]':2, '[C socket]':4, '[D socket]':8, '[S socket]':16}
            layout = b''.join(struct.pack('<Hi', labels[x], -1) for x in data[28:]).ljust(30, b'\0')
            models[item] = dict(slot=part, resource=hashlib.sha256(a.raw(idx)).hexdigest().upper(),
                                sockets=list(layout))
            used.add(part)
        w.require(len(used) == 8, '套装部位重复')
    w.require(len(models) == 120, '装扮模板数量已变化')
    return {paths[SHOP]:raw[:pos] + raw[pos+5:]}, models


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ('source','key','profile','out'):
        parser.add_argument('--'+name, type=Path, required=True)
    parser.add_argument('--delist', action='store_true', help='仅从货架移除补孔券，保留券定义和带孔礼盒')
    args = parser.parse_args()
    w.require(not args.out.exists(), '输出目录已存在')
    data = args.source.read_bytes()
    env = restore.pvf.Client100Envelope(args.key.read_bytes(), args.profile)
    a = restore.pvf.Archive(data, env)
    changes, models = delist(a) if args.delist else build(a)
    names = restore.encoded_names(a)
    image = restore.assemble(a, changes, env, names)
    other = restore.pvf.Archive(image, env)
    restore.verify(a, other, changes, names)
    paths = w.files(other, {'list','stackable','itemshop','etc'})
    items = w.id_map(other, paths[w.LIST])
    v = w.values(other, paths[items[TICKET]])
    shop = w.values(other, paths[SHOP])
    gift = w.values(other, paths[items[GIFT]])
    if args.delist:
        original = w.values(a, w.files(a, {'itemshop', 'etc'})[SHOP])
        w.require(shop == [x for x in original if x != TICKET], '下架回读失败')
    else:
        w.require(shop.count(TICKET) == 1 and shop[shop.index(TICKET)-1] == 7421, '上架回读失败')
    w.require(w.field(v,'name') == NAME
              and w.field(v,'price') == 1 and w.field(v,'value') == 0 and w.field(v,'stackable type') == '[waste]'
              and sum(k in models for k in gift) == 136
              and all(gift[i+1:i+4] == [1,4,0] for i,k in enumerate(gift) if k in models), '候选回读失败')
    report = dict(before=hashlib.sha256(data).hexdigest(), after=hashlib.sha256(image).hexdigest(),
                  ticket=TICKET, changed=len(changes), models=models)
    args.out.mkdir(parents=True)
    (args.out/'Script.pvf').write_bytes(image)
    (args.out/'report.json').write_text(json.dumps(report, indent=2), encoding='utf8')
    print(report['after'],len(models))


if __name__ == '__main__':
    main()
