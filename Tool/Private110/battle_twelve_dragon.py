"""C12. Bind 112's wind-up and two-colour blade to the actor, not hit objects.

The C10.1 controller owns impact, movement and recovery. No projectile, skill,
attack box, damage, displacement, state or callback is added by the visual tracks.
"""
import math
import re
from pathlib import Path

from battle_eleven import Model, path, position, decoded
from battle_ten import check, encode, tokens, FX, LINK, FORM_LINK, MOTIONS, HUMAN_START, WAVE
from battle_ten_one import rotation, number as n, FORM_BODY

MAGE = Path(__file__).resolve().parents[3] / 'Lab/BattleMage-UTPro34/text/character/mage'
READY, READY_LINK = 620602, 404725
# Hand off C's old (unreachable) EX loop pair to the human wind-up. The
# effect filenames below belong only to the retired EX finisher.
PARTS = {2: 632665, 3: 632668, 4: 632669, 5: 632670,
         9: 632674, 10: 632675, 11: 632680, 12: 632681}
# No shared RandomPierceStrike effects (skill 66) and no talisman folders.
MUTE = (632650, 632651, *range(632655, 632665), 632702, 632703, 632704)
PLAIN = '[none effect add]'
SOLID = '[no apply global alpha]'


def donor(stem):
    p = MAGE / 'effect/animation/dragonspearadvent' / ('dragonspearadvent'+stem+'.ani.txt')
    z = p.read_text(encoding='utf-8')
    sheet, = re.findall(r'\x60([^\x60]+\.img)\x60', z)
    check(sheet.startswith(FX), 'Unexpected external art '+sheet)
    fr = []
    for part in re.split(r'\[FRAME\d+\]', z)[1:]:
        fields = dict(re.findall(r'(?m)^\[([A-Z ]+)\]\s*\n[ \t]+([^\n]+)', part))
        check(set(fields) <= {'IMAGE EX', 'IMAGE POS', 'DELAY', 'GRAPHIC EFFECT',
                              'IMAGE RATE', 'IMAGE ROTATE'}, 'Unexpected effect field')
        slot, image = map(int, fields['IMAGE EX'].split())
        if slot < 0:
            check(not fields.get('DELAY'), 'Timed gap in donor')
            continue
        check(slot == 0 and fields['DELAY'] == '60', 'Unexpected effect timing')
        check(fields.get('GRAPHIC EFFECT', '') in ('', chr(96)+'LINEARDODGE'+chr(96)),
              'Unexpected blend')
        fr.append((image, *map(int, fields['IMAGE POS'].split()),
                   tuple(map(float, fields.get('IMAGE RATE', '').split())),
                   float(fields.get('IMAGE ROTATE', '0')), 'GRAPHIC EFFECT' in fields, 60))
    return sheet, fr


