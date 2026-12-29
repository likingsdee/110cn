"""Read the 34.3.5.6 export, adapt Chaser to the 110 test client and audit its tree."""
from pathlib import Path
import csv
import json
import re

from battle_eleven import path
from battle_final_icons import RECORDS
from battle_stage_talisman import decode
from battle_ten import check, digest, encode, tokens
from battle_thirteen_tree import GRID, INDEX, LEGACY
from battle_twelve_levels import REFERENCE, OLD_HITS, ESTIMATED_HITS, total
from chaser_eight_text import CHINESE

CHASER = RECORDS[320]
BASIC = 3551001
BASE_HASH = '267a2fcb5e5913391ee44cceb8055f5ea12b9875e34b516d36b7a5b80b673937'
BASIC_HASH = '45ebec9c68aa77c1d39436a97eddceabc5ca91d614d00485d7bc603c582321a8'
CSV_HASH = 'b95040bfde9321cf4c31681a64e77c327c461b33333dea81b1f6e6422f5780f3'
TEXT_HASH = 'e03f0d33928ede2b4cc41cc46b0fa00501e456a083cb10178dc965cf030899eb'
LEVEL = 'level info'
STATIC = 'static data'
TAGS = ('purchase cost', 'special purchase cost', 'required level', 'required level range',
        'maximum level', 'growtype maximum level', 'awakening maximum level', 'consume MP', 'cool time')
# Old levels 48..58 exactly match the exported self-buffs for new levels 1..11.
# The eighth late column is old index 18. The ninth belongs to generation,
# not the old ice debuff. Generation is handled separately by 40 on this build.
BUFFS = (0, 2, 3, 4, 5, 6, 18)
CEILING = 11


def sources():
    table = REFERENCE.parent / '01-技能核验.csv'
    check(digest(table.read_bytes()) == CSV_HASH, 'Unknown late skill index')
    with table.open(encoding='utf-8-sig', newline='') as f:
        rows = list(csv.reader(f))[1:]
    docs = {int(row[0]): (row[1], row[14], (table.parent / row[14]).read_bytes()) for row in rows}
    check(set(docs) == set(RECORDS) and len(rows) == 53 and
          digest(b''.join(docs[i][2] for i in sorted(docs))) == TEXT_HASH, 'Late skill export changed')
    result = {i: (name, file, sections(raw.decode('utf8'))) for i, (name, file, raw) in docs.items()}
    extra = table.parent.parent / 'BattleMage-Review' / 'supplement.json'
    check(digest(extra.read_bytes()) == 'b5b23e58df1bb71195f7f81cab98ddaaf8b88746f23228f19684a0a552874fe2',
          'UTPro 34 supplemental skill export changed')
    for key, (name, file, text) in json.loads(extra.read_text(encoding='utf8')).items():
        check(int(key) not in result, 'duplicate reference')
        result[int(key)] = (name, file, sections(text))
    check(len(result) == 84, 'incomplete skill export')
    return result


def sections(s):
    # Numeric sections only. Keep repeated fields in occurrence order, including
    # the second [cool time] in 3's [reference skill] block.
    s = re.sub(r'//[^\n]*', '', s).split('[pvp]', 1)[0]
    out = {}
    for key in (*TAGS, STATIC, LEVEL):
        parts = re.findall(r'(?m)^[ \t]*\[' + re.escape(key) + r'\]([^\[]*)', s)
        out[key] = [int(n) for part in parts for n in part.split()]
    return out


def numbers(seq, key):
    end = seq.index('[pvp]') if '[pvp]' in seq else len(seq)
    result = []
    for j, value in enumerate(seq[:end]):
        if value == '[' + key + ']':
            for item in seq[j+1:end]:
                if not isinstance(item, (int, float)):
                    break
                result.append(item)
    return result


def matrix(values):
    if not values or values == [0]:
        return []
    w = values[0]
    check(w > 0 and (len(values)-1) % w == 0, 'Skill level layout')
    return [values[i:i+w] for i in range(1, len(values), w)]


