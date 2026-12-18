"""本服未央。保留司南与玉的模板、旧词条编号和全部地图，只改入场要求和减速来源。"""
import argparse
from functools import lru_cache
import hashlib
import json
from pathlib import Path
import struct

from build import restore
import wardrobe as w
from wardrobe import require

SOURCE = '7292c39bd54dac645e520cd97ae7f06bb0bcac600f726cdebe6556d29e99e3d3'
ROOT = 'gcontents/200618_miangdevilpalace/'
POWER = [0, 1, 10, 30, 80, 120, 150, 200, 250, 300, 400, 500, 600, 650, 700, 750, 800, 900]


def patches(a, paths):
    changes = {}

    def read(name):
        index = paths[name]
        values = w.values(a, index)

        def zero(positions):
            raw = bytearray(a.raw(index))
            for pos in positions:
                require(type(values[pos]) is int and raw[pos * 5] in (0, 1, 2), (name, pos, 'expected number'))
                struct.pack_into('<i', raw, pos * 5 + 1, 0)
            require(index not in changes and raw != a.raw(index), name)
            changes[index] = bytes(raw)

        return values, zero

    seq, zero = read('etc/' + ROOT + 'compassdata.etc')
    positions = [i + 1 for i, key in enumerate(seq) if key == '[odd power require]']
    require([seq[i] for i in positions] == POWER, '玉荣力基线不匹配')
    require([seq[i+1] for i, x in enumerate(seq) if x == '[floor]'] == list(range(1, 19)), '阶数不匹配')
    zero(positions)

    # 只改司南抽选区。9～12 是单独的减三速组，129 与其他异常状态共用一组。
    for floor in range(1, 19):
        seq, zero = read(f'etc/{ROOT}optiondata/floor_{floor}.etc')
        start = seq.index('[compass]') + 1
        end = seq.index('[/compass]', start)
        skip, active = [], 0
        while start < end:
            require(seq[start] == '[group]', (floor, start))
            stop = seq.index('[/group]', start)
            ids = seq[start+2:stop:2]
            if set(ids) & {9, 10, 11, 12}:
                require(ids == [9, 10, 11, 12], (floor, ids))
                skip.append(start + 1)
            else:
                active += seq[start+1]
                if 129 in ids:
                    skip.append(start + 3 + 2 * ids.index(129))
                    require(any(seq[start+3+2*i] for i, key in enumerate(ids) if key != 129), '异常状态组为空')
            start = stop + 1
        require(start == end and len(skip) == 2 and active > 0, (floor, skip))
        zero(skip)

    # 存量司南保留编号。移除减速组的移动分量，攻速与施放值不变。怪物附加减速几率和幅度清零。
    for level in range(1, 5):
        seq, zero = read(f'appendage/{ROOT}character_reduce_speed_{level}.apd')
        require(w.block(seq, 'string data') == ['attack speed', 'move speed', 'cast speed'], level)
        require(w.block(seq, 'float data') == [-25 * level] * 3, level)
        zero([seq.index('[float data]') + 2])
    seq, zero = read(f'appendage/{ROOT}monster_attack_add_slow_1.apd')
    require(w.block(seq, 'string data') == ['slow'] and w.block(seq, 'int data') == [100, 0, 2500, 50, 50], '减速附加状态不匹配')
    zero([seq.index('[int data]') + offset for offset in (1, 4, 5)])
    require(len(changes) == 24, '变更范围不匹配')
    return changes


def build(args):
    require(not args.out.exists() and args.source.resolve().parent not in args.out.resolve().parents, '请指定独立的新目录')
    raw = args.source.read_bytes()
    require(hashlib.sha256(raw).hexdigest() == SOURCE, '需要本服已发布的奶职单刷及星辰百变版本')
    env = restore.pvf.Client100Envelope(args.key.read_bytes(), args.profile)
    a = restore.pvf.Archive(raw, env)
    del raw
    a.string = lru_cache(100000)(a.string)
    paths = w.files(a, {'etc', 'appendage'})
    changes = patches(a, paths)
    names = restore.encoded_names(a)
    image = restore.assemble(a, changes, env, names)
    result = restore.pvf.Archive(image, env)
    restore.verify(a, result, changes, names)
    report = dict(sourceSHA256=SOURCE, sha256=hashlib.sha256(image).hexdigest(),
                  files=sorted(k for k, v in paths.items() if v in changes),
                  oldPower=POWER, newPower=[0]*18, excludedBuffIds=[9, 10, 11, 12, 129])
    args.out.mkdir(parents=True, exist_ok=False)
    (args.out / 'Script.pvf').write_bytes(image)
    (args.out / 'report.json').write_text(json.dumps(report, indent=2) + '\n', encoding='utf-8')
    print('verified', len(changes), report['sha256'])


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    for arg in ('source', 'key', 'profile', 'out'):
        parser.add_argument('--' + arg, type=Path, required=True)
    build(parser.parse_args())
