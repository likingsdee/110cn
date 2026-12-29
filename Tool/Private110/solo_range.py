"""在团本商店版 110CN 上独立奶职单刷范围。只构建新目录，不覆盖输入。"""
import argparse
from collections import Counter
from functools import lru_cache
import hashlib
import json
from pathlib import Path
import struct

from build import restore
from solo_mist import RANGE, WEAPONS, effects, weapon_roles
import wardrobe as w
from wardrobe import require

SOURCE = '6509076d60bebe837d431f71157056e8ee1e13b518384b89d58ba74be401b128'
SOLO, TEMPLATE = 44991, 4110
LIST = 'list/appendage.lst'
COVERAGE = {('mage',): 4340, ('archer',): 425, ('priest',): 564,
            ('at priest',): 205, ('priest', 'at priest'): 3799}


def register(a, paths):
    # 原表允许多个编号共用一份只读参数。引用普通范围模板，不带随机词条的额外标记。
    idx = paths[LIST]
    ids = w.id_map(a, idx)
    require(SOLO not in ids and len(ids) * 10 == len(a.raw(idx)), '状态编号冲突')
    seq = w.values(a, paths[ids[TEMPLATE]])
    require(w.field(seq, 'type') == 'skill data up'
            and w.block(seq, 'int data') == [1, 100, 1]
            and w.block(seq, 'string data') == ['[all]', '-1', '[all]', '[skill scale data]', '0', '%', '15']
            and all(w.field(seq, tag) == 1 for tag in ('max overlap', 'renewal appendage', 'create limit count'))
            and '[new random option appendage]' not in seq, '范围模板变化')
    pos = list(ids).index(TEMPLATE) * 10
    pair = a.raw(idx)[pos:pos+10]
    require(pair[:5] == struct.pack('<Bi', 0, TEMPLATE) and pair[5] == 6, '状态表格式变化')
    return {idx: a.raw(idx) + struct.pack('<Bi', 0, SOLO) + pair[5:]}


def expected(jobs, independent):
    yield '[buff option]'
    for job in jobs:
        for rule in effects(job):
            if independent and 'not my appendage' in rule:
                pos = rule.index('not my appendage')
                del rule[pos:pos+2]
                rule[rule.index('appendage') + 1] = SOLO
            for token in rule:
                if isinstance(token, tuple):
                    yield token[0]
                elif isinstance(token, str):
                    yield '[' + token + ']'
                else:
                    yield token
    yield '[/buff option]'


def update_weapons(a, paths, changes):
    counts, variant = Counter(), {}
    equipment = w.id_map(a, paths['list/equipment.lst'])
    for path in sorted(set(equipment.values())):
        if not path.startswith(WEAPONS) or path not in paths:
            continue
        idx = paths[path]
        seq = w.values(a, idx)
        jobs = weapon_roles(seq)
        if not jobs:
            continue
        start = seq.index('[buff option]')
        end = seq.index('[/buff option]', start) + 1
        raw = a.raw(idx)
        before = raw[start*5:end*5]
        if jobs not in variant:
            block = seq[start:end]
            require(block == list(expected(jobs, False)), path)
            # 保留所有原始字符串索引。仅移除阻止续期的条件并替换施加的状态号。
            tokens = [before[i:i+5] for i in range(0, len(before), 5)]
            for j in reversed(range(len(block))):
                if block[j] == '[not my appendage]':
                    require(block[j+1] == RANGE, path)
                    del tokens[j:j+2]
                elif block[j] == '[appendage]':
                    require(block[j+1] == RANGE, path)
                    tokens[j+1] = struct.pack('<Bi', 0, SOLO)
            variant[jobs] = before, b''.join(tokens)
        old, new = variant[jobs]
        require(before == old and idx not in changes, path)
        changes[idx] = raw[:start*5] + new + raw[end*5:]
        counts[jobs] += 1
    require(counts == COVERAGE, counts)
    return variant


def build(args):
    require(not args.out.exists() and args.source.resolve().parent not in args.out.resolve().parents,
            '请在输入目录外指定全新输出目录')
    src = args.source.read_bytes()
    require(hashlib.sha256(src).hexdigest() == SOURCE, '本工具要求本服团本商店和风暴逆鳞版 PVF')
    env = restore.pvf.Client100Envelope(args.key.read_bytes(), args.profile)
    a = restore.pvf.Archive(src, env)
    del src
    a.string = lru_cache(110000)(a.string)
    paths = w.files(a, {'equipment', 'list', 'appendage'})
    changes = register(a, paths)
    variants = update_weapons(a, paths, changes)
    image = restore.assemble(a, changes, env, a.names)
    b = restore.pvf.Archive(image, env)
    b.string = lru_cache(110000)(b.string)
    restore.verify(a, b, changes, a.names)
    ids = w.id_map(a, paths[LIST])
    require(w.id_map(b, paths[LIST]) == {**ids, SOLO: ids[TEMPLATE]}, '状态表回读不一致')
    counts = Counter()
    for idx in changes:
        if idx == paths[LIST]:
            continue
        seq = w.values(b, idx)
        jobs = weapon_roles(seq)
        start = seq.index('[buff option]')
        end = seq.index('[/buff option]', start) + 1
        require(seq[start:end] == list(expected(jobs, True)), idx)
        raw = b.raw(idx)
        require(raw[:start*5] + variants[jobs][0] + raw[end*5:] == a.raw(idx), idx)
        counts[jobs] += 1
    require(counts == COVERAGE, counts)
    report = dict(sourceSHA256=SOURCE, sha256=hashlib.sha256(image).hexdigest(), appendage=SOLO,
                  weapons=sum(counts.values()), variants={','.join(jobs): dict(count=counts[jobs],
                  previous=hashlib.sha256(old).hexdigest(), current=hashlib.sha256(new).hexdigest())
                  for jobs, (old, new) in variants.items()})
    args.out.mkdir(parents=True, exist_ok=False)
    (args.out / 'Script.pvf').write_bytes(image)
    (args.out / 'report.json').write_text(json.dumps(report, indent=2) + '\n', encoding='utf-8')
    print('verified', report['weapons'], report['sha256'])


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    for arg in ('source', 'key', 'profile', 'out'):
        parser.add_argument('--' + arg, type=Path, required=True)
    build(parser.parse_args())