def native(a, rid):
    seq = decode(a, tokens(a, rid))
    return {key: numbers(seq, key) for key in (*TAGS, STATIC, LEVEL)}


def factor(a):
    # BasicAttackUp.skl exposes a change rate. Level 1 is the 100% identity,
    # not +100%. All three ordinary/dash/jump columns agree at level 110.
    check(digest(a.raw(BASIC)) == BASIC_HASH, 'Unexpected Basic Attack Mastery')
    seq = decode(a, tokens(a, BASIC))
    table = matrix(numbers(seq, LEVEL))
    j = seq.index('[level property]')
    check(table[0] == [1000]*3 and table[109] == [10253]*3 and
          seq[j+4:j+6] == [-1, 0] and abs(seq[j+6]-.1) < 1e-6, 'Mastery unit')
    return table[109][0]


def scaled(row, rate):
    return (row[1] * rate + 500) // 1000


def labels(a):
    check(path(a, CHINESE[0]) == CHINESE[1], 'Chinese skill dictionary')
    return {'Chaser_explain':
            r'    普通攻击或技能命中后，可发射炫纹攻击目标。炫纹命中会强化自身，效果持续一定时间。\n\n'
            r'    开启自动炫纹后，炫纹会定时生成，攻击命中也可额外生成。\n'
            r'    消耗炫纹的技能、觉醒技能和炫纹自身命中不会提供新的发射机会。',
            'Chaser_level_property':
            r'炫纹物理攻击力 <int>%%\n炫纹持续时间 <float1>秒\n生成数量上限 <int>颗\n'
            r'最远发射距离 <int>px\n\n[命中增益]\n持续时间 <float1>秒\n'
            r'基本攻击力和技能攻击力增加率 <float1>%%\n移动速度增加率 <float1>%%\n'
            r'攻击速度增加率 <float1>%%\n物理和魔法暴击率增加率 <float1>%%',
            'Chaser_special_option':
            r'- 15级可学，消耗0 SP，精通1级，上限11级。\n'
            r'- 地下城测试按110级基础精通折算攻击力。\n'
            r'- 与炫纹发射共用0.5秒冷却，同一次命中可选普通或超级炫纹。\n'
            r'- 自动炫纹提供周期生成，命中可额外生成，上限为9颗。'}


def changes(a):
    check(digest(a.raw(CHASER)) == BASE_HASH and path(a, CHASER) == 'skill/mage/chaser.skl',
          'Expected 0D0DF6E9 Chaser')
    ref = sources()[320][2]
    t = tokens(a, CHASER)
    seq = decode(a, t)
    for key, old, wanted in (('purchase cost', [15], [0]), ('maximum level', [70], [11]),
                             ('growtype maximum level', [0,0,0,60,0,0], [0,0,0,1,0,0])):
        j = seq.index('[' + key + ']') + 1
        check(numbers(seq, key) == old and ref[key] == wanted, 'Chaser ' + key)
        t[j:j+len(old)] = [(0, v) for v in wanted]
    old = matrix(numbers(seq, LEVEL))
    late = matrix(ref[LEVEL])
    rate = factor(a)
    check(len(old) == 70 and len(old[0]) == 19 and len(late) == 20 and len(late[0]) == 9,
          'Chaser table widths')
    start = seq.index('[level info]') + 2
    for j, row in enumerate(late[:CEILING]):
        # Preserve the old reader's five elemental ancillary effects at the
        # matching buff rank. Do not feed a nine-column row to a 19-column reader.
        adapted = old[j+47].copy()
        check([adapted[k] for k in BUFFS] == [row[k] for k in (*BUFFS[:-1], 7)], 'Chaser buff rank')
        adapted[1] = scaled(row, rate)
        p = start + j*19
        t[p:p+19] = [(0, v) for v in adapted]
    # Keep the 110 value descriptors and remove retired elemental options
    # from the tooltip. No new client token format is needed.
    start = seq.index('<12::Chaser_level_property>') + 1
    stop = seq.index('[/level property]', start)
    check(stop-start == 3*20, 'Chaser property block')
    t[start:stop] = [pair for n in (1,0,18,19,17,13,6,7,15)
                     for pair in t[start+3*n:start+3*n+3]]
    return {CHASER: encode(t)}


