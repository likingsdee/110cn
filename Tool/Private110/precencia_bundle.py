"""Build the isolated C5 resource pair from the exact B archive and a reviewed local motion export."""
import argparse
import json
from pathlib import Path

from battlemage import (AUTO_DIGEST, AUTO_INDEX, AUTO_PATH, BASE, DONOR, LAYOUT, PLAN, check,
                        digest, patch_skill, raise_generation_floor, restore)
from precencia_probe import FORM, TOKEN, states, token_list

B = '135cf9eda14350e6a5f3831912e680e15d0c0295c4be052be5b95be752315504'
EXPORT = 'ffcf94f221fe3b03e01e0c2898c447fbada545a5123bd16040276c8201729215'
SKILLS = (112, 321, 117, 123, 125, 127, 304, 68, 396)
BODY = 'character/mage/animation/precencia_body.ani'
# Source animation and layer, B record and slot, source sheet frame count.
LAYERS = ((742407, '01', 632453, '01', 15), (742408, '02', 632454, '02', 15),
          (742409, '03', 632455, '03', 23), (742410, '05', 632456, '04', 36),
          (742411, '06', 632458, '06', 36))


def expand_casts(raw, resolve):
    table = token_list(raw, resolve, 'executable skills')
    check(table == (85, 100, [(0, 112), (0, 321)]), 'Expected B cast list')
    start, stop, _ = table
    values = [(0, n) for n in SKILLS]
    result = raw[:start + TOKEN.size] + b''.join(TOKEN.pack(*v) for v in values) + raw[stop:]
    check(states(result, resolve) == states(raw, resolve) and
          token_list(result, resolve, 'executable skills')[2] == values, 'Bad cast list')
    return result


def retime(tokens, images, body=False):
    """Use cumulative rounding so repeated short frames stay aligned with both weapon layers."""
    delays = [tokens[j+1][1] for j, (_, _, label) in enumerate(tokens) if label == '[DELAY]']
    total = sum(delays)
    check((len(delays), total) in ((26, 1268), (23, 1272)), 'Unexpected motion time')
    result, timeline = [], []
    elapsed = position = i = 0
    while i < len(tokens):
        kind, value, label = tokens[i]
        if label == '[OFFSET]':
            check(body and tokens[i+1][2] in ('create transform effect', 'cancel enable')
                  and all(k == 0 for k, _, _ in tokens[i+2:i+5]), 'Unexpected motion event')
            i += 5
            continue
        if label == '[PLAY SOUND]':
            check(body, 'Unexpected layer sound')
            if elapsed == delays[0]:
                for name in ('PRECENCIA_CHANGE', 'R_WZ_PRECENCIA_CHANGE'):
                    result.extend([(3, 0, label), (6, 0, name)])
            i += 2
            continue
        if label == '[IMAGE EX]':
            sheet, frame = tokens[i+1][1], tokens[i+2][1]
            check(sheet == -1 or (sheet == 0 and 0 <= frame < images), 'Frame outside IMG')
        result.append((kind, value, label))
        if label == '[DELAY]':
            elapsed += tokens[i+1][1]
            next_pos = round(elapsed * 540 / total)
            check(next_pos > position, 'Collapsed frame')
            result.append((0, next_pos - position, None))
            position = next_pos
            timeline.append(position)
            i += 2
        elif label in ('[IN TIME]', '[STAY TIME]', '[OUT TIME]', '[TIME]'):
            result.append((0, round(tokens[i+1][1] * 540 / total), None))
            i += 2
        else:
            i += 1
    check(position == 540 and len(timeline) == len(delays), 'Timing mismatch')
    return result, timeline


def entry(archive, index, expected):
    filename, directory, *_, kind = archive.row(index)
    path = (archive.string(directory) + '/' + archive.string(filename)).replace('\\', '/').lower()
    check(kind == 1 and path == expected, f'{index}: unexpected path')
    return archive.raw(index)


