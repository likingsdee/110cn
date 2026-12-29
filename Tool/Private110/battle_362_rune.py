"""Bridge Dragon Spear Advent 112 between 34.3.6.2 and the Stage controller.

Read-only input. The caller combines these records and guarded windows with
the other standalone-client edits. No archive, EXE or installed client writes.
"""
from pathlib import Path
from subprocess import run
from tempfile import TemporaryDirectory
from battle_eleven import path
from battle_review_rune import BOOK, MAGE, ORIGINAL, PROPERTY, REGISTRY, TEXT, _registry
from battle_stage import LAB
from battle_stage_talisman import DRAGON, EQU, PREFIX, SKILL, UNIQUE, decode, options, projected
from battle_ten import check, digest, encode, tokens

ASM = Path(__file__).resolve().parents[2]/'Plugins/BattleMage110/battle_362_rune.asm'
REF = LAB/'BattleMage-Native362/reference362'
BASE_STATIC = 21
HIT = 4
SOURCE = '6bb850dad3444f690c48f9030d94015091a61ebb369b821e981e8f1c072a1f9e'
PAGE = 'd28eee74da9ae770bed5214412efea82a7306f056273dff3d26f75c57d1efa42'


def donor():
    raw = (REF/'skill/mage/dragonspearadvent.skl.txt').read_bytes()
    check(digest(raw) == SOURCE, 'Unexpected 34.3.6.2 skill 112')
    text = raw.decode('utf-8-sig')
    def numbers(key):
        return list(map(int, text.split('['+key+']', 1)[1].split('[/'+key+']', 1)[0].split()))
    static = numbers('static data')[10:]
    width, *rows = numbers('level info')
    check(static == [0, 2, 25000] and width == 1 and len(rows) == 70, '362 stock and ranks')
    return static, rows


def mapped_options(item):
    groups = projected((REF/PREFIX/(str(item)+'.equ.txt')).read_text(encoding='utf-8-sig'))
    if item not in UNIQUE:
        return groups
    # At 4FA6C55 state 0 sets edx=4, then 4A1AC80 -> 4A21880.
    # 4FA75A1 copies the result into the only hit. The old tooltip used 5.
    job = ('[mage]', 112, '[all]')
    check(groups == [[job+('[static]', 10, '+', 1), job+('[level]', 0, '%', -42.5)],
                     [job+('[cooltime]', 0, '%', -10), job+('[level]', 0, '%', UNIQUE[item])]],
          'Unexpected 362 option '+str(item))
    return [[row[:4]+({'[static]': BASE_STATIC, '[level]': HIT, '[cooltime]': 0}[row[3]],)+row[5:]
             for row in group] for group in groups]


def labels(a):
    check(path(a, TEXT) == 'string/skill.chn.str', '112 locale')
    return {
        PROPERTY: r'下劈物理攻击力 <int>%%\n护石追加可用次数 <int>次',
        'random_pierce_strike_ex_special_option':
            r'- 施放时按前方向键可移动，冲击波不追加独立伤害\n- 装备煌龙再临后最多储存2次，基础恢复时间为每次25秒，受冷却修正影响',
    }


def _skill(a):
    static, attacks = donor()
    seq = tokens(a, SKILL)
    d = decode(a, seq)
    end = d.index('[/static data]')
    first = d.index('[static data]')+1
    check(end-first == BASE_STATIC and d[first+10] == 100, '112 legacy static slots')
    level = d.index('[level info]')+2
    check(d[level-1] == 6 and d[level+HIT:d.index('[/level info]'):6] == attacks,
          '112 attack column differs from 362')
    pos = d.index('[/level property]')
    check(d[pos-6:pos] == [1, 99, '<12::'+PROPERTY+'>', -1, 5, 1.0], '112 tooltip')
    # Property form (n, n, 1.0) displays a static, (-1, n, 1.0) a level.
    seq[pos-2] = (0, HIT)
    seq[pos:pos] = [(0, BASE_STATIC), (0, BASE_STATIC), seq[pos-1]]
    seq[end:end] = [(0, value) for value in static]
    return encode(seq)


def _stone(a, item):
    seq = tokens(a, DRAGON[item][0])
    d = decode(a, seq)
    start = d.index('[skill data up]')+1
    end = d.index('[/skill data up]')
    extra = d.index('[skill data up]', end)+1
    stop = d.index('[/skill data up]', extra)
    # Keep the source float token for -42.5, preserving its binary type.
    static = next(t for t in tokens(a, 3048260) if t[0] == 6 and a.string(t[1]) == '[static]')
    switch = seq[start:start+3]+[static, (0, BASE_STATIC), seq[start+5], (0, 1)]
    row = seq[:start]+switch+seq[start+7:start+14]+seq[end:extra]+seq[extra:extra+14]+seq[stop:]
    check(options(decode(a, row)) == mapped_options(item), '112 mapped option '+str(item))
    return encode(row)


def changes(a):
    for i, sha in ORIGINAL.items():
        check(digest(a.raw(i)) == sha, '112 record differs from Timing '+str(i))
    return {SKILL: _skill(a), **{DRAGON[item][0]: _stone(a, item) for item in UNIQUE}}


