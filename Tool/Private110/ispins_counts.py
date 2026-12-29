"""本服四小龙副本提示和队伍头像用两次周奖励。只生成新文件，可按原字节还原。"""
from argparse import ArgumentParser
from hashlib import sha256
from pathlib import Path
from struct import unpack_from


BASE = 'b243a6fd8b49d3a05cd61e49c9274e00a015b3af330e8304fb22d15565bcbb5f'
EDITS = (
    # 副本提示四行，各有独立的减法起点和格式化分母。
    *((rva, 'bb01000000', 'bb02000000') for rva in (0x11D6B0D, 0x11D6BF7, 0x11D6CDB, 0x11D6DB7)),
    *((rva, '41b901000000', '41b902000000') for rva in (0x11D6B1E, 0x11D6C08, 0x11D6CEC, 0x11D6DC8)),
    # 头像四行共用 r12d。最后一行格式化完成后恢复 1，保留后续临时对象清理标志。
    (0x11D6181, '41bc01000000', '41bc02000000'),
    (0x11D63B8, '0f1f840000000000', '41bc010000006690'),
)


def render(data, rollback=False):
    return render_version(data, rollback, BASE, EDITS)


def render_version(data, rollback, baseline, edits):
    if not rollback and sha256(data).hexdigest() != baseline:
        raise ValueError('客户端基线不匹配')
    result = bytearray(data)
    pe = unpack_from('<I', data, 0x3c)[0]
    sections = pe + 24 + unpack_from('<H', data, pe + 20)[0]
    if data[pe:pe+6] != b'PE\0\0\x64\x86' or data[sections:sections+6] != b'.text\0':
        raise ValueError('客户端代码段不匹配')
    start, size, offset = unpack_from('<III', data, sections + 12)
    for rva, before, after in edits:
        old, new = bytes.fromhex(before), bytes.fromhex(after)
        if rollback:
            old, new = new, old
        pos = offset + rva - start
        if not (0 <= rva-start <= size-len(old) and len(old) == len(new) and result[pos:pos+len(old)] == old):
            raise ValueError(f'军团计数位置不匹配 {rva:#x}')
        result[pos:pos+len(old)] = new
    if rollback and sha256(result).hexdigest() != baseline:
        raise ValueError('回滚后摘要不匹配')
    return result


def build(description, renderer):
    parser = ArgumentParser(description=description)
    parser.add_argument('--source', type=Path, required=True)
    parser.add_argument('--out', type=Path, required=True)
    parser.add_argument('--rollback', action='store_true')
    args = parser.parse_args()
    original = args.source.read_bytes()
    output = renderer(original, args.rollback)
    if renderer(output, not args.rollback) != original:
        raise ValueError('双向校验失败')
    with args.out.open('xb') as target:
        target.write(output)
    if args.out.read_bytes() != output:
        raise ValueError('写后校验失败')
    print(sha256(output).hexdigest())


if __name__ == '__main__':
    build(__doc__, render)
