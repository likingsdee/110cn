"""0D0DF6E9 Chaser compatibility, native mastery bridge and 34.3.6.2 table audit."""
from pathlib import Path
from subprocess import run
from tempfile import TemporaryDirectory
import csv

import battle_review_levels as old
from battle_eleven import path
from battle_stage import LAB
from battle_stage_talisman import decode
from battle_ten import check, digest, encode, tokens
from chaser_eight_text import CHINESE

BASE = LAB / 'BattleMage-Native362'
SOURCE = BASE / 'reference362'
ASM = Path(__file__).resolve().parents[2] / 'Plugins/BattleMage110/battle_362_chaser.asm'
AREA = 0xde18000
SPAWN = 0x4f52cd8
EXTRA = 0x4f81910
MASTERY = 0x481c440
CHASER = old.CHASER
SUPER = old.RECORDS[123]
SUPER_HASH = 'dbfa0054191f3cd99f86d74bf45690d7518f69f9583ed9181dc3524013021fba'
LEVEL, STATIC = old.LEVEL, old.STATIC


def source(name):
    return old.sections((SOURCE / (name + '.txt')).read_text(encoding='utf-8-sig'))


def changes(a):
    check(path(a, CHASER) == 'skill/mage/chaser.skl' and digest(a.raw(CHASER)) == old.BASE_HASH
          and digest(a.raw(SUPER)) == SUPER_HASH, 'Chaser requires 0D0DF6E9')
    ref = source('skill/mage/chaser.skl')
    table = old.matrix(ref[LEVEL])
    skill = tokens(a, CHASER)
    view = decode(a, skill)
    for field, before, after in (('purchase cost', [15], [0]), ('maximum level', [70], [11]),
                                 ('growtype maximum level', [0,0,0,60,0,0], [0,0,0,1,0,0])):
        check(old.numbers(view, field) == before and ref[field] == after, '320 ' + field)
        start = view.index('[' + field + ']') + 1
        skill[start:start+len(before)] = [(0, n) for n in after]
    # The 110 reader expects 19 columns. 362 has nine. Its last column is
    # the generation interval, not the old elemental field occupying slot 8.
    prev = old.matrix(old.numbers(view, LEVEL))
    check(len(prev) == 70 and len(prev[0]) == 19 and len(table) == 20 and len(table[0]) == 9,
          '320 rank table dimensions')
    start = view.index('[level info]') + 2
    for rank, row in enumerate(table[:11]):
        out = prev[rank + 47].copy()
        check([out[k] for k in old.BUFFS] == [row[0], *row[2:8]], '320 buff rank')
        out[1] = row[1]  # Unscaled. The executable calls the live 174 helper.
        j = start + rank * 19
        skill[j:j+19] = [(0, v) for v in out]
    start = view.index('<12::Chaser_level_property>') + 1
    end = view.index('[/level property]', start)
    check(end-start == 60, '320 property fields')
    skill[start:end] = [pair for k in (1,0,18,19,17,13,6,7,15)
                        for pair in skill[start+3*k:start+3*k+3]]
    # Keep all other old static indices, including the slot the previous
    # client uses for its two-orb threshold. Only the PvE branch reads this.
    ref123 = source('skill/mage/superchaser.skl')
    super_skill = tokens(a, SUPER)
    j = decode(a, super_skill).index('[static data]') + 2
    check(super_skill[j] == (0, 100) and ref123[STATIC][:2] == [9, 1], '123 static slot 1')
    super_skill[j] = (0, ref123[STATIC][1])
    return {CHASER: encode(skill), SUPER: encode(super_skill)}


def labels(a):
    values = old.labels(a)
    values.update({
        'Chaser_special_option':
            r'- 15级可学，消耗0 SP，精通1级，上限11级。\n'
            r'- 普通炫纹的攻击力受基础精通影响。\n'
            r'- 与炫纹发射共用0.5秒冷却，同一次命中可选普通或超级炫纹。\n'
            r'- 自动炫纹提供周期生成，命中可额外生成，上限为9颗。',
        'fusionchaser_explain':
            '命中敌人后按技能键立即发射。融合自身最多9颗炫纹，不足2颗时尝试补足。超过2颗时，每多融合1颗，攻击力增加1%。',
        'fusionchaser_level_property':
            r'超级炫纹基础攻击力（2颗） <int>%%\n第3颗起每颗额外增加1%%，最多增加7%%'})
    return values


