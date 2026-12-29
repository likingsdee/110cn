"""Read back C11 independently. Verify the engine-visible events and body/weapon pairs."""
import argparse
import csv
from pathlib import Path
import posixpath
import struct
from math import sin, cos, hypot

from battle_eleven import SOURCE, PASS, digest, restore, tokens

TARGET = '188f8ba4119e99b7b75c4146188656a48bb7dc431575d8383d3ab3245534ac51'
NEW = {'newbody.img', 'newbody_weapon_normal.img', 'newbody_weapon_dodge.img'}
VISUAL = {'[IMAGE EX]': 2, '[IMAGE POS]': 2, '[IMAGE ROTATE]': 1, '[IMAGE RATE]': 2}


def name(a, i):
    f, folder, *_ = a.row(i)
    return (a.string(folder)+'/'+a.string(f)).replace('\\', '/').lower()


def seq(a, i):
    return [a.string(v) if k in (3, 6) and v >= 0 else v for k, v in tokens(a, i)]


def values(track, label, width=1):
    return [track[j+1:j+1+width] for j, v in enumerate(track) if v == label]


def engine(a, i):
    # Check every other token, including tag types, values and frame placement.
    items = tokens(a, i)
    out, j = [], 0
    while j < len(items):
        kind, value = items[j]
        key = a.string(value) if kind == 3 else ''
        if key == '[IMAGE PATH]':
            j += 1
            while items[j][0] != 3:
                j += 1
            assert a.string(items[j][1]) == '[/IMAGE PATH]'
        elif key in VISUAL:
            j += VISUAL[key]
        else:
            out.append(items[j])
        j += 1
    return out


def poses(t):
    return list(zip(values(t, '[IMAGE EX]', 2), values(t, '[IMAGE POS]', 2),
                    values(t, '[DELAY]'), strict=True))


def model(t):
    if '[IMAGE PATH]' not in t:
        return False
    sheets = [s.lower() for s in t[t.index('[IMAGE PATH]')+1:t.index('[/IMAGE PATH]')]]
    assert all('awakebody_battlemage_' not in s for s in sheets)
    flags = [s.rsplit('/', 1)[-1] in NEW for s in sheets]
    for slot, pose in values(t, '[IMAGE EX]', 2):
        if slot < 0:
            continue
        assert slot < len(flags)
        if flags[slot]:
            assert 0 <= pose < 36 and pose not in (15, 16, 27)
    return any(flags)


def verify_blade(b):
    blade, master = seq(b, 632676), seq(b, 620598)
    assert values(blade, '[DELAY]') == values(master, '[DELAY]')
    assert values(blade, '[IMAGE EX]', 2) == [[0, 22]]*17
    assert all(x[3] == 0 for x in values(blade, '[RGBA]', 4)[11:])
    assert values(seq(b, 632653), '[DELAY]') == values(seq(b, 620631), '[DELAY]')
    # Check the authored anchors independently, including both axes of rotation.
    # This is a mathematical consistency check, not a rendered weapon test.
    xs = values(blade, '[IMAGE POS]', 2)
    angles = values(blade, '[IMAGE ROTATE]')
    grips = ((243,308), (241,320), (244,291), (237,325), (253,340),
             (272,346), (254,311), (255,304), (260,311), (260,311), (254,311))
    for j, (x, y) in enumerate(grips):
        dx, dy = values(master, '[IMAGE POS]', 2)[j]
        theta, = struct.unpack('<f', struct.pack('<i', angles[j][0]))
        gx = xs[j][0]+250-130*cos(theta)-10*sin(theta)
        gy = xs[j][1]+250+130*sin(theta)-10*cos(theta)
        assert hypot(gx-x-dx, gy-y-dy) < .72
    for i in range(632660, 632664):
        t = seq(b, i)
        assert len(values(t, '[RGBA]', 4)) == len(values(t, '[DELAY]')) > 0
        assert all(rgba[3] == 0 for rgba in values(t, '[RGBA]', 4))
    for i in (632653, 632676, *range(632660, 632664)):
        assert not set(seq(b, i)).intersection(('[ATTACK BOX]', '[OFFSET]', '[SET FLAG]'))


