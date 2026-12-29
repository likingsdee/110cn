"""为单刷状态 44991 独立说明，保留正式版武器和原版范围词条。"""
import argparse
from functools import lru_cache
import hashlib
import json
from pathlib import Path
import struct

from build import restore
from solo_range import LIST, SOLO, TEMPLATE
import wardrobe as w
from wardrobe import require

SOURCE = '26da39d92b162a76b64d23977dd281d098c37c10f5ef6329c2974c6e893c9113'
SLOT = 'appendage/equipment/skill_data_up/sample_skill_data_up.apd'
STRINGS = 'string/equipment.chn.str'
LABEL = '孤勇者的祈愿'
TEXT = {
    'buff etc str': ('private110_prayer_full',
                     LABEL + r'\n辅助职业单人挑战地下城时生效。'
                     r'\n技能攻击力 +50%%\n1~100级技能范围 +15%% (觉醒技能除外)'
                     r'\n命中敌人时触发冰冻吐息 (冷却时间 2秒)'),
    'buff detail str': ('private110_prayer_short',
                        LABEL + r' (单人)\n技能攻击力 +50%%'
                        r'\n1~100级技能范围 +15%% (觉醒技能除外)\n命中触发冰冻吐息 (冷却时间 2秒)'),
}


def replace_description(a, paths):
    # 复用未注册的同类型样例槽，不能直接修改 4110，其他装备仍依赖原版说明。
    idx, slot, strings = (paths[path] for path in (LIST, SLOT, STRINGS))
    ids = w.id_map(a, idx)
    require(len(ids) * 10 == len(a.raw(idx)) and ids[SOLO] == ids[TEMPLATE]
            and SLOT not in ids.values() and a.row(slot)[5] == 1
            and w.field(w.values(a, slot), 'type') == 'skill data up', '独立状态槽冲突')
    base = paths[ids[TEMPLATE]]
    seq = w.values(a, base)
    require(w.field(seq, 'buff detail str') == '<3::appendage_4114>' and '[buff etc str]' not in seq,
            '范围模板说明变化')
    pos = list(ids).index(SOLO) * 10
    table = bytearray(a.raw(idx))
    require(table[pos:pos+6] == struct.pack('<BiB', 0, SOLO, 6), '状态索引格式变化')
    struct.pack_into('<i', table, pos+6, a.append_string(SLOT))

    raw = a.raw(strings)
    require(raw.endswith(b'\r\x00\n\x00\x00\x00\x00\x00'), '本地化表结尾变化')
    tags, lines = bytearray(), []
    for tag, (key, value) in TEXT.items():
        require(key.encode('utf-16-le') not in raw, '本地化键冲突')
        tags.extend(struct.pack('<BiBi', 3, a.append_string(f'[{tag}]'), 8, a.append_string(f'<3::{key}>')))
        lines.append(f'{key}>{value}\r\n')
    offset = seq.index('[buff detail str]') * 5
    apd = a.raw(base)
    return {idx: bytes(table), slot: apd[:offset] + bytes(tags) + apd[offset+10:],
            strings: raw[:-4] + ''.join(lines).encode('utf-16-le') + raw[-4:]}


def build(args):
    require(not args.out.exists() and args.source.resolve().parent not in args.out.resolve().parents,
            '请在输入目录外指定全新输出目录')
    src = args.source.read_bytes()
    require(hashlib.sha256(src).hexdigest() == SOURCE, '需要军团选择页版正式 PVF')
    env = restore.pvf.Client100Envelope(args.key.read_bytes(), args.profile)
    a = restore.pvf.Archive(src, env)
    del src
    a.string = lru_cache(110000)(a.string)
    paths = w.files(a, {'list', 'appendage', 'string'})
    changes = replace_description(a, paths)
    names = restore.encoded_names(a)
    image = restore.assemble(a, changes, env, names)
    b = restore.pvf.Archive(image, env)
    b.string = lru_cache(110000)(b.string)
    restore.verify(a, b, changes, names)
    old = w.id_map(a, paths[LIST])
    require(w.id_map(b, paths[LIST]) == {**old, SOLO: SLOT}, '状态表回读不一致')
    seq = w.values(b, paths[SLOT])
    base = w.values(a, paths[old[TEMPLATE]])
    pos = base.index('[buff detail str]')
    require(seq[:pos] + seq[pos+4:] == base[:pos] + base[pos+2:], '范围或续期参数发生变化')
    loc = b.raw(paths[STRINGS]).decode('utf-16-le')
    for tag, (key, value) in TEXT.items():
        require(w.field(seq, tag) == f'<3::{key}>' and loc.count(f'\r\n{key}>{value}\r\n') == 1,
                '独立状态说明回读失败')
    report = dict(sourceSHA256=SOURCE, sha256=hashlib.sha256(image).hexdigest(), appendage=SOLO,
                  name=LABEL, changed=[LIST, SLOT, STRINGS], text=TEXT)
    args.out.mkdir(parents=True, exist_ok=False)
    (args.out / 'Script.pvf').write_bytes(image)
    (args.out / 'report.json').write_text(json.dumps(report, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
    print('verified', LABEL, report['sha256'])


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    for arg in ('source', 'key', 'profile', 'out'):
        parser.add_argument('--' + arg, type=Path, required=True)
    build(parser.parse_args())
