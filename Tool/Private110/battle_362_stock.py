"""Produce the separate FC955186 EXE correction from the existing Stage recipe."""
from hashlib import sha256
from pathlib import Path
from struct import pack, unpack_from
from subprocess import run
from tempfile import TemporaryDirectory

ROOT = Path(__file__).resolve().parents[2]
LAB = ROOT.parent/'Lab'
FINAL = LAB/'BattleMage-Final362/pvf'
OUT = LAB/'BattleMage-Stock112'
ASM = ROOT/'Plugins/BattleMage110/battle_362_stock.asm'
START, EXTRA = 0xde1407d, 0xde14200
OLD_PAGE = '45f863a216a2d54c843144e2693fe5a32835b0c03225437583573ade5bb09f76'
OLD_EXE = '24b89feded47f355443b021459ea2d895602a6d9447e310cc490d4c9624409f9'
PVF = 'fc9551860b46de56b7639ffd76b64b42f3765bd4d59dcabff6f8812790aa5c09'


def require(cond, message):
    if not cond:
        raise ValueError(message)


def readback(recipe):
    raw = bytearray((LAB/'BattleMage-Stage/pvf/DNF.exe').read_bytes())
    size, extra, count = unpack_from('<III', recipe)
    require(size == len(raw) == 0xde18000 and extra == 0xd000, 'wrong Stage')
    raw.extend(bytes(extra))
    i, end = 12, 0
    records = {}
    for _ in range(count):
        p, n = unpack_from('<II', recipe, i)
        i += 8
        require(n and end <= p and p+n <= len(raw) and i+2*n <= len(recipe)
                and raw[p:p+n] == recipe[i:i+n], 'unexpected Stage window')
        records[p] = recipe[i-8:i+2*n]
        raw[p:p+n] = recipe[i+n:i+2*n]
        i += 2*n
        end = p+n
    require(i == len(recipe), 'trailing bytes')
    return bytes(raw), records


def build():
    with (FINAL/'Script.pvf').open('rb') as src:
        from hashlib import file_digest
        require(file_digest(src, 'sha256').hexdigest() == PVF, 'wrong PVF')
    recipe = (FINAL/'changes.bin').read_bytes()
    image, records = readback(recipe)
    require(sha256(image).hexdigest() == OLD_EXE and
            sha256(image[0xde14000:0xde15000]).hexdigest() == OLD_PAGE, 'wrong executable')
    with TemporaryDirectory() as folder:
        path = Path(folder)/'stock.bin'
        run(['nasm', '-Werror', '-f', 'bin', '-o', path, ASM], check=True, timeout=30)
        code = path.read_bytes()
    require(12 < len(code) < 263 and code[0] == code[-5] == 0xe9 and
            START+5+unpack_from('<i', code, 1)[0] == EXTRA and
            EXTRA+len(code)-7+unpack_from('<i', code, len(code)-4)[0] == START+7 and
            image[START:START+7] == bytes.fromhex('4489b3701a0000') and
            not any(image[EXTRA:EXTRA+len(code)-7]), 'unexpected timer layout')
    for at, part in ((START, code[:7]), (EXTRA, code[7:])):
        require(at not in records, 'overlapping edit')
        records[at] = pack('<II', at, len(part))+image[at:at+len(part)]+part
    result = recipe[:8]+pack('<I', len(records))+b''.join(records[p] for p in sorted(records))
    fixed, _ = readback(result)
    require(image[:START] == fixed[:START] and image[START+7:EXTRA] == fixed[START+7:EXTRA]
            and image[EXTRA+len(code)-7:] == fixed[EXTRA+len(code)-7:], 'unrelated change')
    OUT.mkdir(exist_ok=True)
    (OUT/'stock.bin').write_bytes(result)
    print('FC955186', OLD_EXE, '->', sha256(fixed).hexdigest(), 'windows 7 +', len(code)-7)


if __name__ == '__main__':
    build()
