"""C10.1 visual-only PVF delta on the exact C10 test archive."""
import argparse
import struct
from pathlib import Path

from battle_ten import (FX, LINK, FORM_LINK, WAVE, FLASH, HUMAN_END, HUMAN_START,
                        ACTIVE, MOTIONS, STAFF, SPEAR, check, tokens, encode, delta,
                        digest, restore)

BASE = '1ca7fa084ef7afae58c6544a71e346af91708e09be13fc496596838036a8cf4b'
PACK = '30b8e36641448ca17a6b71193bda0c37432c2cdd67eeab420f8377039b77fa40'
FORM_BODY = 620598
HUMAN_BLADE, HUMAN_LIGHT, HUMAN_TRAIL = FLASH, 632666, 632667
FORM_BLADE, FORM_WAVE, FORM_LIGHT, FORM_TRAIL = 632676, 632677, 632678, 632679
END = 632654
KEEP = (ACTIVE, MOTIONS, SPEAR, STAFF, HUMAN_START, HUMAN_END, FORM_BODY, 620599,
        404722, 620639, 620620, 404743, 620605, 404728, 632671, 632672, 632673,
        2925780, 2925781, 3551032, 3551033, 3551041, 3551045, 3551126, 3551223, 3551335)


def number(x):
    return (0, x)


def rotation(x):
    return 2, struct.unpack('<i', struct.pack('<f', x))[0]


def visuals(a):
    names = {a.string(v): (k, v) for idx in (LINK, FORM_LINK, WAVE, FLASH, 632669,
             632674, FORM_BODY, 632671) for k, v in tokens(a, idx) if k in (3, 6)}
    tag = names.__getitem__

    def text(s):
        return 6, a.append_string(s)

    def track(sheet, poses, additive=False):
        t = [tag('[SHADOW]'), number(0), tag('[FRAME MAX]'), number(len(poses)),
             tag('[IMAGE PATH]'), text(FX+sheet+'.img'), tag('[/IMAGE PATH]')]
        for n, (frame, x, y, duration, angle, alpha) in enumerate(poses):
            t += [tag(f'[FRAME{n:03}]'), tag('[IMAGE EX]'), number(0), number(frame),
                  tag('[IMAGE POS]'), number(x), number(y)]
            if angle:
                t += [tag('[IMAGE ROTATE]'), rotation(angle)]
            if additive:
                t += [tag('[GRAPHIC EFFECT]'), tag('LINEARDODGE')]
            if alpha != 255:
                t += [tag('[RGBA]'), *map(number, (255, 255, 255, alpha))]
            t += [tag('[DELAY]'), number(duration)]
        return encode(t)

    def burst(sheet, x, y, duration, count=10, alpha=190):
        return track(sheet, [(j, x, y, duration, 0, alpha) for j in range(count)], True)

    # The full-colour blade is frame 22, not the outline in frame 1.
    # Its 500x500 canvas contains the grip near (120,240). Keep the edge
    # visible as the initial flash decays. Do not use additive blending here.
    human = [(j, -101, -281, 60, 0, opacity) for j, opacity in
             ((22, 255), (22, 255), (23, 255), (23, 255), (24, 240),
              (24, 180), (25, 105), (26, 45))]
    # Preserve the 17-frame Precencia body. Seven 50 ms frames precede
    # the first attack box. The three 90 ms hit frames hold the blade level.
    form = [(j, x, y, 50, angle, 255) for j, x, y, angle in (
        (17, -233, -349, 1.75), (18, -236, -367, 1.85),
        (19, -222, -371, 1.74), (20, -210, -365, 1.49),
        (21, -165, -360, 1.06), (22, -124, -340, .64),
        (22, -94, -311, .30))]
    form += [(j, -80, -288, 90, 0, 255) for j in (22, 23, 23)]
    form += [(24, -88, -302, 60, 0, 138), (25, -116, -323, 60, 0, 65)]
    changes = {
        HUMAN_BLADE: track('dragonspeard', human),
        HUMAN_LIGHT: burst('shapeb', 70, -405, 48, alpha=144),
        HUMAN_TRAIL: burst('trailc', 0, -385, 35, 9, 175),
        FORM_BLADE: track('dragonspeard', form),
        FORM_WAVE: a.raw(WAVE),
        FORM_LIGHT: burst('shapeb', 70, -405, 48, alpha=144),
        FORM_TRAIL: burst('trailc', 0, -385, 35, 9, 175),
        END: burst('shapea', -75, -352, 50, 8, 136)
    }

    # Re-use native 112-only filenames. The actor owns these layers, so
    # they stop with the action. No detached draw objects or hit callbacks.
    def layers(items, transformed):
        definitions, bindings = [], []
        for index, alias, frame, depth in items:
            file, directory, *_ = a.row(index)
            path = a.string(directory).lower()
            root = 'character/mage/effect/animation/randompiercestrikeex'
            check(path in (root, root+'/precencia'), 'Wrong effect owner')
            prefix = '../../' if transformed else '../'
            suffix = 'Precencia/' if path.endswith('/precencia') else ''
            ref = prefix+'Effect/Animation/RandomPierceStrikeEx/'+suffix+a.string(file)
            name = text(alias)
            definitions += [tag('[use animation]'), text(ref), name]
            mode = '[none effect add]' if transformed else '[add]'
            if transformed and index == 632672:
                mode = '[no apply global alpha]'
            bindings += [tag(mode),
                         number(frame), number(depth), name]
        return encode(definitions+bindings)

    changes[LINK] = layers([
        (WAVE, 'charge_dodge', 0, 10000),
        (HUMAN_TRAIL, 'Slash', 0, 10001),
        (HUMAN_LIGHT, 'Landing', 0, 10002),
        (HUMAN_BLADE, 'charge_light_dodge', 0, 10003)], False)
    changes[FORM_LINK] = layers([
        (632671, 'Finish_07', 0, 10001),
        (632672, 'Finish_08', 11, 10002),
        (632673, 'Finish_09', 11, 10003),
        (FORM_TRAIL, 'Finish_15', 4, 10004),
        (FORM_WAVE, 'Finish_13', 7, 10005),
        (FORM_LIGHT, 'Finish_14', 7, 10006),
        (FORM_BLADE, 'Finish_12', 0, 10007)], True)
    return changes


def build(source, sidecar, profile, pack, output):
    check(not output.exists() and not output.resolve().is_relative_to(source.resolve().parent),
          'Choose an unused output outside the reference')
    original = source.read_bytes()
    check(digest(original) == BASE and digest(pack.read_bytes()) == PACK, 'Expected C10 and Advent')
    env = restore.pvf.Client100Envelope(sidecar.read_bytes(), profile)
    a = restore.pvf.Archive(original, env)
    changes = visuals(a)
    names = restore.encoded_names(a)
    result = restore.assemble(a, changes, env, names)
    b = restore.pvf.Archive(result, env)
    restore.verify(a, b, changes, names)
    for i in KEEP:
        check(a.raw(i) == b.raw(i), 'Protected record changed '+str(i))
    patch = delta(original, result)
    output.mkdir(parents=True)
    (output/'Script.pvf').write_bytes(result)
    (output/'skills.delta').write_bytes(patch)
    print('C10.1', digest(result), len(result), len(patch), sorted(changes))


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ('source', 'sidecar', 'profile', 'pack', 'output'):
        parser.add_argument('--'+name, type=Path, required=True)
    build(**vars(parser.parse_args()))