def exe_changes(image: bytes) -> list[tuple[int, bytes, bytes]]:
    check(len(image) >= AREA+0x1000 and not any(image[AREA:AREA+0x1000]), 'Missing 362 Chaser page')
    check(digest(image[MASTERY:0x481c5eb]) ==
          '77789743eccf60527b7c63114b46a3b8d9499152ffceba384190292d85291c7d',
          'Unexpected old mastery implementation')
    check(image[SPAWN-10:SPAWN+14].hex() == '0f28d6418d5102488bcbe8a37facff8bd8488b8f902c0100'
          and image[EXTRA-3:EXTRA+7].hex() == '4889c1e850b7fcff31d2', 'Chaser call sites')
    with TemporaryDirectory() as temp:
        output = Path(temp) / 'chaser.bin'
        run(['nasm', '-Werror', '-f', 'bin', '-o', output, ASM], check=True, timeout=30)
        binary = output.read_bytes()
    edits = []
    for pos, opcode in ((SPAWN, 0xe9), (EXTRA, 0xe8)):
        data, binary = binary[:5], binary[5:]
        target = pos + 5 + int.from_bytes(data[1:], 'little', signed=True)
        check(data[0] == opcode and AREA <= target < AREA+0x1000, 'Chaser branch target')
        edits.append((pos, image[pos:pos+5], data))
    check(0 < len(binary) <= 0x1000, 'Chaser page size')
    return edits + [(AREA, bytes(len(binary)), binary)]


def references():
    with (BASE / 'audit/skills.csv').open(encoding='utf-8-sig', newline='') as f:
        rows = list(csv.reader(f))[1:]
    docs = {int(i): (name, file, source(file) if file.startswith('skill/') else None)
            for i, name, file, *_ in rows}
    check(len(rows) == len(docs) == 84 and [i for i, (_, _, ref) in docs.items() if ref is None] == [156]
          and sum(len(old.matrix(ref[LEVEL])) for _, _, ref in docs.values() if ref) == 2855,
          'Incomplete 34.3.6.2 skill set')
    return docs


NOTES = {**old.NOTES,
    123: '基础系数取第0列。第3颗起取静态列1的1%，最多7%。保留旧端七列布局和补球、消耗、冷却分流。',
    320: '保留旧端19列。前11级七项增益与攻击列对应新版。发射由39提供，产球由40负责。普通炫纹按角色动态精通计算。',
    398: '逐级表按新版原位。五列段数按5、1、1、1、15核表，实际命中需进图验证。',
    406: '斩击系数等于第0列，第1列为0。此处只比技能表。'}


def compare(i, live, ref):
    if i == 156:
        return '新版目录未登记，旧入口保留'
    rows, late = old.matrix(live[LEVEL]), old.matrix(ref[LEVEL])
    if i == 320:
        check(len(rows) == 70 and len(late) == 20 and
              all(x[:7] + [x[18]] == y[:8] for x, y in zip(rows[:11], late[:11], strict=True)),
              '320 rank mapping')
        return '1～11级攻击和七项增益一致'
    if i in (398, 406):
        check(len(late) == 70 and rows == late, f'{i} 34.3.6.2 levels')
        if i == 406:
            check(all(x > 0 and y == 0 for x, y in rows), '406 slash only')
        return '逐级表一致'
    return old.compare(i, live, ref, None)


