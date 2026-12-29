"""在本服稀有克隆武器礼盒旁增加永久稀有克隆皮肤自选礼盒。"""
import argparse
from hashlib import sha256
from pathlib import Path
import struct

from build import restore
from feeding_shop import LEVELS, ORDER
import wardrobe as w

ID, SKU, PRICE = 499921025, 961025, 2980
PATH = 'stackable/93001/93995.stk'
TABLE = 'etc/transformskinavatar.etc'


def patch(a, paths):
    def vals(path):
        return w.values(a, paths[path])

    def tokens(path):
        return list(struct.iter_unpack('<Bi', a.raw(paths[path])))

    def encode(seq):
        return b''.join(struct.pack('<Bi', *pair) for pair in seq)

    def val(x):
        return (0, x) if isinstance(x, int) else (6, a.append_string(x))

    ids = w.id_map(a, paths[w.LIST])
    equ = w.id_map(a, paths['list/equipment.lst'])
    w.require(ID not in ids and ID not in equ and PATH not in ids.values()
              and a.row(paths[PATH])[5] == 1 and SKU not in vals(w.SHOP), '商品或资源已占用')
    table = vals(TABLE)
    rows = {table[i+2]: w.block(table[i:table.index('[/Skin Select]', i)], 'list')[::2]
            for i, word in enumerate(table) if word == '[Skin Select]'}
    w.require(set(rows) == set(w.JOBS) and all(len(v) == len(LEVELS) for v in rows.values()), '皮肤职业表变化')
    # 复用本服武器礼盒的职业、等级选择结构，奖励全部来自皮肤变换表。
    source = ids[499921001]
    words = vals(source)
    box = tokens(source)
    labels = ['请选择职业', *(w.TITLES[j] for j in ORDER),
              '请选择技能等级', *(f'{lv}级' for _ in ORDER for lv in LEVELS)]
    w.require(w.block(words, 'booster category name') == labels and
              w.field(words, 'booster selection num') == 0 and
              w.field(words, 'name') == '稀有克隆武器装扮自选礼盒', '自选礼盒结构变化')
    box[words.index('[name]')+1] = val('稀有克隆皮肤装扮自选礼盒')
    box[words.index('[explain]')+1] = val('选择职业与技能等级，获得 1 件永久稀有克隆皮肤装扮。可选 40、45、60、70、75、80 级。')
    skin = vals(ids[490714341])
    i = skin.index('[icon]')
    j = words.index('[icon]')
    box[j+1:j+3] = tokens(ids[490714341])[i+1:i+3]
    seen = set()
    for i, key in enumerate(words):
        if key != '[booster select category]':
            continue
        j, k = words[i+1:i+3]
        w.require((j, k) not in seen and words[i+3] == '[avatar]' and
                  words[i+5:i+10] == [1, 4, 0, '[/avatar]', '[/booster select category]'], '奖励结构变化')
        job = w.JOBS[ORDER[j]]
        item = rows[job][k]
        data = vals(equ[item])
        w.require(w.field(data, 'equipment type') == '[skin avatar]' and
                  '[' + job + ']' in w.block(data, 'usable job') and
                  w.field(data, 'rarity') == 2 and w.field(data, 'skill levelup group') // 100 == LEVELS[k] and
                  w.field(data, 'avatar emblem socket num') == 2 and
                  w.block(data, 'avatar type select')[21:28] == [0, 0, 0, 4400, 0, 0, 2],
                  ('皮肤职业、等级、孔位或永久款式不匹配', job, item))
        box[i+4] = val(item)
        seen.add((j, k))
    w.require(len(seen) == len(ORDER)*len(LEVELS), '自选组合数量异常')
    shop = tokens(w.SHOP)
    for section, extra in [('item', [SKU, ID, 1, 0, 0, PRICE, '1个', 0, 0]),
                           ('btn control', [SKU, 0, 1, 0]), ('gift disallowance', [SKU])]:
        end, = [i for i, (kind, off) in enumerate(shop)
                if kind == 3 and a.string(off) == '[/' + section + ']']
        shop[end:end] = map(val, extra)
    return {paths[PATH]: encode(box), paths[w.LIST]: encode(tokens(w.LIST) + [val(ID), val(PATH)]),
            paths[w.SHOP]: encode(shop)}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for key in ('source', 'key', 'profile', 'out'):
        parser.add_argument('--' + key, type=Path, required=True)
    args = parser.parse_args()
    w.require(not args.out.exists(), '输出目录已存在')
    env = restore.pvf.Client100Envelope(args.key.read_bytes(), args.profile)
    a = restore.pvf.Archive(args.source.read_bytes(), env)
    paths = w.files(a, {'etc', 'list', 'stackable', 'equipment'})
    changes = patch(a, paths)
    names = restore.encoded_names(a)
    image = restore.assemble(a, changes, env, names)
    result = restore.pvf.Archive(image, env)
    restore.verify(a, result, changes, names)
    w.require(w.id_map(result, paths[w.LIST])[ID] == PATH, '索引异常')
    w.require(w.values(result, paths[w.SHOP]).count(SKU) == 3, '货架异常')
    args.out.mkdir(parents=True)
    (args.out / 'Script.pvf').write_bytes(image)
    print('verified', ID, SKU, PRICE, len(ORDER)*len(LEVELS), sha256(image).hexdigest())


if __name__ == '__main__':
    main()
