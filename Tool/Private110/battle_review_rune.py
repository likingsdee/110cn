"""Review 112. Keep one native skill-wide attack modifier per option group.

The Stage controller consumes a charge only if PvE level column 2 returns 2.
The visible capacity uses that exact column. It is not a second timer.
"""
from pathlib import Path
import json
from battle_stage import LAB
from battle_stage_talisman import DRAGON, EQU, UNIQUE, SKILL, PREFIX, LATE, decode, options, projected
from battle_ten import TOKEN, check, digest, encode, tokens
from battle_eleven import path

TEXT = 3812309
REGISTRY, BOOK, MAGE = 3342786, 3314350, 3342851
SAME_SKILL = {100400166: 100400471, 100401272: 100400845}
ATTACK = '[skill attack data]'
PROPERTY = 'random_pierce_strike_ex_level_property'
CAPACITY = 2
ORIGINAL = {
    SKILL: '9b45b31472711c2f749374bd2651326a214658e1233332db774d976ee384f6d7',
    3048424: 'c8c50c3d94b4ee42f8f08989f5ad953bfd1839465bc86537fdac6239732189c6',
    3049525: 'ca8fed33bc5d9ce39d4866f91fa66bf99c94677f81fba1465ca45081cb712fc5',
}


def labels(a):
    check(path(a, TEXT) == 'string/skill.chn.str', '112 skill text')
    return {PROPERTY: r'下劈物理攻击力 <int>%%\n连续施放上限 <int>次',
            'random_pierce_strike_ex_special_option': '- 施放时按前方向键可向前移动，冲击波不追加独立伤害'}


def _skill(a):
    raw = tokens(a, SKILL)
    s = decode(a, raw)
    first = s.index('[level info]') + 2
    end = s.index('[/level info]')
    check(s[first-1] == 6 and s[first+CAPACITY:end:6] == [0]*70 and
          s[first+4:end:6] == s[first+5:end:6], '112 rank layout')
    # Normal availability is one. Each unique adds exactly one like the
    # donor. No change to the 4/5 damage, thrust, TP or PvP columns.
    raw[first+CAPACITY:end:6] = [(0, 1)]*70
    prop = s.index('[/level property]')
    check(s[prop-6:prop] == [1, 99, '<12::'+PROPERTY+'>', -1, 5, 1.0], '112 tooltip')
    raw[prop:prop] = [raw[prop-3], (0, CAPACITY), raw[prop-1]]
    return encode(raw)


def _stone(a, item):
    # 100400471 and 100400845 already express a skill-wide bonus to
    # Mage/112 in this client's native grammar. Borrow the destination,
    # never the strength or activation condition of the rare option.
    src = tokens(a, DRAGON[item][0])
    d = decode(a, src)
    template = tokens(a, DRAGON[SAME_SKILL[item]][0])
    t = decode(a, template)
    offset = t.index('[skill data up]')+1
    check(t[offset:offset+6] == ['[mage]', 112, '[all]', ATTACK, 0, '%'],
          '112 native skill-wide attack option')
    target = template[offset:offset+6]
    start = d.index('[skill data up]')+1
    end = d.index('[/skill data up]')
    extra = d.index('[skill data up]', end)+1
    stop = d.index('[/skill data up]', extra)
    identity = ('[mage]', 112, '[all]')
    check(options(d) == [[identity+('[level]', CAPACITY, '+', 2),
                          identity+('[level]', 4, '%', -42.5), identity+('[level]', 5, '%', -42.5)],
                         [identity+('[cooltime]', 0, '%', -10),
                          identity+('[level]', 4, '%', UNIQUE[item]), identity+('[level]', 5, '%', UNIQUE[item])]],
          '112 baseline talisman options')
    base = src[start:start+6]+[(0, 1)]+target+[src[start+13]]
    added = src[extra:extra+7]+target+[src[extra+13]]
    return encode(src[:start]+base+src[end:extra]+added+src[stop:])


def changes(a):
    for i, expected in ORIGINAL.items():
        check(digest(a.raw(i)) == expected, 'Review 112 unexpected baseline '+str(i))
    return {SKILL: _skill(a), **{DRAGON[k][0]: _stone(a, k) for k in UNIQUE}}


def _selected(a, index, ids):
    # Stream the two list columns. Repeated IDs must fail even if a normal
    # dictionary lookup would silently choose the last registration.
    raw = a.raw(index)
    check(len(raw) % (2*TOKEN.size) == 0, 'incomplete registry row')
    pairs = TOKEN.iter_unpack(raw)
    return [(item, a.string(ref).lower().replace('\\', '/'))
            for (_, item), (_, ref) in zip(pairs, pairs) if item in ids]


def _registry(a):
    check(path(a, REGISTRY) == 'list/equipment.lst' and path(a, MAGE) == 'skill/mageskill.lst'
          and path(a, BOOK) == 'etc/runebook.etc', '112 catalogue paths')
    check(sorted(_selected(a, REGISTRY, DRAGON)) ==
          sorted((k, PREFIX+str(k)+'.equ') for k in DRAGON), '112 item index')
    check(_selected(a, MAGE, {112}) == [(112, path(a, SKILL).removeprefix('skill/'))], '112 skill index')
    book = decode(a, tokens(a, BOOK))
    rows = [book[j:book.index('[/talisman skill info]', j)] for j, tag in enumerate(book)
            if tag == '[talisman skill info]' and book[j+1:j+4] == ['[mage]', 3, 112]]
    check(len(rows) == 1 and rows[0][4:] == list(DRAGON) and
          all(book.count(item) == 1 for item in DRAGON), '112 tome catalogue')


