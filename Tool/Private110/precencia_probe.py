"""从本服原包构建互斥的 397 实验包，分别验证攻击状态和指定技能。"""
import argparse
import json
from pathlib import Path
import struct

from battlemage import BASE, check, digest, restore


FORM = (3551215, 'skill/mage/precencia.skl',
        '98523ca139c1a3a2403db7fd09e674b46926e761acef5483fef9e4703012e2f7')
REFERENCE = (3551112, 'skill/mage/exticion.skl',
             '17102045d31865ebb4fb7c1ab09c60a5f71c2d4f99187c5094eb0a06d5aacde5')
SKILL_REFERENCE = (3551842, 'skill/swordman/flowmindone.skl',
                   'd8639348a9fa9d688abf01d8037f3fcc637f52012eea40c6f11ab7243ddd1df8')
DURING = (112, 321)
TOKEN = struct.Struct('<Bi')


def token_list(raw, resolve, label):
    check(len(raw) % TOKEN.size == 0, 'Invalid token length')
    tokens = list(TOKEN.iter_unpack(raw))
    tags = [(i, resolve(key).lower()) for i, (kind, key) in enumerate(tokens) if kind == 3]
    pair = [f'[{label}]', f'[/{label}]']
    bounds = [(i, t) for i, t in tags if t in pair]
    if not bounds:
        return None
    check([t for _, t in bounds] == pair, f'Expected a single {label} list')
    start, end = bounds[0][0], bounds[1][0]
    return start * TOKEN.size, end * TOKEN.size, tokens[start+1:end]


def states(raw, resolve):
    table = token_list(raw, resolve, 'executable states')
    check(table is not None, 'Missing state list')
    _, end, values = table
    check(all(kind == 6 for kind, _ in values), 'Unexpected state token')
    return end, [resolve(k).lower() for _, k in values]


def insert_attack(raw, reference, resolve):
    check(token_list(raw, resolve, 'executable skills') is None, 'Unexpected skill list')
    offset, old = states(raw, resolve)
    end, sample = states(reference, resolve)
    check(old == ['[stand]', '[dash]'], '397: unexpected states or already applied')
    check(sample == old + ['[attack]'], '398: incompatible reference states')
    token = reference[end - TOKEN.size:end]
    result = raw[:offset] + token + raw[offset:]
    check(states(result, resolve)[1] == sample, 'State readback failed')
    return result, offset


def insert_skills(raw, reference, resolve):
    label = 'executable skills'
    check(token_list(raw, resolve, label) is None, '397: skill list already present')
    end, old = states(raw, resolve)
    ref_end, sample = states(reference, resolve)
    check(old == sample == ['[stand]', '[dash]'], 'Unexpected form or reference states')
    table = token_list(reference, resolve, label)
    check(table is not None, 'Missing reference skill list')
    start, stop, values = table
    check(start == ref_end + TOKEN.size and values == [(0, 105)], 'Unexpected reference layout')
    offset = end + TOKEN.size
    numbers = [(0, skill) for skill in DURING]
    block = (reference[start:start+TOKEN.size] + b''.join(TOKEN.pack(*v) for v in numbers)
             + reference[stop:stop+TOKEN.size])
    result = raw[:offset] + block + raw[offset:]
    check(token_list(result, resolve, label) == (offset, offset+len(block)-TOKEN.size, numbers)
          and states(result, resolve) == (end, old), 'Skill readback failed')
    return result, offset


def read_checked(archive, identity):
    index, expected_path, expected_hash = identity
    filename, directory, *_, kind = archive.row(index)
    path = (archive.string(directory) + '/' + archive.string(filename)).replace('\\', '/').lower()
    check(kind == 1 and path == expected_path, f'Unexpected entry for {expected_path}')
    raw = archive.raw(index)
    check(digest(raw) == expected_hash, f'Source changed: {path}')
    return raw


def build_probe(source, profile, output, *, during_skills=False):
    check(not output.exists(), 'Use a new output directory')
    check(not output.resolve().is_relative_to(source.resolve().parent), 'Use a separate directory')
    original = source.read_bytes()
    check(digest(original) == BASE, 'Expected the unmodified baseline')
    env = restore.pvf.Client100Envelope(source.with_name('sk.dat').read_bytes(), profile)
    archive = restore.pvf.Archive(original, env)
    del original
    raw = read_checked(archive, FORM)
    ref = read_checked(archive, SKILL_REFERENCE if during_skills else REFERENCE)
    insert = insert_skills if during_skills else insert_attack
    updated, offset = insert(raw, ref, archive.string)
    changes = {FORM[0]: updated}
    image = restore.assemble(archive, changes, env, archive.names)
    restore.verify(archive, restore.pvf.Archive(image, env), changes, archive.names)
    receipt = dict(base=BASE, sha256=digest(image), skill=397, path=FORM[1],
                   before=FORM[2], after=digest(updated), offset=offset,
                   insertedBytes=len(updated)-len(raw), state=None if during_skills else '[attack]',
                   skills=DURING if during_skills else [],
                   scope='shared section, PvE/PvP behavior untested', client='NOT_RUN')
    output.mkdir(parents=True, exist_ok=False)
    dest = output / 'Script.pvf'
    with dest.open('xb') as f:
        f.write(image)
    check(restore.pvf.file_sha256(dest).lower() == receipt['sha256'], 'Output checksum mismatch')
    (output / 'receipt.json').write_text(json.dumps(receipt, indent=2), encoding='utf-8')
    print('397 probe:', receipt['sha256'])


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ('source', 'profile', 'output'):
        parser.add_argument('--' + name, type=Path, required=True)
    parser.add_argument('--during-skills', action='store_true', help='仅加 112 和 321 的技能表')
    build_probe(**vars(parser.parse_args()))
