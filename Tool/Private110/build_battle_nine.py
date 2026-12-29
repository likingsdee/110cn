"""Emit a guarded, reversible C9 delta from the offline C8.3 reference."""
import argparse
import hashlib
from pathlib import Path
import re
import subprocess
import tempfile

from build_chaser_eight import ASM

SOURCE = '9b4ca9ca4f914e5302edc571a83ba2e6b295d5872c73f3872db5703d93dd66a5'
CODE = ASM.with_name('battle_nine.asm')
TAIL = (0x7467e60, 0x7468000)
GUARDS = ((0x48520d0, 7), (0x4a221c0, 0x6a), (0x4a3ab82, 0x34),
          (0x4a3ae95, 0x26), (0x4a3af95, 0x2a), (0x4f7e6b4, 0x2f),
          (0x4f8bba5, 0x30), (0x4f8bc4f, 13), (0x4fa6c55, 19),
          (0x4fa75a1, 16), (0x4fb0fa8, 12), (0x4fb1046, 16))


def blocks(image):
    # The raw span and page allocation already cover this tail.
    start, end = TAIL
    if (image[0x2a8:0x2ac] != (start-0x1000).to_bytes(4, 'little') or
            image[0x2ac:0x2b8] != bytes.fromhex('001000000070460700100000') or any(image[start:end])):
        raise ValueError('Unexpected .text layout')
    yield 0x2a8, (end-0x1000).to_bytes(4, 'little')
    ranges = [tuple(int(n, 16) for n in m) for m in re.findall(
        r'^window (0x[\da-f]+), (0x[\da-f]+)$', CODE.read_text(encoding='utf-8'), re.M)]
    if len(ranges) != 22 or ranges[-1] != TAIL:
        raise ValueError('Missing C9 code range')
    with tempfile.TemporaryDirectory() as tmp:
        result = Path(tmp) / 'c9.bin'
        subprocess.run(['nasm', '-f', 'bin', '-o', result, CODE], check=True)
        buf = result.read_bytes()
    last = 0x4f70000
    for lo, hi in ranges:
        if not last <= lo < hi or hi-lo > len(buf) or (hi > 0x4fc0000 and (lo, hi) != TAIL):
            raise ValueError('Invalid C9 range')
        yield lo, buf[:hi-lo]
        last, buf = hi, buf[hi-lo:]
    if buf:
        raise ValueError('Unaccounted output')


def generate(source, output):
    image = bytearray(source.read_bytes())
    if hashlib.sha256(image).hexdigest() != SOURCE:
        raise ValueError('Expected the C8.3 reference copy')
    windows = list(blocks(image))
    lines = ['using System.IO;', 'internal static class BattleNineWindows', '{',
             '    internal static void Apply(Stream stream)', '    {']
    for offset, size in GUARDS:
        expected = image[offset:offset+size].hex()
        lines.append(f'        PrecenciaSeven.Expect(stream, 0x{offset:x}, "{expected}");')
    for offset, data in windows:
        previous = image[offset:offset+len(data)].hex()
        lines.append(f'        PrecenciaTrial.WriteWindow(stream, 0x{offset:x}, "{previous}", "{data.hex()}");')
        image[offset:offset+len(data)] = data
    output.write_text('\n'.join(lines + ['    }', '}', '']), encoding='utf-8')
    print('C9', hashlib.sha256(image).hexdigest(), len(windows), 'windows')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('source', type=Path)
    parser.add_argument('output', type=Path)
    generate(**vars(parser.parse_args()))
