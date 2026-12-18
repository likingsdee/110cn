"""为格蓝迪同房间的重复矿石分配独立 C39 编号。只生成配套候选，拒绝覆盖原件。"""
import argparse
from collections import Counter
from hashlib import sha256
import json
from pathlib import Path
import struct

from build import GRANDINE_OBJECTS, check, restore

SOURCE = '81f729d3ec2ec4e9d7db76dacf1957f5d304d7b867b317335f43691945d8b9f1'
FAMILIES = {10673: range(20151, 20157), 10674: range(20157, 20163)}


def plan(a):
    folders, paths = {}, {}
    for i, (name, folder, *_) in enumerate(struct.iter_unpack('<6i', a.table)):
        if folder not in folders:
            try:
                folders[folder] = a.string(folder).replace('\\', '/').lower().strip('/')
            except (UnicodeError, ValueError):
                folders[folder] = ''
        directory = folders[folder]
        if directory.startswith(('map/', 'list', 'dungeon/', GRANDINE_OBJECTS.rstrip('/'))):
            paths[directory + '/' + a.string(name).lower()] = i

    def tokens(path):
        return list(struct.iter_unpack('<Bi', a.raw(paths[path])))

    def lookup(name):
        rows = tokens('list/' + name + '.lst')
        return {k: v for (_, k), (_, v) in zip(rows[::2], rows[1::2])}

    def path_for(ref):
        return a.string(ref).replace('\\', '/').lower()

    objects, maps, dungeons = map(lookup, ['passiveobject', 'map', 'dungeon'])
    list_id = paths['list/passiveobject.lst']
    original = a.raw(list_id)
    aliases = bytearray()
    for n, (base, codes) in enumerate(FAMILIES.items(), 1):
        path = path_for(objects[base])
        check(path == GRANDINE_OBJECTS + f'magtonium{n}.obj', path)
        obj = tokens(path)
        check([a.string(v) for k, v in obj[-2:] if k in (3, 6)] == ['[reward type]', '[quest item]'], path)
        for code in codes:
            check(code not in objects, f'Occupied object code {code}')
            aliases.extend(struct.pack('<BiBi', 0, code, 6, objects[base]))
    changes = {list_id: original + bytes(aliases)}
    selected = {v for d in (104, 7136, 7137) for k, v in tokens(path_for(dungeons[d]))
                if k == 0 and v in maps and v > 1000 and 'grandine' in path_for(maps[v])}
    report = {}
    for mid in sorted(selected):
        path = path_for(maps[mid])
        rows = tokens(path)
        counts, replacements = Counter(), []
        inside = False
        for i, (kind, base) in enumerate(rows):
            if kind == 3:
                inside = a.string(base) == '[special passive object]'
            if not inside or kind != 0 or base not in FAMILIES:
                continue
            check(rows[i+3:i+5] == [(0, 0), (0, 1)] and rows[i+5][0] == 6
                  and a.string(rows[i+5][1]) == '[item]'
                  and rows[i+6:i+11] == [(0, 0), (0, 1)] + [(0, -1)] * 3, path)
            counts[base] += 1
            if counts[base] > 1:
                code = FAMILIES[base][counts[base]-2]
                rows[i] = (0, code)
                replacements.append([i, base, code])
        if replacements:
            check(paths[path] not in changes, path)
            changes[paths[path]] = b''.join(struct.pack('<Bi', *row) for row in rows)
            report[path] = replacements
    check(len(report) == 58 and sum(map(len, report.values())) > 200, 'Unexpected map coverage')
    return changes, report


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for arg in ('source', 'key', 'profile', 'out'):
        parser.add_argument('--' + arg, required=True, type=Path)
    args = parser.parse_args()
    data = args.source.read_bytes()
    check(sha256(data).hexdigest() == SOURCE, 'Expected the approved pre-maintenance PVF')
    env = restore.pvf.Client100Envelope(args.key.read_bytes(), args.profile)
    a = restore.pvf.Archive(data, env)
    changes, report = plan(a)
    image = restore.assemble(a, changes, env, a.names)
    result = restore.pvf.Archive(image, env)
    restore.verify(a, result, changes, a.names)
    info = dict(before=SOURCE, after=sha256(image).hexdigest(), maps=len(report),
                assignments=sum(map(len, report.values())), aliases={str(k): list(v) for k, v in FAMILIES.items()})
    print(json.dumps(info))
    args.out.mkdir(exist_ok=True, parents=True)
    with (args.out / 'Script.pvf').open('xb') as stream:
        stream.write(image)
    with (args.out / 'grandine.json').open('x', encoding='utf-8') as stream:
        json.dump(dict(**info, changes=report), stream, indent=2)


if __name__ == '__main__':
    main()
