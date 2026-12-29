"""C11 test resource for the C10.1 client. Reuse its two installed image packs."""
import argparse
import math
import posixpath
import re
from pathlib import Path

from battle_eleven_poses import POSES, position
from battle_ten import encode, tokens, check, digest, restore, delta
from battle_ten_one import rotation, number as num

SOURCE = '9f00c6e8e535c9e9d7c6c87b1bc6016becea662141d976f0888434a2531ed1e1'
EXT = 'Character/Mage/Effect/Exticion/'
BODY, NORMAL, DODGE = ('NewBody', 'NewBody_Weapon_Normal', 'NewBody_Weapon_Dodge')
OLD = 'awakebody_battlemage_'
BLADE = 'Character/Mage/Effect/DragonSpearAdvent/dragonspeard.img'
# Special layer ids are not master actions. Guard and counter layers are in
# the same directory as the masters. 552/553 are human, 620 is the C7 change.
HUMAN_RETURN = 620552
HUMAN_START = 620553
CHANGE = 620620
PASS = (HUMAN_START, CHANGE, 404743, 632451, 632452, 632456, 632458,
        620631, 620634, 620639, 404752, 404721, 632652, 632677,
        2978457, 3551246, 3551213, 3551222, 3551223, 2925780, 2925781)
MODEL_START = {626559: 3, 628718: 2, 632672: 11, 632673: 11}


def path(a, i):
    f, d, *_ = a.row(i)
    return (a.string(d)+'/'+a.string(f)).replace('\\', '/').lower()


def decoded(a, i):
    return [a.string(v) if k in (3, 6) and v >= 0 else v for k, v in tokens(a, i)]


def get(seq, name, size):
    return [seq[i+1:i+1+size] for i, s in enumerate(seq) if s == name]


def graph(a):
    paths = {path(a, i): i for lo, hi in ((404675, 404753), (620000, 633838))
             for i in range(lo, hi)}
    for master in sorted((*POSES, HUMAN_RETURN)):
        filename = path(a, master)
        link = paths.get(filename+'.als')
        if link is None:
            check(master == 620550, 'Missing layer file '+filename)
            continue
        data = decoded(a, link)
        for ref, alias in get(data, '[use animation]', 2):
            key = posixpath.normpath(posixpath.join(posixpath.dirname(filename),
                                                    ref.lower().replace('\\', '/')))
            child = paths[key]
            sheets = decoded(a, child)
            if not any(OLD in v.lower() for v in sheets if isinstance(v, str)):
                continue
            positions = [n for n, v in enumerate(data) if v == alias and data[n-2] != '[use animation]']
            check(len(positions) == 1, 'Multiple model bindings '+key)
            slot = positions[0]
            check(data[slot-3] in ('[none effect add]', '[no apply global alpha]')
                  and data[slot-2] == MODEL_START.get(child, 0), 'Unexpected layer offset '+key)
            yield master, child


def frames(a, i):
    t = tokens(a, i)
    starts = [j for j, (k, v) in enumerate(t)
              if k == 3 and re.fullmatch(r'\[FRAME\d{3}\]', a.string(v))]
    return t[:starts[0]], [t[lo:hi] for lo, hi in zip(starts, starts[1:]+[len(t)])]