def main(source, candidate, sidecar, profile, report):
    data, result = source.read_bytes(), candidate.read_bytes()
    assert digest(data) == SOURCE and digest(result) == TARGET
    env = restore.pvf.Client100Envelope(sidecar.read_bytes(), profile)
    a, b = (restore.pvf.Archive(x, env) for x in (data, result))
    for i in PASS:
        assert a.raw(i) == b.raw(i)
    paths = {name(b, i): i for lo, hi in ((404675, 404753), (620000, 633838))
             for i in range(lo, hi)}
    rows, adapted, linked, unique = [], [], set(), set()
    counts = [0]*4
    for i in range(620547, 620621):
        p = name(b, i)
        if '/precencia/effect/' in p:
            continue
        assert engine(a, i) == engine(b, i), p
        t = seq(b, i)
        visible = model(t)
        if i in (620552, 620553, 620620):
            assert a.raw(i) == b.raw(i)
            state = '保留变身起手' if i == 620620 else '保留人形过渡'
        else:
            assert visible and a.raw(i) != b.raw(i)
            assert values(t, '[FRAME MAX]') == [[len(poses(t))]]
            adapted.append(i)
            unique.update(x for (slot, x), _, _ in poses(t) if slot == 0)
            state = '新模型动作适配'
        als = paths.get(p+'.als')
        ids = []
        if als:
            assert a.raw(als) == b.raw(als)
            bindings = seq(b, als)
            for rel, label in values(bindings, '[use animation]', 2):
                target = posixpath.normpath(posixpath.join(posixpath.dirname(p), rel.lower()))
                j = paths[target]
                s = seq(b, j)
                if not model(s) or i == 620620:
                    continue
                linked.add(j)
                ids.append(j)
                if j in (626559, 628718, 626580, 626581):
                    assert values(s, '[DELAY]') == values(seq(a, j), '[DELAY]')
                    continue
                bind, = [n for n, token in enumerate(bindings) if token == label
                         and bindings[n-3] in ('[none effect add]', '[no apply global alpha]')]
                assert poses(s) == poses(t)[bindings[bind-2]:], (i, j)
                assert not set(s).intersection(('[ATTACK BOX]', '[DAMAGE BOX]', '[OFFSET]', '[SET FLAG]'))
        data_row = [len(values(t, '[DELAY]')), t.count('[ATTACK BOX]'),
                    t.count('[DAMAGE BOX]'), t.count('[SET FLAG]')]
        counts = [x+y for x, y in zip(counts, data_row)]
        rows.append((i, posixpath.basename(p), state, *data_row, len(ids),
                     ' '.join(str(v) for slot, v in values(t, '[IMAGE EX]', 2) if slot >= 0)))
    assert (len(rows), len(adapted), len(linked), len(unique)) == (70, 67, 199, 31)
    verify_blade(b)
    with report.open('w', encoding='utf-8-sig', newline='') as f:
        w = csv.writer(f)
        w.writerow(('记录', '动作', '接入方式', '帧数', '攻击框', '受击框', '事件标记', '适配子层', '可见图位'))
        w.writerows(rows)
    print('PASS 70 masters, 67 adapted, 199 unique model layers, 31 poses. All bindings resolved.')
    print('PASS identical nonvisual event stream. Frames, attack boxes, hurt boxes, flags:', counts)
    print('PASS C7 intro, human transitions, skill tables, 112 timing, grip math, muted EX tracks')
    print('Rendering NOT_OBSERVED', TARGET)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    for key in ('source', 'candidate', 'sidecar', 'profile', 'report'):
        parser.add_argument('--'+key, type=Path, required=True)
    main(**vars(parser.parse_args()))
