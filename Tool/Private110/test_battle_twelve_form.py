"""C12 offline replay of visual-only changes against C10.1, plus optional readback."""
from pathlib import Path
import argparse
from battle_eleven import SOURCE, digest, restore, POSES, path
from battle_twelve_form import changes
from test_battle_eleven import engine, seq, model, values, poses


def verify(a, b):
    # Independent expectations. The two EX slots belong to the 112 verifier.
    masters = set(POSES)-{620598, 620602}
    extras = {620328, 620329, 620330, 620331, 620332, 620333, 620419, 620420,
              620421, 620423, 620626, 620627, 620629}
    direct = {620550, 620419, 620329, 620331}
    lookup = {path(b, i): i for lo, hi in ((404593,404598), (404629,404634),
              (404675,404752), (620547,620621), (626550,633838)) for i in range(lo,hi)}
    totals = [0, 0, 0, 0]
    for i in sorted(masters | extras):
        assert engine(a, i) == engine(b, i), i
        track = seq(b, i)
        assert model(track), i
        assert values(track, '[FRAME MAX]') == [[len(values(track, '[DELAY]'))]]
        counts = [track.count(x) for x in ('[DELAY]', '[ATTACK BOX]', '[DAMAGE BOX]', '[OFFSET]')]
        totals = [x+y for x,y in zip(totals, counts)]
        if i in direct:
            assert any(slot == 0 for slot,idx in values(track, '[IMAGE EX]', 2))
            continue

        assert all(slot == -1 for slot,idx in values(track, '[IMAGE EX]', 2)), i
        als = lookup[path(b, i)+'.als']
        links = seq(b, als)
        # Verify the actual binding against the directory tree. The previous
        # C11 glow-only child was additive at alpha 46, insufficient by itself.
        import posixpath
        bodies = []
        for ref, alias in values(links, '[use animation]', 2):
            key = posixpath.normpath(posixpath.join(posixpath.dirname(path(b,i)),ref.lower()))
            candidate = lookup.get(key)
            if candidate is None:
                continue
            layer = seq(b, candidate)
            if not values(layer,'[IMAGE PATH]'):
                continue
            if not values(layer,'[IMAGE PATH]')[0][0].lower().endswith('/newbody.img'):
                continue
            if '[GRAPHIC EFFECT]' in layer:
                continue
            bound = [j for j,token in enumerate(links)
                     if token==alias and links[j-3] in ('[none effect add]', '[no apply global alpha]')]
            assert len(bound)==1 and links[bound[0]-2]==0
            assert all(r[3] in (0,255) for r in values(layer,'[RGBA]',4))
            assert values(layer,'[LOOP]') == values(track,'[LOOP]')
            assert model(layer)
            if i != 620423:
                assert values(layer,'[DELAY]') == values(track,'[DELAY]')
            bodies.append(candidate)
        assert len(bodies)==1, (i,bodies)

    for slots in ((632431,632432,632433), (631416,631414,631415),
                  (631453,631454,631455), (631492,631490,631491),
                  (629158,629159,629160), (629166,629167,629168),
                  (629190,629191,629192), (629207,629208,629209),
                  (632510,632509,632508), (632551,632550,632549), (632573,632572,632571)):
        tracks = [seq(b,i) for i in slots]
        assert poses(tracks[0]) == poses(tracks[1]) == poses(tracks[2])
        assert all(model(t) for t in tracks)
        assert all(not set(t).intersection(('[ATTACK BOX]', '[OFFSET]', '[DAMAGE BOX]', '[SET FLAG]'))
                   for t in tracks)
    assert poses(seq(b,631492)) == [
        ([0,s],[-247,-380],[60 if j<13 else 62])
        for j,s in enumerate((8,11,12,9,10,11,12,9,10,11,12,9,10,10))]
    for i in (631494,631495):
        assert values(seq(a,i),'[DELAY]') == values(seq(b,i),'[DELAY]')
        assert all(slot == -1 for slot,idx in values(seq(b,i),'[IMAGE EX]',2))
    for i in (620418,620422,620552,620553,620620,404743,632451,632452,632456,632458):
        assert a.raw(i) == b.raw(i), i
    print('C12 form verified: masters',len(masters), 'special',len(extras),
          'frames/hit/hurt/offset', totals)


class Overlay:
    def __init__(self, archive, edits):
        self.original = archive
        self.edits = edits
    def __getattr__(self, key):
        return getattr(self.original, key)
    def raw(self, i):
        return self.edits[i] if i in self.edits else self.original.raw(i)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    for key in ('source','sidecar','profile'):
        parser.add_argument('--'+key, type=Path, required=True)
    parser.add_argument('--candidate', type=Path)
    args = parser.parse_args()
    env = restore.pvf.Client100Envelope(args.sidecar.read_bytes(), args.profile)
    data = args.source.read_bytes()
    assert digest(data) == SOURCE
    source = restore.pvf.Archive(data,env)
    edits = changes(source)
    assert len(edits) == 322
    dest = (restore.pvf.Archive(args.candidate.read_bytes(),env)
            if args.candidate else Overlay(source,edits))
    for i, expected in edits.items():
        assert dest.raw(i) == expected, i
        if i > 600000:
            assert model(seq(dest,i)), i
    verify(source,dest)
