"""C14 Phase Shift base duration. Input is the isolated C13 reference image."""
from hashlib import sha256
from pathlib import Path
from subprocess import run
from tempfile import TemporaryDirectory

SOURCE = Path(__file__).resolve().parents[2]/'Plugins/BattleMage110/battle_fourteen_shift.asm'
ENTRY, EXTRA = 0x4a2580b, 0xde15000
CONTEXT = (
    (0x4a25600, 0x4a258cd, '19f6924e0f2ac24f312d9b85500a1dcca163643616ad6d104ef9ee5f064ec422'),
    (0xde12000, 0xde12070, '504ed23afd7a290527796b56ffc78ff40211fc08e7443611dcfaa333e39f7493'),
    (0x4a1c10c, 0x4a1c161, '85a212f982ae695344aa02af20a620196af4eaea779e37043d565971c4d54ec4'),
)


def changes(image: bytes) -> dict[int, bytes]:
    for start, end, expected in CONTEXT:
        if sha256(image[start:end]).hexdigest() != expected:
            raise ValueError(f'C13 Shift controller mismatch at {start:#x}')
    with TemporaryDirectory() as tmp:
        payload = Path(tmp)/'shift.bin'
        run(['nasm', '-Werror', '-f', 'bin', '-o', payload, SOURCE], check=True, timeout=30)
        code = payload.read_bytes()
    if not 6 < len(code) <= 6+4096 or code[:1] != b'\xe9' or code[5] != 0x90:
        raise ValueError('C14 Shift section size or entry mismatch')
    return {ENTRY:code[:6], EXTRA:code[6:]}
