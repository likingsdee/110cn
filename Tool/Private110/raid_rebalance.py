"""基于本服未央版，按团本专用平衡表调整希洛克和奥兹玛，同步格兰迪矿石掉率。"""
import argparse
from functools import lru_cache
import hashlib
import json
from pathlib import Path
import struct

from build import restore
import wardrobe as w
from wardrobe import require

SOURCE = '0ec94048b91012539a04b081867c288b08581d3529704a8cf219a4ea1b76120b'
BAKAL = 'contents/2022/bakalraid/dungeon/table/normal_diff.tbl'
SIROCO = 'dungeon/kcontents2/siroco_raid_hard/dungeon_table/hard_diff_1.tbl'
HARD = 'dungeon/kcontents2/siroco_raid_hard_chn/dungeon_table/hard_cnh_diff_1.tbl'
OZMA = 'contents/2021/ozma_raid/dungeon/raid/dungeon_table/normal_diff.tbl'
TIERS = ('normal', 'expert', 'master', 'king', 'slayer')


def patches(a, paths):
    changes, report = {}, {}
    mobs = w.id_map(a, paths['list/monster.lst'])
    dungeons = w.id_map(a, paths['list/dungeon.lst'])

    def ability(code, tag):
        values = w.values(a, paths[mobs[code]])
        i = values.index('[' + tag + ']')
        require(values[i + 1] == '*' and values[i + 2] > 0, (code, tag))
        return values[i + 2]

    def scalar(raw, i):
        return struct.unpack_from('<f', raw, i * 5 + 1)[0]

    # 两种表的高等级组队行起点不同。只比较普通巴卡尔首阶段和旧团本共享血条的主形态。
    ref = a.raw(paths[BAKAL])
    ref_values = w.values(a, paths[BAKAL])
    require(ref_values[291:294] == ['[normal]', 1, 200] and ref_values[346] == '[/normal]', BAKAL)
    hp = ability(109014482, 'HP MAX') * scalar(ref, 20) * scalar(ref, 292 + 18)
    atk = ability(109014482, 'EQUIPMENT_PHYSICAL_ATTACK') * scalar(ref, 40) * scalar(ref, 292 + 34)
    require(8e10 < hp < 9e10 and 1600 < atk < 1700, (hp, atk))

    for path, boss, maps, old_hp, old_atk in (
        (SIROCO, 109011135, 30, 6.3, 0.55),
        (HARD, 109011792, 33, 15, 0.36),
        (OZMA, 109010898, 21, 11.25, 1.18),
    ):
        # 核对实际挂载路径，拒绝改动引导、单人小队或剧情共用表。
        root = path.split('dungeon_table/')[0]
        refs = []
        for name in set(dungeons.values()):
            if not name.endswith('.dgn') or ('siroco' not in name and 'ozma' not in name) or name not in paths:
                continue
            table = w.field(w.values(a, paths[name]), 'monsterapc diff table')
            if table and table.lower().replace('\\', '/') == path:
                refs.append(name)
        require(len(refs) == maps and all(n.startswith(root) for n in refs), (path, len(refs)))
        idx = paths[path]
        values = w.values(a, idx)
        raw = bytearray(a.raw(idx))
        require(values[343:345] == [85, 200] and values[397] == '[/dungeon party balance]', path)
        base_hp = ability(boss, 'HP MAX') * scalar(raw, 343 + 18)
        base_atk = ability(boss, 'EQUIPMENT_PHYSICAL_ATTACK') * scalar(raw, 343 + 34)
        rows = []
        for difficulty, name in enumerate(TIERS):
            start = values.index('[' + name + ']', 398) + 1
            require(values[start + 2800] == '[/' + name + ']', path)
            # 旧表在每级行另有难度修正，不能直接把巴卡尔的表头覆盖过来。
            level = start + 134 * 14
            require(values[level] == 135, path)
            def factor(col):
                n = values[level + col]
                return scalar(raw, level + col) if n > 1000000000 else n

            # 奥兹玛下发难度 0..3。最后一档沿用三牛，希洛克有独立困难表。
            rank = min(3, difficulty) if path == OZMA else (3 if path == HARD else 0)
            hp_ratio, atk_ratio = 1 + rank * 0.20, 1 + rank * 0.05
            # 奥兹玛高混沌原有攻击已高于普通巴卡尔，不向下覆盖。
            original_attack = old_atk * base_atk * factor(9)
            atk_ratio = max(atk_ratio, original_attack * (1 + rank * .05) / atk)
            for pos, old, target, base in (
                (20 + difficulty, old_hp, hp * hp_ratio, base_hp * factor(5)),
                (40 + difficulty, old_atk, atk * atk_ratio, base_atk * factor(9)),
            ):
                require(abs(scalar(raw, pos) - old) < .0001 and raw[pos*5] == ref[20*5], (path, pos))
                require(target / base > old, (path, name, pos, target / base, old))
                struct.pack_into('<f', raw, pos*5+1, target / base)
                require(abs(scalar(raw, pos) * base / target - 1) < .000001, (path, pos))
            rows.append(dict(difficulty=name, hpRatio=round(hp_ratio, 2), attackRatio=round(atk_ratio, 2)))
        changes[idx] = bytes(raw)
        report[path] = dict(referenceMonster=boss, mapCount=len(refs), tableTargets=rows)

    for code in (104, 7136, 7137):
        idx = paths[dungeons[code]]
        values = w.values(a, idx)
        start = values.index('[special passive object item]')
        stop = next(i for i in range(start+1, len(values)) if isinstance(values[i], str) and values[i].startswith('['))
        pos, = [i + 1 for i in range(start + 1, stop - 1) if values[i:i+2] == [3341, 3000]]
        raw = bytearray(a.raw(idx))
        require(raw[pos*5] in (0, 1, 2), code)
        struct.pack_into('<i', raw, pos*5+1, 3500)
        changes[idx] = bytes(raw)
    require(len(changes) == 6, '变更范围不匹配')
    return changes, report


def build(args):
    require(not args.out.exists() and args.source.resolve().parent not in args.out.resolve().parents, '请指定独立的新目录')
    raw = args.source.read_bytes()
    require(hashlib.sha256(raw).hexdigest() == SOURCE, '需要本服已发布的未央版本')
    env = restore.pvf.Client100Envelope(args.key.read_bytes(), args.profile)
    a = restore.pvf.Archive(raw, env)
    del raw
    a.string = lru_cache(100000)(a.string)
    paths = w.files(a, {'list', 'dungeon', 'contents', 'monster'})
    changes, targets = patches(a, paths)
    names = restore.encoded_names(a)
    image = restore.assemble(a, changes, env, names)
    result = restore.pvf.Archive(image, env)
    restore.verify(a, result, changes, names)
    report = dict(sourceSHA256=SOURCE, sha256=hashlib.sha256(image).hexdigest(),
                  files=sorted(k for k, v in paths.items() if v in changes),
                  grandinePer10000=3500, reference=BAKAL, balance=targets)
    args.out.mkdir(parents=True, exist_ok=False)
    (args.out / 'Script.pvf').write_bytes(image)
    (args.out / 'report.json').write_text(json.dumps(report, indent=2) + '\n', encoding='utf-8')
    print('verified', len(changes), report['sha256'])


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    for arg in ('source', 'key', 'profile', 'out'):
        parser.add_argument('--' + arg, type=Path, required=True)
    build(parser.parse_args())
