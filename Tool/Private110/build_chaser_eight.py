"""Emit only guarded C# replacement windows, never a copy of the test executable."""
import argparse
import hashlib
from pathlib import Path
import re
import subprocess
import tempfile


ASM = Path(__file__).resolve().parents[2] / 'Plugins/BattleMage110/chaser_eight.asm'
REFERENCE = '9ac4a648645ed6dae91c68ac21b1fe48d12f14ab9a45ef32b2fc03128aad9262'
PAIRED = 'ed3f64af0d2acaca7aee74705ad97d255bc1a39d14b3cb0d70d012e246a75c28'
REVISION = ASM.with_name('chaser_eight_one.asm')
PRESS = ASM.with_name('chaser_eight_three.asm')
C82 = '467d5dc9239b45d014e2c32b197853fb2dc7318f8d962fb96728b0a3a6ea8067'


def windows(asm=ASM):
    ranges = [tuple(int(x, 16) for x in pair) for pair in re.findall(
        r'^window (0x[\da-f]+), (0x[\da-f]+)$', asm.read_text(encoding='utf-8'), re.M)]
    with tempfile.TemporaryDirectory() as tmp:
        result = Path(tmp) / 'chaser.bin'
        subprocess.run(['nasm', '-f', 'bin', '-o', result, asm], check=True)
        data = result.read_bytes()
    last = 0x48bef1a if asm == REVISION else 0x4f40000
    for start, end in ranges:
        if start < 0x4f40000 and (start, end) != (0x48bef1a, 0x48bef20):
            raise ValueError('Outside mage code and reserved check')
        extra = asm == PRESS and (start, end) == (0x7467c20, 0x7467e60)
        if not last <= start < end or (end > 0x4fa0000 and not extra) or end-start > len(data):
            raise ValueError('Invalid mage code range')
        yield start, data[:end-start]
        last, data = end, data[end-start:]
    if data or not ranges:
        raise ValueError('Unaccounted code')


def press_windows(image):
    # Use only verified, file-backed padding on the existing final pages.
    # No change to section permissions, raw length, alignment or image size.
    for offset, before, after in ((0x2a8, 0x7466c0e, 0x7466e60),
                                  (0x2f8, 0x1a583f0, 0x1a58430)):
        if int.from_bytes(image[offset:offset+4], 'little') != before:
            raise ValueError('Unexpected section length')
        yield offset, after.to_bytes(4, 'little')
    if any(image[0x7467c0e:0x7467e60]) or any(image[0xca553f0:0xca55430]):
        raise ValueError('Expected unused section tails')
    yield from windows(PRESS)


def generate(source, output, revision=False, press=False):
    image = bytearray(source.read_bytes())
    if hashlib.sha256(image).hexdigest() != (C82 if press else PAIRED if revision else REFERENCE):
        raise ValueError('Expected the matching reference fixture')
    name = 'ChaserPress' if press else 'ChaserRevision' if revision else 'ChaserWindows'
    lines = ['internal static class ' + name + ' {', '    internal static void Apply(System.IO.Stream stream) {']
    if revision:
        # Prologs, return sites, rejection, release helper and template publication.
        for start, end in ((0x155030, 0x155090), (0x489899, 0x48989f), (0x48f22b6, 0x48f22d1),
                           (0x4800d70, 0x4800d7f), (0x4800e3b, 0x4800e46),
                           (0x48bdb50, 0x48bdbb3), (0x48bef04, 0x48bef1a),
                           (0x48bef20, 0x48bef30), (0x48bf91e, 0x48bf934),
                           (0x4fb0de0, 0x4fb0dfb), (0x4fb0e9c, 0x4fb0ea7),
                           (0x4f8101b, 0x4f81047), (0x4f8189c, 0x4f818c9)):
            lines.append(f'        PrecenciaSeven.Expect(stream, 0x{start:x}, "{image[start:end].hex()}");')
    if press:
        for start, end in ((0x3c, 0x40), (0x1d0, 0x1d8), (0x2a0, 0x2c8), (0x2f0, 0x318),
                           (0x7467c0e, 0x7467c20), (0xca553f0, 0xca55430),
                           (0x4f52e0d, 0x4f52e26), (0x4f6454d, 0x4f64577),
                           (0x4f4d0ce, 0x4f4d0dc), (0x4f80fca, 0x4f8101b),
                           (0x4f8103f, 0x4f8109a), (0x4f810ae, 0x4f81122)):
            lines.append(f'        PrecenciaSeven.Expect(stream, 0x{start:x}, "{image[start:end].hex()}");')
    blocks = list(press_windows(image) if press else windows(REVISION if revision else ASM))
    for start, block in blocks:
        old = image[start:start+len(block)]
        lines.append(f'        PrecenciaTrial.WriteWindow(stream, 0x{start:x}, "{old.hex()}", "{block.hex()}");')
        image[start:start+len(block)] = block
    if output.name != name + '.cs':
        raise ValueError('Use a dedicated build directory and ' + name + '.cs')
    output.write_text('\n'.join(lines + ['    }', '}', '']), encoding='ascii')
    print('C8.3' if press else 'C8.1' if revision else 'C8', hashlib.sha256(image).hexdigest(), len(blocks), 'windows')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('source', type=Path)
    parser.add_argument('output', type=Path)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument('--revision', action='store_true')
    mode.add_argument('--press', action='store_true')
    generate(**vars(parser.parse_args()))
