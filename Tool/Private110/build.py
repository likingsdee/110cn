"""110CN 测试服专用资源。只在独立输出目录构建，输入为本服文字版。"""
import argparse
import hashlib
import re
import struct
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'TextRestore110'))
import restore

SOURCE = 'bc5f972c87aff6f903aa31dee6a1b7fc15359aab7c4ae2dd52931cda024a4f5c'
TICKET = 499911001
GRANDINE_OBJECTS = 'passiveobject/actionobject/map/powerstation/grandine/'
REPORT_EXAMPLE = 'passiveobject/mapobject/breakableobject/act6statue2_peter.obj'
BASE = [(10345005, 6), (10327283, 10), (3037, 100)]
BONUS = [(10327283, 941240, 1), (10333178, 20000, 10), (3326, 15000, 100), (3341, 11000, 1), (3037, 7200, 1000),
         (490714437, 2600, 1), (3341, 1000, 5), (10342931, 600, 5),
         (499911003, 300, 1), (3242, 1000, 100), (499911002, 50, 1), (490027442, 10, 1)]
TICKET_TEXT = (
    '【智智体彩】每张售价 50,000 金币。\n在城镇选择数量，一次最多开启 1000 张。\n'
    '【每张必得】浓缩雾核 6 个、金绿柱石 10 个、无色小晶块 100 个。\n'
    '【额外抽取一项】每张独立开奖，概率如下。\n'
    '金绿柱石 1 个  94.124%\n黑暗之眼储能器 10 个  2%\n强烈的气息 100 个  1.5%\n魔刹石 1 个  1.1%\n'
    '无色小晶块 1000 个  0.72%\n纯净的黄金增幅书 1 本  0.26%\n魔刹石 5 个  0.1%\n'
    '晶体组合  0.06% (同时获得以下三种)\n扭曲的次元晶体 10 个、清澈的迷雾晶体 (1锁定) 5 个、清澈的迷雾晶体 (3锁定) 5 个\n20,000 点券  0.03%\n'
    '矛盾的结晶体 100 个  0.1%\n100,000 点券  0.005%\n+15 装备增幅券 1 张  0.001%\n'
    '点券直接计入账号余额。请预留背包空间。')
CONVENIENCE = [490031653, 490029399, 490713714, 490713715, 490713716, 490713712, 490713713, 490033480]
MATERIALS = [3137, 3141, 3146, 3160, 3150, 10327281]
STARTERS = {
    499911004: ('双至尊礼盒', [490714257, 490714259]),
    499911005: ('成长型史诗套装礼盒', [490033768, 490033769, 490033770, 490033783, 490033784, 490033789]),
    499911006: ('透明龙袍礼盒', [490029275]),
}
SHOP = 'itemshop/(r)equipmentshop7.shp'
TABS = {'读博': [TICKET], '成长便利': CONVENIENCE + [10093372, 2660672],
        '新手礼包': list(STARTERS), '转甲材料': MATERIALS}
PRICE = 50_000


def check(ok, message):
    if not ok:
        raise ValueError(message)


def index(a):
    paths, dirs = {}, {}
    for i, (name, folder, *_) in enumerate(struct.iter_unpack('<6i', a.table)):
        try:
            if folder not in dirs:
                dirs[folder] = a.string(folder).replace('\\', '/').lower().strip('/')
            d = dirs[folder]
            if d.startswith(('stackable', 'list', 'etc', 'dungeon', 'event', 'itemshop', 'contents/2022',
                             'contents/2021/ozma_raid', 'character', GRANDINE_OBJECTS.rstrip('/'),
                             REPORT_EXAMPLE.rsplit('/', 1)[0])):
                paths[d + '/' + a.string(name).lower()] = i
        except (ValueError, UnicodeError):
            continue
    return paths


