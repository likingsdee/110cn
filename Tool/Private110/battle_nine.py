"""Build the C9 companion table for the tested C7 visual branch only."""
import argparse
from pathlib import Path

from chaser_eight import FUSION, TOKEN, check, delta, digest, entry, restore
from chaser_eight_text import CHINESE

BASE = '642b79411bb449e6e75fca549de43c14ad5a33826a2f9efe7fcaa5498bcea090'
SPEAR = (3551222, 'skill/mage/randompiercestrikeex.skl')
LABELS = {
    'phase_shift_special_option': r'- 被击或倒地时可用方向键指定瞬移方向\n- 战斗法师习得后可在站立时主动施放实战型替身草人，缩短瞬移后僵直\n- 拾取草人可获得原有增益',
    'name_17115': '战斗法师的武器精通',
    'name_17085': '武器精通（原棍棒精通）',
    'random_pierce_strike_ex_name': '煌龙降临',
    'random_pierce_strike_ex_explain': '    凝聚力量后向前方发动一次终结攻击。太古化身状态下也可施放。',
    'random_pierce_strike_ex_basic_explain': '    向前方发动一次强力攻击。',
    'random_pierce_strike_ex_caption': '    凝聚力量，向前方发动终结攻击。',
    'random_pierce_strike_ex_special_option': '- 攻击力按原连续直刺与终结攻击的合计值计算',
    'random_pierce_strike_ex_level_property': '终结攻击力 <int>%%',
    'random_pierce_strike_exex_name': '强化 - 煌龙降临',
    'random_pierce_strike_exex_explain2': r'增加[煌龙降临]的攻击力。\n每级攻击力增加率 10%%',
    'random_pierce_strike_exex_basic_explain2': '增加[煌龙降临]的攻击力。',
    'fusionchaser_ex_name': '强化 - 超级炫纹',
    'fusionchaser_ex_explain': '    消耗炫纹，向刚命中的目标发射超级炫纹。',
    'fusionchaser_ex_basic_explain': '    向刚命中的目标发射超级炫纹。',
    'fusionchaser_ex_explain2': r'增加[超级炫纹]的攻击力。\n每级攻击力增加率 10%%',
    'fusionchaser_ex_basic_explain2': '增加[超级炫纹]的攻击力。',
}


def skill(a):
    t = list(TOKEN.iter_unpack(entry(a, *SPEAR)))
    check(t[134] == (0, 6) and t[115] == (0, 15) and
          a.string(t[555][1]) == '[/level info]' and
          a.string(t[904][1]) == '<12::random_pierce_strike_ex_level_property>' and
          a.string(t[923][1]) == '[/level property]', 'Unexpected 112 layout')
    # Both native finisher choices, PvE only. Keep column 3 for legacy readers.
    for p in range(135, 555, 6):
        thrust, normal, alternate = t[p+3:p+6]
        check(thrust[0] == normal[0] == 0 and normal == alternate, 'Unexpected damage columns')
        t[p+4] = t[p+5] = (0, normal[1] + t[115][1] * thrust[1])
    repeats = [i+3 for i, (kind, value) in enumerate(t) if kind == 3 and
               a.string(value) == '[tool AttackRate Level Data]' and t[i+1] == (0, 3)]
    check(len(repeats) == 2 and all(t[i] == (0, 15) for i in repeats), 'Unexpected tool rows')
    for i in repeats:
        t[i] = (0, 0)
    check(t[911:914] == [(0, -1), (0, 5), (2, 1065353216)], 'Unexpected final placeholder')
    t[905:923] = t[911:914]
    return b''.join(TOKEN.pack(*pair) for pair in t)


def localize(a):
    raw = a.raw(CHINESE[0])
    lines = raw.decode('utf-16le').split('\r\n')
    labels = dict(LABELS)
    for key in ('explain_17120', 'explain_17090', 'spear_mastery_basic_explain', 'pole_mastery_basic_explain'):
        labels[key] = r'    矛和棍棒共用两项精通中较高的等级，不叠加。装备不同武器时适用对应效果。'
    for key, value in labels.items():
        matches = [i for i, line in enumerate(lines) if line.startswith(key + '>')]
        check(len(matches) == 1, 'Missing or duplicate string ' + key)
        lines[matches[0]] = key + '>' + value
    return '\r\n'.join(lines).encode('utf-16le')


IDLE = (620605, 632431, 632432, 632433)


