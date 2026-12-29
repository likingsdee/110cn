"""低档增幅动画及火蜥蜴药水的本服 PVF 候选。仅写入新目录。"""
import argparse
from hashlib import sha256
import json
from pathlib import Path
import struct

from build import restore
from wardrobe import LIST, field, id_map, require, values

TIMES = 'etc/upgradeuiparameter.etc'
FIRE = 10329185
OLD = '84d6761fe7c479e47974a3706b6dbd6a12a86c5eaa33f14ebd7e676e099190b4'
NEW = 'fb728e0dfc62abf3af25b176687e7ac40fa687e3bd79e0452171718dfbb63c33'


def timing(a, idx):
    data = bytearray(a.raw(idx))
    rows = values(a, idx)
    require(rows[0] == '[draw time]' and rows[-1] == '[/draw time]', '时长表结构变化')
    for name in ('amplify', 'new amplify', 'hightech amplify'):
        require(rows.count(name) == 1, name)
        i = rows.index(name) + 1
        require(rows[i] == 5000 and isinstance(rows[i+25], str)
                and all(data[j*5] == 0 for j in range(i, i+25)), name)
        fast = name == 'hightech amplify'
        before = [(100, 550 if fast else 700, 500), (150, 700 if fast else 1000, 500),
                  (300, 1000 if fast else 2000, 700)]
        for offset, level in enumerate((0, 4, 7, 10)):
            j = i + 1 + offset * 6
            require(rows[j] == level and rows[j+4:j+6] == [2000, 300], '档位或结果时长变化')
            times = tuple(rows[j+1:j+4])
            if level == 10:
                require(times == before[0], '高档基线变化')
                continue
            after = (50, 250 if fast else 300, 200)
            require(times in (before[offset], after), '低档基线变化')
            for k, ms in enumerate(after, 1):
                struct.pack_into('<i', data, (j+k)*5+1, ms)
    return bytes(data)


def flask(a, fire, sibling):
    raw = a.raw(fire)
    digest = sha256(raw).hexdigest()
    require(digest in (OLD, NEW), '火蜥蜴药水版本不匹配')
    if digest == NEW:
        require(field(values(a, fire), 'attach type') == '[trade]', '交易限制变化')
        return raw
    src, dst = values(a, sibling), values(a, fire)
    require(field(src, 'attach type') == '[trade]' and field(dst, 'attach type') == '[trade delete]',
            '绑定方式变化')
    # 与相邻属性药水复用现成的不可交易枚举，不修改共享字符串。
    start = (src.index('[attach type]') + 1) * 5
    pos = (dst.index('[attach type]') + 1) * 5
    changed = raw[:pos] + a.raw(sibling)[start:start+5] + raw[pos+5:]
    require(sha256(changed).hexdigest() == NEW, '与存量药水兼容条件不同')
    return changed


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for key in ('source', 'key', 'profile', 'out'):
        parser.add_argument('--' + key, required=True, type=Path)
    args = parser.parse_args()
    require(not args.out.exists(), '输出目录已存在')
    data = args.source.read_bytes()
    env = restore.pvf.Client100Envelope(args.key.read_bytes(), args.profile)
    a = restore.pvf.Archive(data, env)
    ids = id_map(a, restore.resource_indices(a, {LIST})[LIST])
    names = {TIMES, ids[FIRE], ids[FIRE+1]}
    files = restore.resource_indices(a, names)
    t, f, s = (files[n] for n in (TIMES, ids[FIRE], ids[FIRE+1]))
    changes = {t: timing(a, t), f: flask(a, f, s)}
    require(all(a.raw(k) != v for k, v in changes.items()), '已修改或输入版本不匹配')
    image = restore.assemble(a, changes, env, a.names)
    result = restore.pvf.Archive(image, env)
    restore.verify(a, result, changes, a.names)
    require(timing(result, t) == changes[t] and flask(result, f, s) == changes[f], '复读不一致')
    args.out.mkdir(parents=True)
    (args.out / 'Script.pvf').write_bytes(image)
    report = dict(before=sha256(data).hexdigest(), after=sha256(image).hexdigest(), files=[TIMES, ids[FIRE]])
    (args.out / 'report.json').write_text(json.dumps(report, indent=2), encoding='utf-8')
    print(report)


if __name__ == '__main__':
    main()