def indexes(a):
    raw = decode(a, tokens(a, INDEX))
    skills = {n: 'skill/' + name.replace('\\', '/').lower()
              for n, name in zip(raw[::2], raw[1::2], strict=True)}
    paths = {path(a, i): i for i in range(3550900, 3551390)}
    ids = {i for page in GRID for i in (*GRID[page], *LEGACY[page])}
    records = {i: paths[skills[i]] for i in ids}
    check(len(records) == 84 and all(records[i] == v for i, v in RECORDS.items())
          and paths[skills[174]] == BASIC, 'Unexpected skill tree routes')
    return records


def fmt(values):
    return ' '.join(str(v) for v in values) or '—'


def compare(i, live, late, rate):
    if i == 156:
        return '新版目录已移除，仅存旧文件'
    if not late:
        return '无晚期导出'
    ref = matrix(late[LEVEL])
    rows = matrix(live[LEVEL])
    if i == 320:
        check(len(rows) == 70 and len(ref) == 20 and
              all(row[1] == scaled(y, rate) and [row[k] for k in BUFFS] == [*y[:1], *y[2:8]]
                  for row, y in zip(rows[:CEILING], ref[:CEILING], strict=True)), '320 adaptation')
        return '1～11级按110级基础精通折算'
    if i == 35:
        check(len(ref) == 30 and all([x[0], x[1], x[4], x[2]] == y
              for x, y in zip(rows[:30], ref, strict=True)), 'Mastery columns')
        return '0/1/4/2列对应晚期0～3列，共30级'
    if i in (112, 123, 305):
        cols = {112:(4, 5), 123:(0,), 305:(0, 1)}[i]
        check(len(ref) == 70 and all(all(x[k] == y[0] for k in cols)
              for x, y in zip(rows, ref, strict=True)), 'Damage columns ' + str(i))
        return '/'.join(map(str, cols)) + '列各自等于晚期第0列，不相加'
    if i == 398:
        check(len(ref) == 70 and all(total(x, OLD_HITS) == total(y, ESTIMATED_HITS)
              for x, y in zip(rows, ref, strict=True)), 'Estimated 398 totals')
        return '按假设命中数加权相等，需核实实际段数'
    if not rows and not ref:
        return '均无逐级表'
    if rows == ref:
        return '逐级表一致'
    if rows and len(rows) == len(ref) and len(rows[0]) == len(ref[0]):
        diff = [j for j in range(len(rows[0])) if any(x[j] != y[j] for x, y in zip(rows, ref))]
        return '差异列 ' + fmt(diff)
    return '表结构不同'


NOTES = {
    4: '全女法共用，晚期第0列约高5%，未覆盖其他转职。',
    12: '全女法共用，晚期第0列约高5%，另受基础精通影响。',
    14: '全女法共用，晚期第0、1、5、6、7列约高5.2%。',
    35: '合并精通沿用旧矛、棍棒入口。静态参数与适用武器需另测。',
    36: '晚期上限为0，保留旧棍棒入口兼容已学等级。',
    39: '晚期停用，测试版承担320的0.5秒普通发射冷却。',
    40: '晚期停用，测试版继续承担定时产球和命中生成。',
    67: '晚期等级配置已变，保留原记录。',
    112: '核对每次斩击基础系数。储存次数、护石增伤、TP和冷却需分开验。',
    123: '核对两球基础伤害。实际还受消耗数、TP和目标状态影响。',
    128: '晚期停用，兼容旧角色记录。',
    156: '公告删除，旧页仍能退点，前置320一级。单测时先退净此项。',
    305: '需另核第9级追加倍率，不按两列累加。',
    320: '保留0耗蓝和39发射入口，7项增益按新表，定时产球由40负责。',
    398: '逐级表五列顺序和命中数不同，需双朝向实测。',
    406: '第0列即整次斩击，第1列为0。逐级一致仅指技能表。',
}


