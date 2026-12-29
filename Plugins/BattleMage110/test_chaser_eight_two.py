"""C8.1 and C8.2 input branch replay. Cast approval is a separate fixture."""
import argparse
from hashlib import sha256
from pathlib import Path
import re

from test_chaser_eight_one import (ACTOR, BASE, R14, RAX, RCX, Revision, approval, casts,
                                   coefficient, hit_supply, hits, isolated, last_orb,
                                   ordinary, projectile, refresh, reg)

SOURCE = 'e39d54ead498f00d2daa129c1796c0fcc9f65e50345c26a91dba4970b5a486fe'
RESULT = '467d5dc9239b45d014e2c32b197853fb2dc7318f8d962fb96728b0a3a6ea8067'
CHECK_MODE, EXIT = 0x49daa11, 0x49daa88


class InputGate(Revision):
    def __init__(self, image):
        super().__init__(image)
        begin, end = 0x49da670, 0x49db000
        self.cpu.mem_write(BASE + begin, bytes(image[begin:end]))
        self.copy += ((begin, end),)

    def step(self, cpu, address, size, unused):
        if address == BASE + 0x4f67b40:
            assert cpu.reg_read(RCX) == ACTOR
            self.queries += 1
            self.reply(self.count & 0xffffffff)
        else:
            super().step(cpu, address, size, unused)

    def check(self, skill, n, expected, growth=3):
        self.reset(n)
        self.queries = 0
        self.cpu.reg_write(RAX, growth)
        self.cpu.reg_write(R14, ACTOR)
        self.cpu.reg_write(reg.UC_X86_REG_R15, skill)
        self.run(0x49da70e, expected)
        assert self.queries == int(growth == 3 and skill in (10, 123))
        if expected == EXIT:
            assert self.cpu.reg_read(RAX) & 255 == 0
        assert self.count == n and not self.refills and not self.auth and not self.launches


def input_checks(t, revised):
    for skill, need in ((10, 1), (123, 2)):
        for n in range(-1, 11):
            t.check(skill, n, CHECK_MODE if n >= (0 if revised else need) else EXIT)
        t.check(skill, 0, 0x49daf38, 1)
        t.check(skill, 0, 0x49dab0b, 2)
    for skill in (*range(512), 0x1000a, 0x1007b, 0xffffffff):
        if skill not in (10, 123):
            t.check(skill, 0, {128: 0x49da9a0, 321: 0x49da96b}.get(skill, CHECK_MODE))
    print('PASS input thresholds', 'C8.2' if revised else 'C8.1', 'other skills, growths, no generation')


def main(source, installed):
    if not __debug__:
        raise RuntimeError('Assertions required')
    image = bytearray(source.read_bytes())
    assert sha256(image).hexdigest() == SOURCE
    input_checks(InputGate(image), False)
    cs = Path(__file__).resolve().parents[2] / 'Tool/Private110/ChaserEightTwo.cs'
    changes = []
    for addr, old, new in re.findall(
            r'WriteWindow\(stream, (0x[\da-f]+),\s*"([\da-f]+)",\s*"([\da-f]+)"\);',
            cs.read_text(encoding='utf-8')):
        pos = int(addr, 16)
        before, after = bytes.fromhex(old), bytes.fromhex(new)
        assert image[pos:pos+len(before)] == before
        changes.extend(pos+i for i, (x, y) in enumerate(zip(before, after, strict=True)) if x != y)
        image[pos:pos+len(before)] = after
    assert changes == [0x49da9f7, 0x49daa0c] and sha256(image).hexdigest() == RESULT
    if installed:
        assert image == installed.read_bytes()
    t = InputGate(image)
    input_checks(t, True)
    coefficient(t, True)
    last_orb(t, True)
    for test in (refresh, approval, hit_supply, hits, ordinary, projectile, isolated):
        test(t)
    casts(t, failed_requests=1)
    print('PASS C8.2', RESULT)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('source', type=Path)
    parser.add_argument('--installed', type=Path)
    main(**vars(parser.parse_args()))
