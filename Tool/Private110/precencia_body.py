"""Build the optional C6 body layers from an exact C5 PVF, outside both clients."""
import argparse
import struct
import zlib
from pathlib import Path

from precencia_bundle import BODY, TOKEN, check, digest, entry, restore


C5 = 'f30404fa38654f02641dc60a7ec83c015c1be5499805c81ad00475410817d8ce'
EXT = 'Character/Mage/Effect/Exticion/'
CHANGE = '../Effect/Animation/Precencia/Change/'


def layers(archive):
    def tokens(index, path):
        return list(TOKEN.iter_unpack(entry(archive, index, path)))

    def effect(index, name):
        return tokens(index, 'character/mage/' + (CHANGE[3:] + name + '.ani').lower())

    def encode(seq):
        return b''.join(TOKEN.pack(*item) for item in seq)

    body = tokens(620620, BODY)
    links = tokens(404743, BODY + '.als')
    normal = effect(632456, 'Precencia_Change_04')
    dodge = effect(632458, 'Precencia_Change_06')
    old = effect(632451, 'Precencia_Body_00')
    effect(632452, 'Precencia_Body_02')
    check([archive.string(t[1]) for t in (body[3], normal[5], dodge[5])] ==
          [EXT + 'NewBody' + suffix + '.img' for suffix in ('', '_Weapon_Normal', '_Weapon_Dodge')],
          'Unexpected body or weapon sheet')

    def track(seq):
        return [(archive.string(v), seq[i+1:i+(2 if archive.string(v) == '[DELAY]' else 3)])
                for i, (k, v) in enumerate(seq)
                if k == 3 and archive.string(v) in ('[IMAGE EX]', '[IMAGE POS]', '[DELAY]')]

    reference = track(body)
    check(len(reference) == 26 * 3 and track(normal) == track(dodge) == reference and
          sum(args[0][1] for tag, args in reference if tag == '[DELAY]') == 540, 'Motion timing changed')
    # Reuse the two existing body slots. The weapon tracks have no sound, flash or hit events.
    normal[5] = dodge[5] = body[3]
    rgba, = {t for t in old if t[0] == 3 and archive.string(t[1]) == '[RGBA]'}
    glow = []
    frame = 0
    for t in dodge:
        if t[0] == 3 and archive.string(t[1]) == '[GRAPHIC EFFECT]':
            # A modest additive pass, peaking around the original white flash.
            alpha = 96 if 11 <= frame <= 15 else 48
            glow.extend([rgba, (0, 255), (0, 255), (0, 255), (0, alpha)])
            frame += 1
        glow.append(t)
    check(frame == 26 and track(glow) == reference, 'Invalid glow frames')
    check(len(links) == 35 and [archive.string(links[i][1]) for i in (30, 34)] == ['05', '06']
          and links[29] == (0, 10001) and links[33] == (0, 10002), 'Unexpected weapon depths')
    # These paths and aliases are still in the original B string pool.
    extra, draw = [], []
    for slot, path, alias, depth in [('00', 73628121, 72311109, 10001), ('02', 73627863, 5714119, 10002)]:
        check(archive.string(path) == CHANGE + 'Precencia_Body_' + slot + '.ani' and
              archive.string(alias) == 'Body_' + slot, 'Missing body reference')
        extra.extend([links[0], (6, path), (6, alias)])
        draw.extend([links[15], (0, 0), (0, depth), (6, alias)])
    links[29], links[33] = (0, 10003), (0, 10004)
    result = links[:15] + extra + links[15:27] + draw + links[27:]
    return {404743: encode(result), 632451: encode(normal), 632452: encode(glow)}


def delta(before, after):
    """Copy unchanged spans, including those displaced by recompressed animation groups."""
    data = bytearray(b'BMC5' + bytes.fromhex(digest(before)) + bytes.fromhex(digest(after)))
    pos = 0
    while pos < len(after):
        block = after[pos:pos+16384]
        start = before.find(block, max(0, pos-65536), pos+len(block)+65536)
        if start >= 0:
            data.extend(struct.pack('<iii', start, len(block), 0))
        else:
            data.extend(struct.pack('<iii', 0, 0, len(block)))
            data.extend(block)
        pos += len(block)
    return zlib.compress(data, level=6, wbits=-15)


def build(source, sidecar, profile, output):
    check(not output.exists() and not output.resolve().is_relative_to(source.resolve().parent),
          'Use a fresh output directory outside the client')
    data = source.read_bytes()
    check(digest(data) == C5, 'Expected the C5 archive')
    env = restore.pvf.Client100Envelope(sidecar.read_bytes(), profile)
    a = restore.pvf.Archive(data, env)
    changes = layers(a)
    result = restore.assemble(a, changes, env, a.names)
    restore.verify(a, restore.pvf.Archive(result, env), changes, a.names)
    patch = delta(data, result)
    output.mkdir(parents=True, exist_ok=False)
    (output / 'Script.pvf').write_bytes(result)
    (output / 'body.delta').write_bytes(patch)
    print(digest(result), len(result), len(patch))


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    for arg in ('source', 'sidecar', 'profile', 'output'):
        parser.add_argument('--' + arg, type=Path, required=True)
    build(**vars(parser.parse_args()))