def audit(a, b, folder, docs):
    rate = factor(b)
    names = dict(line.split('>', 1) for line in b.raw(CHINESE[0]).decode('utf-16le').splitlines() if '>' in line)
    summary, detail = [], []
    for i, rid in sorted(indexes(b).items()):
        seq = decode(b, tokens(b, rid))
        key = seq[seq.index('[name]')+1]
        old, now = native(a, rid), native(b, rid)
        name, file, ref = docs.get(i, (names.get(key[5:-1], key), '', None))
        status = compare(i, now, ref, rate)
        fields = [key + ' ' + fmt(now[key]) + ' → ' + fmt(ref[key]) for key in TAGS
                  if ref and now[key] != ref[key]]
        changed = [t for t in (*TAGS, STATIC, LEVEL) if old[t] != now[t]]
        before, rows, target = matrix(old[LEVEL]), matrix(now[LEVEL]), matrix(ref[LEVEL]) if ref else []
        summary.append([i, name, status, len(rows), len(target) if ref else '—',
                        fmt(changed), '、'.join(fields) or ('一致' if ref else '无导出'),
                        ('一致' if now[STATIC] == ref[STATIC] else '不同') if ref else '无导出',
                        fmt(now[STATIC]), fmt(ref[STATIC]) if ref else '—',
                        NOTES.get(i, ''), path(b, rid), file])
        for j in range(max(len(rows), len(target))):
            row = rows[j] if j < len(rows) else []
            other = target[j] if j < len(target) else None
            note = ''
            if i == 320:
                note = '超出新等级上限，不参与核对' if j >= CEILING else (
                    f'攻击 {other[1]} × {rate}/1000 ≈ {row[1]}，7项增益相等')
            elif i == 398:
                note = f'按假设段数加权 {total(row, OLD_HITS)} = {total(other, ESTIMATED_HITS)}'
            detail.append([i, name, j+1, fmt(before[j] if j < len(before) else []), fmt(row), fmt(other or []), note])
    for title, headers, rows in [
        ('技能数值核查', ['技能号','技能','地下城逐级表（列从0计）','本地行数','晚期行数','本轮变化字段',
                     '学习与消耗差异（本地 → 晚期）','静态参数','本地静态表','晚期静态表','说明','本地记录','晚期来源'], summary),
        ('技能逐级对照', ['技能号','技能','等级','0D0DF6E9','本次','34.3.5.6','说明'], detail)]:
        with (folder / (title + '.csv')).open('w', encoding='utf-8-sig', newline='') as f:
            csv.writer(f).writerows([headers, *rows])
    return len(summary), len(detail)


