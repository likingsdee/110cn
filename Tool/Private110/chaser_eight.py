"""Optional matching C8 test resources. Run separately on each C7 visual baseline."""
import argparse
from pathlib import Path

from precencia_body import TOKEN, check, delta, digest, entry, restore
from precencia_shadow import C6


C7 = '78d20c5a0d196180c60600c78115064f97aa3d83274ae6d2693586c3f65e0788'
FUSION = (3551125, 'skill/mage/fusionchaser.skl',
          'ce0da5bf53458fbd04323226c198b0a2d27db3ebabe1bf1ce3b95c79d61a69aa')
LAUNCH = (3551041, 'skill/mage/chaserlaunch.skl',
          '7324fe238ffdd35c1da00186d03f280118e25f591fb4cd5b1754568928c33ab0')
CHASER = (3551032, 'skill/mage/chaser.skl',
          'a0b6af92466daded8edd46bc29e5c7ef4aabd03bb0b2a2d3fc25f4eeac6b8083')
TEXT = {
    '[name]': '超级炫纹',
    '[explain]': '命中敌人后按技能键立即发射。融合自身最多9颗炫纹，不足2颗时尝试补足。超过2颗时，每多融合1颗，攻击力增加5%。',
    '[basic explain]': '命中敌人后，融合炫纹并向目标发射一颗超级炫纹。',
}


def edit(a, identity):
    i, path, expected = identity
    raw = entry(a, i, path)
    check(digest(raw) == expected, 'Unexpected source ' + path)
    t = list(TOKEN.iter_unpack(raw))
    tags = {j: a.string(v) for j, (k, v) in enumerate(t) if k == 3}
    if identity == CHASER:
        # Keep learned ranks and the passive data layout for old saves. Only expose a hotkey.
        check(tags[24] == '[type]' and a.string(t[25][1]) == '[passive]', 'Unexpected 320 layout')
        active = list(TOKEN.iter_unpack(a.raw(LAUNCH[0])))[10]
        check(active[0] == 6 and a.string(active[1]) == '[active]', 'Missing active type')
        t[25] = active
    elif identity == LAUNCH:
        check([tags[j] for j in (36, 37, 48, 49, 57)] ==
              ['[dungeon]', '[cool time]', '[/dungeon]', '[pvp]', '[cool time]']
              and t[38:40] == [(0, 250)] * 2 and t[58:60] == [(0, 1000)] * 2, 'Cooldown layout')
        t[38:40] = [(0, 500)] * 2
    else:
        check(identity == FUSION and tags[1097] == '[/pvp]', 'Unexpected fusion layout')
        for j, (tag, value) in enumerate(TEXT.items()):
            pos = 1098 + 2 * j
            check(tags[pos] == tag and t[pos+1][0] == 8, 'Unexpected skill text')
            t[pos+1] = (6, a.append_string(value))
    return b''.join(TOKEN.pack(*item) for item in t)


def build(source, sidecar, profile, output):
    check(not output.exists() and not output.resolve().is_relative_to(source.resolve().parent),
          'Choose a fresh directory outside the client')
    data = source.read_bytes()
    check(digest(data) in (C6, C7), 'Expected a C7 test resource')
    env = restore.pvf.Client100Envelope(sidecar.read_bytes(), profile)
    a = restore.pvf.Archive(data, env)
    changes = {spec[0]: edit(a, spec) for spec in (CHASER, LAUNCH, FUSION)}
    names = restore.encoded_names(a)
    result = restore.assemble(a, changes, env, names)
    b = restore.pvf.Archive(result, env)
    restore.verify(a, b, changes, names)
    for i, path, _ in (CHASER, LAUNCH, FUSION):
        check(entry(b, i, path) == changes[i], 'Skill readback failed')
    tokens = list(TOKEN.iter_unpack(b.raw(FUSION[0])))
    check([b.string(tokens[i][1]) for i in (1099, 1101, 1103)] == list(TEXT.values()), 'Text readback')
    patch = delta(data, result)
    output.mkdir(parents=True, exist_ok=False)
    (output / 'Script.pvf').write_bytes(result)
    (output / 'chaser.delta').write_bytes(patch)
    print(digest(data), digest(result), len(result), len(patch))


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ('source', 'sidecar', 'profile', 'output'):
        parser.add_argument('--' + name, type=Path, required=True)
    build(**vars(parser.parse_args()))
