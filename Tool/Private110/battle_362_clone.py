"""Stage ABI checks and isolated loader for the 362 awakening copy object."""
from pathlib import Path
import struct
import subprocess
import tempfile

from battle_ten import check, digest

ENTRY = 0xDE20000
SIZE = 0x2000
ASM = Path(__file__).resolve().parents[2] / 'Plugins/BattleMage110/battle_362_clone.asm'
SCRATCH = ASM.parents[3] / 'Lab/BattleMage-Native362/copymap'
# Every direct engine entry used in the assembly. Hash the first 64 bytes of
# each site in order. The overall build also checks the complete Stage EXE.
CALLS = (
    0x406E4D0, 0x1E58E0, 0x406B540, 0x406DD10, 0x406DCD0, 0x4948CE0, 0x406DD90,
    0x5A4EE40, 0x3DE36F0, 0x34A5F20, 0x56C7E80, 0x5A4ED80, 0x4711D70, 0x4720D70,
    0x472AAE0, 0x472A9D0, 0x49492B0, 0x40734C0, 0x5A14F20,
    0x4069F10, 0x147660, 0x406B1B0, 0x406C990,
)
IDENTITY = '62ad3a46fa8575dba22abc979a94cfb2a5fef51f9cbdc460a8ea25a14f0bf021'
STATE_VTABLE = 0x78F21E8
STATE_SLOTS = {0x540: 0x406B1B0, 0x618: 0x406C990, 0x7D8: 0x147660, 0x7E0: 0x147660}
CLONE_VTABLE = 0x863CC08
SLOTS = {
    0x78: 0x4B1260, 0x1A8: 0x4729B10, 0x1B0: 0x4729B50, 0x1B8: 0x4729BC0,
    0x2C8: 0x4729AD0, 0x2D0: 0x471FAD0, 0x460: 0x472B210, 0x4D0: 0x4729D30,
    0x590: 0x4728570, 0x6E0: 0x472AEA0,
}


def _identity(image):
    check(len(image) >= ENTRY + SIZE, '362 clone allocation')
    check(digest(b''.join(image[a:a + 64] for a in CALLS)) == IDENTITY, '362 clone engine ABI')
    for offset, expected in STATE_SLOTS.items():
        value = struct.unpack_from('<Q', image, STATE_VTABLE + offset)[0]
        check(value == 0x140000000 + expected, '362 clone state +' + hex(offset))
    for offset, expected in SLOTS.items():
        value = struct.unpack_from('<Q', image, CLONE_VTABLE + offset)[0]
        check(value == 0x140000000 + expected, '362 clone vtable +' + hex(offset))


def binary():
    SCRATCH.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=SCRATCH) as folder:
        out = Path(folder) / 'clone.bin'
        subprocess.run(['nasm', '-Werror', '-f', 'bin', '-o', str(out), str(ASM)], check=True)
        data = out.read_bytes()
    check(0 < len(data) <= SIZE, '362 clone helper extent')
    return data


def exe_changes(image):
    _identity(image)
    check(not any(image[ENTRY:ENTRY + SIZE]), '362 clone allocation in use')
    data = binary()
    return [(ENTRY, bytes(len(data)), data)]


def verify_exe(image):
    _identity(image)
    data = binary()
    check(image[ENTRY:ENTRY + SIZE] == data.ljust(SIZE, b'\0'), '362 clone code')
