"""在独立目录生成军团选择页资源，只改两个 XUI 的原生控件。"""
import argparse
from functools import lru_cache
import hashlib
import json
from pathlib import Path
import re
import xml.etree.ElementTree as ET

from build import restore
from wardrobe import files, require

BASES = {
    '6509076d60bebe837d431f71157056e8ee1e13b518384b89d58ba74be401b128': 'raid-storm',
    '642afdec090842384a1ed9309984730eaf4c597f88bb17edf417896c5816d5d2': 'solo-range',
}
CELL = 'ui/channel/legionslotcell.xui'
DETAIL = 'ui/channel/legionslot.xui'
# 保留原生控件 ID、层次、字号、颜色和鼠标行为。stringLenth 是原版字段名。
LAYOUT = {
    CELL: {
        'weeklyCountValue': dict(string='STR:'),
        'weeklyCountValueTxt': dict(Pos='VECTOR:69, 55', Size='VECTOR:121, 28',
                                    string='STR:', stringLenth='NUM:121', lineNum='NUM:2',
                                    lineGap='NUM:2', isSortToEachLine='BOOL:true'),
    },
    DETAIL: {
        'arrow': dict(Pos='VECTOR:234, 306'),
        'infoExplainTxt': dict(Pos='VECTOR:212, 314'),
        'enterFame': dict(Pos='VECTOR:294, 365'),
        'enterFameValue': dict(Pos='VECTOR:346, 365'),
        'playCountValue': dict(Pos='VECTOR:405, 365', Size='VECTOR:130, 11',
                               string='STR:', stringLenth='NUM:130'),
        'playCount': dict(Pos='VECTOR:210, 380', Size='VECTOR:376, 12', string='STR:',
                          stringLenth='NUM:376', sortType='NUM:1'),
    },
}


def update_layout(raw, path):
    original = raw.decode('utf-16-le')
    text = original.rstrip('\0')
    suffix = original[len(text):]
    expected = ET.fromstring(text)
    for name, attrs in LAYOUT[path].items():
        tag = 'CNUIControlImage' if name == 'arrow' else 'CNUIControlText'
        nodes = expected.findall(f'.//{tag}[@ID="STR:{name}"]')
        require(len(nodes) == 1, (path, name))
        nodes[0].attrib.update(attrs)
        match = re.search(rf'<{tag}\b[^<>]*\bID="STR:{name}"[^<>]*/>', text)
        require(match is not None, name)
        control = match.group()
        for key, value in attrs.items():
            attr = f'{key}="{value}"'
            control, n = re.subn(rf'\b{key}="[^"]*"', attr, control)
            if not n:
                control = control[:-2] + attr + ' />'
        text = text[:match.start()] + control + text[match.end():]
    require(ET.tostring(ET.fromstring(text)) == ET.tostring(expected), path)
    return (text + suffix).encode('utf-16-le')


def build(args):
    require(not args.out.exists() and args.source.resolve().parent not in args.out.resolve().parents,
            '需在输入目录外指定全新输出目录')
    src = args.source.read_bytes()
    digest = hashlib.sha256(src).hexdigest()
    require(digest in BASES, '未验证的 PVF 版本')
    env = restore.pvf.Client100Envelope(args.key.read_bytes(), args.profile)
    a = restore.pvf.Archive(src, env)
    del src
    a.string = lru_cache(110000)(a.string)
    paths = files(a, {'ui'})
    changes = {paths[path]: update_layout(a.raw(paths[path]), path) for path in LAYOUT}
    require(len(changes) == 2 and all(a.raw(i) != raw for i, raw in changes.items()), '控件未更新')
    image = restore.assemble(a, changes, env, a.names)
    b = restore.pvf.Archive(image, env)
    b.string = lru_cache(110000)(b.string)
    restore.verify(a, b, changes, a.names)
    require(all(b.raw(i) == raw for i, raw in changes.items()), 'XUI 回读不一致')
    report = dict(base=BASES[digest], sourceSHA256=digest, sha256=hashlib.sha256(image).hexdigest(),
                  controls={path: list(ids) for path, ids in LAYOUT.items()})
    args.out.mkdir(parents=True, exist_ok=False)
    (args.out / 'Script.pvf').write_bytes(image)
    (args.out / 'report.json').write_text(json.dumps(report, indent=2) + '\n', encoding='utf-8')
    print('verified', report['base'], report['sha256'])


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    for option in ('source', 'key', 'profile', 'out'):
        parser.add_argument('--' + option, type=Path, required=True)
    build(parser.parse_args())
