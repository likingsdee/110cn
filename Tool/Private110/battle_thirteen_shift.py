"""Compile the C13 Phase Shift component. No files in the input tree are changed."""
from hashlib import sha256
from pathlib import Path
import re
import subprocess
from tempfile import TemporaryDirectory

CODE = Path(__file__).resolve().parents[2] / 'Plugins/BattleMage110/battle_thirteen_shift.asm'
EXTRA = 0xde12000
WINDOWS = {
    0x4f7e631: '0f84df984e02',
    0x4f9a2e5: '7476488d4df0',
    0x4f9a564: '6644897c2420',
    0x4f9a5cd: 'e9d6d94c029090',
    0x4fb0fb4: '0f87cf6f4b02',
}
# These C12 code ranges are identity-mapped. Include the inherited C9
# shortcut filter, original skill 3 approval, teleport and effect source.
CONTEXT = (
    (0x4f7e62f, 0xb4, '8c63bbf5a14ad7fe8d61e9bb229d4e72277288ad12eb9e0899d59cd0eb2cbbd1'),
    (0x4f9a2d7, 0x300, '50ea6ea12ee413182671532102128cd182da48622730eb06a5ffec844a70aa20'),
    (0x4fb0fa8, 0xb0, '24bef096e4d29f5e0671e453ef8266efc171dc3862a6508f8835d551f5dba067'),
    (0x7467f16, 0x9e, '7ace74fd2d0817af1ce36a26127c5fb9284a03be64365cd3cb7204fa35b69bcf'),
    (0x4d6a130, 0x29d, 'c6b86c31f7382fea40d0e4dfa76e82bf23551de1b60cfb851f9181dfa298ae67'),
)


def changes(image: bytes) -> dict[int, bytes]:
    source = CODE.read_text(encoding='utf-8')
    ranges = [(int(a, 16), int(b, 16)) for a, b in re.findall(
        r'^window (0x[\da-f]+), (0x[\da-f]+)$', source, re.M)]
    expected = [(p, p + len(bytes.fromhex(h))) for p, h in WINDOWS.items()]
    if ranges != expected or f'section extra align=1 vstart={EXTRA:#x}' not in source:
        raise ValueError('C13 Shift: unexpected regions')
    for p, end in ranges:
        if image[p:end] != bytes.fromhex(WINDOWS[p]):
            raise ValueError(f'C13 Shift: wrong C12 instructions at {p:#x}')
    for p, n, expected_hash in CONTEXT:
        if sha256(image[p:p+n]).hexdigest() != expected_hash:
            raise ValueError(f'C13 Shift: wrong C12 context at {p:#x}')
    with TemporaryDirectory() as tmp:
        result = Path(tmp) / 'shift.bin'
        subprocess.run(['nasm', '-f', 'bin', '-o', result, CODE], check=True)
        data = result.read_bytes()
    patches = {}
    for p, end in ranges:
        patches[p], data = data[:end-p], data[end-p:]
    if not 0 < len(data) <= 0x1000:
        raise ValueError('C13 Shift: incorrect .bm13 extent')
    patches[EXTRA] = data
    return patches
