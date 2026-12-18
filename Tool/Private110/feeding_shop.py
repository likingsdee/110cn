"""从黄金调整箱版生成积分礼袋、智智体彩和武器装扮商城的独立候选。"""
import argparse
import hashlib
import struct
from pathlib import Path

from build import restore, TICKET, TICKET_TEXT
import wardrobe as w

SOURCE = '6c162cc01288f82e445faa667f73df87e2c5a2a1b23ee6235823b3b1d5137d07'
MILEAGE = 'etc/mileageshop_chn.etc'
LEVELS = (40, 45, 60, 70, 75, 80)
ORDER = (0, 11, 7, 1, 2, 5, 8, 3, 4, 14, 6, 12, 13, 15, 9, 10, 16)
# 顺序决定商城 SKU 与新礼盒编号，已有条目不能重排。原礼盒仅提供职业、外观和图标。
STYLES = (
    (490714233, '晴空之岚'), (490713638, '次元之星'), (490713413, '夏梦水上乐园'),
    (490027151, '美味厨房'), (490034000, '乐器'), (490712261, '三觉·顿悟之境'),
    (490711127, '2019金秋二觉'), (490705413, '使徒之魂'), (490705700, '赤龙闹海'),
    (490705762, '苍龙舞空'), (490016150, '瓦尔哈拉'), (490024341, '昔日时光'),
    (490702967, '泰拉石'), (490711727, '蓝闪蝶之翼'), (490710900, '精灵咏叹调'),
    (490028708, '九霄骑士'), (490711121, '遗忘英雄传说'), (490711120, '兽人英雄'),
    (490714014, '捣蛋大王'), (490025242, '爱心玫瑰'), (490707109, '幽兰之魂'),
    (490710570, '新春·时空'), (490710488, '新春·次元'),
)


