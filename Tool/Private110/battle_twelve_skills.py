"""Battle mage C12. Adapt late data only at fields consumed by the C10.1 client."""
from pathlib import Path
import re
from battle_ten import tokens, encode, check, digest
from battle_eleven import path
from chaser_eight_text import CHINESE

SKILLS = Path(__file__).resolve().parents[3] / 'Lab/BattleMage-UTPro34/text/skill/mage'
PIN = {
    'superchaser': 'f6b2c66aa22e34a3c70b2321d0b6998195f399f1b0215e4f0f4cd0642698d7ac',
    'armonia': '861d70c2c5f07cd2c6d2dde56d13c8750a08100c05d497ae9e69515f61e5110f',
    'chasersexplosion': 'bb56f9284b4d606e2886d0381eb9ec161bf02d7d04634497b531d471c965b957',
    'warpondamagebm': '023e46cf3d1d864f37bf9c5f78d1196dafd1a4b2024d0454418ec49da8fe1fb1',
}
SHIFT, STRIKE, SUPER, PASSIVE = 3551335, 3551045, 3551125, 3550980


def donor(name, field):
    s = (SKILLS/(name+'.skl.txt')).read_text(encoding='utf-8')
    check(digest(s.encode()) == PIN[name], 'Unrecognized export '+name)
    m = re.search(r'(?ms)^[ \t]*\['+re.escape(field)+r'\]\s*(.*?)^[ \t]*\[/'+re.escape(field)+r'\]', s)
    check(m is not None, 'Missing field '+field)
    return [int(v) for v in m[1].split()]


def load(a, record, name):
    check(path(a, record) == 'skill/mage/'+name+'.skl', 'Skill record drift')
    t = tokens(a, record)
    tags = {j:a.string(v) for j, (kind, v) in enumerate(t) if kind == 3}
    def mark(key):
        return next(j for j, value in tags.items() if value == '['+key+']')
    return t, mark


def values(nums):
    return [(0, v) for v in nums]


def damage(a):
    # C8.1 calls the old seven-column reader before applying its ball-count
    # multiplier. Leave the other six columns and the second (PvP) table alone.
    t, mark = load(a, SUPER, 'fusionchaser')
    r = donor('superchaser', 'level info')
    start, end = mark('level info')+1, mark('/level info')
    check(len(r)==71 and r[0]==1 and t[start]==(0,7) and end-start==491,
          'Unexpected super chaser table')
    for rank, dmg in enumerate(r[1:]):
        pos = start+1+7*rank
        check(t[pos][0]==0 and 0 < t[pos][1] < dmg, 'Unexpected super chaser power')
        t[pos] = (0, dmg)
    # Remove the obsolete Auto Chaser prerequisite without invalidating any
    # pre-existing build or refunding SP. Keep old IDs 123 and 223 intact.
    p = mark('pre required skill')
    check(mark('/pre required skill')==p+3 and t[p+1:p+3]==values([40,1]), 'Old 123 prerequisite')
    del t[p:p+4]
    return encode(t)


def static(a, rid, name, prev):
    t, mark = load(a, rid, name)
    start, end = mark('static data')+1, mark('/static data')
    target = donor(name, 'static data')
    check(t[start:end] == values(prev) and len(prev) == len(target), 'Static layout '+name)
    t[start:end] = values(target)
    return encode(t)


def shift(a):
    # The 110CN skill catalogue contains only skill 3. Use the ordinary
    # [grow type cool time] override (also present outside PvP on BoneShield).
    # This does not register a new passive or alter other mage specializations.
    t, mark = load(a, SHIFT, 'warpondamage')
    p, end = mark('grow type cool time'), mark('/grow type cool time')
    q = mark('cool time')+1
    check(p>mark('pvp')>q and t[q:q+2]==values([30000,11000]), 'Unexpected warp CD')
    lv = donor('warpondamagebm', 'level info')
    check(lv == [3,5000,100,100], 'Unknown passive')
    t[q+2:q+2] = [t[p], *values([3,30000-lv[1],11000-lv[1]]), t[end]]
    return encode(t)


def text(a):
    labels = {
        'explain_16845':r'    将所有炫纹集中到武器上砸向地面。没有炫纹时立即生成一颗并施放。\n    融合的炫纹越多，攻击范围越大。',
        'chaser_press_basic_explain':'    将炫纹集中到武器上砸向地面，没有炫纹时生成一颗。',
        'Chaser_basic_explain':'    普通攻击或技能命中后，可按炫纹键发射一颗炫纹。',
        'Chaser_caption':'    命中后向目标发射炫纹。',
        'Chaser_special_option':r'- 可直接放进快捷栏，与炫纹发射共用冷却。\n- 同一次命中可选普通发射或超级炫纹。\n- 自动炫纹提供周期生成，命中可额外生成，上限为9颗。',
        'phase_shift_special_option':r'- 被击或倒地时可用方向键指定瞬移方向。\n- 战斗法师也能在站立时按快捷键主动施放，减少收招僵直和5秒基础冷却。\n- 拾取草人可获得增益。',
    }
    lines = a.raw(CHINESE[0]).decode('utf-16le').split('\r\n')
    for key, value in labels.items():
        idx, = [j for j,line in enumerate(lines) if line.startswith(key+'>')]
        lines[idx] = key+'>'+value
    j, = [j for j,line in enumerate(lines) if line.startswith('Armonia_explain>')]
    check('消耗炫纹产生魔法轨迹' in lines[j], 'Armonia text changed')
    lines[j] = lines[j].replace('消耗炫纹产生魔法轨迹','产生魔法轨迹')
    return '\r\n'.join(lines).encode('utf-16le')


def changes(a):
    return {SUPER:damage(a), SHIFT:shift(a), CHINESE[0]:text(a),
            STRIKE:static(a, STRIKE, 'chasersexplosion', [125,0,40,9,100,500,0,0,7,237]),
            PASSIVE:static(a, PASSIVE, 'armonia', [1])}
