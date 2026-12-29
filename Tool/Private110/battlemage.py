"""为指定 110CN 基线生成战斗法师 PvE 攻击数值候选，不写入安装目录。"""
import argparse
import hashlib
import json
from pathlib import Path
import struct

from build import check, restore


BASE = 'f0232478c2af55b383d36bdd9c960d4f0a30c4e5aa6fa872a154968df16b7b1e'
DONOR = '5ae96e634090be91da3cbc6b3d88f66c6c121bb502620a0d69ce50271e7da23b'
PLAN = 'ba799704387760161bdb840937ebdf8a68c932d95068431018d159175c911981'
AUTO_INDEX = 3551033
AUTO_PATH = 'skill/mage/chaserautocreate.skl'
AUTO_DIGEST = 'd5299be0818f5098edf6c05f8d6f2295b3fc9498551c8f06dc32e778f6b948fd'
# 仅对 BASE 有效。记录号、旧表宽度、允许写入的旧攻击列。身份另按路径与条目摘要验证。
LAYOUT = {
    10: (3551045, 1, (0,)),
    13: (3551296, 3, (0,)),
    65: (3551211, 5, (0, 1, 4)),
    66: (3551221, 3, (0, 1, 2)),
    68: (3551248, 4, (0, 1)),
    69: (3551082, 9, (0, 1, 4, 7, 8)),
    117: (3551297, 1, (0,)),
    125: (3551079, 4, (0, 1, 2)),
    127: (3551320, 4, (0, 2, 3)),
    304: (3550997, 5, (0, 1, 2, 3, 4)),
    305: (3551219, 2, (0, 1)),
    321: (3551035, 1, (0,)),
    396: (3551173, 1, (0,)),
}


def digest(data):
    return hashlib.sha256(data).hexdigest()


def patch_skill(raw, resolve, skill, reviewed):
    _, width, columns = LAYOUT[skill]
    check(digest(raw) == reviewed['old_sha256'], f'{skill}: source entry changed')
    expected = (0,) if skill == 305 else columns
    check(reviewed['width'] == (1 if skill == 305 else width)
          and set(reviewed['columns']) == set(map(str, expected)), f'{skill}: column mismatch')
    tokens = list(struct.iter_unpack('<Bi', raw))
    tags = [(i, resolve(n).lower()) for i, (t, n) in enumerate(tokens) if t == 3]
    pvp = next((i for i, tag in tags if tag == '[pvp]'), len(tokens))
    blocks = [(i, j) for (i, tag), (j, close) in zip(tags, tags[1:])
              if i < pvp and tag == '[level info]' and close == '[/level info]']
    check(len(blocks) == 1, f'{skill}: expected one PvE level table')
    start, end = blocks[0]
    check(tokens[start+1] == (0, width) and end == start + 2 + 70 * width,
          f'{skill}: unexpected level layout')
    check(all(t == 0 for t, _ in tokens[start+2:end]), f'{skill}: non-integer level data')
    rates = [[tokens[i+1][1], tokens[i+3][1]] for i, name in tags
             if name == '[tool attackrate level data]']
    if skill == 305:
        # 星纹陨爆旧版有两列相同数值，保留两个读取位置。
        check(rates == [[0, 1], [1, 1], [0, 1]] and reviewed['rates'] == [[0, 1], [0, 1]],
              '305: unexpected attack references')
        check(all(tokens[i] == tokens[i+1] for i in range(start+2, end, 2)),
              '305: original attack columns differ')
    else:
        check(rates == reviewed['rates'], f'{skill}: attack indices or hit counts differ')

    updated = bytearray(raw)
    changes = 0
    for col in columns:
        values = reviewed['columns'][str(0 if skill == 305 else col)]
        check(len(values) == 70, f'{skill}: incomplete level data')
        for rank, value in enumerate(values):
            i = start + 2 + rank * width + col
            previous = tokens[i][1]
            check(type(value) is int and 0 < previous < value < 2**31, f'{skill}: invalid attack')
            struct.pack_into('<i', updated, 5*i + 1, value)
            changes += 1
    return bytes(updated), changes