def verify(a, b, folder):
    folder = Path(folder)
    docs = references()
    idx = old.indexes(b)
    check(set(idx) == set(docs), '362 tree mismatch')
    check(all(b.raw(i) == data for i, data in changes(a).items()), '320/123 readback')
    lang = b.raw(CHINESE[0]).decode('utf-16le')
    check(all(key + '>' + value + '\r\n' in lang for key, value in labels(a).items()), 'Chaser labels')
    live = old.native(b, CHASER)
    check(live['purchase cost'] == [0] and live['required level'] == [15] and
          live['maximum level'] == [11] and live['growtype maximum level'] == [0,0,0,1,0,0] and
          live['consume MP'] == [0,0] and not live['cool time'] and
          old.native(b, old.RECORDS[39])['cool time'] == [500,500] and
          old.native(b, SUPER)[STATIC][1] == 1, 'Chaser learning and launch')
    mastery = old.native(b, old.BASIC)
    check(old.factor(b) == 10253 and mastery[STATIC][0] == 1 and
          mastery == source('skill/mage/basicattackup.skl'), '174 mode, rates or units')
    for rid in (old.BASIC, old.RECORDS[39], old.RECORDS[40], idx[156]):
        check(a.raw(rid) == b.raw(rid), f'Untouched dependency {rid}')
    view = decode(b, tokens(b, CHASER))
    start = view.index('<12::Chaser_level_property>') + 1
    fields = view[start:view.index('[/level property]', start)]
    check(fields[1::3] == [1,18,0,10,0,2,6,5,3] and fields[0::3] == [-1,-1,0,10,-1,-1,-1,-1,-1],
          'Displayed 320 fields')
    prev, now = tokens(a, CHASER), tokens(b, CHASER)
    j = view.index('[pvp]')
    check(prev[j:start] == now[j:start] and old.matrix(live[LEVEL])[11:] ==
          old.matrix(old.native(a, CHASER)[LEVEL])[11:], '320 PvP and unused ranks')
    summary, detail = [], []
    fmt = old.fmt
    for i, rid in sorted(idx.items()):
        name, file, ref = docs[i]
        baseline, current = old.native(a, rid), old.native(b, rid)
        status = compare(i, current, ref)
        differences = [key + ' ' + fmt(current[key]) + ' → ' + fmt(ref[key]) for key in old.TAGS
                       if ref and current[key] != ref[key]]
        changed = [key for key in (*old.TAGS, STATIC, LEVEL) if current[key] != baseline[key]]
        before, actual = old.matrix(baseline[LEVEL]), old.matrix(current[LEVEL])
        target = old.matrix(ref[LEVEL]) if ref else []
        summary.append([i, name, status, len(actual), len(target) if ref else '—',
                        fmt(changed), '、'.join(differences) or ('一致' if ref else '未登记'),
                        ('一致' if current[STATIC] == ref[STATIC] else '不同') if ref else '未登记',
                        fmt(current[STATIC]), fmt(ref[STATIC]) if ref else '—',
                        NOTES.get(i, ''), path(b, rid), file])
        for j in range(max(len(before), len(actual), len(target))):
            note = ''
            if i == 320:
                note = '原始攻击列和七项增益一致，基础精通由客户端计算' if j < 11 else '超过等级上限'
            elif i == 398:
                note = '按5/1/1/1/15加权 ' + str(old.total(actual[j], (5,1,1,1,15)))
            detail.append([i, name, j+1, *(fmt(t[j] if j < len(t) else []) for t in (before, actual, target)), note])
    folder.mkdir(parents=True, exist_ok=True)
    for title, headers, rows in [
        ('技能数值核查', ['技能号','技能','地下城逐级表（列从0计）','本地行数','新版行数','本轮变化字段',
                     '学习与消耗差异（本地 → 新版）','静态参数','本地静态表','新版静态表','说明','本地记录','新版来源'], summary),
        ('技能逐级对照', ['技能号','技能','等级','0D0DF6E9','本次','34.3.6.2','说明'], detail)]:
        with (folder / (title + '.csv')).open('w', encoding='utf-8-sig', newline='') as f:
            csv.writer(f).writerows([headers, *rows])
    (folder / '炫纹与数值核查.md').write_text("""# 炫纹与技能表

## 换包前的角色处理

已有角色应在旧表仍生效时核对所有加点页、决斗页和 SP/TP。先退回 156 强化炫纹，再退掉 320 原有付费等级，保留系统赠送等级。不能退点的角色暂缓迁移。服务端按当前表退费，切换 0 SP 后再退无法返还历史 SP。此包不改存档，不会自动补点。通用上限也影响决斗场，本次沿用旧决斗场数值。

## 两种发射

普通炫纹的精通等级为 1，上限 11。1～11 级攻击列直接采用 34.3.6.2 的 247～300。新版 0x46C214 和 0x46C6FF 均先读等级列 1，再按类型 8 调 0x5149020。这里在旧端生成炫纹、写入攻击系数前调对应的 0x481C440，由该函数检查适用性、基础精通等级和动态倍率。保留旧端形态修正、普通发射 0 耗蓝、39 发射入口、40 产球和七项增益。装备等级加成、旧 TP、形态与实际伤害仍需实测。

超级炫纹遵循新版 0x4797F7～0x479855，额外数量乘静态列 1，再按百分比加到基础倍率。2、3、9 颗对应 100%、101%、107%。旧端发射时独立写入超级炫纹的攻击系数，不叠加普通炫纹的基础精通。

## 核查范围

技能树共 84 项。34.3.6.2 有 83 项登记、2,855 行地下城等级表。另核对了 174 基础精通的 200 行等级表与静态字段，两版一致。156 属于旧版兼容入口。逐级对照包含旧端保留行。共用技能 4、11、12、14～18、20、25 以及兼容入口 36、40 存在级表差异，未全局更改其他女法师职业。表结构差异、学习消耗和静态字段见同目录 CSV。此项核查不能证明命中次数、目标状态、装备乘区或实机总伤害。
""", encoding='utf-8')
    return {'tree': len(summary), 'reference': 83, 'reference_rows': 2855, 'rows': len(detail)}
