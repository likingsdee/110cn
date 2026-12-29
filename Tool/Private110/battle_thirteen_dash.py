"""C13 isolated directional start for mage skill 112, based on the C12 test image."""
from pathlib import Path
from struct import pack
from subprocess import run
from tempfile import TemporaryDirectory

SOURCE = Path(__file__).resolve().parents[2] / 'Plugins/BattleMage110/battle_thirteen_dash.asm'
ORIGIN = 0xde11000
START, DIRECTION, IMPACT, LEAVE = 0x4fa6c68, 0x4fa6d06, 0x4fa7585, 0x4f6dc13
EXPECTED = {
    START: '498b042444887c243844887c243044897c242844887c24204533c94533c0',
    DIRECTION: 'ba04000000448bc2',
    IMPACT: '498b1c248d511b',
    LEAVE: '83b9f829010000',
    0x4f50d4e: '488d059bce010048894424304489642438c785a008000039000000',
    0x4f5138e: '488d05cb57050048894424304489642438c785a008000039000000',
    0x4fa6b96: '48897820',
    0x4fa6c86: '33d2498bccff90d8150000',
    0x4fa6d0e: '498bccff9000160000',
    0x4fa757c: '83f9030f85290a0000',
    0x4f6dc10: '488bf1',
    0x47216f0: '488b8948010000ba02000000e96fb42400',
}


def changes(image: bytes) -> dict[int, bytes]:
    """Return only the C12 edits and one RX fragment for the parent's .bm13 section."""
    for rva, text in EXPECTED.items():
        old = bytes.fromhex(text)
        if image[rva:rva + len(old)] != old:
            raise ValueError(f'unexpected C12 skill 112 code at {rva:#x}')
    with TemporaryDirectory() as folder:
        path = Path(folder) / 'dash.bin'
        run(['nasm', '-f', 'bin', str(SOURCE), '-o', str(path)], check=True)
        code = path.read_bytes()
    if not 0x120 < len(code) <= 0x1000:
        raise ValueError('C13 dash fragment exceeds its slot or is incomplete')

    def branch(at, offset):
        block = b'\xe9' + pack('<i', ORIGIN + offset - at - 5)
        return block.ljust(len(bytes.fromhex(EXPECTED[at])), b'\x90')

    return {START: branch(START, 0), DIRECTION: bytes.fromhex('89fa41b804000000'),
            IMPACT: branch(IMPACT, 0x100), LEAVE: branch(LEAVE, 0x120), ORIGIN: code}