def grandine_reports(a, paths, changes):
    # The native [quest item] object mode requests C39 on destruction.
    # The material and odds still come from the dungeon's group zero.
    example = list(struct.iter_unpack('<Bi', a.raw(paths[REPORT_EXAMPLE])))
    pairs = [(tag, val) for tag, val in zip(example, example[1:])
             if tag[0] == 3 and a.string(tag[1]) == '[reward type]'
             and val[0] == 6 and a.string(val[1]) == '[quest item]']
    check(len(pairs) == 1, REPORT_EXAMPLE)
    marker = b''.join(struct.pack('<Bi', *token) for token in pairs[0])
    for n, code in enumerate((10673, 10674), 1):
        path = GRANDINE_OBJECTS + f'magtonium{n}.obj'
        i = paths[path]
        check(i not in changes, path)
        raw = a.raw(i)
        tokens = list(struct.iter_unpack('<Bi', raw))
        labels = [a.string(v).lower() if k == 3 else '' for k, v in tokens]
        check('[reward type]' not in labels and labels.count('[hp destroy]') == 1
              and tokens[labels.index('[hp destroy]') + 1] == (0, 1)
              and tokens[-2] == (0, code) and labels[-1] == '[/sound category]', path)
        changes[i] = raw + marker


def remove_book_fusion_box(a, paths, changes):
    # Only delist the box here. Other merchants and the refund jar share its template.
    path = 'itemshop/100001774_enchant_book.shp'
    i = paths[path]
    raw = changes[i] if i in changes else a.raw(i)
    rows = list(struct.iter_unpack('<Bi', raw))
    box = (0, 10344964)
    check(rows[1:2] == [(0, 100001774)] and rows.count(box) == 1, path)
    pos = rows.index(box)
    check(rows[pos-1:pos+2] == [(0, 10344965), box, (0, 10343706)], path)
    changes[i] = raw[:pos*5] + raw[(pos+1)*5:]


def starter_weapon(a, paths, changes):
    # 先选红字，再用原有职业/转职两级菜单选武器。四种属性共用首层的角色限购。
    def read(p):
        i = paths[p]
        return list(struct.iter_unpack('<Bi', changes[i] if i in changes else a.raw(i)))

    def save(p, rows):
        changes[paths[p]] = b''.join(struct.pack('<Bi', *row) for row in rows)

    def tag(key):
        return (3, a.append_string('[' + key + ']'))

    def text(value):
        return (6, a.append_string(value))

    def header(name, explain, icon):
        return [tag('name'), text(name), tag('explain'), text(explain), tag('grade'), (0, 1),
                tag('rarity'), (0, 4), tag('usable job'), text('[all]'), tag('/usable job'),
                tag('attach type'), text('[trade]'), tag('minimum level'), (0, 1),
                tag('icon'), text('Item/stackable/consumption_2.img'), (0, icon),
                tag('stackable type'), text('[booster selection]'), (0, 0),
                tag('move wav'), text('BONE_TOUCH'), tag('value'), (0, 0)]

    lst = 'list/stackable.lst'
    rows = read(lst)
    by_id = {i: a.string(v).lower().replace('\\', '/') for (_, i), (_, v) in zip(rows[::2], rows[1::2])}
    reserved = set(by_id) | {i for _, i in read('list/equipment.lst')[::2]}
    used = set(by_id.values())

    def add(item, tokens):
        path = f'stackable/92001/{92019 + item - 499911007}.stk'
        check(item not in reserved and path in paths and path not in used
              and paths[path] not in changes and a.row(paths[path])[5] == 1, (item, path))
        rows.extend([(0, item), text(path)])
        save(path, tokens + [tag('action usable place'), text('[seria room]'), text('[village]'),
                             tag('/action usable place')])

    # 只复制本版吞噬本源/胜负之役的词条、分解限制及选择表，不带活动期限。
    source = read(by_id[490032143])
    tags = [a.string(n).lower() if k == 3 else '' for k, n in source]
    start, end = tags.index('[action type]'), tags.index('[/booster category name]') + 1
    shape = tags.index('[booster category num]') + 1
    check(source[shape:shape+3] == [(0, 2), (0, 17), (0, 5)] and tags.count('[equipment]') == 65
          and '[booster equipment upgrade]' not in tags and '[expiration date]' not in tags[start:end],
          'starter weapon choices')
    choices = []
    for pos in range(start, end):
        if tags[pos] == '[equipment]':
            choices += [tag('booster equipment upgrade'), (0, 12), tag('booster equipment separate'), (0, 8)]
        choices.append(source[pos])
    # 子盒编号末位对应 amplifyitem.etc 的 1 体力、2 精神、3 力量、4 智力。
    options = []
    for stat, ability in [(3, '力量'), (4, '智力'), (1, '体力'), (2, '精神')]:
        item = 499911010 + stat
        options.extend([(0, item), (0, 1)])
        add(item, header(f'异次元{ability}武器自选礼盒 (红12 锻8)',
                         f'选择1把105级吞噬本源或胜负之役史诗武器。\n异次元{ability}，增幅+12，锻造+8。', 334) + choices)
    add(499911007, header('105级史诗武器自选礼盒 (红12 锻8)',
                         '每个角色限购1次。\n先选择异次元力量、智力、体力或精神，再选择1把105级吞噬本源或胜负之役史诗武器。\n增幅+12，锻造+8。属性选定后无法重选。', 334)
        + [tag('price'), (0, 1), tag('purchase limit'), text('character'), text('accumulate'), (0, 1),
           tag('/purchase limit'), tag('booster category num'), (0, 0), tag('booster selection num'), (0, 1),
           tag('booster select category'), (0, 0), (0, 0), tag('stackable'), *options, tag('/stackable'),
           tag('/booster select category')])
    shop = read(SHOP)
    pos = shop.index((0, 499911006)) + 1
    check(shop[pos-3:pos] == [(0, j) for j in STARTERS] and a.string(shop[pos][1]) == '[/item list]'
          and (0, 499911007) not in shop, 'starter weapon shelf')
    shop.insert(pos, (0, 499911007))
    save(SHOP, shop)
    save(lst, rows)


