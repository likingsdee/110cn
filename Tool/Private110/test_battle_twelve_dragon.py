"""Read back C12 skill 112 against a C10.1 archive. No client files are touched."""
import argparse
import posixpath
from pathlib import Path

from battle_eleven import path, decoded, get, restore
from battle_ten import check
from battle_twelve_dragon import changes


def verify(a, b):
    def show(i):
        return decoded(b, i)

    def slots(i):
        return get(show(i), '[IMAGE EX]', 2)

    def duration(i):
        return sum(v for v, in get(show(i), '[DELAY]', 1))

    def visible(i):
        return [v for k, v in slots(i) if k >= 0]

    def linked(i, valid):
        # Resolve actual relative references using archive names, independently
        # of how the patch builder constructed them.
        refs = get(show(i), '[use animation]', 2)
        names = {path(b, idx): idx for idx in valid}
        edges = {}
        for ref, alias in refs:
            key = posixpath.normpath(posixpath.join(posixpath.dirname(path(b, i)), ref.lower()))
            check(key in names and alias not in edges, 'Unexpected link '+key)
            edges[alias] = names[key]
        check(set(edges.values()) == set(valid), 'Missing tracks '+str(i))
        tags = ('[add]', '[none effect add]', '[no apply global alpha]')
        binds = {edges[alias]: (start, layer) for tag in tags for start, layer, alias
                 in get(show(i), tag, 3)}
        check(len(binds) == len(valid), 'Unbound layer '+str(i))
        for child in valid:
            data = show(child)
            check(not set(('[DAMAGE BOX]', '[ATTACK BOX]', '[OFFSET]')).intersection(data),
                  'Nonvisual child '+str(child))
        return binds

    check(all(a.raw(i) == b.raw(i) for i in (620631, 620632, 620634, 620636, 620639, 632652, 632677)),
          'Shared human animation or attack changed')
    # The independent form change may replace body layers for skill 66.
    for i in (620595, 620596, 620597):
        for key, width in (('[DELAY]', 1), ('[ATTACK BOX]', 6), ('[DAMAGE BOX]', 6), ('[OFFSET]', 4)):
            check(get(decoded(a, i), key, width) == get(show(i), key, width), 'Shared form '+key)
    old, new = decoded(a, 2978457), show(2978457)
    check(len(new) == len(old) and [i for i, (p, q) in enumerate(zip(old, new)) if p != q] == [115],
          'Unexpected action routing')
    check('character/mage/'+new[115].lower() == path(b, 620602) and
          path(b, 404725) == path(b, 620602)+'.als', 'Wrong wind-up link')
    check(a.raw(620634) == b.raw(620602) and duration(620602) == 660, 'Wind-up mismatch')
    pre = linked(404725, (632665, 632668, 632669, 632670, 632674, 632675, 632680, 632681))
    check([pre[i][0] for i in sorted(pre)] == [0, 0, 0, 0, 3, 4, 3, 4], 'Ready layer clocks')
    check(all(duration(i) + 60*frame <= 660 for i, (frame, _) in pre.items()), 'Long wind-up')
    check(visible(632665) == [0]*6+[1]+[2]*4 and visible(632668) == [4]*6+[5]+[6]*4,
          'Ready blade pair')
    impact = linked(404752, (632652, 632653, 632666, 632667))
    check(all(v[0] == 0 and duration(k) == 480 for k, v in impact.items()), 'Impact clocks')
    form = linked(404721, (632671, 632672, 632673, 632676, 632677, 632678, 632679))
    check(form[632677][0] == 7 and form[632672][0] == form[632673][0] == 11, 'Form clocks')
    check(not visible(620598) and len(visible(632671)) == 17 and 'LINEARDODGE' not in show(632671),
          'Missing form body')
    check(duration(632671) == duration(620598) == duration(632676) == duration(632678),
          'Form body timing')
    old_form = decoded(a, 620598)
    for j, value in enumerate(old_form):
        if value == '[IMAGE EX]':
            old_form[j+1:j+3] = [-1, 0]
    check(old_form == show(620598), 'Transformed event, collision or timing changed')
    for base, glow in ((632653, 632666), (632676, 632678)):
        check(visible(base) == list(range(13, 27)) and visible(glow) == list(range(13)),
              'D frames missing')
        check('LINEARDODGE' not in show(base) and 'LINEARDODGE' in show(glow), 'Blade blends')
        for key, width in (('[IMAGE POS]', 2), ('[DELAY]', 1), ('[IMAGE ROTATE]', 1),
                           ('[IMAGE RATE]', 2)):
            check(get(show(base), key, width)[:13] == get(show(glow), key, width)[:13], key)
    for i in (632650, 632651, *range(632655, 632665), 632702, 632703, 632704):
        check(not visible(i) and get(show(i), '[DELAY]', 1) == get(decoded(a, i), '[DELAY]', 1),
              'Legacy EX effect still visible '+str(i))
    print('112 PASS: 8 wind-up tracks, 2 paired D blades, 2 waves, unchanged combat markers,'
          ' 15 retired EX effects. In-game NOT_RUN.')


def run(source, sidecar, profile, candidate=None):
    env = restore.pvf.Client100Envelope(sidecar.read_bytes(), profile)
    a = restore.pvf.Archive(source.read_bytes(), env)
    if candidate:
        b = restore.pvf.Archive(candidate.read_bytes(), env)
    else:
        updates = changes(a)
        names = restore.encoded_names(a)
        b = restore.pvf.Archive(restore.assemble(a, updates, env, names), env)
        restore.verify(a, b, updates, names)
    verify(a, b)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    for field in ('source', 'sidecar', 'profile', 'candidate'):
        parser.add_argument('--'+field, type=Path, required=(field != 'candidate'))
    run(**vars(parser.parse_args()))
