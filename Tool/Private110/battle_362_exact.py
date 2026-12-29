"""Battle Mage PvE shared skills and Chaser timer for the 0D0DF6E9 bridge."""

import csv
import mmap
from pathlib import Path
from struct import pack, unpack_from
from subprocess import run
from tempfile import TemporaryDirectory

from battle_362_chaser import LEVEL, STATIC, old, references
from battle_ten import check, digest

ASM = Path(__file__).resolve().parents[2] / 'Plugins/BattleMage110/battle_362_exact.asm'
AREA, LIMIT = 0xde19000, 0xde1f000
LOAD, TIMER = 0x4a219e4, 0x4f7b24f
RANKS, SLOTS = 70, 26 * 32
COLUMNS = {
    4: (0,), 11: (4, 5), 12: (0,), 14: (0, 1, 5, 6, 7),
    15: (0, 1), 16: (0, 1), 17: (0, 1), 18: (0, 1),
    20: (8, 14, 16, 19), 25: tuple(range(13, 30, 2)),
}
PERIODS = (7500, 7000, 6500, 6000, 5500, 5000, 5000, 5000, 5000, 5000, 5000)
# Keep only the immutable 8 KiB data from the validated PVF between build steps.
_payload = None


def _tables(archive, docs):
    ids = old.indexes(archive)
    slots = bytearray(SLOTS)
    differences = []
    for skill, cols in COLUMNS.items():
        live = old.native(archive, ids[skill])
        ref = docs[skill][2]
        rows = old.matrix(live[LEVEL])
        late = old.matrix(ref[LEVEL])
        check(len(rows) == RANKS and len(late) == RANKS + int(skill == 25)
              and live[STATIC] == ref[STATIC] and live['maximum level'] == ref['maximum level'] == [30 if skill == 12 else 70]
              and all(len(a) == len(b) for a, b in zip(rows, late)), f'{skill} shared layout')
        check(tuple(j for j in range(len(rows[0])) if any(a[j] != b[j] for a, b in zip(rows, late)))
              == cols, f'{skill} changed columns')
        for j in cols:
            slots[skill * 32 + j] = 1 + len(differences) // RANKS
            differences.extend(b[j] - a[j] for a, b in zip(rows, late))
    periods = tuple(r[8] for r in old.matrix(docs[320][2][LEVEL])[:11])
    check(periods == PERIODS and len(differences) == 2100 and all(differences),
          'Unexpected 362 rank or timer data')
    return pack('<11I', *periods), bytes(slots) + pack('<2100f', *differences)


def changes(a):
    global _payload
    _payload = _tables(a, references())
    # These records also serve the other Mage subclasses. No global PVF edit.
    return {}


def labels(a):
    return {}


def _ensure_tables():
    if _payload is None:
        from battle_review import load
        changes(load()[2])
    return _payload


def _assemble(tables):
    periods, columns = tables
    with TemporaryDirectory() as tmp:
        (Path(tmp) / 'periods.bin').write_bytes(periods)
        (Path(tmp) / 'columns.bin').write_bytes(columns)
        run(['nasm', '-Werror', '-f', 'bin', '-o', 'exact.bin', ASM], cwd=tmp, check=True, timeout=30)
        raw = (Path(tmp) / 'exact.bin').read_bytes()
    rank, timer, code = raw[:6], raw[6:14], raw[14:]
    check(AREA + len(code) <= LIMIT and code[0x3c0:0x3ec] == periods and code[0x400:] == columns
          and code[:6] == bytes.fromhex('f3420f1034ba'), 'Shared skill data alignment')
    for site, branch, opcode in ((LOAD, rank, 0xe9), (TIMER, timer, 0xe9)):
        dest = site + 5 + int.from_bytes(branch[1:5], 'little', signed=True)
        check(branch[0] == opcode and AREA <= dest < AREA + 0x3c0, 'Invalid shared skill branch')
    return ((LOAD, rank), (TIMER, timer), (AREA, code))


