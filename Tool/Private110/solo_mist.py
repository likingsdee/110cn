"""110CN 单人辅助职业刷图与星辰百变部件自选兑换。构建独立 PVF，不替换运行中的文件。"""
import argparse
from collections import Counter
from functools import lru_cache
import hashlib
import json
from pathlib import Path
import struct

from build import restore
import wardrobe as w
from wardrobe import require

SOURCE = '7d2d342278a44f7a87b8cd0e07897cadc48c6f052de9be631df1092b66fafa3c'
ROLES = {'priest': 1, 'at priest': 1, 'mage': 5, 'archer': 1}
WEAPONS = tuple(f'equipment/character/{job}/weapon/' for job in ('priest', 'mage', 'archer'))
RANGE, PROC, DAMAGE, COOLDOWN = 44037, 109083078, 50, 2000
SHOPS = (100000712, 100000694)
JAR, MATERIAL, PRICE, TEMPLATE = 10353041, 10344903, 20, 10343902
BOX, SLOT = 499911250, 'stackable/92001/92150.stk'
TITLE = '星辰百变装备兑换券自选礼盒'
EXPLAIN = '选择部位后，可从5个系列中自选1张星辰百变装备兑换券。\n兑换礼盒消耗20个星辰百变部件，开启时无需额外材料。'
PARTS, SERIES = 11, 5


def pack(tokens):
    return b''.join(struct.pack('<Bi', *pair) for pair in tokens)


def encode(a, seq):
    # 标签和带方括号的字符串在二进制里类型不同，字符串值显式传入元组。
    for value in seq:
        if isinstance(value, int):
            yield 0, value
        elif isinstance(value, tuple):
            yield 6, a.append_string(value[0])
        else:
            yield 3, a.append_string('[' + value + ']')


def weapon_roles(seq):
    if w.field(seq, 'equipment type') != '[weapon]':
        return ()
    jobs = w.block(seq, 'usable job')
    return tuple(job for job in ROLES if f'[{job}]' in jobs)


def effects(job):
    # 三条规则独立判定，不能用上次轮询产生的状态决定本次攻击是否触发。
    guard = ['module', ('[dungeon]',), '/module', 'character', (job,), ROLES[job], -1,
             'buff character', ('yes',), 'party count', ('=',), 1]
    myself = ['target', ('myself',), -1]
    # 原版 buffer_1_1 的技攻和 R_50287 的范围。只续短期效果，不移除其他词条的同号状态。
    yield ['if', 'time', 500, 1, 0, *guard, '/if', 'then', *myself, 'equipment duration', 500,
           'stat by condition', ('skill attack bonus rate',), ('%',), DAMAGE, '/then']
    yield ['if', 'time', 250, 1, 0, *guard, 'not my appendage', RANGE, '/if', 'then', *myself,
           'equipment duration', 1000, 'temporary type buff', 'appendage', RANGE, '/then']
    # 自然系列 P_91 的命中点范围攻击。独立内置冷却，不占用原套装的分组冷却。
    yield ['if', 'attack success', 1, *guard, 'cooltime', COOLDOWN, '/if', 'then',
           'target', ('enemy',), -1, 'probability', 100, 'passive object', PROC,
           0, 0, 0, 0, 0, (' ',), '/passive object', '/then']


def add_solo(a, paths, equipment, changes):
    cache = {}
    counts = Counter()
    for path in sorted(set(equipment.values())):
        if not path.startswith(WEAPONS) or path not in paths:
            continue
        idx = paths[path]
        seq = w.values(a, idx)
        jobs = weapon_roles(seq)
        if not jobs:
            continue
        require(idx not in changes and a.row(idx)[5] == 1, path)
        if jobs not in cache:
            rules = [token for job in jobs for rule in effects(job) for token in rule]
            cache[jobs] = pack(encode(a, ['buff option', *rules, '/buff option']))
        # 原版武器可有多个独立的 buff option。插在第一个前，兼容原脚本末尾的未闭合空标签。
        pos = seq.index('[buff option]') if '[buff option]' in seq else len(seq)
        pos *= 5
        raw = a.raw(idx)
        changes[idx] = raw[:pos] + cache[jobs] + raw[pos:]
        counts.update(jobs)
    require(len(changes) == 9333 and set(counts) == set(ROLES), ('weapon coverage', len(changes), counts))
    return dict(counts)