def starter_supplies(a, paths, changes):
    # 独立模板只在本服新手页限购，不改变活动秘药的期限或原礼盒的兑换条件。
    def read(p):
        i = paths[p]
        return list(struct.iter_unpack('<Bi', changes[i] if i in changes else a.raw(i)))

    def save(p, rows):
        changes[paths[p]] = b''.join(struct.pack('<Bi', *row) for row in rows)

    def tag(key):
        return (3, a.append_string('[' + key + ']'))

    def text(value):
        return (6, a.append_string(value))

    lst = 'list/stackable.lst'
    rows, shop = read(lst), read(SHOP)
    by_id = {i: a.string(v).lower().replace('\\', '/') for (_, i), (_, v) in zip(rows[::2], rows[1::2])}
    reserved = set(by_id) | {i for _, i in read('list/equipment.lst')[::2]}
    pos = shop.index((0, 499911007)) + 1
    check(a.string(shop[pos][1]) == '[/item list]', 'starter supplies shelf')
    for offset, (item, source, limit, title, description) in enumerate([
        (499911008, 490714196, 1, '无尽之斗神之吼秘药',
         '放入快捷栏后，在地下城中自动触发，伤害增加12%。持续1分钟，与斗神之吼秘药共享冷却时间。使用后不消耗。每个角色限购1个。'),
        (499911009, 490027633, 12, '共鸣灵力装备自选礼盒 (50级)',
         '开启后，可以从武器、防具、首饰、特殊装备共12个部位中选择获得1件属性Lv50的共鸣灵力装备。每个角色限购12个。')
    ]):
        path = f'stackable/92001/{92020 + offset}.stk'
        check(item not in reserved and path in paths and path not in by_id.values()
              and paths[path] not in changes and a.row(paths[path])[5] == 1, (item, path))
        data = read(by_id[source])
        labels = [a.string(n).lower() if k == 3 else '' for k, n in data]
        if source == 490027633:
            # 保留活动礼盒的固定 50 级列，沿用同版含武器的完整部位选择表和名称顺序。
            at = labels.index('[action type]') + 2
            check([n for k, n in data[at:at + 3]] == [98, 4, 9], source)
            full = read(by_id[10341847])
            tags = [a.string(n).lower() if k == 3 else '' for k, n in full]
            rewards = [full[i+1][1] for i, t in enumerate(tags) if t == '[equipment]']
            check(len(rewards) == 12 and rewards[0] == 101001106
                  and rewards[1:] == [data[i+1][1] for i, t in enumerate(labels) if t == '[equipment]'], source)
            start = labels.index('[booster category num]')
            choices = slice(tags.index('[booster category num]'), tags.index('[/booster category name]') + 1)
            data = data[:start] + full[choices]
            labels = labels[:start] + tags[choices]
        check('[purchase limit]' not in labels and '[value]' not in labels, source)
        result = [tag('name'), text(title), tag('explain'), text(description)]
        for i in range(labels.index('[grade]'), len(labels)):
            if labels[i] in ('[price]', '[expiration date]', '[stack limit]') or labels[i-1] in (
                    '[price]', '[expiration date]', '[stack limit]'):
                continue
            result.append(text('[trade]') if labels[i-1] == '[attach type]' else data[i])
        result.extend([tag('price'), (0, 1), tag('value'), (0, 0), tag('stack limit'), (0, limit),
                       tag('purchase limit'), text('character'), text('accumulate'), (0, limit), tag('/purchase limit')])
        rows.extend([(0, item), text(path)])
        shop.insert(pos + offset, (0, item))
        save(path, result)
    save(SHOP, shop)
    save(lst, rows)