def motions(archive, data):
    check(digest(data) == EXPORT, 'Motion export has not been reviewed')
    source = json.loads(data)
    before = entry(archive, 620620, BODY)
    links = entry(archive, 404743, BODY + '.als')
    # Keep original ids for known tags and paths. The additional ASCII names are local to this build.
    known = {archive.string(n): n for blob in (before, links)
             for k, n in TOKEN.iter_unpack(blob) if k in (3, 6, 8)}

    def encode(tokens):
        result = bytearray()
        for k, v, name in tokens:
            if name is not None:
                check(k in (3, 6, 8) and name and '?' not in name, 'Unresolved name')
                if name not in known:
                    known[name] = archive.append_string(name)
                v = known[name]
            else:
                check(k in (0, 2), 'Unknown token')
            result.extend(TOKEN.pack(k, v))
        return bytes(result)

    body, timeline = retime(source['730341'], 36, body=True)
    changes = {620620: encode(body)}
    als = source['455835']
    slots = {}
    for export, label, index, slot, count in LAYERS:
        path = f'../Effect/Animation/Precencia/Change/Precencia_Change_{slot}.ani'
        check(path in known, 'Missing original reference')
        entry(archive, index, 'character/mage/' + path[3:].lower())
        layer, times = retime(source[str(export)], count)
        check(count != 36 or times == timeline, 'Weapon layer lost sync')
        changes[index] = encode(layer)
        slots[f'../Effect/Animation/Precencia/PrecenciaTransformBody_{label}.ani'] = path
    references = [s for k, _, s in als if k == 6 and s.endswith('.ani')]
    check(len(references) == 5 and set(references) == set(slots), 'Missing layer')
    changes[404743] = encode((k, v, slots.get(name, name)) for k, v, name in als)
    return changes


def build(source, profile, export, plan, output):
    check(not output.exists() and not output.resolve().is_relative_to(source.resolve().parent),
          'Use a new directory outside the client')
    check(restore.pvf.file_sha256(source).lower() == B, 'Expected the isolated B archive')
    data = plan.read_bytes()
    check(digest(data) == PLAN, 'Unrecognized attack plan')
    reviewed = json.loads(data)
    check(reviewed['base'] == BASE and reviewed['supply'] == DONOR, 'Unexpected snapshots')
    env = restore.pvf.Client100Envelope(source.with_name('sk.dat').read_bytes(), profile)
    a = restore.pvf.Archive(source.read_bytes(), env)
    changes = motions(a, export.read_bytes())
    changes[FORM[0]] = expand_casts(entry(a, FORM[0], FORM[1]), a.string)
    total = 0
    for skill, (idx, _, _) in LAYOUT.items():
        review = reviewed['skills'][str(skill)]
        changes[idx], n = patch_skill(entry(a, idx, review['path']), a.string, skill, review)
        total += n
    auto = entry(a, AUTO_INDEX, AUTO_PATH)
    check(digest(auto) == AUTO_DIGEST, 'Unexpected auto chaser')
    changes[AUTO_INDEX], n = raise_generation_floor(auto, a.string)
    check(total == 2170 and n == 34 and len(changes) == 22, 'Incomplete trial')
    names = restore.encoded_names(a)
    image = restore.assemble(a, changes, env, names)
    after = restore.pvf.Archive(image, env)
    restore.verify(a, after, changes, names)
    receipt = dict(base=B, export=EXPORT, plan=PLAN, sha256=digest(image),
                   casts=SKILLS, attacks=total, generation=n,
                   entries={i: digest(after.raw(i)) for i in changes})
    output.mkdir(parents=True, exist_ok=False)
    with (output / 'Script.pvf').open('xb') as fp:
        fp.write(image)
    check(restore.pvf.file_sha256(output / 'Script.pvf').lower() == receipt['sha256'], 'Write failed')
    (output / 'receipt.json').write_text(json.dumps(receipt, indent=2), encoding='utf-8')
    print(receipt['sha256'])


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    for arg in ('source', 'profile', 'export', 'plan', 'output'):
        parser.add_argument('--' + arg, type=Path, required=True)
    build(**vars(parser.parse_args()))
