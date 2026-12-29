"""Independent C10.1 readback of the 112 impact graphs and protected records."""
import argparse
import posixpath
from pathlib import Path

from battle_ten_one import BASE, KEEP, digest, restore
from test_battle_ten_pvf import paths, read, track

OUTPUT = '9f00c6e8e535c9e9d7c6c87b1bc6016becea662141d976f0888434a2531ed1e1'


def verify_layers(a, parent, link, expected):
    filename = paths(a, parent)
    assert paths(a, link) == filename+'.als'
    root = posixpath.dirname(filename)
    layers = read(a, link)
    assert '[create draw only object]' not in layers
    names = {label: posixpath.normpath(posixpath.join(root, path.lower()))
             for path, label in track(layers, '[use animation]', 2)}
    assert len(names) == len(expected)
    depths, found = set(), set()
    frames = track(read(a, parent), '[FRAME MAX]', 1)[0][0]
    for mode in ('[add]', '[none effect add]', '[no apply global alpha]'):
        for start, depth, label in track(layers, mode, 3):
            assert 0 <= start < frames and depth not in depths
            index, timing = expected[label]
            assert names[label] == paths(a, index) and start == timing
            assert label not in found
            found.add(label)
            depths.add(depth)
    assert found == set(expected)


def main(source, candidate, sidecar, profile):
    env = restore.pvf.Client100Envelope(sidecar.read_bytes(), profile)
    before, after = source.read_bytes(), candidate.read_bytes()
    assert digest(before) == BASE and digest(after) == OUTPUT
    a, b = (restore.pvf.Archive(data, env) for data in (before, after))
    for index in KEEP:
        assert a.raw(index) == b.raw(index)
    verify_layers(b, 620631, 404752, {'charge_dodge': (632652, 0), 'Landing': (632666, 0),
                  'Slash': (632667, 0), 'charge_light_dodge': (632653, 0)})
    verify_layers(b, 620598, 404721, {'Finish_07': (632671, 0), 'Finish_08': (632672, 11),
                  'Finish_09': (632673, 11), 'Finish_12': (632676, 0),
                  'Finish_13': (632677, 7), 'Finish_14': (632678, 7), 'Finish_15': (632679, 4)})
    print('PASS 11 resolved layers and', len(KEEP), 'unchanged action, attack, skill and regression records')
    for index, sheet, count, limit in (
            (632653, 'dragonspeard', 8, 27), (632676, 'dragonspeard', 12, 27),
            (632652, 'shockwaveb', 10, 10), (632677, 'shockwaveb', 10, 10),
            (632666, 'shapeb', 10, 10), (632678, 'shapeb', 10, 10),
            (632667, 'trailc', 9, 9), (632679, 'trailc', 9, 9), (632654, 'shapea', 8, 8)):
        t = read(b, index)
        assert track(t, '[IMAGE PATH]', 1) == [['Character/Mage/Effect/DragonSpearAdvent/'+sheet+'.img']]
        assert track(t, '[FRAME MAX]', 1) == [[count]]
        refs = track(t, '[IMAGE EX]', 2)
        assert len(refs) == len(track(t, '[DELAY]', 1)) == count
        assert all(slot == 0 and 0 <= frame < limit for slot, frame in refs)
        assert not set(('[ATTACK BOX]', '[DAMAGE BOX]', '[OFFSET]', '[LOOP]', '[PLAY SOUND]')).intersection(t)
        if sheet == 'dragonspeard':
            assert '[GRAPHIC EFFECT]' not in t
            assert refs[7 if index == 632676 else 0] == [0, 22]
    assert b.raw(632652) == b.raw(632677)
    for parent, blade, start in ((620631, 632653, 0), (620598, 632676, 7)):
        body = read(b, parent)
        assert '[ATTACK BOX]' not in body[:body.index('[FRAME%03d]' % start)]
        assert body.index('[ATTACK BOX]') < body.index('[FRAME%03d]' % (start+1))
        delays = track(body, '[DELAY]', 1)
        assert track(read(b, blade), '[DELAY]', 1) == delays[:12]
    print('PASS blade, wave and impact aligned at human 0 and form 7. Rendering NOT_OBSERVED.')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    for key in ('source', 'candidate', 'sidecar', 'profile'):
        parser.add_argument('--'+key, type=Path, required=True)
    main(**vars(parser.parse_args()))
