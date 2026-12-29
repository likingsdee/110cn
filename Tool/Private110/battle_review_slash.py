"""Review copy only. Route 406 through the new single-slash PVF data.

Keep both 110 attack owners. Never delete the old explosion slot from the
positional character table, or renumber the entries which follow it.
"""
from pathlib import Path
import re

from battle_eleven import path, get
from battle_stage_talisman import decode
from battle_ten import check, digest, encode, tokens
from battle_ten_one import rotation
from battle_twelve_levels import REFERENCE, SPECS, reference
from chaser_eight_text import CHINESE

SKILL, NAME, WIDTH, _, LATE_SKILL = SPECS[406]
SLASH, EXP, OBJECT_SLASH = 2925702, 2925703, 2961059
CHAR, OBJECT = 2978457, 3458735
MAIN = 'character/mage/attackinfo/avatarfinish.atk'
EXTRA = 'character/mage/attackinfo/avatarfinishexp.atk'
ATK_HASH = '12c55239127e98e530403c912e0777195d4e8b62614a67f2646a260c5cb80cd7'
BASE_SKILL = '9c23f52fb3e39f70a79b63af4820cf11b4e9b4412b82d6c2fa89526858bb14d8'
LATE_ATK = '4f456e45b1ff8c1431c19cb6a5d87f0dacb3a723e89d011db4320fd624649108'
LATE_CHAR = '3f416b39c60d4c8b7ec5a40969b8aca25d2c778dff6ccc3183e40408c720bc46'
TOOL = '[skill damage tool data]'


def source(filename, sha):
    raw = (REFERENCE / (filename+'.txt')).read_bytes()
    check(digest(raw) == sha, 'Unexpected 34.3.5.6 '+filename)
    return raw.decode('utf-8-sig')


def labels(a):
    src = a.raw(CHINESE[0]).decode('utf-16le')
    old = dict(re.findall(r'(?m)^(AvatarFinish_\w+)>([^\r\n]*)', src))
    late = source('skill/mage/avatarfinish.skl', LATE_SKILL)
    desc = re.search(r'\[explain\]\s*\{[^}]+\}\s*//([^\r\n]*)', late)[1].rstrip()
    prop = old['AvatarFinish_level_property'].split(r'\n')
    check('控制状态' in old['AvatarFinish_explain'] and '伤痕' not in desc and
          '斩击' in desc and len(prop) == 2 and '伤痕爆炸' in prop[1] and
          prop[0].count('<int>') == 1, 'Unexpected 406 description')
    return {'AvatarFinish_explain': desc, 'AvatarFinish_level_property': prop[0]}


def read(a, i):
    return decode(a, tokens(a, i))


def ports(a):
    late = source('character/mage/magecustomdata.chr', LATE_CHAR)
    late_slots = late.split('[etc attack info]')[1].split('[/etc attack info]')[0]
    check(late_slots.count('AttackInfo/AvatarFinish.atk') == 1 and
          'AvatarFinishExp' not in late_slots, 'Unexpected late 406 dispatch')
    table = read(a, CHAR)
    slots = table[table.index('[etc attack info]')+1:table.index('[/etc attack info]')]
    check(slots[55] == 'AttackInfo/AvatarFinish.atk' and
          slots[99:102] == ['AttackInfo/PrecenciaJumpAttack.atk', 'AttackInfo/AvatarFinishExp.atk',
                            'AttackInfo/DragonDancePrecenciaMultiHit.atk'], '110 attack slots')
    obj = read(a, OBJECT)
    check(get(obj, '[attack info]', 1) == [[slots[55]]] and
          get(obj, '[basic motion]', 1) == [['Animation/Avatar/AvatarFinish_Star_B.ani']],
          'Unexpected independent slash owner')


def ranks(a):
    late = reference(REFERENCE, 'skill/mage/'+NAME+'.skl', WIDTH, LATE_SKILL)
    row = read(a, SKILL)
    start, end = row.index('[level info]'), row.index('[/level info]')
    check(row[start+1] == WIDTH == 2 and
          row[start+2:end] == [n for pair in late for n in pair] and
          all(x > 0 and y == 0 for x, y in late), '406 slash must already equal the full late table')
    return late


def imported(a):
    # Reuse registered 110 symbols. A different skill supplies the tool-only
    # DummyVariable tag, and 620423 already plays the correct hit sound.
    symbols = {a.string(v): (k, v) for i in (2925694, 620423, 3550900, SLASH, SKILL)
               for k, v in tokens(a, i) if k in (3, 6) and v >= 0}

    def pack(text):
        out = []
        for word in re.findall(r'\[[^\]]+\]|\S+', text):
            if word.startswith(('[', '`')):
                k, v = symbols[word.strip('`')]
                check(k == (3 if word[0] == '[' else 6), '406 tag type '+word)
                out.append((k, v))
            else:
                out.append(rotation(float(word)) if '.' in word else (0, int(word)))
        return out

    atk = source(MAIN, LATE_ATK).split('#PVF_File')[1]
    skill = source('skill/mage/avatarfinish.skl', LATE_SKILL)
    return pack(atk), pack(skill[skill.index(TOOL):])