def patch(a, paths):
    changes = {}

    def tokens(path):
        return list(struct.iter_unpack('<Bi', a.raw(paths[path])))

    def save(path, pairs):
        changes[paths[path]] = b''.join(struct.pack('<Bi', *pair) for pair in pairs)

    def value(v):
        return (0, v) if isinstance(v, int) else (6, a.append_string(v))

    def tag(key):
        return (3, a.append_string('[' + key + ']'))

    mileage = tokens(MILEAGE)
    words = w.values(a, paths[MILEAGE])
    w.require(words.count(490714114) == 2, 'unexpected mileage bag offers')
    for sku, qty in [(1000383, 1), (1000384, 10)]:
        i, = [i for i, x in enumerate(words) if x == sku and words[i+1:i+5] == [490714114, qty, 0, 20*qty]]
        mileage[i+4] = value(200*qty)
    save(MILEAGE, mileage)

    ids = w.id_map(a, paths[w.LIST])
    ticket = ids[TICKET]
    body = tokens(ticket)
    words = w.values(a, paths[ticket])
    text = words.index('[explain]') + 1
    w.require(words[text] == TICKET_TEXT and 10309021 not in words, 'unexpected lottery')
    body[text] = value(TICKET_TEXT.replace('94.124%', '93.124%').replace(
        '魔刹石 1 个  1.1%', '魔刹石 1 个  1.1%\n灵魂之源 1 个  1%'))
    # 只从额外金绿柱石中移出 1 个百分点，不改保底与后续稀有奖项的区间。
    i = words.index(941240)
    w.require(words[i-1:i+3] == [10327283, 941240, 1, 10333178], 'bonus pool')
    body[i:i+2] = map(value, [931240, 1, 10309021, 10000, 1])
    save(ticket, body)

    # 新春原克隆礼盒的奖励是普通装扮，克隆成品以本服技能转换表为准。
    table = w.values(a, paths['etc/transformweaponavatar.etc'])
    groups = {table[i+2]: w.block(table[i:table.index('[/Weapon Random]', i)], 'list')
              for i, key in enumerate(table) if key == '[Weapon Random]'}
    clones = [groups[w.JOBS[job]] for job in ORDER]
    equipment = w.id_map(a, paths['list/equipment.lst'])

    def check_avatar(job, item, model):
        data = w.values(a, paths[equipment[item]])
        jobs = w.block(data, 'usable job')
        periods = [v for v in w.block(data, 'avatar type select') if isinstance(v, int)][::7]
        w.require(w.field(data, 'equipment type') == '[weapon avatar]' and
                  ('[all]' in jobs or '[' + w.JOBS[job] + ']' in jobs) and
                  1 <= model <= 4 and (model > len(periods) or periods[model-1] == 0),
                  ('weapon avatar', job, item, model))
        return data

    for job, row in zip(ORDER, clones):
        w.require(len(row) == len(LEVELS) and len(set(row)) == len(row), 'clone levels')
        for item, level in zip(row, LEVELS):
            data = check_avatar(job, item, 4)
            w.require(w.field(data, 'skill levelup group') // 100 == level
                      and w.field(data, 'rarity') == 2, ('clone', item, level))

    # 乐器、夏梦等原礼盒的枪剑士、弓箭手位置不同。按职业名重排，保留同职业的全部可选款式。
    strings = {}
    for line in a.raw(paths['string/stackable.chn.str']).decode('utf-16-le').splitlines():
        key, _, text = line.partition('>')
        strings[key.strip().lstrip('\ufeff')] = text.strip()

    def job_names(data):
        labels = w.block(data, 'booster category name')[1:]
        return [strings[v.split('::')[-1].rstrip('>')] if '::' in v else v for v in labels]

    reference = job_names(w.values(a, paths[ids[490714233]]))
    job_by_label = dict(zip(reference, ORDER, strict=True))

    def style_rows(source):
        data = w.values(a, paths[ids[source]])
        names = job_names(data)
        jobs = [job_by_label[label] for label in names]
        order = ORDER[:len(jobs)]
        w.require(len(jobs) in (16, 17) and set(jobs) == set(order), ('job list', source))
        by_job = {}
        for i, key in enumerate(data):
            if key != '[booster select category]':
                continue
            index, sub = data[i+1:i+3]
            job = jobs[index]
            section = data[i+3:data.index('[/booster select category]', i)]
            options = list(w.groups(w.block(section, 'avatar'), 4))
            w.require(sub == 0 and job not in by_job and options and
                      len({opt[0] for opt in options}) == len(options), ('category', source, job))
            for avatar, count, model, period in options:
                entry = check_avatar(job, avatar, model)
                w.require(count == 1 and period == 0 and '[skill levelup group]' not in entry,
                          ('style', source, avatar))
            by_job[job] = [options]
        return [by_job[job] for job in order]

    listing = tokens(w.LIST)
    shop = tokens(w.SHOP)
    current = w.values(a, paths[w.SHOP])
    assigned = set(ids.values())
    for offset, (original, series) in enumerate(((490714258, '稀有克隆'), *STYLES)):
        sku, item = 961001 + offset, 499921001 + offset
        path = f'stackable/93001/{93971 + offset}.stk'
        w.require(sku not in current and item not in ids and item not in equipment and path not in assigned
                  and a.row(paths[path])[5] == 1, ('reserved resource conflict', sku))
        src = w.values(a, paths[ids[original]])
        icon = src.index('[icon]')
        clone = offset == 0
        price = 2980 if clone else 980
        name = series + '武器装扮自选礼盒'
        rows = [[[[v, 1, 4, 0]] for v in row] for row in clones] if clone else style_rows(original)
        choose = any(len(options) > 1 for row in rows for options in row)
        description = ('选择职业与技能等级，获得 1 件永久稀有克隆武器装扮。可选 40、45、60、70、75、80 级。'
                       if clone else f'选择职业，获得 1 件永久{series}武器装扮。')
        if choose:
            description += '有多款时可自选其中 1 款。'
        if len(rows) < len(ORDER):
            description = '本系列不含弓箭手。' + description
        dimensions = [2, len(rows), len(LEVELS)] if clone else [1, len(rows)]
        labels = ['请选择职业', *(w.TITLES[j] for j in ORDER[:len(rows)])]
        if clone:
            labels += ['请选择技能等级', *(f'{lv}级' for _ in rows for lv in LEVELS)]
        data = [tag('name'), value(name), tag('explain'), value(description),
                tag('grade'), value(1), tag('rarity'), value(2),
                tag('usable job'), value('[all]'), tag('/usable job'),
                tag('attach type'), value('[account]'), tag('minimum level'), value(1),
                tag('icon'), value(src[icon+1]), value(src[icon+2]),
                tag('stackable type'), value('[booster selection]'), value(0),
                tag('move wav'), value('BONE_TOUCH'), tag('booster category num'), *map(value, dimensions),
                tag('booster selection num'), value(int(choose))]
        for j, row in enumerate(rows):
            for k, options in enumerate(row):
                data.extend([tag('booster select category'), value(j), value(k), tag('avatar'),
                             *(value(v) for option in options for v in option),
                             tag('/avatar'), tag('/booster select category')])
        data.extend([tag('booster category name'), *map(value, labels), tag('/booster category name'),
                     tag('stack limit'), value(1)])
        save(path, data)
        listing.extend([value(item), value(path)])
        for section, extra in [('item', [sku, item, 1, 0, 0, price, '1个', 0, 0]),
                               ('btn control', [sku, 0, 1, 0]), ('gift disallowance', [sku])]:
            end, = [i for i, (kind, off) in enumerate(shop) if kind == 3 and a.string(off) == '[/' + section + ']']
            shop[end:end] = map(value, extra)
    save(w.LIST, listing)
    save(w.SHOP, shop)
    return changes


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for key in ('source', 'key', 'profile', 'out'):
        parser.add_argument('--' + key, type=Path, required=True)
    args = parser.parse_args()
    data = args.source.read_bytes()
    w.require(hashlib.sha256(data).hexdigest() == SOURCE, 'unexpected PVF')
    env = restore.pvf.Client100Envelope(args.key.read_bytes(), args.profile)
    a = restore.pvf.Archive(data, env)
    paths = w.files(a, {'list', 'stackable', 'etc', 'equipment', 'string'})
    changes = patch(a, paths)
    names = restore.encoded_names(a)
    image = restore.assemble(a, changes, env, names)
    result = restore.pvf.Archive(image, env)
    restore.verify(a, result, changes, names)
    w.require(len(changes) == 5 + len(STYLES), 'unexpected edit count')
    args.out.mkdir(parents=True, exist_ok=False)
    (args.out / 'Script.pvf').write_bytes(image)
    print('verified', len(changes), hashlib.sha256(image).hexdigest())


if __name__ == '__main__':
    main()