def apply(a, paths, changes):
    def read(p):
        i = paths[p]
        return list(struct.iter_unpack('<Bi', changes[i] if i in changes else a.raw(i)))

    def save(p, tokens):
        changes[paths[p]] = b''.join(struct.pack('<Bi', *t) for t in tokens)

    def tag(s):
        return (3, a.append_string('[' + s + ']'))

    def number(n):
        return (0, n)

    def text(s):
        return (6, a.append_string(s))

    def labels(tt):
        return [a.string(v).lower() if k == 3 else '' for k, v in tt]

    def field(tt, key, value=None):
        key = '[' + key + ']'
        tags = labels(tt)
        if key in tags:
            check(tags.count(key) == 1, key)
            pos = tags.index(key)
            end = next((i for i in range(pos+1, len(tt)) if tags[i]), len(tt))
            if end < len(tt) and tags[end] == '[/' + key[1:]:
                end += 1
            del tt[pos:end]
        else:
            pos = len(tt)
        if value is not None:
            tt[pos:pos] = [tag(key[1:-1]), number(value) if isinstance(value, int) else text(value)]

    lst = 'list/stackable.lst'
    rows = read(lst)
    by_id = {num: a.string(offset).replace('\\', '/').lower() for (_, num), (_, offset) in zip(rows[::2], rows[1::2])}
    reserved = {i for _, i in read('list/equipment.lst')[::2]} | set(by_id)
    used = set(by_id.values())

    def add(item, name, explain, cost, groups, limited=False):
        path = f'stackable/test{item-499911000}_stackable.stk'
        check(item not in reserved and path not in used and path in paths, (item, path))
        rows.extend([number(item), text(path)])
        tokens = [tag('name'), text(name), tag('explain'), text(explain), tag('grade'), number(1),
                  tag('rarity'), number(3), tag('usable job'), text('[all]'), tag('/usable job'),
                  tag('attach type'), text('[trade]'), tag('minimum level'), number(1),
                  tag('icon'), text('Item/stackable/consumption_event.img'), number(220),
                  tag('stackable type'), text('[booster]' if groups else '[etc]'), number(0),
                  tag('move wav'), text('BONE_TOUCH'), tag('stack limit'), number(99999 if item == TICKET else 1000),
                  tag('value'), number(0)]
        if cost:
            tokens += [tag('price'), number(cost)]
        if limited:
            tokens += [tag('purchase limit'), text('character'), text('accumulate'), number(1), tag('/purchase limit')]
        if groups:
            tokens.append(tag('booster info'))
            for group in groups:
                tokens += [tag('stackable'), number(1)] + [number(n) for row in group for n in row] + [tag('/stackable')]
            tokens += [tag('/booster info'), tag('action usable place'), text('[seria room]'), text('[village]'),
                       tag('/action usable place'), tag('hide booster info'), number(1)]
        save(path, tokens)

    check(sum(rate for _, rate, _ in BONUS) == 1_000_000, 'lottery weights')
    add(TICKET, '智智体彩', TICKET_TEXT, PRICE,
        [[(i, 10000, n)] for i, n in BASE] + [BONUS])
    for i, n in [(499911002, 100000), (499911003, 20000)]:
        add(i, f'{n}点券', '点券直接计入账号余额。', 0, [])
    for i, (name, contents) in STARTERS.items():
        add(i, name, '每个角色限购一次。开启后获得' + name[:-2] + '。', 1, [[(j, 10000, 1)] for j in contents], True)
    save(lst, rows)
    shop = read(SHOP)
    at = labels(shop).index('[/sell info]')
    extra = []
    for title, products in TABS.items():
        check(all(number(j) not in shop for j in products), title)
        extra += [tag('tab'), text(title), tag('item list'), *map(number, products), tag('/item list'), tag('/tab')]
    shop[at:at] = extra
    save(SHOP, shop)

    p = 'etc/chn_privilegeservice.etc'
    privilege = read(p)
    i = labels(privilege).index('[teleport cooltime]') + 1
    check(privilege[i] == number(5), 'privilege teleport')
    privilege[i] = number(3)
    save(p, privilege)

    for j, price in [(10093372, 10_000_000), (2660672, 1000)]:
        p = by_id[j]
        tt = read(p)
        field(tt, 'need material')
        field(tt, 'price', price)
        field(tt, 'value', 0)
        if j == 2660672:
            # 沿用普通版的背包、冷却、解除异常和使用区域，抗性使用本版世界仪的属性名。
            pos = labels(tt).index('[stat change]') + 3
            check(a.string(tt[pos][1]) == 'immune all', 'shining world toy')
            tt[pos] = text('all activestatus resistance')
            field(tt, 'explain', '解除自身异常状态，10 秒内所有异常状态抗性增加 1000。冷却时间 10 秒。')
        else:
            field(tt, 'explain', '普通增幅冲击 +14 及以上失败时，消耗 1 张保护券，装备保留，增幅等级归零。')
        save(p, tt)

    for j in CONVENIENCE + [490017340, 490000031]:
        p = by_id[j]
        tt = read(p)
        for key in ['expiration date', 'usable period', 'purchase limit', 'need material']:
            field(tt, key)
        field(tt, 'price', 200000 if j == 490017340 else 1)
        field(tt, 'value', 0)
        if j == 490000031:
            at = labels(tt).index('[action type]')
            check(a.string(tt[at+1][1]) == '[add fatigue]' and tt[at+2] == number(156), 'fatigue action')
            tt[at+2] = number(1)
            field(tt, 'name', '抗疲劳秘药（恢复至上限）')
            field(tt, 'explain', '疲劳值未满时可用。恢复至当前疲劳上限，不限次数，无冷却。')
        if j in (490713714, 490713715, 490713716) and '[/action usable place]' in labels(tt):
            end = labels(tt).index('[/action usable place]')
            if '[seria room]' not in [a.string(v) for k, v in tt if k == 6]:
                tt.insert(end, text('[seria room]'))
        save(p, tt)
    for j in [490714437, 490027442] + [j for _, stock in STARTERS.values() for j in stock]:
        tt = read(by_id[j])
        field(tt, 'expiration date')
        field(tt, 'usable period')
        save(by_id[j], tt)
    # 110 原始神器礼盒少了弓箭手。沿用本版同套装的 17 职业选择表及原职业排序。
    clone = read(by_id[490029275])
    full = read(by_id[490713289])
    def span(tt):
        return slice(labels(tt).index('[booster category num]'), labels(tt).index('[/booster category name]')+1)
    check(full[span(full)][2] == number(17) and number(417550026) in full, 'archer clone avatar')
    clone[span(clone)] = full[span(full)]
    save(by_id[490029275], clone)

    # 角色基础负重（克），保留各等级附加值及背包扩展加成。
    p = 'etc/inventorylimit.etc'
    tt = read(p)
    stop = labels(tt).index('[/primal inventory]')
    check(stop == 241, 'inventory rows')
    for i in range(3, stop, 3):
        check(tt[i][0] == 0 and 10000 <= tt[i][1] <= 100000, 'primal inventory')
        tt[i] = number(5_000_000)
    save(p, tt)
    count = 0
    for p in paths:
        if not p.startswith('character/') or not p.endswith('.chr') or 'customdata' in p:
            continue
        tt = read(p)
        tags = labels(tt)
        if '[inventory limit]' in tags:
            pos = tags.index('[inventory limit]')+1
            check(tt[pos][0] == 2 and tags.index('[initial value]') < pos < 75, p)
            tt[pos] = (2, struct.unpack('<i', struct.pack('<f', 5_000_000))[0])
            save(p, tt)
            count += 1
    check(count == 17, 'character inventory templates')
    for p in ('etc/raid/anton.etc', 'etc/raid/luke/luke.etc', 'etc/raid/fiendwar_kr/fiendwar.etc',
              'etc/raid/prey/prey.etc', 'etc/raid/siroco/siroco.etc', 'contents/2021/ozma_raid/etc/ozma.etc'):
        tt = read(p)
        tags = labels(tt)
        for key in ['[weekly clear count]'] + (['[hard weekly clear count]'] if 'siroco' in p else []):
            pos = tags.index(key)+1
            check(tt[pos] == number(1 if 'hard' in key else 2), p)
            tt[pos] = number(4)
        save(p, tt)
    for j in MATERIALS:
        tt = read(by_id[j])
        if '[value]' not in labels(tt):
            old = tt[labels(tt).index('[price]')+1][1] if '[price]' in labels(tt) else 0
            field(tt, 'value', old)
        field(tt, 'need material')
        field(tt, 'price', 2000 if j == 10327281 else 1000)
        save(by_id[j], tt)
    stone = read(by_id[3341])
    field(stone, 'value', 5000000)
    save(by_id[3341], stone)
    grandine_reports(a, paths, changes)
    for p in ('dungeon/act9/grandine.dgn', 'dungeon/cataclysm/powerstation/grandine_station_a.dgn',
              'dungeon/cataclysm/powerstation/grandine_station_b.dgn'):
        tt = read(p)
        at = labels(tt).index('[special passive object item]')
        found = 0
        for i in range(at+1, len(tt)):
            if tt[i][0] == 3:
                break
            if tt[i-1:i+1] == [number(3341), number(1500)]:
                tt[i] = number(3000)
                found += 1
        check(found, p)
        save(p, tt)
    for p, rules in [
        ('contents/2022/stolenlandispins/etc/legionsystem.etc',
         {'[weekly enter count]': (3, 6, 3), '[phase reward count]': (1, 2, 3)}),
        ('contents/2022/bakalraid/etc/bakal.etc',
         {'[weekly clear count]': (1, 4, 1), '[weekly reward count]': (1, 4, 1)})]:
        tt = read(p)
        for label, (old, new, count) in rules.items():
            positions = [i+1 for i, t in enumerate(labels(tt)) if t == label]
            check(len(positions) == count and all(tt[i] == number(old) for i in positions), label)
            for i in positions:
                tt[i] = number(new)
        save(p, tt)
    p = 'contents/2022/machinerevolution/etc/machinerevolution.cos'
    s = a.raw(paths[p]).decode('utf-16le')
    for key, old in [('play', 3), ('reward', 1)]:
        s, n = re.subn(r'(\[max weekly '+key+r' count\]\s+)'+str(old)+r'\b', r'\g<1>4', s, flags=re.I)
        check(n == 1, (p, key))
    changes[paths[p]] = s.encode('utf-16le')
    p = 'event/honeytime.evt'
    tt = read(p)
    start = labels(tt).index('[daily reward items]')+1
    for i in range(start, start+24, 6):
        check(tt[i+3] == number(900000), (p, i))
        tt[i+3] = number(600000)
    tt[start+1] = number(499911002)
    save(p, tt)
    import valor_beads
    valor_beads.apply(a, paths, changes)
    remove_book_fusion_box(a, paths, changes)
    starter_weapon(a, paths, changes)
    starter_supplies(a, paths, changes)