def exe_changes(image):
    patches = _assemble(_ensure_tables())
    end = AREA + len(patches[-1][1])
    check(len(image) >= end and not any(image[AREA:end]), 'Shared skill area occupied or absent')
    check(digest(image[0x4a21880:0x4a22113]) ==
          '7c4c82a83c5f8d60525ed8e5a4ccce96f8c1db92dfeb95bc7193a2aa04429487'
          and digest(image[0x4f63470:0x4f635b4]) ==
          '0a9a0c3112d7ba848c5d1bbd626261a211a08896e68705ccb30004737c10d81c'
          and digest(image[0x4f7b23c:0x4f7b364]) ==
          'e348df02feb2aba467bfc56e9620b939640f7a0a5318d3b47a2c57b7b14f7d2c',
          'Unexpected level getter or auto-chaser setup')
    return [(pos, bytes(image[pos:pos+len(data)]), data) for pos, data in patches]


def verify_image(image, tables=None):
    check(digest(image[0x2a30968:0x2a30a0f]) ==
          '107f59f0201301bac0565d5b072fffd10d324b7319792f1f85f0e048f25d132e'
          and image[0x748c734:0x748c738] == pack('<f', 1.0), 'Unexpected 305 branch or factor')
    edits = _assemble(tables or _ensure_tables())
    for pos, data in edits:
        check(image[pos:pos+len(data)] == data, f'Executable skill readback {pos:x}')
    return image[AREA+0x3c0:AREA+0x3ec], image[AREA+0x400:AREA+len(edits[-1][1])]


def _effective(columns, skill, rows):
    result = []
    for lv, row in enumerate(rows):
        out = list(row)
        for j in range(min(32, len(row))):
            slot = columns[skill * 32 + j]
            if slot:
                diff, = unpack_from('<f', columns, SLOTS + 4 * ((slot - 1) * RANKS + lv))
                check(diff.is_integer(), 'Fractional rank delta')
                out[j] += int(diff)
        result.append(out)
    return result


def _compatibility(b, ids, docs):
    route = {i: old.native(b, ids[i]) for i in (35, 36, 39, 40, 320)}
    main = old.matrix(docs[35][2][LEVEL])
    for skill, cols in ((35, (0, 1, 4, 2)), (36, (0, 1, 3, 5))):
        check(route[skill]['maximum level'] == [30] and len(main) == 30 and
              [[r[k] for k in cols] for r in old.matrix(route[skill][LEVEL])[:30]] == main,
              f'{skill} mastery route')
    check(all(docs[i][2]['maximum level'] == [0] for i in (36, 39, 40))
          and route[39]['cool time'] == docs[320][2]['cool time'] == [500, 500]
          and route[40]['maximum level'] == [11] and route[320]['maximum level'] == [11]
          and all(v[2:4] == [1000, 1000] for v in old.matrix(route[40][LEVEL])[:11]),
          'Legacy launch, generation or mastery entry')
    return route


def _write_reports(folder, updates, rows):
    folder.mkdir(parents=True, exist_ok=True)

    def write(file, records):
        with file.open('w', encoding='utf-8-sig', newline='') as fp:
            csv.writer(fp).writerows(records)

    write(folder / '战法生效数值.csv', [
        ['技能号', '技能', '等级', '读取入口', '本次PVF原始行', '战法地下城适配后', '34.3.6.2对照行', '说明'],
        *rows])
    report = folder / '技能数值核查.csv'
    if report.exists():
        with report.open(encoding='utf-8-sig', newline='') as fp:
            records = list(csv.reader(fp))
        check(len(records) == 85, 'Unexpected 362 skill audit')
        for row in records[1:]:
            if int(row[0]) in updates:
                row[2], row[10] = updates[int(row[0])]
        write(report, records)
    report = folder / '炫纹与数值核查.md'
    if report.exists():
        md = report.read_text(encoding='utf-8')
        md = md.replace('共用技能 4、11、12、14～18、20、25 以及兼容入口 36、40 存在级表差异，未全局更改其他女法师职业。',
                        '十项共用技能与 35、36、39、40、305、320 的兼容路径见《战法生效数值.csv》。'
                        '《技能逐级对照.csv》记录两端原始表。')
        report.write_text(md, encoding='utf-8')