def raise_generation_floor(raw, resolve):
    """旧 40 的 level property 将第 2、3 列乘 0.1 后显示为百分比。"""
    tokens = list(struct.iter_unpack('<Bi', raw))
    tags = [(i, resolve(n).lower()) for i, (t, n) in enumerate(tokens) if t == 3]
    check([t for _, t in tags].count('[pvp]') == 1, '40: expected one PvP section')
    pvp = next(i for i, tag in tags if tag == '[pvp]')
    tables = [(i, j) for (i, tag), (j, close) in zip(tags, tags[1:])
              if i < j < pvp and tag == '[level info]' and close == '[/level info]']
    check(len(tables) == 1, '40: ambiguous PvE table')
    start, end = tables[0]
    check(tokens[start+1] == (0, 6) and end == start+2+21*6, '40: unexpected layout')
    updated, count = bytearray(raw), 0
    for row in range(start+2, end, 6):
        for col in (2, 3):
            kind, chance = tokens[row+col]
            check(kind == 0 and chance > 0, '40: invalid probability')
            if chance < 1000:
                struct.pack_into('<i', updated, 5*(row+col)+1, 1000)
                count += 1
    check(count > 0, '40: already applied')
    return bytes(updated), count


def build_candidate(source, profile, donor, plan_path, output, *, chaser_generation=False):
    check(not output.exists(), 'Output must be a new directory')
    for path in (source, donor):
        check(not output.resolve().is_relative_to(path.resolve().parent), 'Use a separate directory')
    plan_data = plan_path.read_bytes()
    check(digest(plan_data) == PLAN, 'Unrecognized attack plan')
    plan = json.loads(plan_data)
    check(plan['supply'] == DONOR and plan['base'] == BASE
          and set(plan['skills']) == set(map(str, LAYOUT)), 'Unexpected skill selection')
    check(restore.pvf.file_sha256(donor).lower() == DONOR, 'Wrong donor PVF')
    original = source.read_bytes()
    check(digest(original) == BASE, 'Wrong base PVF or patch already applied')
    env = restore.pvf.Client100Envelope(source.with_name('sk.dat').read_bytes(), profile)
    before = restore.pvf.Archive(original, env)
    del original
    changes, summary = {}, []
    for skill, (index, _, columns) in LAYOUT.items():
        review = plan['skills'][str(skill)]
        filename, directory, *_, kind = before.row(index)
        path = (before.string(directory) + '/' + before.string(filename)).replace('\\', '/').lower()
        check(kind == 1 and path == review['path'] and path.startswith('skill/mage/'),
              f'{skill}: incorrect target')
        updated, count = patch_skill(before.raw(index), before.string, skill, review)
        changes[index] = updated
        summary.append(dict(skill=skill, name=review['name'], path=path, columns=columns,
                            changes=count, before=review['old_sha256'], after=digest(updated)))

    if chaser_generation:
        filename, directory, *_, kind = before.row(AUTO_INDEX)
        path = (before.string(directory) + '/' + before.string(filename)).replace('\\', '/').lower()
        raw = before.raw(AUTO_INDEX)
        check(kind == 1 and path == AUTO_PATH and digest(raw) == AUTO_DIGEST,
              '40: unexpected generation skill')
        updated, count = raise_generation_floor(raw, before.string)
        check(count == 34, '40: unexpected number of probability changes')
        changes[AUTO_INDEX] = updated
        summary.append(dict(skill=40, name='自动炫纹', path=path, columns=[2, 3],
                            changes=count, before=AUTO_DIGEST, after=digest(updated),
                            field='extra_chaser_chance_per_mille', minimum=1000))

    image = restore.assemble(before, changes, env, before.names)
    restore.verify(before, restore.pvf.Archive(image, env), changes, before.names)
    receipt = dict(base=BASE, donor=DONOR, plan=PLAN, sha256=digest(image), entries=summary)
    output.mkdir(parents=True, exist_ok=False)
    (output / 'Script.pvf').write_bytes(image)
    check(restore.pvf.file_sha256(output / 'Script.pvf').lower() == receipt['sha256'],
          'Written archive differs from verified image')
    (output / 'receipt.json').write_text(json.dumps(receipt, ensure_ascii=False, indent=2),
                                         encoding='utf-8')
    print(f"{len(summary)} skills, {sum(s['changes'] for s in summary)} values, {receipt['sha256']}")


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    for arg in ('source', 'profile', 'donor', 'plan', 'output'):
        parser.add_argument('--' + arg, type=Path, required=True)
    parser.add_argument('--chaser-generation', action='store_true',
                        help='另将 PvE 自动炫纹普攻与直接攻击技能额外生成率下限设为 100%%')
    args = parser.parse_args()
    build_candidate(args.source, args.profile, args.donor, args.plan, args.output,
                    chaser_generation=args.chaser_generation)
