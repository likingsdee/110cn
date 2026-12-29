"""C12 visuals for C10.1. Keep its action graph, gameplay frames and hit timing.

In particular, never depend on an equipment-substituted actor slot to draw the
walking body. The ordinary, opaque attached body takes the place of the original
additive highlight, as in the working C7 transform. Keep all slots local.
"""
import posixpath
from battle_eleven import (BODY, NORMAL, DODGE, HUMAN_RETURN, OLD, Model,
                           POSES, check, decoded, encode, frames, get, graph,
                           num, path, position, tokens)
from battle_eleven_poses import PIVOT

# Routed by the 112 module. Do not touch the original transform action either.
DRAGON = (620598, 620602)
# Body, normal weapon, additive weapon. Preserve the 110CN state machine for
# the three attacks rather than overwriting its frame-indexed callbacks.
SKILLS = {
    620420: (631416, 631414, 631415),
    620421: (631453, 631454, 631455),
    620423: (631492, 631490, 631491),
    620328: (629158, 629159, 629160),
    620330: (629166, 629167, 629168),
    620332: (629190, 629191, 629192),
    620333: (629207, 629208, 629209),
    620626: (632510, 632509, 632508),
    620627: (632551, 632550, 632549),
    620629: (632573, 632572, 632571),
}
# Explicit 03, 04, 05 frames in LayOfPrimitive/New, timed independently of
# C10.1's 23 summon frames. A short hold finishes its 842 ms summon phase.
SPIN = (8, 11, 12, 9, 10, 11, 12, 9, 10, 11, 12, 9, 10)
END = (17, 18, 19, 20, 20, 19, 18, 17, 8)
QUASAR = (10,) + (11, 12, 10)*5 + (13, 14, 17, 18, 19, 20)
WHIRL = (10, 11, 12)*9 + (13,)
CAST = (8, 9, 10, 12, 13)
SPECIAL = {
    620419: END, 620420: END, 620421: (11, 12, 9, 10, 11, 12),
    620328: (0,), 620329: (28, 29, 30, 31),
    620330: (28, 29, 30, 31, 32, 32, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26,
             28, 29, 30, 31, 32, 33, 34, 35, 35),
    620331: (35, 35, 35, 35, 34, 33, 32, 31, 8),
    620332: CAST + (14, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 14, 8, 10, 11, 12),
    620333: WHIRL,
    620626: (18, 19, 20, 14, 8), 620627: QUASAR,
    620629: CAST + (14, 8, 11, 12),
}
# Additional monochrome echoes, party views and independent transition tracks.
# The two mixed sheets must keep their original non-Precencia frames.
ECHOES = {
    626556: (NORMAL, (0,)*6 + (26, 14) + (8,)*12),
    628667: (BODY, POSES[620571]), 628671: (BODY, POSES[620571]),
    628682: (BODY, POSES[620572]), 628725: (BODY, POSES[620574]),
    629165: (NORMAL, WHIRL), 629178: (BODY, (8,)), 629582: (BODY, POSES[620581]),
    632469: (BODY, POSES[620560]), 632470: (NORMAL, POSES[620560]),
    632471: (DODGE, POSES[620560]),
    632507: (BODY, SPECIAL[620626]), 632547: (BODY, QUASAR),
    632565: (BODY, (1,)+SPECIAL[620629]+(10, 11)),
    632570: (BODY, (14, 8, 11, 12, 10, 11)),
    632582: (BODY, (0,)*4 + (10, 11, 12, 10, 11, 12, 12)),
}