def changes(a):
    for i, filename in ((SLASH, MAIN), (OBJECT_SLASH, 'passiveobject/'+MAIN), (EXP, EXTRA)):
        check(path(a, i) == filename and digest(a.raw(i)) == ATK_HASH, 'Unexpected 406 '+filename)
    check(path(a, SKILL) == 'skill/mage/avatarfinish.skl' and digest(a.raw(SKILL)) == BASE_SKILL,
          'Wrong 110 skill 406')
    ports(a)
    ranks(a)
    attack, tool = imported(a)
    # The original character index may still be looked up by the 110 client.
    # Apply its existing non-attacking flags (e.g. ATElementalBusterDark).
    inactive = tokens(a, EXP)
    original = decode(a, inactive)
    for flag in ('[attack enemy]', '[weapon damage apply]'):
        check(get(read(a, 2960874), flag, 1) == [[0]] and
              get(original, flag, 1) == [[1]], '406 inactive slot '+flag)
        inactive[original.index(flag)+1] = (0, 0)
    skill = tokens(a, SKILL)
    row = decode(a, skill)
    p = row.index('[/level property]')
    check(row[p-6:p] == [-1, 0, 1., -1, 1, 1.], '406 level property')
    # Only one placeholder remains in the locale. Keep both runtime columns.
    # The damage tool is explanatory metadata, not the engine's hit callback.
    updated = skill[:p-3]+skill[p:row.index(TOOL)]+tool
    return {SLASH: encode(attack), OBJECT_SLASH: encode(attack), EXP: encode(inactive),
            SKILL: encode(updated)}


def verify(a, b, folder):
    ports(b)
    late = ranks(b)
    for i in (SLASH, OBJECT_SLASH):
        row = read(b, i)
        check(row == ['[attack type]', '[physic]', '[attack enemy]', 1, '[weapon damage apply]', 1,
                      '[elemental property]', '[no element]', '[damage reaction]', '[down]',
                      '[attack direction]', '[hit horizon]', '[hit info]', '[etc]', '[blood]', 100,
                      5., '[hit wav]', 'PRECENCIA_LAYOFPRIMITIVE_SLASH', '[push aside]', 180,
                      '[lift up]', 350], '406 normal knockdown')
    for flag in ('[attack enemy]', '[weapon damage apply]'):
        check(get(read(b, EXP), flag, 1) == [[0]], '406 explosion still enabled')
    for i, count in ((2476158, 5), (620551, 10)):
        check(a.raw(i) == b.raw(i) and len(get(read(b, i), '[ATTACK BOX]', 6)) == count,
              '406 main hit frames changed')
    before, after = tokens(a, SKILL), tokens(b, SKILL)
    row = decode(b, after)
    p = row.index('[/level property]')
    t = row.index(TOOL)
    check(before[:p] == after[:p] and before[p+3:t+3] == after[p:t] and
          row[p-4:p] == ['<12::AvatarFinish_level_property>', -1, 0, 1.] and
          not any('SuperHold' in str(x) for x in row) and
          get(row, '[tool AttackRate Level Data]', 4) == [[0, 1, 1, 0]] and
          get(row, '[tool Skill AttackRate Mul Data]', 2) == [[0, 5.]] and
          row[-1] == '[/skill damage tool data]', '406 slash-only metadata')
    lines = b.raw(CHINESE[0]).decode('utf-16le').splitlines()
    for key, val in labels(a).items():
        check([x for x in lines if x.startswith(key+'>')] == [key+'>'+val], '406 locale '+key)
    report = [
        '# 一骑当千碎霸（406）',
        '',
        '34.3.5.6 的 AvatarFinish.atk 采用普通击倒、横推 180、浮空 350。'
        '已按该表回读角色与独立对象的斩击，两套原判定框和帧序不变。',
        '',
        '新版角色表只登记斩击。旧版 100 号爆炸槽保留索引，关闭对敌攻击与武器伤害。'
        '旧说明和统计中的两项 1217 毫秒强控及 60% / 40% 分段已移除。'
        '统计字段不决定客户端的控制状态。',
        '',
        '基线和导出包的全部 70 行均与新版一致。斩击已承担全额系数，无需再次叠加。'
        '下表为资源原值，角色最终伤害还受装备、被动和敌方防御影响。',
        '',
        '待实测人形、太古化身分别命中普通目标和免抓取目标时，确认无强制锁定、'
        '无延时伤痕命中、仅结算一次斩击。离线校验无法排除旧客户端内置的控制回调。',
        '',
        '| 等级 | 斩击 | 伤痕爆炸 |',
        '|---:|---:|---:|',
        *(f'| {i} | {x} | {y} |' for i, (x, y) in enumerate(late, 1)),
    ]
    (Path(folder)/'一骑当千碎霸核验.md').write_text('\n'.join(report)+'\n', encoding='utf-8-sig')
