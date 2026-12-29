"""Read back the C12 skill tables against the independent UTPro CSV export.

With --candidate use the actual combined release. Without it, assemble a
levels-only image in memory so even this isolated check exercises the writer.
"""
import argparse
import csv
from collections import defaultdict
from pathlib import Path

from battle_ten import digest, restore, tokens
from battle_twelve_levels import changes

BASE = Path(__file__).resolve().parents[3]
REFERENCE = BASE / 'Lab' / 'BattleMage-UTPro34'
SKILLS = {69: 3551082, 398: 3551112, 406: 3550998}
ALIASES = {35: 3551246, 112: 3551222, 123: 3551125, 223: 3551126, 327: 3551223}
NOTES = {
    4: '共享基础技能，保留旧值', 12: '共享基础技能，保留旧值', 14: '共享基础技能，保留旧值',
    35: '旧双精通按既有逻辑取高', 36: '旧双精通按既有逻辑取高',
    40: '晚期分职业上限已清零，保留已测自动炫纹产球概率',
    69: '接入刺击速度、两处爆炸范围，不动攻击力和决斗场覆盖',
    112: '沿用终结伤害双槽映射', 123: '沿用旧融合入口及已测机能',
    223: '沿用旧强化入口', 327: '沿用旧强化入口',
    305: '晚期单列与旧双列均相同，保留旧结构',
    320: '表宽及行数不同，保留已测炫纹',
    398: '按推定总倍率折回旧段数，动作与实际判定另验',
    406: '单次斩击，伤痕倍率归零，旧控制行为不由数值表修改',
    416: '未找到旧同名记录，草人功能由其他模块处理',
}


def csv_rows(path):
    with path.open(encoding='utf-8-sig', newline='') as f:
        return list(csv.reader(f))[1:]


def write(path, header, rows):
    with path.open('w', encoding='utf-8-sig', newline='') as f:
        w = csv.writer(f)
        w.writerow(header.split('|'))
        w.writerows(rows)


def path_of(a, i):
    f, d, *_ = a.row(i)
    return (a.string(d) + '/' + a.string(f)).replace('\\', '/').lower()


def read_table(a, record):
    t = tokens(a, record)
    marks = {a.string(v): j for j, (k, v) in reversed(list(enumerate(t))) if k == 3}
    start = marks.get('[level info]', len(t))
    if start >= marks.get('[pvp]', len(t)):
        return [], (t, [])
    end = marks['[/level info]']
    width = t[start+1][1]
    body = t[start+2:end]
    assert not body or width > 0 and len(body) % width == 0
    rows = [[x[1] for x in body[j:j+width]] for j in range(0, len(body), width or 1)]
    if record in SKILLS.values():
        assert all(k == 0 for k, _ in body)
    return rows, (t[:start+2], t[end:])


def verify_row(i, old, late, now):
    if i == 69:
        assert now == late
        assert {n for n, pair in enumerate(zip(now, old, strict=True)) if pair[0] != pair[1]} == {2, 3, 5}
        return None, None, None
    if i == 406:
        assert len(now) == 2 and now == late and now[1] == 0
        assert abs(sum(late) / sum(old) - 1.5225) < .000004
        return sum(old), sum(late), sum(now)
    assert i == 398
    def legacy(x):
        return x[0]*4 + x[1]*5 + x[2] + x[3]*15 + x[4]
    goal = late[0]*5 + sum(late[1:4]) + late[4]*15
    assert abs(goal / legacy(old) - 1.113) < .00004
    assert legacy(now) == goal
    assert all(abs(now[j] - goal * old[j] / legacy(old)) <= .5 for j in range(4))
    assert abs(now[4] - goal * old[4] / legacy(old)) <= 13
    return legacy(old), goal, legacy(now)


def main(candidate, output):
    env = restore.pvf.Client100Envelope((BASE/'input/sk.dat').read_bytes(),
                                        BASE/'server/Server/Data/Client110Profile.json')
    original = (BASE/'Lab/BattleMage-C10.1/pvf/Script.pvf').read_bytes()
    assert digest(original) == '9f00c6e8e535c9e9d7c6c87b1bc6016becea662141d976f0888434a2531ed1e1'
    a = restore.pvf.Archive(original, env)
    edits = changes(a)
    assert set(edits) == set(SKILLS.values())
    if candidate:
        raw = candidate.read_bytes()
    else:
        raw = restore.assemble(a, edits, env, a.names)
    b = restore.pvf.Archive(raw, env)
    if not candidate:
        restore.verify(a, b, edits, a.names)
    paths = {path_of(a, i): i for i in range(3550800, 3551400)}
    levels = defaultdict(list)
    for row in csv_rows(REFERENCE/'02a-逐级数值.csv'):
        if row[2] == '常规':
            table = levels[int(row[0])]
            assert int(row[3]) == len(table)+1 and row[5] == '一致'
            table.append([int(x) for x in row[6:6+int(row[4])]])
    assert sum(map(len, levels.values())) == 2052
    summary, details = [], []
    def shape(rows):
        return '%dx%d' % (len(rows), len(rows[0])) if rows else ''
    def cells(row):
        return ' '.join(map(str, row))
    for skill in csv_rows(REFERENCE/'01-技能核验.csv'):
        i = int(skill[0])
        source = skill[14][5:-4]
        record = paths.get(source, ALIASES.get(i))
        late = levels[i]
        before = after = []
        path = ''
        if record is not None:
            path = path_of(a, record)
            before, context = read_table(a, record)
            after, new_context = read_table(b, record)
            if i in SKILLS:
                assert SKILLS[i] == record and len(before) == len(late) == len(after) == 70
                assert context == new_context and b.raw(record) == edits[record]
                for rank, (x, y, z) in enumerate(zip(before, late, after, strict=True), 1):
                    values = verify_row(i, x, y, z)
                    details.append([i, skill[1], rank, cells(x), cells(y), cells(z), *values])
            elif i == 305:
                assert all([a0] == [a1] == b0 for (a0, a1), b0 in zip(before, late, strict=True))
            elif i not in NOTES:
                assert before == late, i
        else:
            assert i == 416
        note = NOTES.get(i, '常规逐级已一致' if before else '两侧均无常规逐级表')
        summary.append([i, skill[1], record, path, source, shape(before), shape(late),
                        shape(after), '是' if i in SKILLS else '否', note])
    assert len(summary) == 53 and len(details) == 210
    output.mkdir(parents=True, exist_ok=True)
    write(output/'技能数值对应.csv', '技能号|名称|旧记录|旧路径|晚期路径|原行列|晚期行列|回读行列|本模块修改|数值处理范围', summary)
    write(output/'逐级数值核验.csv', '技能号|名称|级别|原列|晚期列|回读列|旧总倍率|目标总倍率（398推定）|旧段数回读总倍率', details)
    print('readback', 'combined' if candidate else 'isolated', digest(raw),
          '53 skills, 3 changed, 210 ranks, non-level tokens preserved')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--candidate', type=Path)
    parser.add_argument('--output', type=Path, required=True)
    args = parser.parse_args()
    main(args.candidate, args.output)