class Model:
    def __init__(self, a):
        self.a = a
        self.names = {a.string(v): (k, v) for i in (620620, 620598, 620605, 620559, 632431,
                      632451, 632452, 632456, 632458, 632676, 632660)
                      for k, v in tokens(a, i) if k in (3, 6)}
        self.sheets = {key: self.names[EXT+key+'.img'] for key in (BODY, NORMAL, DODGE)}

    def body(self, owner):
        tag = self.names.__getitem__
        head, parts = frames(self.a, owner)
        check(len(parts) == len(POSES[owner]), 'Incorrect pose count '+str(owner))
        at = head.index(tag('[IMAGE PATH]'))+1
        check(self.a.string(head[at][1]).lower().endswith('/'+OLD+'0000.img'), 'Old master sheet')
        head[at] = self.sheets[BODY]
        for j, part in enumerate(parts):
            pose, x, y = position(owner, j)
            image = part.index(tag('[IMAGE EX]'))+1
            pos = part.index(tag('[IMAGE POS]'))+1
            check(part[image] == num(0), 'Unexpected master sprite')
            part[image+1] = num(pose)
            part[pos:pos+2] = [num(x), num(y)]
            # Old mirrored and rotated poses use a 700px canvas. Use actual
            # drawn poses for those turns. Leave offsets, events and boxes intact.
            for marker, width in (('[IMAGE RATE]', 2), ('[IMAGE ROTATE]', 1)):
                if marker in self.names and tag(marker) in part:
                    loc = part.index(tag(marker))
                    del part[loc:loc+width+1]
        return encode(head+sum(parts, []))

    def child(self, master, child):
        tag = self.names.__getitem__
        src = decoded(self.a, child)
        sheet = get(src, '[IMAGE PATH]', 1)[0][0].lower()
        old = sheet.split(OLD)[-1].removesuffix('.img')
        if old == 'weapon_one':
            old = 'weapon_glow' if 'LINEARDODGE' in src else 'weapon'
        new = {'0000': BODY, '0000_glow': BODY, 'weapon': NORMAL, 'weapon_glow': DODGE}[old]
        if child in (626580, 626581, 626559, 628718):
            # Human hand-off and monochrome trails use a second sprite or
            # deliberately blank intervals. Preserve those intervals and tints.
            head, parts = frames(self.a, child)
            head[head.index(tag('[IMAGE PATH]'))+1] = self.sheets[new]
            for j, part in enumerate(parts):
                im = part.index(tag('[IMAGE EX]'))+1
                if part[im] != num(0):
                    continue
                idx = j+MODEL_START.get(child, 0)
                pose, x, y = position(master, idx) if master != HUMAN_RETURN else (28, -244, -392)
                loc = part.index(tag('[IMAGE POS]'))+1
                part[im+1] = num(pose)
                part[loc:loc+2] = [num(x), num(y)]
                if tag('[IMAGE ROTATE]') in part:
                    start = part.index(tag('[IMAGE ROTATE]'))
                    del part[start:start+2]
            return encode(head+sum(parts, []))

        # Re-time visual layers to the owner. C10.1 had short first-attack
        # layers, and separate pole parts in the middle of Apostle Dance.
        head, parts = frames(self.a, master)
        start = MODEL_START.get(child, 0)
        out = [tag('[SHADOW]'), num(0), tag('[FRAME MAX]'), num(len(parts)-start),
               tag('[IMAGE PATH]'), self.sheets[new], tag('[/IMAGE PATH]')]
        if tag('[LOOP]') in head:
            out = [tag('[LOOP]'), head[head.index(tag('[LOOP]'))+1]]+out
        for k, part in enumerate(parts[start:]):
            j = k+start
            pose, x, y = position(master, j)
            out += [tag(f'[FRAME{k:03}]'), tag('[IMAGE EX]'), num(0), num(pose),
                    tag('[IMAGE POS]'), num(x), num(y)]
            alpha = 255
            if tag('[RGBA]') in part:
                alpha = part[part.index(tag('[RGBA]'))+4][1]
            if old == '0000_glow':
                alpha = min(alpha, 46)
            if child in (626675, 626676):
                alpha = 0  # The main pair now covers the complete turn.
            if alpha != 255:
                out += [tag('[RGBA]'), *map(num, (255, 255, 255, alpha))]
            if old.endswith('_glow'):
                out += [tag('[GRAPHIC EFFECT]'), tag('LINEARDODGE')]
            out += [tag('[DELAY]'), part[part.index(tag('[DELAY]'))+1]]
        return encode(out)

    def blade(self, owner, anchors):
        tag = self.names.__getitem__
        delays = get(decoded(self.a, owner), '[DELAY]', 1)
        check(len(delays) == len(anchors), 'Blade length')
        t = [tag('[SHADOW]'), num(0), tag('[FRAME MAX]'), num(len(delays)),
             tag('[IMAGE PATH]'), tag(BLADE), tag('[/IMAGE PATH]')]
        for j, ((gx, gy, angle, opacity), (delay,)) in enumerate(zip(anchors, delays)):
            # Rotate the drawn grip (120,240) around the 500px sheet centre.
            c, s = math.cos(angle), math.sin(angle)
            x = round(gx-250+130*c+10*s)
            y = round(gy-250-130*s+10*c)
            t += [tag(f'[FRAME{j:03}]'), tag('[IMAGE EX]'), num(0), num(22),
                  tag('[IMAGE POS]'), num(x), num(y), tag('[IMAGE ROTATE]'), rotation(angle),
                  tag('[RGBA]'), *map(num, (255, 255, 255, opacity)),
                  tag('[DELAY]'), num(delay)]
        return encode(t)

    def impact(self):
        # Attach the blade to the same hand as the new weapon on release.
        # Native weapon resumes at 11. No new hit/attack tokens.
        hand = [(243, 308), (241, 320), (244, 291), (237, 325), (253, 340),
                (272, 346), (254, 311), (255, 304), (260, 311), (260, 311), (254, 311)]
        angle = (1.05, 1.32, 1.57, 1.72, 1.55, 1.13, .42, -.22, -.30, -.30, -.19)
        form = []
        for j, (cx, cy) in enumerate(hand):
            _, x, y = position(620598, j)
            form.append((cx+x, cy+y, angle[j], 132 if j == 10 else 255))
        form += [(0, 0, 0, 0)]*6
        human = [(9,-39,.34,255), (12,-36,.04,255), (15,-34,-.07,255),
                 (15,-34,-.07,255), (15,-34,-.07,224), (12,-38,-.05,125),
                 (8,-43,0,42), (0,0,0,0)]
        changes = {632676: self.blade(620598, form), 632653: self.blade(620631, human)}
        for i in range(632660, 632664):
            check('/randompiercestrikeex/lightning_dodge' in path(self.a, i),
                  'Only the old EX lightning layers may be muted')
            t = tokens(self.a, i)
            for j in reversed([j for j, v in enumerate(t) if v == self.names['[GRAPHIC EFFECT]']]):
                t[j:j] = [self.names['[RGBA]'], *map(num, (255, 255, 255, 0))]
            changes[i] = encode(t)
        return changes


