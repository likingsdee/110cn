"""C13 skill book for the C12 battle mage. No changes to saved IDs or grant tables."""
from battle_ten import check, digest, tokens, encode
from battle_eleven import decoded, path
from battle_twelve_skills import SHIFT, donor
from chaser_eight_text import CHINESE

INDEX, PASSIVE = 3342851, 3551020
SP, TP = 2982169, 2982170

# UTPro 34.3.5.6 mage_sp / mage_tp. Same third-awakening placeholders as C12.
GRID = {
    SP: {
        1:(1,3), 12:(4,0), 60:(6,2), 37:(6,1,60), 4:(4,1), 130:(2,0),
        3:(8,2,416), 28:(9,3), 14:(3,3), 320:(5,3), 65:(4,3), 35:(1,4),
        127:(5,5), 306:(6,4), 125:(4,4), 13:(2,6,117), 123:(5,6,10),
        66:(4,7), 10:(5,7,321), 68:(3,8), 69:(6,9,303), 303:(7,9),
        304:(7,13), 84:(1,10), 301:(1,0), 117:(2,11), 112:(6,12),
        126:(1,12), 247:(3,13), 300:(1,13), 511:(0,0), 305:(4,10),
        319:(2,13), 321:(5,12,396), 376:(3,14), 381:(5,15), 386:(5,14),
        396:(5,14), 397:(2,15), 398:(5,15), 395:(3,14), 406:(4,13,247),
        416:(8,3), 11:(9,0),
    },
    TP: {
        165:(0,0), 210:(1,0), 212:(3,0), 140:(4,0), 146:(5,0), 147:(6,0),
        155:(7,0), 222:(8,0), 227:(9,0), 225:(10,0), 223:(0,2), 221:(2,2),
        224:(1,2), 162:(3,2), 226:(4,2), 326:(5,2), 327:(6,2), 213:(2,0),
    },
}
# Existing role entries remain reachable, including refundable SP and TP.
# Do not put hard 10->321 / 321->396 conditions on existing learned skills:
# LocalSkills validates the entire saved build, even for unrelated edits.
LEGACY = {
    SP: {67:(3,0), 25:(9,1), 15:(7,1,16,42), 17:(10,1), 20:(0,2),
         16:(7,2), 18:(10,2), 39:(7,0), 2:(10,4), 42:(7,3), 36:(2,4),
         40:(4,5), 83:(3,10), 128:(7,12), 365:(8,1)},
    TP: {141:(0,1), 243:(1,1), 211:(2,1), 144:(3,1), 142:(4,1), 156:(7,2), 351:(5,1)},
}


def span(d):
    check(d.count('battlemage') == 1, 'Expected one battle mage job')
    start = d.index('battlemage') + 1
    return start, d.index('[/character job]', start)


def tree(a, rid):
    d, t = decoded(a,rid), tokens(a,rid)
    start, end = span(d)
    tags = {s:t[j] for j,s in enumerate(d) if t[j][0] == 3}
    ids = [d[j+1] for j in range(start,end) if d[j]=='[index]']
    pos = GRID[rid] | LEGACY[rid]
    check(len(ids)==len(set(ids)) and set(ids)==set(pos)-{416}, 'Old skill set drift')
    part = []
    for k,(x,y,*links) in pos.items():
        part.extend([tags['[skill info]'], tags['[index]'], (0,k), tags['[cell pos]'], (0,x), (0,y)])
        for link in links:
            check(link in pos, 'Missing skill link')
            part.extend([tags['[next skill]'], (0,link)])
        part.append(tags['[/skill info]'])
    return encode(t[:start]+part+t[end:])


def register(a):
    # Use only the unlisted obsolete cancel record. The active Fusion Chaser
    # entry (123), TP 223, all pre-existing mappings and both trees survive.
    check(path(a,PASSIVE)=='skill/mage/cancelfusionchaser.skl' and
          digest(a.raw(PASSIVE))=='898abb10aaf0441cc5328299dfed9afb599332af195c4bccf4a0251a67374287',
          'Retired record is no longer free')
    for rid in range(3342835,3342860):
        check(path(a,rid).startswith('skill/'), 'List range drift')
        for kind,v in tokens(a,rid):
            if kind==6 and v>=0:
                check('cancelfusionchaser.skl' not in a.string(v).lower(), 'Retired skill referenced')
    t = tokens(a,INDEX)
    at = t.index((0,451))
    check(t[at-2]==(0,406) and (0,416) not in t, 'Skill 416 collision')
    t[at:at] = [(0,416), (6,a.append_string('Mage/CancelFusionChaser.skl'))]
    return encode(t)


