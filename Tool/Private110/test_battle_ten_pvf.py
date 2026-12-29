"""Independent C10 PVF readback. Requires the exact local C8.3 and 34.3.5.6 inputs."""
import argparse
import json
import posixpath
from pathlib import Path

from battle_ten import (ACTIVE, FLASH, FORM_LINK, HUMAN_END, HUMAN_START, LINK, MOTIONS,
                         SPEAR, STAFF, TABLE, TRACKS, WAVE, digest, prior, restore, tokens)


def read(a, index):
    return [a.string(v) if kind in (3, 6, 8) else v for kind, v in tokens(a, index)]


def track(seq, name, width):
    return [seq[j+1:j+1+width] for j, value in enumerate(seq) if value == name]


def first_rows(seq):
    j = seq.index('[level info]')
    width = seq[j+1]
    return [seq[p:p+width] for p in range(j+2, seq.index('[/level info]'), width)]


def source_rows(records, skill):
    r = next(item for item in records if item['id'] == skill)
    return first_rows([x[-1] for x in r['tokens']])


def paths(a, index):
    f, d, *_ = a.row(index)
    return (a.string(d)+'/'+a.string(f)).replace('\\', '/').lower()


def main(source, candidate, table, tracks, sidecar, profile):
    assert digest(table.read_bytes()) == TABLE and digest(tracks.read_bytes()) == TRACKS
    data = json.loads(table.read_bytes())
    poses = json.loads(tracks.read_bytes())
    env = restore.pvf.Client100Envelope(sidecar.read_bytes(), profile)
    original = source.read_bytes()
    assert digest(original) == prior.BASE
    a = restore.pvf.Archive(original, env)
    b = restore.pvf.Archive(candidate.read_bytes(), env)
    dragon = read(b, ACTIVE)
    assert '[pre required skill]' not in dragon and track(dragon, '[feature skill index]', 1) == [[327]]
    assert track(dragon, '[consume MP]', 2)[0] == [800, 1680]
    assert track(dragon, '[cool time]', 2)[0] == [50000, 50000]
    ref = source_rows(data, 112)
    now, old = first_rows(dragon), first_rows(read(a, ACTIVE))
    assert len(now) == len(ref) == len(old) == 70
    for src, new, before in zip(ref, now, old, strict=True):
        assert new == before[:4]+src*2
    for index, crit, hit in ((SPEAR, 2, 4), (STAFF, 5, 3)):
        before, after = (first_rows(read(arc, index)) for arc in (a, b))
        common = source_rows(data, 35)
        assert len(common) == 30 and after[30:] == before[30:]
        for row, src in zip(after[:30], common, strict=True):
            assert [row[1], row[hit], row[crit]] == src[1:4]
    for i in (ACTIVE, SPEAR, STAFF):
        s, t = read(a, i), read(b, i)
        assert s[s.index('[pvp]'):s.index('[/pvp]')] == t[t.index('[pvp]'):t.index('[/pvp]')]
    print('PASS 70 levels, both finish columns, prerequisite, MP/CD, 30 weapon levels and PvP tables')

    before, after = read(a, MOTIONS), read(b, MOTIONS)
    assert [i for i, pair in enumerate(zip(before, after, strict=True)) if pair[0] != pair[1]] == [115, 117]
    for slot, index, count, donor in [(57, HUMAN_START, 11, '729991'), (58, HUMAN_END, 8, '729990')]:
        assert ('character/mage/'+after[slot*2+1]).lower() == paths(b, index)
        seq = read(b, index)
        assert track(seq, '[FRAME MAX]', 1) == [[count]]
        assert [v for v in seq if isinstance(v, str) and v.startswith('[FRAME0')] == [
            f'[FRAME{i:03}]' for i in range(count)]
        for j, (img, x, y, angle, delay, damage) in enumerate(poses[donor][1]):
            start = seq.index(f'[FRAME{j:03}]')
            end = seq.index(f'[FRAME{j+1:03}]') if j+1 < count else len(seq)
            frame = seq[start:end]
            assert track(frame, '[DELAY]', 1) == [[delay]]
            assert track(frame, '[IMAGE EX]', 2) == [[0, img]]
            assert track(frame, '[IMAGE POS]', 2) == [[x, y]]
            assert track(frame, '[IMAGE ROTATE]', 1) == ([] if angle is None else [[angle]])
            assert track(frame, '[DAMAGE BOX]', 6) == [damage]
            assert track(frame, '[ATTACK BOX]', 6) == (
                [] if index == HUMAN_START else track(read(a, HUMAN_START), '[ATTACK BOX]', 6)[:3])
    for index in (LINK, FORM_LINK):
        filename = paths(b, index)
        folder = posixpath.dirname(filename)
        links = read(b, index)
        if index == LINK:
            assert filename == paths(b, HUMAN_END)+'.als'
            assert [v[0] for v in track(links, '[add]', 3)] == [0, 0]
        else:
            assert filename == paths(b, 620598)+'.als'
            assert links[6:-12] == read(a, index)
            assert [v[:2] for v in track(links, '[create draw only object]', 5)[-2:]] == [
                [7, 'BM10_wave'], [7, 'BM10_flash']]
        for pair, i in zip(track(links, '[use animation]', 2)[:2], (WAVE, FLASH), strict=True):
            assert posixpath.normpath(posixpath.join(folder, pair[0])).lower() == paths(b, i)
    for i, sheet in ((WAVE, 'shockwaveb'), (FLASH, 'shapeb')):
        s = read(b, i)
        assert s[s.index('[IMAGE PATH]')+1].lower() == 'character/mage/effect/dragonspearadvent/'+sheet+'.img'
        assert track(s, '[IMAGE EX]', 2) == [[0, n] for n in range(10)]
        assert track(s, '[DELAY]', 1) == [[48]]*10
        assert not set(('[ATTACK BOX]', '[DAMAGE BOX]', '[OFFSET]', '[LOOP]')).intersection(s)
    assert '煌龙降临' not in b.raw(prior.CHINESE[0]).decode('utf-16le')
    for i in (620639, 620598, 620599, 620605, 620620, 404743, 3551032, 3551033, 3551041,
              3551045, 3551125, 3551126, 3551223, 3551335, 3342851):
        assert a.raw(i) == b.raw(i)
    print('PASS 19 poses, original impact coverage, both visual paths, no extra hits, C8.3 baseline guards')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    for key in ('source', 'candidate', 'table', 'tracks', 'sidecar', 'profile'):
        parser.add_argument('--'+key, type=Path, required=True)
    main(**vars(parser.parse_args()))