def changes_for(a):
    model = Model(a)
    changes = {i: model.body(i) for i in POSES}
    for master, child in graph(a):
        result = model.child(master, child)
        check(changes.get(child, result) == result, 'Conflicting shared layer '+str(child))
        changes[child] = result
    check(len(changes) == 67+199, 'Unexpected model graph size')
    changes.update(model.impact())
    return changes


def build(source, sidecar, profile, output):
    check(not output.exists() and not output.resolve().is_relative_to(source.resolve().parent),
          'Use a fresh lab output path')
    original = source.read_bytes()
    check(digest(original) == SOURCE, 'Expected C10.1 PVF')
    env = restore.pvf.Client100Envelope(sidecar.read_bytes(), profile)
    a = restore.pvf.Archive(original, env)
    changes = changes_for(a)
    check(set(PASS).isdisjoint(changes), 'Protected record')
    result = restore.assemble(a, changes, env, a.names)
    b = restore.pvf.Archive(result, env)
    restore.verify(a, b, changes, a.names)
    for i in PASS:
        check(a.raw(i) == b.raw(i), 'Changed protected record '+str(i))
    patch = delta(original, result)
    output.mkdir(parents=True)
    (output/'Script.pvf').write_bytes(result)
    (output/'model.delta').write_bytes(patch)
    print('C11', digest(result), len(result), len(patch), len(changes))


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    for key in ('source', 'sidecar', 'profile', 'output'):
        parser.add_argument('--'+key, type=Path, required=True)
    build(**vars(parser.parse_args()))
