"""406, 0D0DF6E9 + Stage client. No new code section or new skill ID.

The 110 client has different owners for its two primary slash paths. Keep
their input, attack, cleanup, animation and damage calls intact. Both of the
additional hit callbacks have a built-in path for 'no supplemental effect'.
"""
from decimal import Decimal
from pathlib import Path
import re
import struct

import battle_review_slash as review
from battle_ten import check, digest

LAB = Path(__file__).resolve().parents[3] / 'Lab'
REF = LAB / 'BattleMage-Native362' / 'reference362'
SKILL = 'skill/mage/avatarfinish.skl'
CHAR = 'character/mage/magecustomdata.chr'
DIRECT, OBJECT = 0x1650620, 0x1650BC0
SET_OBJECT, ENTER = 0x1651180, 0x1651850
# RVA, original, replacement. The displacement bytes and destinations remain
# the same. Use the existing epilogues to avoid touching the unwind contracts.
PATCHES = (
    (0x16506DC, bytes.fromhex('0f85 cc030000'), bytes.fromhex('90e9 cc030000')),
    (0x1650C49, bytes.fromhex('7542'), bytes.fromhex('eb42')),
)
# The original code identity checks cover the registration, constructor,
# callbacks, state switch, coefficient selection and attack owner setup.
SPAN = (
    (0x4F94FF6, 0x4F9504D, '942295dca8b5b7bdb1898dfd5923c269a65711c2ab8dfd4ed27901a551369385'),
    (0x164F9B0, 0x164F9DD, '2e70ce39824e9e7e32b4cc96c73df92db0b204f96ecc5bc0a05388d73c033cc1'),
    (DIRECT, 0x1650AEA, '9ec2b25e9a38a85e77e52300260c6b620628d0cbc98e3852939ddc73eb6aff74'),
    (OBJECT, 0x165111E, '90b4d27b77dbe348d8bf17c5c791055e5f9fba3b4651406b4d59b46601fe56f0'),
    (SET_OBJECT, 0x1651320, '828fd503159c3b01dd401e884e52060856fca70c267959d4b7183c3c4bc4f10e'),
    (ENTER, 0x1651F68, 'e65045d6b26236c84e1dc80e7615cd43ecf8f0798738fc092fedaf33bc2445ab'),
)


def _exe_identity(image, patched):
    for offset, method in ((0x30, OBJECT), (0x3F8, DIRECT), (0x10, SET_OBJECT), (0x168, ENTER)):
        check(struct.unpack_from('<Q', image, 0x78EC8A0 + offset)[0] == 0x140000000 + method,
              '406 callback mismatch at vtable+' + hex(offset))
    for start, end, expected in SPAN:
        code = bytearray(image[start:end])
        for rva, old, new in PATCHES:
            if start <= rva < end:
                off = rva - start
                check(code[off:off + len(old)] == (new if patched else old), '406 branch ' + hex(rva))
                code[off:off + len(old)] = old
        check(digest(code) == expected, '406 code changed at ' + hex(start))


def exe_changes(image: bytes):
    _exe_identity(image, False)
    return list(PATCHES)


def verify_exe(image: bytes):
    _exe_identity(image, True)


def _symbols(text):
    # The two export tools format float tokens differently (e.g. 5.0 vs 5).
    return [Decimal(t) if re.fullmatch(r'-?\d+(\.\d+)?', t) else t for t in text.split()]


def _native(a):
    # Reuse the earlier validated 110 token encoder and locale. Require its
    # relevant source values and *all* 70 live ranks to match the 362 export.
    def read(name):
        return (REF / (name + '.txt')).read_text(encoding='utf-8-sig')

    slots = read(CHAR).split('[etc attack info]')[1].split('[/etc attack info]')[0].split()
    check(slots[41] == '`AttackInfo/AvatarFinish.atk`' and
          not any('avatarfinishexp' in item.lower() for item in slots), '362 slash registration')
    check(_symbols(read(review.MAIN)) == _symbols(review.source(review.MAIN, review.LATE_ATK)),
          '362 slash attack')
    skill = read(SKILL)
    tool = review.source(SKILL, review.LATE_SKILL)
    check(_symbols(skill[skill.index(review.TOOL):]) == _symbols(tool[tool.index(review.TOOL):]),
          '362 slash statistics')
    levels = list(map(int, skill.split('[level info]')[1].split('[/level info]')[0].split()))
    ranks = review.ranks(a)
    check(len(ranks) == 70 and levels == [2] + [v for pair in ranks for v in pair],
          '362 slash ranks')
    return ranks


def changes(a):
    _native(a)
    return review.changes(a)


def labels(a):
    return review.labels(a)


def verify(a, b, folder):
    ranks = _native(b)
    review.verify(a, b, folder)
    # Replace the former PVF-only report. The 362 passive object still has
    # legacy attack data and is not the active 362 slash. The 110 animation
    # uses it, therefore **both** 110 owners must inherit the active 362 data.
    report = [
        '# 一骑当千碎霸（406）',
        '',
        '34.3.6.2 的 182 状态用攻击槽 41，取等级表第 1 列。'
        '两种动作共用这一份斩击。核对点为 0x1E76381、0x1E763BD。',
        '',
        '旧端 189 状态保留角色攻击槽 55 和独立对象 25731（0x6483）。'
        '两条路径均采用新版主斩击的普通击倒、横推 180、浮空 350 和命中音。'
        '保留独立对象 5 个、角色 10 个原判定框。旧爆炸槽 100 原位关闭对敌攻击和武器伤害。',
        '',
        '配套客户端在原有退出分支结束两条命中追加处理。'
        '角色直击不再挂接 0x181、0x8F，对象命中不再挂接 0x93 或调用伤痕系数。'
        '原斩击的两处系数读取分别位于 0x1651E9B、0x1651224。',
        '',
        '0D0DF6E9 已有全额斩击。以下 70 行逐项对照 34.3.6.2，无二次加成。'
        '表中为资源系数。离线回放只覆盖客户端分支，实战伤害、免抓取目标和联机表现仍需进图验证。',
        '',
        '| 等级 | 斩击 | 伤痕爆炸 |',
        '|---:|---:|---:|',
        *(f'| {i} | {x} | {y} |' for i, (x, y) in enumerate(ranks, 1)),
    ]
    (Path(folder) / '一骑当千碎霸核验.md').write_text('\n'.join(report) + '\n', encoding='utf-8-sig')