def passive(a):
    data = donor('warpondamagebm','static data')
    lv = donor('warpondamagebm','level info')
    check(data==[0,300,100,1,5000] and lv==[3,5000,100,100], 'Shift ABI mismatch')
    fields = [
        ('name','实战型替身草人'),
        ('explain',r'    站立时也可主动使用替身草人，瞬移后可立即衔接动作。冷却时间减少5秒。\n    不再生成草人或提供无敌，直接获得5秒的攻击速度和移动速度加成，各增加10%。'),
        ('basic explain','    可主动使用替身草人，直接获得速度加成，移除无敌时间。'),
        ('caption','    战斗法师专用的替身草人使用技巧。'),
        ('purchase cost',0), ('/purchase cost',), ('pre required skill',3,1), ('/pre required skill',),
        ('required level',15), ('required level range',2), ('type','[passive]'),
        ('skill class',3), ('maximum level',1), ('growtype maximum level',0,0,0,1,0,0),
        ('skill fitness growtype',), ('/skill fitness growtype',),
        ('icon','Character/Mage/Effect/SkillIcon.img',2),  # C12 atlas, same icon as 3
        ('static data',*data), ('/static data',), ('level info',*lv), ('/level info',),
    ]
    known = {}
    for rid in (SHIFT, PASSIVE, 3551125, 3551246, 3551045, 3548609):
        for kind,v in tokens(a,rid):
            if kind in (3,6) and v>=0:
                known[kind,a.string(v)] = v
    def string(k,s):
        return (k, known[k,s] if (k,s) in known else a.append_string(s))
    t = []
    for key,*items in fields:
        t.append(string(3,'['+key+']'))
        t.extend((0,v) if isinstance(v,int) else string(6,v) for v in items)
    return encode(t)


def conditional(a):
    t, d = tokens(a,SHIFT), decoded(a,SHIFT)
    p = d.index('[cool time]')+3
    check(d[p-2:p+5]==[30000,11000,'[grow type cool time]',3,25000,6000,'[/grow type cool time]'],
          'Unexpected base shift cooldown')
    sample = decoded(a,3548609)
    j = sample.index('[reference skill]')
    check(sample[j:j+7]==['[reference skill]','[index]',58,'[cool time]',25000,25000,
                          '[/reference skill]'], 'Unknown reference format')
    rule = tokens(a,3548609)[j:j+7]
    rule[2],rule[5] = (0,416),(0,6000)
    t[p:p+5] = rule
    return encode(t)


def text(a):
    lines = a.raw(CHINESE[0]).decode('utf-16le').split('\r\n')
    for key,extra in {
        'phase_shift_special_option': r'- 被击或倒地时可用方向键指定瞬移方向，拾取草人获得增益。\n- 学习实战型替身草人后可主动施放，冷却减少5秒，直接获得速度加成，不再生成草人或提供无敌。',
        'Armonia_explain': r'\n\n[超级炫纹]\n    没有有效命中目标时，搜索附近的强敌并攻击。',
        'Precencia_explain': r'\n    炫纹或超级炫纹命中时，太古化身剩余冷却时间减少1秒。每轮最多减少40秒。',
        'random_pierce_strike_ex_explain': r'\n    施放时按住前方向键可向前移动。',
    }.items():
        i, = [j for j,s in enumerate(lines) if s.startswith(key+'>')]
        if key=='Armonia_explain':
            lines[i] = lines[i].replace('[流星雷连击]','[煌龙天临]')
        lines[i] = (key+'>' if key.startswith('phase_') else lines[i])+extra
    return '\r\n'.join(lines).encode('utf-16le')


def changes(a):
    return {INDEX:register(a), PASSIVE:passive(a), SHIFT:conditional(a),
            SP:tree(a,SP), TP:tree(a,TP), CHINESE[0]:text(a)}
