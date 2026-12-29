"""Build a C7 standing animation candidate from the C6 visual test archive."""
import argparse
from pathlib import Path

from precencia_body import BODY, CHANGE, EXT, TOKEN, check, delta, digest, entry, restore


C6 = '42ed264e1bb7ca30c56827ad24a0e976689cf877815a521ab18abc882056ad24'


def animation(archive):
    def read(index, path):
        return list(TOKEN.iter_unpack(entry(archive, index, path)))

    def effect(index, name):
        return read(index, 'character/mage/' + (CHANGE[3:] + 'Precencia_' + name + '.ani').lower())

    def tag(item):
        return archive.string(item[1]) if item[0] == 3 else ''

    def track(seq):
        return [(tag(t), seq[i+1:i+(2 if tag(t) == '[DELAY]' else 3)])
                for i, t in enumerate(seq) if tag(t) in ('[IMAGE EX]', '[IMAGE POS]', '[DELAY]')]

    body = read(620620, BODY)
    links = read(404743, BODY + '.als')
    normal = effect(632451, 'Body_00')
    glow = effect(632452, 'Body_02')
    reference = track(body)
    check([archive.string(links[i][1]) for i in (36, 40, 44, 48)] == ['Body_00', 'Body_02', '05', '06']
          and all(tag(links[i]) == '[none effect add]' for i in (33, 37, 41, 45)), 'C6 layer order')
    check(tag(body[0]) == '[FRAME MAX]' and body[1] == (0, 26)
          and tag(normal[0]) == '[SHADOW]' and normal[1] == (0, 0)
          and body[3] == normal[5] == glow[5] and archive.string(body[3][1]) == EXT + 'NewBody.img',
          'Unexpected main track')
    check(len(reference) == 78 and sum(args[0][1] for key, args in reference if key == '[DELAY]') == 540
          and all(track(layer) == reference for layer in
                  (normal, glow, effect(632456, 'Change_04'), effect(632458, 'Change_06'))), 'C6 motion drift')
    # The main animation still drives sound, flash, shake, position and frame progression.
    # Use the empty-image convention of the linked Change_01 without hiding either visible layer.
    blank = effect(632453, 'Change_01')
    check(tag(blank[8]) == '[IMAGE EX]' and blank[9:11] == [(0, -1), (0, 0)], 'Missing empty frame')
    indices = [i for i, t in enumerate(body) if tag(t) == '[IMAGE EX]']
    check(len(indices) == 26 and all(body[i+1] == (0, 0) for i in indices), 'Missing body frames')
    for i in indices:
        body[i+1:i+3] = blank[9:11]
    # Suppress only the extra character pass and its shadow. No new image pack or string table.
    return {620620: b''.join(TOKEN.pack(*item) for item in normal[:2] + body)}


def build(source, sidecar, profile, output):
    check(not output.exists() and not output.resolve().is_relative_to(source.resolve().parent),
          'Use a fresh output directory outside the client')
    data = source.read_bytes()
    check(digest(data) == C6, 'Expected the C6 visual archive')
    env = restore.pvf.Client100Envelope(sidecar.read_bytes(), profile)
    original = restore.pvf.Archive(data, env)
    changes = animation(original)
    result = restore.assemble(original, changes, env, original.names)
    candidate = restore.pvf.Archive(result, env)
    restore.verify(original, candidate, changes, original.names)
    check(entry(candidate, 620620, BODY) == changes[620620], 'Main animation readback')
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
