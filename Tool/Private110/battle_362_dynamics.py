"""State-local 398 dynamics for Stage. Source events come from the 362 action."""
from pathlib import Path
import struct
import subprocess
import tempfile
from battle_ten import check
from battle_362_clone import ASM as CLONE, CLONE_VTABLE, SCRATCH
from battle_362_exticion import STATIC

ENTRY = 0xde22000
SIZE = 0x3000
ASM = CLONE.with_name('battle_362_dynamics.asm')
CALLS = (
    (0x1660779, '48898358020000'), (0x1661096, '488d0d53ca2106'),
    (0x1661d1a, 'e8b1780604'), (0x1661543, 'e8680d0000'), (0x16607f8, 'e87327a002'))
TAGS = [('set copy object', 3, 180), ('rotate start', 12, 780), ('move down', 33, 2040),
        ('rotate recovery', 58, 3660), ('zoom in', 70, 4380), ('remove copy object', 101, 6240)]


def records():
    yield 0x4f94cab, bytes.fromhex('b968020000'), bytes.fromhex('b9d0020000')
    yield 0x166081f, bytes.fromhex('ba68020000'), bytes.fromhex('bad0020000')
    for i, (at, old) in enumerate(CALLS):
        old = bytes.fromhex(old)
        yield at, old, struct.pack('<Bi', 0xe8, ENTRY+5*i-at-5).ljust(len(old), b'\x90')
    SCRATCH.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=SCRATCH) as folder:
        out = Path(folder) / 'dynamic.bin'
        subprocess.run(['nasm', '-Werror', '-f', 'bin', '-o', out, ASM], check=True)
        data = out.read_bytes()
    check(0 < len(data) <= 0x2800, '398 dynamics size')
    for tag, _, _ in TAGS:
        check(data.count(tag.encode('utf-16le')) == 1, tag)
    yield ENTRY, bytes(len(data)), data


def exe_changes(image):
    patches = list(records())
    check(len(image) == ENTRY+SIZE and not any(image[ENTRY:]), '398 dynamics allocation')
    for at, old, _ in patches:
        check(image[at:at+len(old)] == old, '398 precondition '+hex(at))
    return patches


def verify_exe(image):
    for at, _, new in records():
        check(image[at:at+len(new)] == new, '398 installed '+hex(at))
    for slot, fn in [(0x140, 0x472ccb0), (0x790, 0x406ead0)]:
        check(struct.unpack_from('<Q', image, CLONE_VTABLE+slot)[0] == 0x140000000+fn, '398 clone ABI')


def verify_motion(motion):
    tags = [s for s, _, _ in TAGS]
    check([(s, j, t) for j,t,k,s,*_ in motion['events'] if k=='[OFFSET]' and s in tags] == TAGS,
          '398 event order')
    check(STATIC[5:] == [1000,160,0,30,320,30,150,450,140], '398 static columns')