def ticket_grid(jar):
    require(w.block(jar, 'need material') == [MATERIAL, 2], '原罐子价格不符')
    rows = list(w.groups(w.block(jar, 'int data'), 3))
    pool = [row[0] for row in rows]
    require(pool == list(range(490033220, 490033220 + PARTS * SERIES))
            and all(row[1:] == [1000, 1] for row in rows), '原罐子奖池或顺序不符')
    return [pool[n::PARTS] for n in range(PARTS)]


def selector(a, original, grid):
    # 沿用现有全身自选盒的分类坐标、图标、账号绑定和本地化部位名称。
    rows = list(struct.iter_unpack('<Bi', original))
    tags = [a.string(n) if kind == 3 else None for kind, n in rows]
    require(tags.count('[booster select category]') == tags.count('[equipment]') == PARTS
            and '[need material]' not in tags, '部位模板已变化')
    for key, value in (('[name]', TITLE), ('[explain]', EXPLAIN)):
        rows[tags.index(key)+1] = (6, a.append_string(value))
    cursor = 0
    for n, choices in enumerate(grid):
        start = tags.index('[equipment]', cursor)
        cursor = tags.index('[/equipment]', start) + 1
        require(tags[start-3] == '[booster select category]' and rows[start-2:start] == [(0, n), (0, 0)]
                and cursor-start == 2 + 2 * SERIES and len(choices) == SERIES, ('部位模板', n))
        rewards = [token for item in choices for token in (item, 1)]
        rows[start:cursor] = encode(a, ['stackable', *rewards, '/stackable'])
    rows.extend(encode(a, ['need material', MATERIAL, PRICE, '/need material']))
    return pack(rows)


def add_box(a, paths, equipment, changes):
    def seq(path):
        return w.values(a, paths[path])

    index = paths['list/stackable.lst']
    items = w.id_map(a, index)
    require(BOX not in items and BOX not in equipment and SLOT not in items.values()
            and a.row(paths[SLOT])[5] == 1, '自选礼盒槽位已占用')
    grid = ticket_grid(seq(items[JAR]))
    for row in grid:
        for item in row:
            require(w.block(seq(items[item]), 'action type') == ['[mistgear ticket]'], item)
    changes[paths[SLOT]] = selector(a, a.raw(paths[items[TEMPLATE]]), grid)
    changes[index] = a.raw(index) + pack(encode(a, [BOX, (SLOT,)]))
    shops = w.id_map(a, paths['list/itemshop.lst'])
    for shop in SHOPS:
        path = shops[shop]
        page = seq(path)
        require(page.count(JAR) == 1 and BOX not in page, path)
        pos = page.index(JAR) + 1
        require(page[:pos].count('[item list]') == page[:pos].count('[/item list]') + 1, path)
        raw = a.raw(paths[path])
        changes[paths[path]] = raw[:pos*5] + pack([(0, BOX)]) + raw[pos*5:]
    return grid


def check_solo(before, after, indices):
    # 逐件剥离新增块，确保原有武器效果（包括其他 buff option）字节未变。
    # 每种职业组合的新增块只解码一次，分别验证轮询和攻击事件的完整条件。
    seen = set()
    checked = 0
    after.string = lru_cache(250000)(after.string)
    for idx in indices:
        src, dst = before.raw(idx), after.raw(idx)
        seq = w.values(before, idx)
        jobs = weapon_roles(seq)
        start = 5 * (seq.index('[buff option]') if '[buff option]' in seq else len(seq))
        end = start + len(dst) - len(src)
        require(jobs and end > start and dst[:start] + dst[end:] == src, ('原武器变更', idx))
        checked += 3 * len(jobs)
        key = jobs, dst[start:end]
        if key in seen:
            continue
        seen.add(key)
        block = w.block(w.values(after, idx), 'buff option')
        for job in jobs:
            for kind in ('stat by condition', 'appendage', 'passive object'):
                guard, action = w.block(block, 'if'), w.block(block, 'then')
                require(block[0] == '[if]' and w.block(guard, 'module') == ['[dungeon]']
                        and w.field(guard, 'buff character') == 'yes'
                        and guard.count('[character]') == guard.count('[party count]') == 1, idx)
                char, party = guard.index('[character]'), guard.index('[party count]')
                require(guard[char+1:char+4] == [job, ROLES[job], -1] and guard[party+1:party+3] == ['=', 1]
                        and '[' + kind + ']' in action, (idx, job, kind))
                if kind == 'passive object':
                    require(w.field(guard, 'attack success') == 1 and w.field(guard, 'cooltime') == COOLDOWN
                            and w.field(action, 'target') == 'enemy' and w.field(action, kind) == PROC, idx)
                else:
                    require(0 < w.field(guard, 'time') <= w.field(action, 'equipment duration') <= 1000
                            and w.field(action, 'target') == 'myself', idx)
                    if kind == 'appendage':
                        require(w.field(guard, 'not my appendage') == w.field(action, kind) == RANGE, idx)
                block = block[block.index('[/then]')+1:]
        require(not block, ('存在未核对的额外效果', idx))
    return checked


