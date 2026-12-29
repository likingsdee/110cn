"""Local C13 passive 395. Inputs and load addresses are those of the C12 test family."""
from pathlib import Path
import tempfile
import subprocess

MODULE = Path(__file__).resolve().parents[2]/'Plugins/BattleMage110/battle_thirteen_target.asm'
CODE = 0xde13000
HIT = bytes.fromhex('41c787e0300100ffffffff')
BEFORE = {
    0x4f807db: HIT,
    0x4f80861: HIT,
    0x4f8185f: bytes.fromhex('4183bfe0300100ff745b498d8ff0000000e8bb2fa900413b87e03001007d46498b8fd83001004885c9743a488b0141b00131d2ff90900d000084c07428'),
    0x4f8192e: bytes.fromhex('894424204c89f9498b97d83001004531c04189f9e869b0fcff'),
}
# The C8.1 refill discriminator compares the exact PC after the +2010 call.
REQUIRED = {
    0x4f818ba: 'ff901020000084c07505',
    0x49566b0: '488b91c001000048b8ab',
    0x4956610: '4883ec284c8b91b80100',
    0x4721600: '488b894801000033d2e9',
    0x47216c0: '488b8948010000ba0100',
    0x5a14830: '40534883ec20488bd98b',
    0x4f4c9b0: '4885d20f845d07000048',
}


def changes(image: bytes) -> dict[int, bytes]:
    for pos, data in list(BEFORE.items()) + [(p,bytes.fromhex(s)) for p,s in REQUIRED.items()]:
        if image[pos:pos+len(data)] != data:
            raise ValueError('C12 chaser controller mismatch at '+hex(pos))
    with tempfile.TemporaryDirectory() as tmp:
        binary = Path(tmp)/'target.bin'
        subprocess.run(['nasm','-Werror','-f','bin','-o',str(binary),str(MODULE)],check=True,timeout=30)
        buffer = binary.read_bytes()
    result = {}
    for pos, expected in BEFORE.items():
        result[pos], buffer = buffer[:len(expected)], buffer[len(expected):]
    if not 0 < len(buffer) <= 0x1000:
        raise ValueError('395 selector size')
    result[CODE] = buffer
    return result
