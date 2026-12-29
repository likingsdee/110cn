"""Build C10 from the user's C8.3 PVF and independently verified local 34.3.5.6 exports."""
import argparse
import json
from pathlib import Path

import battle_nine as prior
from chaser_eight import FUSION, TOKEN, check, delta, digest, restore

TABLE = '82e9f0002c2ccf2443815ce91e630d9b148364d67b30246482baa359acaa5e9d'
TRACKS = '6696ad1efaea644b1b7c50f64d058e02b00c7d221d4b7690b8b982b87999a8b3'
HUMAN_START, HUMAN_END = 620634, 620631
WAVE, FLASH = 632652, 632653
LINK, FORM_LINK = 404752, 404721
MOTIONS = 2978457
SPEAR, STAFF = 3551246, 3551213
ACTIVE = prior.SPEAR[0]
FX = 'Character/Mage/Effect/DragonSpearAdvent/'


def data_file(path, expected):
    data = path.read_bytes()
    check(digest(data) == expected, 'Unexpected reference export ' + path.name)
    return json.loads(data)


def levels(record, width, count):
    t = record['tokens']
    start, end = [next(i for i, token in enumerate(t) if token[2:] == [tag])
                  for tag in ('[level info]', '[/level info]')]
    check(t[start+1] == [0, width] and end-start-2 == count*width and
          all(k == 0 for k, _ in t[start+2:end]), 'Unexpected level data')
    return [[v for k, v in t[i:i+width]] for i in range(start+2, end, width)]


def encode(t):
    return b''.join(TOKEN.pack(*x) for x in t)


def tokens(a, i):
    return list(TOKEN.iter_unpack(a.raw(i)))


def localize(a):
    lines = prior.localize(a).decode('utf-16le').split('\r\n')
    edits = {
        'name_17115': '战斗法师武器精通',
        'random_pierce_strike_ex_name': '煌龙天临',
        'random_pierce_strike_ex_explain': '    凝聚龙之炫纹的力量，向前方发动一次强力下劈。太古化身状态下也可施放。',
        'random_pierce_strike_ex_basic_explain': '    向前方发动一次强力攻击。',
        'random_pierce_strike_ex_caption': '    下劈时产生冲击波，攻击前方敌人。',
        'random_pierce_strike_ex_special_option': '- 原地施放，冲击波不追加独立伤害',
        'random_pierce_strike_ex_level_property': '下劈物理攻击力 <int>%%',
        'random_pierce_strike_exex_name': '强化 - 煌龙天临',
        'random_pierce_strike_exex_explain2': r'增加[煌龙天临]的攻击力。\n每级攻击力增加率 10%%',
        'random_pierce_strike_exex_basic_explain2': '增加[煌龙天临]的攻击力。',
    }
    for key, value in edits.items():
        hits = [j for j, line in enumerate(lines) if line.startswith(key+'>')]
        check(len(hits) == 1, 'Unexpected text field ' + key)
        lines[hits[0]] = key+'>'+value
    return '\r\n'.join(lines).encode('utf-16le')


def dragon(a, rows):
    # The 110CN finisher reads column 4. Keep the six-column ABI including
    # its other finisher variant. Do not add the old 15 thrusts to donor damage.
    t = list(TOKEN.iter_unpack(prior.skill(a)))
    for j, (power,) in enumerate(rows):
        p = 135+6*j
        t[p+4] = t[p+5] = (0, power)
    check(t[25:29][1:3] == [(0, 66), (0, 1)] and
          [a.string(t[i][1]) for i in (25, 28)] == ['[pre required skill]', '[/pre required skill]'],
          'Unexpected old prerequisite')
    del t[25:29]
    return encode(t)


def mastery(a, index, rows):
    # Common fields only. Spear and pole store hit and crit in different columns.
    t = tokens(a, index)
    width, mapping = (6, {1: 1, 2: 3, 4: 2}) if index == SPEAR else (7, {1: 1, 3: 2, 5: 3})
    check(a.string(t[33][1]) == '[level info]' and t[34] == (0, width)
          and a.string(t[35+70*width][1]) == '[/level info]', 'Unexpected weapon columns')
    for j, row in enumerate(rows):
        for dst, src in mapping.items():
            t[35+width*j+dst] = (0, row[src])
    return encode(t)