def check_box(a, paths, grid):
    items = w.id_map(a, paths['list/stackable.lst'])
    shops = w.id_map(a, paths['list/itemshop.lst'])
    for shop in SHOPS:
        page = w.values(a, paths[shops[shop]])
        require(page.count(BOX) == 1 and page[page.index(JAR)+1] == BOX, shop)
    box = w.values(a, paths[items[BOX]])
    require(w.field(box, 'name') == TITLE and w.field(box, 'attach type') == '[account]'
            and w.field(box, 'stackable type') == '[booster selection]'
            and w.field(box, 'booster selection num') == 1 and w.block(box, 'need material') == [MATERIAL, PRICE]
            and '[equipment]' not in box and box.count('[stackable]') == PARTS, '自选礼盒回读不符')
    for n, row in enumerate(grid):
        start = box.index('[booster select category]')
        require(box[start+1:start+3] == [n, 0] and w.block(box[start:], 'stackable') ==
                [x for ticket in row for x in (ticket, 1)], ('自选兑换券不符', n))
        box = box[box.index('[/booster select category]', start)+1:]


def build(args):
    require(not args.out.exists() and args.source.resolve().parent not in args.out.resolve().parents,
            '请在输入目录外指定全新输出目录')
    env = restore.pvf.Client100Envelope(args.key.read_bytes(), args.profile)
    src = args.source.read_bytes()
    require(hashlib.sha256(src).hexdigest() == SOURCE, '必须基于已核对的本服 PVF 构建')
    a = restore.pvf.Archive(src, env)
    del src
    a.string = lru_cache(250000)(a.string)
    paths = w.files(a, {'equipment', 'list', 'stackable', 'itemshop'})
    equipment = w.id_map(a, paths['list/equipment.lst'])
    changes = {}
    roles = add_solo(a, paths, equipment, changes)
    print('weapon coverage', roles, len(changes))
    weapons = tuple(changes)
    num = len(weapons)
    grid = add_box(a, paths, equipment, changes)
    require(len(changes) == num + 4, '修改条目数不符')
    print('assembling', len(changes))
    names = restore.encoded_names(a)
    image = restore.assemble(a, changes, env, names)
    print('checking archive')
    result = restore.pvf.Archive(image, env)
    restore.verify(a, result, changes, names)
    rules = check_solo(a, result, weapons)
    print('verified solo conditions', rules)
    check_box(result, paths, grid)
    report = dict(sourceSHA256=SOURCE, sha256=hashlib.sha256(image).hexdigest(), files=len(changes),
                  weapons=num, byRole=roles, checkedRules=rules, damagePercent=DAMAGE, rangeAppendage=RANGE,
                  proc=PROC, cooldownMs=COOLDOWN, shops=SHOPS, box=BOX, price=[MATERIAL, PRICE],
                  ticketsByPart=grid)
    args.out.mkdir(parents=True, exist_ok=False)
    (args.out / 'Script.pvf').write_bytes(image)
    (args.out / 'report.json').write_text(json.dumps(report, indent=2) + '\n', encoding='utf-8')
    print('verified', report['sha256'])


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    for arg in ('source', 'key', 'profile', 'out'):
        parser.add_argument('--' + arg, type=Path, required=True)
    build(parser.parse_args())
