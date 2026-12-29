"""从斗萝正式版构建团本材料自选礼盒及 1 换 10 商店，原编号同步升级历史礼盒。"""
import argparse
from functools import lru_cache
import hashlib
import json
from pathlib import Path
import struct

from build import restore
import wardrobe as w
from wardrobe import require
from solo_mist import encode, pack
from raid_stones import OFFERS, STONE

SOURCE = 'c873ee1e816584b7ddb818ad9d43f95f593ceb9d92188f10fc39c7b4fb7efb80'
SELECTOR, RATE = 499911253, 10
CHOICES = (10334653, 40, 10338508, 30, 10336285, 38)
NAME = '攻坚战·融合之路材料自选礼盒'
DESCRIPTION = ('开启后，可以从以下账号绑定材料中选择一种获得。\n'
               '融合的四方龙息 40个\n耀眼的记忆碎片 30个\n燃烧的爆龙王印章 38个')


def build(args):
    require(not args.out.exists() and args.out.resolve() not in (args.source.resolve(), args.key.resolve()),
            '请指定全新输出目录')
    source = args.source.read_bytes()
    require(hashlib.sha256(source).hexdigest() == SOURCE, '当前脚本仅适用于 C873EE1E 斗萝正式版')
    env = restore.pvf.Client100Envelope(args.key.read_bytes(), args.profile)
    a = restore.pvf.Archive(source, env)
    del source
    a.string = lru_cache(150000)(a.string)
    paths = w.files(a, {'list', 'stackable', 'itemshop'})
    index = paths[w.LIST]
    items = w.id_map(a, index)
    shops = w.id_map(a, paths['list/itemshop.lst'])
    reserved = set(items) | set(w.id_map(a, paths['list/equipment.lst']))
    changes = {index: a.raw(index)}

    slot = 'stackable/92001/92029.stk'
    require(SELECTOR not in reserved and slot in paths and slot not in items.values()
            and a.row(paths[slot])[5] == 1, (SELECTOR, slot))
    changes[index] += pack(encode(a, [SELECTOR, (slot,)]))
    for item in CHOICES[::2]:
        require(w.field(w.values(a, paths[items[item]]), 'attach type') == '[account]', item)
    # 本服已验证的一页式材料选择框。无购买限制、到期时间、额外费用或分解产物。
    changes[paths[slot]] = pack(encode(a, [
        'name', (NAME,), 'explain', (DESCRIPTION,), 'grade', 1, 'rarity', 4,
        'usable job', ('[all]',), '/usable job', 'attach type', ('[account]',), 'minimum level', 1,
        'icon', ('Item/stackable/consumption_2.img',), 334, 'stackable type', ('[booster selection]',), 0,
        'move wav', ('BONE_TOUCH',), 'value', 0, 'booster category num', 0, 'booster selection num', 1,
        'booster select category', 0, 0, 'stackable', *CHOICES, '/stackable', '/booster select category',
        'action usable place', ('[seria room]',), ('[village]',), '/action usable place'
    ]))
    offers = []
    for shop, currency, label, box, oldpath in OFFERS:
        require(items[box] == oldpath, box)
        oldidx = paths[oldpath]
        v = w.values(a, oldidx)
        require(w.block(v, 'need material') == [currency, 1] and w.block(v, 'etc') == [1, STONE, 1000, 5], box)
        tokens = list(struct.iter_unpack('<Bi', a.raw(oldidx)))
        tokens[v.index('[name]') + 1] = (6, a.append_string(f'魔刹石礼盒 ({RATE}个)'))
        tokens[v.index('[explain]') + 1] = (6, a.append_string(
            f'消耗1个{label}兑换。开启后获得{RATE}个魔刹石，可出售给NPC获得{RATE * 100}万金币。'))
        tokens[v.index('[etc]') + 4] = (0, RATE)
        changes[oldidx] = pack(tokens)
        entries = w.values(a, paths[shops[shop]])
        require(entries.count(box) == 1 and entries[entries.index(box)-1] == currency, shop)
        offers.append((shop, currency, box))
    require(len(changes) == 4, '仅允许更新物品索引、融合自选礼盒和两个原魔刹石礼盒')
    names = restore.encoded_names(a)
    image = restore.assemble(a, changes, env, names)
    result = restore.pvf.Archive(image, env)
    restore.verify(a, result, changes, names)
    new = w.id_map(result, index)
    require(len(new) == len(items) + 1 and items.items() <= new.items(), '原物品索引必须保留')
    selector = w.values(result, paths[new[SELECTOR]])
    require(w.field(selector, 'attach type') == '[account]' and w.field(selector, 'name') == NAME
            and w.field(selector, 'booster selection num') == 1 and w.block(selector, 'stackable') == list(CHOICES),
            '融合材料自选内容不匹配')
    for shop, currency, box in offers:
        offer = w.values(result, paths[new[box]])
        page = paths[shops[shop]]
        require(w.values(result, page) == w.values(a, page)
                and w.field(offer, 'name') == f'魔刹石礼盒 ({RATE}个)' and w.field(offer, 'attach type') == '[account]'
                and w.block(offer, 'need material') == [currency, 1] and w.block(offer, 'etc') == [1, STONE, 1000, RATE], (shop, box))
    report = dict(sourceSHA256=SOURCE, sha256=hashlib.sha256(image).hexdigest(),
                  files=sorted(k for k, idx in paths.items() if idx in changes),
                  offers=offers, reward=[STONE, RATE], selector=SELECTOR, choices=CHOICES)
    args.out.mkdir(parents=True, exist_ok=False)
    (args.out / 'Script.pvf').write_bytes(image)
    (args.out / 'report.json').write_text(json.dumps(report, indent=2, ensure_ascii=False) + '\n', encoding='utf-8')
    print('verified', len(changes), report['sha256'])


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    for opt in ('source', 'key', 'profile', 'out'):
        parser.add_argument('--' + opt, type=Path, required=True)
    build(parser.parse_args())