def ticket_quantity(result, patch):
    # 已通过原本的批量使用资格和窗口检查。两个分支除模式外实参相同，
    # 共用第一处的参数初始化。r14d 已清零，ebx 为模板编号，esi 为背包槽位。
    args = bytes.fromhex('488bc8 4488742440 4489742438 4489742430 4489742428 c744242032000000 448bce 4533c0')
    bulk, gradual = 0x4b500b1, 0x4b50145
    check(result[bulk+41:bulk+46] == bytes.fromhex('e8e1fcaa00'), '批量开启入口变化')
    patch(bulk, args + bytes.fromhex('418d5014'), bytes.fromhex('418d5614') + args)
    # 彩票走模式 20，其他逐个开启道具仍走模式 26。直接使用单张的入口不变。
    select = (b'\x81\xfb' + struct.pack('<I', TICKET)
              + b'\x0f\x84' + struct.pack('<i', bulk - (gradual+12))
              + bytes.fromhex('418d561a e9') + struct.pack('<i', bulk+4 - (gradual+21)))
    patch(gradual, args + bytes.fromhex('418d501a'), select.ljust(41, b'\x90'))

    # rdi 指向数量上限，前一字段为物品编号。保留库存约束及原材料检查。
    # 模板缺失时由刚初始化的空材料列表走原析构分支。
    start = 0x55ff0c1
    before = bytes.fromhex('8907 3df4010000 7e06 c707f4010000 488d4da8 e807e1b4fa 90 '
                           '418b8ec8000000 e82a5b06ff 4c8be8 4885c0 0f8494000000')
    limit = (bytes.fromhex('817ffc') + struct.pack('<I', TICKET)
             + bytes.fromhex('baf4010000 7502 01d2 39d0 0f4fc2 8907 488d4da8'))
    for prefix, target in [(b'', 0x14d1e0), (bytes.fromhex('8b4ffc'), 0x4664c10)]:
        limit += prefix
        limit += b'\xe8' + struct.pack('<i', target - (start+len(limit)+5))
    limit += bytes.fromhex('4c8be8 4885c0')
    limit += bytes([0x74, 0x55ff125-(start+len(limit)+2)])
    patch(start, before, limit.ljust(len(before), b'\x90'))


