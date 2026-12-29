"""Index active Precencia actions and their first-level ALS tracks in C9 or C9M."""
import argparse
import csv
from pathlib import Path
import posixpath

from battle_nine import TOKEN, check, digest, restore

ROOT = 'character/mage/animation/precencia/'
BASE = '078b6b6836be066d2003f3b5d3c1a46179e6a459df4d9db84b82a44c3b949072'
MODEL = 'eb5263aaff52784d6f6f020032bc699fe9b12bc1c1c31cd443e85ba37a1d8c69'
IMAGE = 'c9c092a8cc4236005b58726888446027a01687b562b604c5efde5006d3d8df8f'
SHEETS = {'awakebody_battlemage_0000': 123, 'awakebody_battlemage_0000_glow': 123,
          'awakebody_battlemage_weapon': 123, 'awakebody_battlemage_weapon_glow': 123,
          'awakebody_battlemage_weapon_one': 2, 'newbody': 36,
          'newbody_weapon_normal': 36, 'newbody_weapon_dodge': 36}


def audit(source, sidecar, profile, images, output):
    data = source.read_bytes()
    check(digest(data) in (BASE, MODEL) and digest(images.read_bytes()) == IMAGE, 'Unexpected inputs')
    a = restore.pvf.Archive(data, restore.pvf.Client100Envelope(sidecar.read_bytes(), profile))

    def name(i):
        f, d, *_ = a.row(i)
        return (a.string(d) + '/' + a.string(f)).replace('\\', '/').lower()

    def tokens(i):
        return [a.string(v) if k in (3, 6) and v >= 0 else v for k, v in TOKEN.iter_unpack(a.raw(i))]

    paths = {name(i): i for lo, hi in ((404675, 404744), (620000, 633838)) for i in range(lo, hi)}
    rows, refs, layer_ids = [], set(), set()
    for i in range(620547, 620621):
        path = name(i)
        if '/precencia/effect/' in path:
            continue
        check(path.startswith(ROOT) or i == 620620, 'Wrong master path')
        master = tokens(i)
        links = tokens(paths[path+'.als']) if path+'.als' in paths else []
        layers = [posixpath.normpath(posixpath.join(posixpath.dirname(path), s.lower().replace('\\', '/')))
                  for s in links if isinstance(s, str) and s.lower().endswith('.ani')]
        layer_ids.update(layers)
        check(all(p in paths for p in layers), 'Unresolved layer(s) ' + str(set(layers)-paths.keys()))
        body, used, count, maximum = [], set(), 0, master[master.index('[FRAME MAX]')+1]
        for key in [path]+layers:
            seq = tokens(paths[key])
            if '[IMAGE PATH]' not in seq:
                continue
            start, end = seq.index('[IMAGE PATH]')+1, seq.index('[/IMAGE PATH]')
            sheets = [posixpath.basename(p.lower()).removesuffix('.img') for p in seq[start:end]]
            used.update(s for s in sheets if s in SHEETS)
            for j, token in enumerate(seq):
                if token != '[IMAGE EX]':
                    continue
                slot, frame = seq[j+1:j+3]
                if slot < 0:
                    continue
                check(slot < len(sheets), 'Bad sheet reference ' + key)
                s = sheets[slot]
                if s in SHEETS:
                    check(0 <= frame < SHEETS[s], f'{key} {s} {frame} out of range')
                    refs.add((s, frame))
                    count += 1
                if key == path:
                    body.append(frame)
        delay = sum(master[j+1] for j, t in enumerate(master) if t == '[DELAY]')
        status = ('沿用 C7 起手' if i == 620620 else '新模型站姿试验' if 'newbody' in used else
                  '保留原战斗模型' if 'awakebody_battlemage_0000' in used else '人形过渡')
        rows.append([i, posixpath.basename(path), status, maximum, delay, master.count('[ATTACK BOX]'),
                     master.count('[DAMAGE BOX]'), len(layers), count, ' '.join(map(str, body)),
                     ' / '.join(sorted(used))])
    check(len(rows) == 70, 'Missing actions')
    with output.open('w', encoding='utf-8-sig', newline='') as f:
        writer = csv.writer(f)
        writer.writerow(['记录', '动作', '接入状态', '帧数', '原始延时合计(ms)', '攻击框数', '受击框数',
                         '关联层数', '已校验模型帧引用', '主轨可见帧序号', '涉及模型图层'])
        writer.writerows(rows)
    print('actions', len(rows), 'distinct direct layers', len(layer_ids),
          'checked model frame references', sum(row[8] for row in rows), 'unique', len(refs))


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ('source', 'sidecar', 'profile', 'images', 'output'):
        parser.add_argument('--' + name, type=Path, required=True)
    audit(**vars(parser.parse_args()))