def idle(a):
    """Use only the eight standing poses in the already installed C5 sheet."""
    def tokens(index):
        return list(TOKEN.iter_unpack(a.raw(index)))

    def positions(t, tag):
        return [i for i, (k, v) in enumerate(t) if k == 3 and a.string(v) == tag]

    changes = {}
    for index, donor, suffix in zip(IDLE, (632451, 632452, 632456, 632458),
                                    ('', '', '_Weapon_Normal', '_Weapon_Dodge'), strict=True):
        t, ref = tokens(index), tokens(donor)
        slot = positions(t, '[IMAGE PATH]')[0]+1
        image = ref[positions(ref, '[IMAGE PATH]')[0]+1]
        check(a.string(image[1]) == 'Character/Mage/Effect/Exticion/NewBody' + suffix + '.img',
              'Mismatched model source')
        check([t[i+1] for i in positions(t, '[DELAY]')] == [(0, 150)]*6, 'Idle timing')
        t[slot] = image
        for frame, (im, xy, new) in enumerate(zip(positions(t, '[IMAGE EX]'),
                                                positions(t, '[IMAGE POS]'),
                                                (0, 1, 3, 4, 5, 7), strict=True)):
            check(t[im+1:im+3] == [(0, 0), (0, frame)] and
                  t[xy+1:xy+3] == [(0, -343), (0, -438)], 'Idle source mismatch')
            # The new layers share a 500x500 canvas. Align both feet to the old ground line.
            t[im+2] = (0, new)
            t[xy+1:xy+3] = [(0, -244), (0, -395)]
        if index == 632431:
            rgba = ref[positions(ref, '[RGBA]')[0]]
            for i in reversed(positions(t, '[GRAPHIC EFFECT]')):
                t[i:i] = [rgba, (0, 255), (0, 255), (0, 255), (0, 48)]
        changes[index] = b''.join(TOKEN.pack(*pair) for pair in t)
    return changes


def verify(a, b, model):
    old, new = [list(TOKEN.iter_unpack(x.raw(SPEAR[0]))) for x in (a, b)]
    check(old[:135] == new[:135] and old[555:905] == new[555:905] and
          new[905:908] == old[911:914], 'Changed prerequisites or PvP data')
    for p in range(135, 555, 6):
        value = old[p+4][1] + 15 * old[p+3][1]
        check(old[p:p+4] == new[p:p+4] and new[p+4:p+6] == [(0, value)] * 2,
              'Incorrect 112 row ' + str(p))
    for index in (FUSION[0], 3551032, 3551041, 3551126, 3551223, 3551246, 3551213,
                  3551335, 620620, 404743, 404728, 620598, 620634, 620547, 620548, 620549):
        check(a.raw(index) == b.raw(index), 'Unexpected change ' + str(index))
    if model:
        def collision(archive):
            t = list(TOKEN.iter_unpack(archive.raw(IDLE[0])))
            return [t[i:i+7] for i, (k, v) in enumerate(t) if k == 3 and archive.string(v) == '[DAMAGE BOX]']
        check(collision(a) == collision(b) and len(collision(a)) == 6, 'Idle hit boxes changed')
        for index in IDLE:
            t = list(TOKEN.iter_unpack(b.raw(index)))
            frames = [t[i+2][1] for i, (k, v) in enumerate(t) if k == 3 and b.string(v) == '[IMAGE EX]']
            check(frames == [0, 1, 3, 4, 5, 7], 'Layer mismatch')
    else:
        check(all(a.raw(i) == b.raw(i) for i in IDLE), 'Main version must preserve model')


def build(source, sidecar, profile, output, model=False):
    check(not output.exists() and not output.resolve().is_relative_to(source.resolve().parent),
          'Choose a new directory outside the client')
    data = source.read_bytes()
    check(digest(data) == BASE, 'Expected C8.3 / 642B7941')
    env = restore.pvf.Client100Envelope(sidecar.read_bytes(), profile)
    a = restore.pvf.Archive(data, env)
    changes = {CHINESE[0]: localize(a), SPEAR[0]: skill(a)}
    if model:
        changes.update(idle(a))
    result = restore.assemble(a, changes, env, a.names)
    b = restore.pvf.Archive(result, env)
    restore.verify(a, b, changes, a.names)
    verify(a, b, model)
    patch = delta(data, result)
    output.mkdir(parents=True, exist_ok=False)
    (output / 'Script.pvf').write_bytes(result)
    (output / 'skills.delta').write_bytes(patch)
    print(digest(data), digest(result), len(result), len(patch))


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--model', action='store_true', help='Optional four-layer standing animation test')
    for name in ('source', 'sidecar', 'profile', 'output'):
        parser.add_argument('--' + name, type=Path, required=True)
    build(**vars(parser.parse_args()))