def gold_table(executable):
    check(hashlib.sha256(executable).hexdigest() == 'e33229fd15b3e331ac95d8add33f40bd8aaefa9392c4bfb5173e51de164de22b',
          '客户端版本与已核对版本不同')
    old = struct.pack('<8i', *(n * 100_000_000 for n in range(5, 13)))
    new = struct.pack('<8i', *(n * 100_000_000 for n in range(6, 21, 2)))
    offsets = [m.start() for m in re.finditer(re.escape(old), executable)]
    check(offsets == [0x76e3f34, 0x779d124, 0x77d6964, 0x77d971c, 0x8d88374, 0x8de84bc],
          '金币表布局不匹配')
    result = bytearray(executable)

    def patch(pos, before, after):
        check(len(before) == len(after) and result[pos:pos+len(before)] == before, hex(pos))
        result[pos:pos+len(before)] = after

    # 只更新以同一金币扩容阶段为索引的三张表。阶段 0 的等级限制保持原样。
    for pos in (0x76e3f34, 0x77d6964, 0x8d88374):
        patch(pos, old, new)
    # 扩容面板共用当前值 4 + 2*stage。rdi 已等于 rsi+448h，缩短相同清零操作。
    patch(0x3d4cd4a, bytes.fromhex('8d6804 488db948040000 33c9 48898e60040000'),
          bytes.fromhex('8d6c0004 488db948040000 33c9 48894f18 9090'))
    for pos in (0x3d4ce88, 0x3d4cef5):
        patch(pos, bytes.fromhex('448d4501'), bytes.fromhex('448d4502'))
    # 成功对话框以新阶段独立格式化两个参考上限。只改变格式化实参。
    for pos in (0x3fa18c8, 0x3fa193c):
        patch(pos, bytes.fromhex('488bd0 448d4304'), bytes.fromhex('4892 448d441b04'))
    ticket_quantity(result, patch)
    return result