def choreography(a, tracks):
    # Slot 12 remains the shared thrust. C10 routes only 112 to slot 57.
    # Put the impact at 58, with the existing two ALS slots of ChargeEx.
    motion = tokens(a, MOTIONS)
    check([a.string(motion[j][1]) for j in (25, 115, 117)] == [
        'Animation/RandomPierceStrikeTry.ani', 'Animation/RandomPierceStrikeChargeEx.ani',
        'Animation/RandomPierceStrikeFinishEx.ani'] and motion[116] == motion[118] == (0, 3),
        'Mage motion slots changed')
    motion[115], motion[117] = motion[117], motion[115]
    result = {MOTIONS: encode(motion)}
    names = {}
    for i in (HUMAN_START, HUMAN_END, 620598, WAVE, LINK, FORM_LINK):
        for kind, ref in tokens(a, i):
            if kind in (3, 6):
                names[a.string(ref)] = (kind, ref)
    def tag(s):
        check(names[s][0] == 3, 'Expected tag ' + s)
        return names[s]

    def num(v):
        return (0, v)

    def text(s):
        return (6, a.append_string(s))

    old = tokens(a, HUMAN_START)
    boxes = [old[j:j+7] for j, x in enumerate(old) if x == tag('[ATTACK BOX]')]
    check(len(boxes) == 36 and boxes == boxes[:3]*12, 'Expected three stable boxes')
    impact = sum(boxes[:3], [])
    check(a.string(old[3][1]).lower() == 'character/mage/equipment/avatar/skin/mg_body%04d.img',
          'Unexpected avatar sheet')
    for index, key, count in ((HUMAN_START, '729991', 11), (HUMAN_END, '729990', 8)):
        poses = tracks[key][1]
        check(len(poses) == count, 'Donor motion length')
        t = [tag('[FRAME MAX]'), num(count), *old[2:5]]
        for j, (image, x, y, angle, delay, damage) in enumerate(poses):
            check(0 <= image < 174 and delay == 60 and len(damage) == 6, 'Invalid pose')
            t += [tag(f'[FRAME{j:03}]'), tag('[IMAGE EX]'), num(0), num(image),
                  tag('[IMAGE POS]'), num(x), num(y)]
            if angle is not None:
                t += [tag('[IMAGE ROTATE]'), (2, angle)]
            t += [tag('[DELAY]'), num(delay), tag('[DAMAGE TYPE]'), names['SUPERARMOR'],
                  tag('[DAMAGE BOX]'), *map(num, damage)]
            if index == HUMAN_END:
                t += impact
                if j == 0:
                    t += [tag('[PLAY SOUND]'), names['SILVER_SATK_ENERGY']]
        result[index] = encode(t)

    # Both 10-frame visual tracks start at the point of impact. No event,
    # collision or damage tokens are copied from an effect into the attack.
    for index, sheet, x, y in ((WAVE, 'shockwaveb', -165, -500), (FLASH, 'shapeb', 70, -405)):
        t = [tag('[SHADOW]'), num(0), tag('[FRAME MAX]'), num(10),
             tag('[IMAGE PATH]'), text(FX+sheet+'.img'), tag('[/IMAGE PATH]')]
        for j in range(10):
            t += [tag(f'[FRAME{j:03}]'), tag('[IMAGE EX]'), num(0), num(j),
                  tag('[IMAGE POS]'), num(x), num(y), tag('[GRAPHIC EFFECT]'),
                  names['LINEARDODGE'], tag('[DELAY]'), num(48)]
        result[index] = encode(t)
    links = tokens(a, LINK)
    check(len(links) == 14 and links[7] == num(0) and links[11] == num(1), 'Impact links')
    links[11] = num(0)
    result[LINK] = encode(links)
    form = tokens(a, FORM_LINK)
    check(form[-6:-4] == [tag('[create draw only object]'), num(7)], 'Expected transformed impact')
    definitions, draws = [], []
    for j, alias in ((1, 'BM10_wave'), (4, 'BM10_flash')):
        path = a.string(links[j][1])
        check(path.startswith('../Effect/Animation/RandomPierceStrikeEx/'), 'Unexpected impact path')
        name = text(alias)
        definitions += [tag('[use animation]'), text('../'+path), name]
        draws += [tag('[create draw only object]'), num(7), name, *form[-3:]]
    result[FORM_LINK] = encode(definitions+form+draws)
    return result


def build(source, sidecar, profile, table, tracks, output):
    check(not output.exists() and not output.resolve().is_relative_to(source.resolve().parent),
          'Choose a new output directory outside the client')
    refs = {v['id']: v for v in data_file(table, TABLE)}
    power = levels(refs[112], 1, 70)
    common = levels(refs[35], 4, 30)
    check(power[0] == [52222] and power[-1] == [405795] and common[19] == [0, 200, 60, 117],
          'Unexpected originals')
    original = source.read_bytes()
    check(digest(original) == prior.BASE, 'Expected C8.3 642B7941')
    env = restore.pvf.Client100Envelope(sidecar.read_bytes(), profile)
    a = restore.pvf.Archive(original, env)
    changes = {prior.CHINESE[0]: localize(a), ACTIVE: dragon(a, power),
               SPEAR: mastery(a, SPEAR, common), STAFF: mastery(a, STAFF, common)}
    changes.update(choreography(a, data_file(tracks, TRACKS)))
    names = restore.encoded_names(a)
    result = restore.assemble(a, changes, env, names)
    b = restore.pvf.Archive(result, env)
    restore.verify(a, b, changes, names)
    for i in (FUSION[0], 3551032, 3551033, 3551041, 3551045, 3551126, 3551223, 3551335,
              3342851, 620620, 404743, 620605, 404728, 620639, 620598, 620599, 620547, 620548, 620549):
        check(a.raw(i) == b.raw(i), 'Changed protected baseline record ' + str(i))
    patch = delta(original, result)
    output.mkdir(parents=True)
    (output/'Script.pvf').write_bytes(result)
    (output/'skills.delta').write_bytes(patch)
    print('C10', digest(result), len(result), len(patch), sorted(changes))


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ('source', 'sidecar', 'profile', 'table', 'tracks', 'output'):
        parser.add_argument('--'+name, type=Path, required=True)
    build(**vars(parser.parse_args()))
