"""本服风暴逆鳞普通分档。增幅试验单独生成，不能混入正式分发。"""
import argparse
from hashlib import sha256
import json
from pathlib import Path
import struct

from build import restore
from wardrobe import id_map, require, values


def selector(a):
    listing = 'list/dungeon.lst'
    ids = id_map(a, restore.resource_indices(a, {listing})[listing])
    routes = ((1, 100003220, 100003296), (2, 100003294, 100003297))
    files = restore.resource_indices(a, {ids[n].lstrip('/') for _, *pair in routes for n in pair})
    changes = {}
    for level, weekly, normal in routes:
        src, dst = (files[ids[n].lstrip('/')] for n in (weekly, normal))
        source, target = values(a, src), values(a, dst)
        start = source.index('[difficulty]')
        pair = ['[difficulty]', level, '[designate dungeon difficulty]', level]
        require(source[start:start+4] == pair, '每周逆鳞的难度配置已变化')
        parent = target.index('[difficulty another dungeon parent]')
        require(target[parent+1] == 100003295, '普通逆鳞父图不匹配')
        pos = parent + 2
        if target[pos:pos+4] == pair:
            continue
        require(target[pos] == '[open dungeon info]' and all(k not in target for k in pair[::2]),
                '普通逆鳞存在其他难度配置')
        raw = a.raw(dst)
        changes[dst] = raw[:pos*5] + a.raw(src)[start*5:(start+4)*5] + raw[pos*5:]
    return changes


def amplify(a):
    path = 'etc/upgradeuiparameter.etc'
    idx = restore.resource_indices(a, {path})[path]
    tokens = values(a, idx)
    raw = bytearray(a.raw(idx))
    require(tokens[0] == '[draw time]' and tokens[-1] == '[/draw time]', '时长表结构已变化')
    for name in ('amplify', 'new amplify', 'hightech amplify'):
        require(tokens.count(name) == 1, name)
        i = tokens.index(name)
        require(tokens[i+2:i+26:6] == [0, 4, 7, 10] and isinstance(tokens[i+26], str)
                and all(raw[j*5] == 0 for j in range(i+1, i+26)), '增幅档位结构已变化')
        low = tokens[i+3:i+8]
        high = tokens[i+21:i+26]
        fast = name == 'hightech amplify'
        require(low == [100, 550 if fast else 700, 500, 2000, 300] and
                high in (low, [300, 3000 if fast else 5000, 700, 2000, 300]), '增幅时长已变化')
        struct.pack_into('<BiBiBi', raw, (i+21)*5, 0, low[0], 0, low[1], 0, low[2])
    return {} if raw == a.raw(idx) else {idx: bytes(raw)}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('mode', choices=('selector', 'amplify-candidate'))
    for arg in ('source', 'key', 'profile', 'out'):
        parser.add_argument('--' + arg, type=Path, required=True)
    args = parser.parse_args()
    env = restore.pvf.Client100Envelope(args.key.read_bytes(), args.profile)
    data = args.source.read_bytes()
    a = restore.pvf.Archive(data, env)
    is_display = args.mode == 'selector'
    transform = selector if is_display else amplify
    changes = transform(a)
    require(len(changes) == (2 if is_display else 1), '已处理或来源不完整')
    image = restore.assemble(a, changes, env, a.names)
    result = restore.pvf.Archive(image, env)
    restore.verify(a, result, changes, a.names)
    require(not transform(result), '复读校验失败')
    info = dict(mode=args.mode, before=sha256(data).hexdigest(), after=sha256(image).hexdigest(),
                changed=len(changes))
    args.out.mkdir(parents=True, exist_ok=False)
    (args.out / 'Script.pvf').write_bytes(image)
    (args.out / 'report.json').write_text(json.dumps(info, indent=2), encoding='utf-8')
    print(json.dumps(info))


if __name__ == '__main__':
    main()