def exe_changes(image: bytes) -> list[tuple[int, bytes, bytes]]:
    check(digest(image[0xde11000:0xde12000]) == PAGE, '112 Stage stock controller')
    check(image[0x4fa6c55:0x4fa6c68].hex() == '8d5104488bcee82040a7ff418984248c2a0100',
          '112 attack source no longer reads level 4')
    with TemporaryDirectory() as folder:
        target = Path(folder)/'rune112.bin'
        run(['nasm', '-Werror', '-f', 'bin', '-o', target, ASM], check=True, timeout=30)
        code = target.read_bytes()
    body = code[43:]
    check(0 < len(body) <= 0xb00 and not any(image[0xde11500:0xde11500+len(body)]), '112 overflow')
    parts = [(0xde11300, code[:31]), (0xde1139f, code[31:43]), (0xde11500, body)]
    for offset, stub in parts[:2]:
        dest = offset+5+int.from_bytes(stub[1:5], 'little', signed=True)
        check(stub[0] == 0xe9 and 0xde11500 <= dest < 0xde11500+len(body), '112 detour offset')
    return [(offset, bytes(image[offset:offset+len(v)]), v) for offset, v in parts]


def verify(a, b, folder):
    _registry(b)
    for i in (EQU, MAGE, REGISTRY, BOOK):
        check(a.raw(i) == b.raw(i), '112 unexpected registry or item text edit')
    check(all(b.raw(i) == v for i, v in changes(a).items()), '112 record scope')
    static, attacks = donor()
    d = decode(b, tokens(b, SKILL))
    end = d.index('[/static data]')
    level = d.index('[level info]')+2
    stop = d.index('[/level info]')
    check(d[end-3:end] == static and d[level+HIT:stop:6] == d[level+5:stop:6] == attacks
          and d[level+2:stop:6] == [0]*70, '112 native fields and attack')
    prop = d.index('[/level property]')
    check(d[prop-6:prop] == [-1, HIT, 1.0, BASE_STATIC, BASE_STATIC, 1.0], '112 tooltip fields')
    tp = d[d.index('[special level up]')+1:d.index('[/special level up]')]
    check(tp[1::4] == [3, 4, 5] and tp[3::4] == [10]*3 and
          d[d.index('[cool time]')+1:][:2] == [50000]*2, '112 TP or cooldown')
    text = b.raw(TEXT).decode('utf-16le')
    for key, value in labels(a).items():
        check(text.count('\n'+key+'>'+value+'\r\n') == 1, '112 locale '+key)
    names = b.raw(EQU).decode('utf-16le')
    for item, (i, sha) in DRAGON.items():
        row = decode(b, tokens(b, i))
        check(path(b, i) == PREFIX+str(item)+'.equ' and row[row.index('[rune skillIndex]')+1] == 112
              and row[row.index('[useable growtype]')+1] == 3, '112 stone routing '+str(item))
        check(options(row) == mapped_options(item), '112 option mismatch '+str(item))
        if item not in UNIQUE:
            check(digest(b.raw(i)) == sha, '112 rare changed')
            continue
        check(row.index('[/skill data up]') < row.index('[add talisman option]') <
              row.index('[skill data up]', row.index('[/skill data up]')) <
              row.index('[/add talisman option]'), '112 socket gate')
        for key, expected in [('detail_explain_', ('25秒', '2次', '-42.5%%')),
                              ('add_talisman_detail_explain_', ('-10%%', '+'+str(UNIQUE[item])+'%%'))]:
            line = names.split('\n'+key+str(item)+'>', 1)[1].splitlines()[0]
            check(all(word in line.replace(' ', '') for word in expected), '112 item description '+str(item))
    (Path(folder)/'煌龙再临核验.md').write_text(
        '# 煌龙天临和煌龙再临\n\n'
        '已读回技能 112、护石图鉴、职业索引及四件护石。70 级逐级下劈攻击与 34.3.6.2 一致，'
        'TP 仍为每级 10%。人形和太古化身共用同一处下劈取值。'
        '旧端 0x4FA6C55 取等级列 4，0x4FA75A1 把该值交给命中。说明和两件护石也改为只指向该列。'
        '旧静态列 10 保持 100，旧等级列 2 保持 0。新版静态列 10 至 12 对应本包 21 至 23。'
        '面板“护石追加可用次数”读取开关，未装备为 0，装备独特护石为 1。该数值不表示实时剩余层数。\n\n'
        '|装备编号|基础效果|点亮附加选项后新增|\n|---|---|---|\n'
        '|100400471|单次施放|攻击 +10%，冷却 -11%|\n'
        '|100400845|单次施放|攻击 +14%，冷却 -11%|\n'
        '|100400166|储存 2 次，攻击 -42.5%|攻击 +4%，冷却 -10%|\n'
        '|100401272|储存 2 次，攻击 -42.5%|攻击 +12%，冷却 -10%|\n\n'
        '原生 0x472F69 查开关，0x4742D2 和 0x474313 取周期和容量，0x1A54F0E 在经过时间超过周期时回充。'
        '适配使用旧端静态取值、已修正的主冷却与当前恢复速度。命中和退出共用一次扣层。'
        '无额外冷却修正时，满层在第 0 秒和第 5 秒各释放一次，第三次应被阻止。'
        '第一次回充应在刚超过 25 秒时可用，点亮附加选项后改为刚超过 22.5 秒。'
        '换下护石后，新施放应恢复单次冷却。实际穿戴、面板刷新、最终伤害和服务器同步需进图复核。\n',
        encoding='utf-8-sig')