def verify(a, b, folder):
    folder = Path(folder)
    docs = sources()
    check(b.raw(CHASER) == changes(a)[CHASER], 'Unexpected Chaser edits')
    check(all(key + '>' + value + '\r\n' in b.raw(CHINESE[0]).decode('utf-16le')
              for key, value in labels(a).items()), 'Chaser tooltip not merged')
    live = native(b, CHASER)
    check(live['purchase cost'] == [0] and live['required level'] == [15] and
          live['maximum level'] == [11] and live['growtype maximum level'] == [0,0,0,1,0,0] and
          live['consume MP'] == [0,0] and not live['cool time'] and
          native(b, RECORDS[39])['cool time'] == [500,500], 'Chaser entry and launch')
    for rid in (BASIC, RECORDS[39], RECORDS[40], 3551039):
        check(a.raw(rid) == b.raw(rid), 'Chaser dependency changed')
    prev = tokens(a, CHASER)
    result = tokens(b, CHASER)
    view = decode(b, result)
    start = view.index('<12::Chaser_level_property>')+1
    fields = view[start:view.index('[/level property]', start)]
    check(fields[1::3] == [1,18,0,10,0,2,6,5,3] and
          fields[0::3] == [-1,-1,0,10,-1,-1,-1,-1,-1], 'Chaser displayed values')
    j = decode(a, prev).index('[pvp]')
    check(j == view.index('[pvp]') and prev[j:start] == result[j:start]
          and prev[decode(a, prev).index('[/level property]'):] == result[view.index('[/level property]'):]
          and matrix(live[LEVEL])[CEILING:] == matrix(native(a, CHASER)[LEVEL])[CEILING:],
          'Chaser PvP tables or reserved levels changed')
    count, rows = audit(a, b, folder, docs)
    base = matrix(native(a, CHASER)[LEVEL])[47][1]
    first, last = (matrix(live[LEVEL])[j][1] for j in (0, CEILING-1))
    check((base, first, last) == (1925, 2532, 3076), 'Chaser rank endpoints')
    (folder / '数值说明.md').write_text(f"""# 战斗法师数值核查

对比 0D0DF6E9、本次回读与 34.3.5.6 的 UTPro 导出。技能树含兼容入口共 {count} 项，读取 {len(docs)} 份对应资料。其中补读的 31 份经晚期技能目录核实，30 份同编号同路径，156 仅存旧文件、已从目录移除。逐级对照共 {rows} 行，列号从 0 开始。核查限地下城等级表、静态参数及学习和消耗字段。无逐级表的 TP 等技能需另外核对实际倍率。改版依据见[国服 3 月 21 日公告](https://dnf.qq.com/cp/a20240321balance/)。

## 换包前

已有角色须在旧表生效时先核对各加点页、决斗页和原有 SP/TP，退掉付费炫纹等级。若 156 强化炫纹挡住退到零级，先退 156，再退付费的 320，保留系统赠送等级。不能正常退点的角色暂缓迁移。服务端 LocalSkills.Train 按当前表退费，换为 0 SP 后再退不会返还历史花费。若 48 级全为付费，原耗费为 720 SP。此包不改存档、不自动补点。换包后应使用同版本服务端技能表核对重新学习消耗为零，普通学习上限 1，含外部等级加成上限 11。通用上限也影响决斗场，旧决斗场表保留，不含新版决斗场平衡。

## 炫纹

测试对象为 110 级角色。旧客户端仍读 19 列，晚期表有 9 列。新 1～11 级的持续时间和增益七项与旧 48～58 级对应列逐项相同。旧属性附带效果沿用对应等级，旧第 18 列接晚期第 7 列。第 8 列产球间隔不写入旧减速字段，仍沿用自动炫纹。兼容旧 TP 入口保留。旧表 12～70 级为保留数据，不能用于本轮对比。

公告要求炫纹受基础精通影响。旧 174 说明仅列普攻、前冲、跳跃和天击。此包假定旧普通发射没有另外乘上基础精通。取本地基础精通的基本攻击力变化率，第 1 级为 1000 × 0.1% = 100%，第 110 级为 10253 × 0.1% = 1025.3%。按总倍率计算并四舍五入，1 级 247 → {first}，11 级 300 → {last}。该折算不动态跟随角色等级、装备和基础精通 TP，未验证额外乘区。不应直接推广到其他等级。

实测请在 110 级、同装备、同形态、同目标、同球型、同增益下，先去掉 156 与基础精通 TP，分别记录普通发射键与炫纹本体键一次发射的非溢出伤害。对照旧 48 级炫纹的攻击列 {base} 与本次 1 级 {first}，固定其余乘区后预计约 {first/base:.3f} 倍。再分别加基础精通 TP 和炫纹等级，检查有无漏乘、重复乘算或旧 TP 叠加。实测若不符，优先复核倍率来源。

## 尚需补证

龙牙、天击、落花掌共用女法师记录。晚期攻击列约高 5%～5.2%，本轮保留共用表，需隔离其他转职后才能单独补齐。三觉沿用旧五列段数 4/5/1/15/1，晚期估计为 5/1/1/1/15，70 级加权结果逐级相等，仍需实测命中次数。二觉斩击表已包含全部目标系数，伤痕列为零。护石、TP、被动乘区、目标状态、实际命中次数及整套输出不能由表值单独确认。
""", encoding='utf-8')
    return {'tree': count, 'reference': len(docs), 'rows': rows}