def build(source, profile, output, wardrobe_source=None):
    import craft
    output.mkdir(parents=True, exist_ok=False)
    original = (source/'Script.pvf').read_bytes()
    check(hashlib.sha256(original).hexdigest() == SOURCE, 'PVF 基线不匹配')
    env = restore.pvf.Client100Envelope((source/'sk.dat').read_bytes(), profile)
    a = restore.pvf.Archive(original, env)
    paths = index(a)
    changes = {}
    craft.apply(a, paths, changes)
    apply(a, paths, changes)
    if wardrobe_source is not None:
        import wardrobe
        report = wardrobe.apply(a, paths, changes, wardrobe_source, env)
        print('Wardrobe:', len(report['products']), 'offers,', len(report['duplicates']),
              'duplicate listings,', len(report['excluded']), 'without clothing', flush=True)
    names = restore.encoded_names(a)
    image = restore.assemble(a, changes, env, names)
    result = restore.pvf.Archive(image, env)
    restore.verify(a, result, changes, names)
    for file, data in [('Script.pvf', image), ('DNF.exe', gold_table((source/'DNF.exe').read_bytes()))]:
        print(file, len(data), hashlib.sha256(data).hexdigest(), flush=True)
        (output/file).write_bytes(data)
    print('Verified changes:', len(changes))


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('client', type=Path)
    parser.add_argument('output', type=Path)
    parser.add_argument('--wardrobe', type=Path, help='从配套来源 PVF 导入商城礼包页的纯装扮礼盒')
    parser.add_argument('--profile', type=Path, default=Path('Server/Data/Client110Profile.json'))
    args = parser.parse_args()
    build(args.client, args.profile, args.output, args.wardrobe)