class Form(Model):
    def __init__(self, a):
        super().__init__(a)
        for i in (404728, 404633, 620333, 620330):
            for k, v in tokens(a, i):
                if k in (3, 6):
                    self.names.setdefault(a.string(v), (k, v))

    def remap(self, record, sheet, poses, hidden=False):
        """Change sprite coordinates only. Never renumber or remove a frame."""
        tag = self.names.__getitem__
        head, parts = frames(self.a, record)
        check(len(parts) == len(poses), 'Pose count '+str(record))
        start = head.index(tag('[IMAGE PATH]'))+1
        choices = [n for n in range(start, head.index(tag('[/IMAGE PATH]')))
                   if OLD in self.a.string(head[n][1]).lower()]
        check(len(choices) == 1, 'Sheet count '+str(record))
        slot = choices[0]-start
        head[start+slot] = self.sheets[sheet]
        for j, part in enumerate(parts):
            im = part.index(tag('[IMAGE EX]'))+1
            if part[im] != num(slot):
                continue
            xy = part.index(tag('[IMAGE POS]'))+1
            if hidden:
                part[im:im+2] = [num(-1), num(0)]
                part[xy:xy+2] = [num(0), num(0)]
            else:
                x, y = PIVOT[poses[j]]
                dx, dy = part[xy][1]+343, part[xy+1][1]+438
                if record in (620419, 620420):
                    dx = dy = 0
                part[im+1] = num(poses[j])
                part[xy:xy+2] = [num(dx-x), num(dy-y)]
            for label, size in (('[IMAGE RATE]', 2), ('[IMAGE ROTATE]', 1)):
                if tag(label) in part:
                    index = part.index(tag(label))
                    del part[index:index+size+1]
        return encode(head + sum(parts, []))

    def layer(self, owner, sheet):
        tag = self.names.__getitem__
        head, parts = frames(self.a, owner)
        samples = []
        if owner == 620423:
            check(sum(x[0] for x in get(decoded(self.a, owner), '[DELAY]', 1)) == 842,
                  'Expected legacy summon timing')
            samples = [(s, -247, -380, 60, 255) for s in SPIN]
            samples.append((10, -247, -380, 62, 255))
        else:
            for j, part in enumerate(parts):
                if owner in POSES:
                    pose, x, y = position(owner, j)
                else:
                    pose = SPECIAL[owner][j]
                    px, py = PIVOT[pose]
                    pos = part.index(tag('[IMAGE POS]'))+1
                    dx, dy = part[pos][1]+343, part[pos+1][1]+438
                    if owner in (620420, 620421):
                        dx = dy = 0
                    x, y = dx-px, dy-py
                if part[part.index(tag('[IMAGE EX]'))+1][1] < 0:
                    pose = -1
                delay = part[part.index(tag('[DELAY]'))+1][1]
                alpha = part[part.index(tag('[RGBA]'))+4][1] if tag('[RGBA]') in part else 255
                samples.append((pose, x, y, delay, alpha))

        result = [tag('[SHADOW]'), num(0), tag('[FRAME MAX]'), num(len(samples)),
                  tag('[IMAGE PATH]'), self.sheets[sheet], tag('[/IMAGE PATH]')]
        if tag('[LOOP]') in head:
            result[:0] = [tag('[LOOP]'), head[head.index(tag('[LOOP]'))+1]]
        for n, (pose, x, y, delay, alpha) in enumerate(samples):
            empty = pose < 0
            result += [tag(f'[FRAME{n:03}]'), tag('[IMAGE EX]'), num(-1 if empty else 0),
                       num(0 if empty else pose), tag('[IMAGE POS]'), num(x), num(y)]
            if alpha != 255:
                result += [tag('[RGBA]'), *map(num, (255, 255, 255, alpha))]
            if sheet == DODGE:
                result += [tag('[GRAPHIC EFFECT]'), tag('LINEARDODGE')]
            result += [tag('[DELAY]'), num(delay)]
        return encode(result)

    def make_396_link(self, record, body):
        """Transfer ignore-global-alpha from the old weapon to the body.

        The two weapon layers now use the same parent alpha. Keep old drawing
        order with respect to all the number-specific effects in the old ALS.
        """
        source = decoded(self.a, record)
        result = tokens(self.a, record)
        names = {alias: posixpath.basename(ref.lower())
                 for ref, alias in get(source, '[use animation]', 2)}
        hit = 0
        for n in range(len(source)-3):
            if source[n] not in ('[no apply global alpha]', '[none effect add]'):
                continue
            file = names[source[n+3]]
            if file == posixpath.basename(path(self.a, body)):
                check(source[n+1] == 0, 'Unexpected 396 body binding')
                result[n] = self.names['[no apply global alpha]']
                hit += 1
            elif source[n] == '[no apply global alpha]':
                result[n] = self.names['[none effect add]']
        check(hit == 1, 'Missing 396 body slot')
        return encode(result)


def changes(a):
    model = Form(a)
    output = {}
    def add(record, data):
        check(record not in output or output[record] == data, 'Shared track '+str(record))
        output[record] = data

    # The AOS track has no private ALS. For parries, use the two available
    # bindings for one opaque body and one weapon. Their gameplay stays put.
    drawn = set()
    for owner, child in graph(a):
        if owner in DRAGON:
            continue
        glow = OLD+'0000_glow.img' in get(decoded(a, child), '[IMAGE PATH]', 1)[0][0].lower()
        if owner in (620590, 620591):
            glow = child in (620577, 620579)
            add(child, model.layer(owner, BODY if glow else NORMAL))
        elif glow and owner != HUMAN_RETURN:
            add(child, model.layer(owner, BODY))
        else:
            add(child, model.child(owner, child))
        if glow and owner != HUMAN_RETURN:
            drawn.add(owner)
    check(drawn == set(POSES)-set(DRAGON)-{620550}, 'Body binding incomplete')
    for owner in sorted(drawn):
        add(owner, model.remap(owner, BODY, POSES[owner], hidden=True))
    add(620550, model.body(620550))

    # 396 summon, loop, impact. Keep the legacy human windup/dissolve intact.
    # The old 07 pair starts at frame 8; blank it to avoid two weapons after
    # moving its entire coverage to the original frame-0 pair.
    for owner, children in SKILLS.items():
        add(owner, model.remap(owner, BODY, SPECIAL.get(owner, (0,)*23), hidden=True))
        for child, sheet in zip(children, (BODY, NORMAL, DODGE)):
            source = decoded(a, child)
            check(OLD in get(source, '[IMAGE PATH]', 1)[0][0].lower(), 'Unexpected model slot')
            check(not set(source).intersection(('[ATTACK BOX]', '[DAMAGE BOX]', '[OFFSET]',
                      '[SET FLAG]', '[PLAY SOUND]')), 'Not a pure visual track')
            add(child, model.layer(owner, sheet))
    for i, owner in ((404630, 620420), (404631, 620421), (404633, 620423)):
        add(i, model.make_396_link(i, SKILLS[owner][0]))
    for i, sheet in ((631494, NORMAL), (631495, DODGE)):
        add(i, model.remap(i, sheet, (0,)*13, hidden=True))
    for owner in sorted(set(SPECIAL)-set(SKILLS)):
        add(owner, model.remap(owner, BODY, SPECIAL[owner]))
    for i, (sheet, poses) in ECHOES.items():
        add(i, model.remap(i, sheet, poses))
    return output