class Dragon:
    def __init__(self, a):
        self.a = a
        self.model = Model(a)
        self.tags = dict(self.model.names)
        for i in (LINK, FORM_LINK, READY_LINK, 632655, 632671, 632652, 620634):
            self.tags.update({a.string(v): (k, v) for k, v in tokens(a, i) if k in (3, 6) and v >= 0})
        self.strings = {}

    def text(self, s):
        if s not in self.strings:
            self.strings[s] = (6, self.a.append_string(s))
        return self.strings[s]

    def track(self, sheet, frames):
        t = self.tags.__getitem__
        out = [t('[SHADOW]'), n(0), t('[FRAME MAX]'), n(len(frames)), t('[IMAGE PATH]'),
               self.text(sheet), t('[/IMAGE PATH]')]
        for j, (image, x, y, scale, angle, glow, delay) in enumerate(frames):
            out += [t(f'[FRAME{j:03}]'), t('[IMAGE EX]'), n(0 if image >= 0 else -1),
                    n(max(0, image)), t('[IMAGE POS]'), n(x), n(y)]
            if scale:
                out += [t('[IMAGE RATE]'), *map(rotation, scale)]
            if angle:
                out += [t('[IMAGE ROTATE]'), rotation(angle)]
            if glow:
                out += [t('[GRAPHIC EFFECT]'), t('LINEARDODGE')]
            out += [t('[DELAY]'), n(delay)]
        return encode(out)

    def bind(self, children, deep=True):
        defs, adds = [], []
        for index, frame, depth, mode in children:
            p = path(self.a, index)
            check(p.startswith('character/mage/effect/animation/randompiercestrikeex/'), 'EX only')
            link = ('../../' if deep else '../')+p[len('character/mage/'):]
            key = self.text('DA'+str(index))
            defs += [self.tags['[use animation]'], self.text(link), key]
            adds += [self.tags[mode], n(frame), n(depth), key]
        return encode(defs+adds)

    def ready(self, out):
        a = self.a
        m = tokens(a, MOTIONS)
        check([a.string(m[i][1]).lower().split('/')[-1] for i in (115, 117, 869)] ==
              ['randompiercestrikefinishex.ani', 'randompiercestrikechargeex.ani',
               'randompiercestrikeexloopc_body.ani'], 'Not C10.1 EX entries')
        check(path(a, READY_LINK) == path(a, READY)+'.als' and
              path(a, READY) == 'character/mage/'+a.string(m[869][1]).lower(), 'Missing EX pair')
        m[115] = m[869]
        out[MOTIONS] = encode(m)
        out[READY] = a.raw(HUMAN_START)
        # C10 already has the 11 Ready poses; put the source weapon, its glow,
        # spin trail and three sweeps back on the exact registered parent frames.
        als = (MAGE/'animation/dragonspearadventready_01.ani.als.txt').read_text(encoding='utf8')
        links = []
        for start, z, alias in re.findall(r'\[none effect add\]\s+(\d+)\s+(-?\d+)\s+\x60(\d+)\x60', als):
            key = int(alias)
            if key not in PARTS:
                continue
            sheet, frames = donor('ready_'+alias)
            check(int(start)+len(frames) <= 11, 'Wind-up layer outlasts player')
            out[PARTS[key]] = self.track(sheet, frames)
            links.append((PARTS[key], int(start), int(z), PLAIN))
        check([r[0] for r in links] == list(PARTS.values()), 'Unexpected donor bindings')
        out[READY_LINK] = self.bind(links)

    def human(self, out):
        # Two parallel attack tracks, fitted into the eight C10 impact frames.
        # Both use the same clock so the additive edge never leads the blade.
        body = decoded(self.a, 620631)
        check(sum(body[j+1] for j, x in enumerate(body) if x == '[DELAY]') == 480,
              'Impact duration changed')
        for i, name in enumerate(('attackfrontc_00', 'attackfrontc_01')):
            sheet, frames = donor(name)
            check([f[0] for f in frames] == list(range(13, 27) if i == 0 else range(13)),
                  'Unexpected paired blade')
            seq = [(*f[:-1], round((j+1)*480/14)-round(j*480/14)) for j, f in enumerate(frames)]
            if i:
                seq.append((-1, 0, 0, (), 0, False, 480-round(13*480/14)))
            out[(632653, 632666)[i]] = self.track(sheet, seq)
        out[632667] = self.track(*donor('attackfronta_02'))
        out[LINK] = self.bind([(WAVE, 0, 10000, '[add]'), (632667, 0, 10001, '[add]'),
                               (632653, 0, 10002, '[add]'), (632666, 0, 10003, '[add]')], False)

    def form(self, out):
        a = self.a
        # Actor is collision and sfx only; the non-additive layer displays the
        # new figure. Restore its normal weapon only after the blade releases.
        t = tokens(a, FORM_BODY)
        d = decoded(a, FORM_BODY)
        delays = [d[j+1] for j, key in enumerate(d) if key == '[DELAY]']
        check(delays == [50]*7+[90]*3+[60]*7, 'Unexpected transformed finisher')
        for j, key in enumerate(d):
            if key == '[IMAGE EX]':
                t[j+1:j+3] = [n(-1), n(0)]
        out[FORM_BODY] = encode(t)
        poses = [(*position(FORM_BODY, j), (), 0, False, delay) for j, delay in enumerate(delays)]
        out[632671] = self.track('Character/Mage/Effect/Exticion/NewBody.img', poses)
        for child in (632672, 632673):
            out[child] = self.model.child(FORM_BODY, child)

        # Use the C11 grip estimate on the 500px body canvas. Split each
        # 90ms strike frame in two for the 14-frame DragonSpearD sequence.
        grip = ((243, 308), (241, 320), (244, 291), (237, 325), (253, 340),
                (272, 346), (254, 311), (255, 304), (260, 311), (260, 311), (254, 311))
        angles = (1.05, 1.32, 1.57, 1.72, 1.55, 1.13, .42, -.22, -.30, -.30, -.19)
        clock = [*range(7), 7, 7, 8, 8, 9, 9, 10]
        for i, index in enumerate((632676, 632678)):
            frames = []
            for j, k in enumerate(clock):
                angle = angles[k]
                c, s = math.cos(angle), math.sin(angle)
                _, dx, dy = position(FORM_BODY, k)
                x = round(grip[k][0]+dx-250+130*c+10*s)
                y = round(grip[k][1]+dy-250-130*s+10*c)
                duration = delays[k]//2 if 7 <= k <= 9 else delays[k]
                sprite = (j if j < 13 else -1) if i else j+13
                frames.append((sprite, x, y, (), angle, i == 1, duration))
            frames.append((-1, 0, 0, (), 0, False, sum(delays[11:])))
            out[index] = self.track(FX+'DragonSpearD.img', frames)
        out[FORM_LINK] = self.bind([(632671, 0, 10001, SOLID), (632672, 11, 10002, SOLID),
                                    (632673, 11, 10003, PLAIN), (632679, 4, 10004, PLAIN),
                                    (632677, 7, 10005, PLAIN), (632676, 0, 10006, PLAIN),
                                    (632678, 0, 10007, PLAIN)])

    def clear_old_effects(self, out):
        # Transparent colours alone do not suppress the legacy additive pass.
        # Preserve every delay, including the source's extra terminal blank.
        for i in MUTE:
            check(path(self.a, i).rsplit('/', 1)[0] ==
                  'character/mage/effect/animation/randompiercestrikeex', 'Wrong FX owner')
            t = tokens(self.a, i)
            d = decoded(self.a, i)
            check('[ATTACK BOX]' not in d and '[DAMAGE BOX]' not in d, 'Nonvisual record')
            for j, key in enumerate(d):
                if key == '[IMAGE EX]':
                    t[j+1:j+3] = [n(-1), n(0)]
            out[i] = encode(t)


def changes(a):
    fx = Dragon(a)
    out = {}
    fx.ready(out)
    fx.human(out)
    fx.form(out)
    fx.clear_old_effects(out)
    return out
