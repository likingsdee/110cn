"""仅生成本服 2019 HUD 个人传送候选包，不覆盖现有资源。"""
import argparse
from hashlib import sha256
import json
from pathlib import Path
import re
import xml.etree.ElementTree as ET

from build import check, restore

SOURCE = 'c3aa6b45094a59c1415698c2421674a9a67f3201c3b6ed9fc4bab2201ad5461e'
WEAPONS = '1ea13b950f91f9e5df4a295e56cdf8955412176907605639606ac06e7b11c0b5'
ROOT = 'ui/hud/2019stylehud/2019stylemainhud.xui'
CENTER = ROOT.replace('.xui', '_center.xui')
DONOR = 'ui/hud/hud2.xui'
EFFECT = 'ui/event/chn_event_2019/190122_privilege/animation/privilege_teleport_effect.ani'
ICON = 'STR:privilege_teleport_icon'
FX = 'STR:privilege_teleport_effect'
AURA = 'STR:aura_gauge_lineardodge'


def control(xml, name):
    nodes = ET.fromstring(xml.rstrip('\0')).findall(f".//*[@ID='{name}']")
    check(len(nodes) == 1, f'Expected one control {name}')
    return nodes[0]


def add_controls(center, donor):
    check(ICON not in center and FX not in center, 'Existing teleport controls')
    check(control(center, AURA).get('Pos') == 'VECTOR:30, -16', 'Unexpected aura position')
    check(control(donor, ICON).get('IsVisible') == 'BOOL:false', 'Unexpected icon visibility')
    effect = control(donor, FX)
    check(effect.get('AnimationPath', '').lower() == 'str:' + EFFECT
          and effect.get('IsEnable') == 'BOOL:false', 'Unexpected teleport effect')
    # Keep the original 50 px vertical offset from the aura and the 3,4 effect offset.
    # The new aura slot is 15 px wide. Center the 32 px icon above it.
    anchor, = [s for s in center.split('\n') if AURA in s]
    lines = [anchor]
    for name, pos in ((ICON, '22, -66'), (FX, '25, -62')):
        line, = [s.strip() for s in donor.splitlines() if name in s]
        lines.append(' ' * (len(anchor) - len(anchor.lstrip())) +
                     re.sub(r' Pos="VECTOR:[^"]+"', f' Pos="VECTOR:{pos}"', line) + anchor[len(anchor.rstrip()):])
    changed = center.replace(anchor, '\n'.join(lines))
    for name, pos in ((ICON, '22, -66'), (FX, '25, -62')):
        expected = control(donor, name)
        expected.set('Pos', 'VECTOR:' + pos)
        node = control(changed, name)
        check(node.tag == expected.tag and node.attrib == expected.attrib, 'Unexpected HUD change')
    return changed


def align_controls(center, donor):
    # Measured HUD centers at native scale: icon (43,39), ring (48,45), aura (51,89).
    # The 32/44 px virtual rectangles have different artwork origins.
    expected = add_controls('\n'.join(row for row in center.split('\n')
                                     if ICON not in row and FX not in row), donor)
    check(center == expected, 'Unexpected previous teleport layout')
    for name, pos in ((ICON, '30, -66'), (FX, '28, -68')):
        line, = [row for row in center.splitlines() if name in row]
        updated = re.sub(r' Pos="VECTOR:[^"]+"', f' Pos="VECTOR:{pos}"', line)
        center = center.replace(line, updated)
        original = control(donor, name)
        original.set('Pos', 'VECTOR:' + pos)
        check(control(center, name).attrib == original.attrib, 'Unexpected control change')
    return center


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for arg in ('source', 'key', 'profile', 'out'):
        parser.add_argument('--' + arg, type=Path, required=True)
    args = parser.parse_args()
    data = args.source.read_bytes()
    source = sha256(data).hexdigest()
    check(source in (SOURCE, WEAPONS), 'Unexpected source PVF')
    env = restore.pvf.Client100Envelope(args.key.read_bytes(), args.profile)
    archive = restore.pvf.Archive(data, env)
    files = archive.find_targets({k: k for k in (ROOT, CENTER, DONOR, EFFECT)})

    def xml(k):
        return archive.raw(files[k]).decode('utf-16le')

    check(control(xml(ROOT), 'STR:center').get('UIPath', '').lower() == 'str:' + CENTER,
          'Unexpected center layout')
    check(archive.raw(files[EFFECT]), 'Missing animation')
    transform = align_controls if source == WEAPONS else add_controls
    changes = {files[CENTER]: transform(xml(CENTER), xml(DONOR)).encode('utf-16le')}
    image = restore.assemble(archive, changes, env, archive.names)
    restore.verify(archive, restore.pvf.Archive(image, env), changes, archive.names)
    info = dict(before=source, after=sha256(image).hexdigest(), changed=[CENTER])
    args.out.mkdir(parents=True, exist_ok=False)
    (args.out / 'Script.pvf').write_bytes(image)
    (args.out / 'hud.json').write_text(json.dumps(info, indent=2), encoding='utf-8')
    print(json.dumps(info))


if __name__ == '__main__':
    main()