def verify(a, b, folder, image=None):
    docs = references()
    ids = old.indexes(b)
    tables = _tables(a, docs)
    check(tables == _tables(b, docs), 'Changed shared skill records')
    for i in (*COLUMNS, 35, 36, 39, 40):
        check(a.raw(ids[i]) == b.raw(ids[i]), f'Shared or legacy PVF record {i}')
    folder = Path(folder)
    if image is None and (folder / 'DNF.exe').exists():
        with (folder / 'DNF.exe').open('rb') as fp, mmap.mmap(fp.fileno(), 0, access=mmap.ACCESS_READ) as exe:
            return verify(a, b, folder, exe)
    periods, columns = verify_image(image, tables) if image is not None else tables
    route = _compatibility(b, ids, docs)
    details, updates = [], {}

    def append(i, rank, entry, actual, effective, target):
        check(effective == target, f'Skill {i} rank {rank} readback')
        details.append([i, docs[i][0], rank, entry, old.fmt(actual), old.fmt(effective),
                        old.fmt(target), updates[i][1]])

    for i, changed in COLUMNS.items():
        live = old.native(b, ids[i])
        source = old.matrix(live[LEVEL])
        dest = old.matrix(docs[i][2][LEVEL])
        note = '战法地下城读取等级表时逐级修正第 ' + old.fmt(changed) + ' 列，保留后续装备与 TP 计算。'
        if docs[i][2]['growtype maximum level'][3] == 0:
            note += '新版战法不可学习，本端兼容已学记录。'
        if i == 25:
            note += '新版第 71 行超过两端等级上限。'
        if i == 12:
            note += '两端上限为 30，另核对 40 行冗余数据。'
        updates[i] = ('战法地下城读取值逐级一致', note)
        result = _effective(columns, i, source)
        for rank, (raw, value, target) in enumerate(zip(source, result, dest[:70], strict=True), 1):
            append(i, rank, '等级表', raw, value, target)

    for i, order in ((35, (0, 1, 4, 2)), (36, (0, 1, 3, 5))):
        updates[i] = ('映射至新版 35 的 30 级逐级表',
                      f'本地第 {old.fmt(order)} 列对应新版 35 第 0 至 3 列。保留已测双精通入口。')
        for rank, (raw, target) in enumerate(zip(old.matrix(route[i][LEVEL])[:30],
                                                  old.matrix(docs[35][2][LEVEL]), strict=True), 1):
            append(i, rank, '新版 35', raw, [raw[k] for k in order], target)
    updates[305] = ('两种攻击类型各自对应新版第 0 列',
                    '301 决定读取第 1 或第 0 列，原分支各乘 1.0。第 9 级跃升已包含在等级表内。')
    quasar = old.matrix(old.native(b, ids[305])[LEVEL])
    target305 = old.matrix(docs[305][2][LEVEL])
    check([x[0] for x in target305[7:10]] == [242670, 290531, 314126], '305 level 9')
    for rank, (raw, target) in enumerate(zip(quasar, target305, strict=True), 1):
        check(raw[0] == raw[1], '305 alternate coefficient')
        append(305, rank, '301 两个分支择一', raw, raw[:1], target)
    updates[39] = ('按新版 320 普通发射冷却', '旧入口提供 500 毫秒冷却。普通发射保留实测零耗蓝。')
    cd = route[39]['cool time']
    append(39, '—', '冷却毫秒', cd, cd, docs[320][2]['cool time'])
    updates[40] = ('计时间隔按新版 320 的实际等级',
                   '保留自动炫纹开关、命中产球和数量上限。第 5 列的原计时间隔由 320 第 8 列接管。')
    updates[320] = ('1～11 级攻击、七项增益及周期一致',
                    '本地第 0～6、18 列加上客户端计时器参数，对应新版第 0～8 列。基础精通由原函数动态计算。')
    for rank, (raw, target) in enumerate(zip(old.matrix(route[320][LEVEL])[:11],
                                              old.matrix(docs[320][2][LEVEL])[:11], strict=True), 1):
        interval = unpack_from('<I', periods, (rank - 1) * 4)[0]
        append(40, rank, '320 等级对应的周期毫秒', [], [interval], target[8:9])
        append(320, rank, '等级表及周期', raw, raw[:7] + [raw[18], interval], target)
    _write_reports(folder, updates, details)
    return {'shared_rows': 700, 'corrected_cells': 2100, 'compatibility_rows': len(details)-700,
            'chaser_period_ms': list(PERIODS), 'exe_readback': image is not None}