def _late():
    data = (LAB/'BattleMage-Stage/talisman/late.json').read_bytes()
    check(digest(data) == LATE, '112 late export')
    return {int(Path(row['path']).stem): projected(row['text']) for row in json.loads(data)
            if not row['truncated'] and int(Path(row['path']).stem) in DRAGON}


def verify(a, b, folder):
    _registry(b)
    source = _late()
    for i in (EQU, MAGE, REGISTRY, BOOK):
        check(a.raw(i) == b.raw(i), '112 unrelated registration changed')
    for i, raw in changes(a).items():
        check(b.raw(i) == raw, '112 changed outside planned scope')
    d = decode(b, tokens(b, SKILL))
    first = d.index('[level info]')+2
    end = d.index('[/level info]')
    check(d[first+CAPACITY:end:6] == [1]*70, '112 capacity without equipment')
    tp = d[d.index('[special level up]')+1:d.index('[/special level up]')]
    check(tp[1::4] == [3, 4, 5] and d[d.index('[cool time]')+1:][:2] == [50000]*2,
          '112 TP/clock')
    prop = d.index('[/level property]')
    check(d[prop-6:prop] == [-1, 5, 1.0, -1, CAPACITY, 1.0], '112 capacity display')
    text = b.raw(TEXT).decode('utf-16le')
    for k, v in labels(a).items():
        check(text.count('\n'+k+'>'+v+'\r\n') == 1, '112 localized property '+k)
    for item, (i, sha) in DRAGON.items():
        row = decode(b, tokens(b, i))
        check(path(b, i) == PREFIX+str(item)+'.equ' and row[row.index('[rune skillIndex]')+1] == 112
              and row[row.index('[useable growtype]')+1] == 3, '112 item routing')
        if item not in UNIQUE:
            check(digest(b.raw(i)) == sha and options(row) == source[item], '112 rare item')
            continue
        base, activated = source[item]
        check(base[0] == ('[mage]', 112, '[all]', '[static]', 10, '+', 1)
              and base[1][3:] == ('[level]', 0, '%', -42.5) and activated[1][3:] ==
              ('[level]', 0, '%', UNIQUE[item]), '112 late modifiers')
        # Compare operands independently; the client determines how to
        # stack the two percentages. Both target the same skill/slot.
        check(options(row) == [[base[0][:3]+('[level]', CAPACITY, '+', 1),
                                base[1][:3]+(ATTACK, 0, '%', -42.5)],
                               [activated[0], activated[1][:3]+(ATTACK, 0, '%', UNIQUE[item])]]
              and row.index('[/skill data up]') < row.index('[add talisman option]') <
              row.index('[skill data up]', row.index('[/skill data up]')) <
              row.index('[/add talisman option]'), '112 unique option mapping')
    (Path(folder)/'煌龙再临核验.md').write_text(
        '# 煌龙再临对照\n\n'
        '已从成品读回装备表、护石图鉴、魔法师技能索引、技能 112 和四件装备。'
        '技能面板的「连续施放上限」读取储存控制器使用的等级列，显示容量，不显示当前余量。'
        '70 行基础容量均为 1，TP、伤害列、决斗场及基础 50 秒冷却未改。\n\n'
        '| 装备 | 上限 | 基础攻击修正 | 附加效果点亮后再获得 |\n'
        '|---|---|---|---|\n'
        '| 不装备 | 1 | 无 | 无 |\n'
        '| 100400471 荧光护石 | 1 | 无 | 攻击 +10%，冷却 -11% |\n'
        '| 100400845 圣痕护石 | 1 | 无 | 攻击 +14%，冷却 -11% |\n'
        '| 100400166 煌龙再临 | 2 | -42.5% | 攻击 +4%，冷却 -10% |\n'
        '| 100401272 光芒圣痕·煌龙再临 | 2 | -42.5% | 攻击 +12%，冷却 -10% |\n\n'
        '两件独特护石改用同技能普通品级已有的技能攻击力字段，基础、附加各一次，'
        '删除旧终结列的并行修正。两项指向同一字段，保留晚期原始百分数。'
        '仅靠表格不能确定游戏实际加乘顺序，未将两项提前合并。\n\n'
        '实机验收时固定装备、TP、暴击和目标，先不点亮附加效果。空闲满层后在第 0 秒、'
        '第 5 秒各施放一次，第三次应被拒绝。无其他冷却修正时，约第 25 秒恢复一层，'
        '点亮附加效果改为约 22.5 秒。卸下后应恢复单次施放。记录面板上限、每击伤害与实际恢复时点。'
        '若上限仍为 1，优先查穿戴槽与客户端刷新。若上限为 2 但无法连放，再查计时控制器。'
        '这些实机结果尚未观察。\n', encoding='utf-8-sig')
