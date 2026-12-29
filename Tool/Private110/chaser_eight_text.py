"""Build C8.1 tooltips or C8.2 ordinary Chaser MP resources from the matching previous version."""
import argparse
from pathlib import Path

from chaser_eight import FUSION, TEXT, TOKEN, check, delta, digest, entry, restore


SOURCES = {
    '009a5e5b075667152b4aeee8f0f8a523e2954dbffa36f917602060d34c8c5de7',
    '6dc9d24249f9037af460a1828dbabb5243376c7d951ceb991faa15aafdd77036',
}
CHINESE = (3812309, 'string/skill.chn.str')
TOOLTIPS = {
    '6afcc8d929c48bd5deb1bbeea47f6d79b570258e30ef3cfce339df3310d3a46f',
    'db8a22ada772796fcbd696fe519b3aea741e9ae519efa7c129a01eb0e89ee54a',
}
LABELS = {
    'fusionchaser_name': TEXT['[name]'],
    'fusionchaser_basic_explain': TEXT['[basic explain]'],
    'fusionchaser_explain': TEXT['[explain]'],
    'fusionchaser_caption': '命中敌人后，消耗自身炫纹发射一颗超级炫纹。',
    'fusionchaser_special_option': r'- 无需蓄力，使用最近一次有效命中的目标\n- 最多融合9颗，少于2颗时尝试补足',
    'fusionchaser_level_property': r'超级炫纹基础攻击力（2颗） <int>%%\n第3颗起每颗额外增加5%%，最多增加35%%',
}


def edits(a):
    # The localization file is UTF-16 text, not a tokenized type-1 entry.
    filename, directory, *_ = a.row(CHINESE[0])
    check((a.string(directory) + '/' + a.string(filename)).lower() == CHINESE[1], 'Localization path')
    raw = a.raw(CHINESE[0])
    check(digest(raw) == '6b9dc137ed44baf282ff16263fa36c5f4f3dcde207f93f85f2bac235cec007b9',
          'Unexpected Chinese string table')
    lines = raw.decode('utf-16le').split('\r\n')
    for key, text in LABELS.items():
        matches = [i for i, line in enumerate(lines) if line.startswith(key + '>')]
        check(len(matches) == 1, 'Expected one definition of ' + key)
        lines[matches[0]] = key + '>' + text
    skill = list(TOKEN.iter_unpack(entry(a, *FUSION[:2])))
    for idx, key in ((1105, 'caption'), (1107, 'special_option'), (1119, 'level_property')):
        check(skill[idx][0] == 8 and a.string(skill[idx][1]) == '<12::fusionchaser_' + key + '>',
              'Unexpected localized field')
    one = (2, 1065353216)
    check(skill[1120:1129] == [(0, -1), (0, 0), one, (0, -1), (0, 4), one, (0, 4), (0, 4), one]
          and a.string(skill[1129][1]) == '[/level property]', 'Unexpected field bindings')
    # Remove only the old rotation and explosion-radius placeholders, never the level data.
    del skill[1123:1129]
    return {CHINESE[0]: '\r\n'.join(lines).encode('utf-16le'),
            FUSION[0]: b''.join(TOKEN.pack(*pair) for pair in skill)}


def ordinary_mp(a):
    raw = entry(a, 3551032, 'skill/mage/chaser.skl')
    check(digest(raw) == 'a621be39f3a7b769e86eca8169385e29510912d238b74e4c2505f04e068474e5',
          'Expected C8.1 active Chaser data')
    t = list(TOKEN.iter_unpack(raw))
    launch = list(TOKEN.iter_unpack(entry(a, 3551041, 'skill/mage/chaserlaunch.skl')))
    check(t[25][0] == 6 and a.string(t[25][1]) == '[active]' and
          t[40] == launch[25] and a.string(t[40][1]) == '[consume MP]' and
          t[41:43] == [(0, 12), (0, 140)] and launch[26:28] == [(0, 0), (0, 0)],
          'Ordinary Chaser MP fields do not match')
    t[41:43] = launch[26:28]
    return {3551032: b''.join(TOKEN.pack(*pair) for pair in t)}


def build(source, sidecar, profile, output, mana=False):
    check(not output.exists() and not output.resolve().is_relative_to(source.resolve().parent),
          'Choose a fresh directory outside the client')
    data = source.read_bytes()
    check(digest(data) in (TOOLTIPS if mana else SOURCES), 'Unexpected source PVF version')
    env = restore.pvf.Client100Envelope(sidecar.read_bytes(), profile)
    a = restore.pvf.Archive(data, env)
    changes = ordinary_mp(a) if mana else edits(a)
    result = restore.assemble(a, changes, env, a.names)
    b = restore.pvf.Archive(result, env)
    restore.verify(a, b, changes, a.names)
    for i in (620620, 404743, 3551032, 3551033, 3551041, FUSION[0], CHINESE[0]):
        if i not in changes:
            check(a.raw(i) == b.raw(i), 'Unexpected change outside selected records')
    if mana:
        before, after = (list(TOKEN.iter_unpack(v.raw(3551032))) for v in (a, b))
        check([i for i, (x, y) in enumerate(zip(before, after, strict=True)) if x != y] == [41, 42]
              and after[41:43] == [(0, 0), (0, 0)], 'Unexpected MP readback')
    patch = delta(data, result)
    output.mkdir(parents=True, exist_ok=False)
    (output / 'Script.pvf').write_bytes(result)
    (output / ('mana.delta' if mana else 'tooltip.delta')).write_bytes(patch)
    print(digest(data), digest(result), len(result), len(patch))


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--mana', action='store_true', help='C8.1 tooltips to C8.2 ordinary MP test')
    for name in ('source', 'sidecar', 'profile', 'output'):
        parser.add_argument('--' + name, type=Path, required=True)
    build(**vars(parser.parse_args()))
