"""Offline C10.1 dispatch test on a C10 input and the paired installed result."""
import argparse
import subprocess
import tempfile
from hashlib import sha256
from pathlib import Path

from test_battle_nine import ACTOR, TABLE, BASE, Replay, x
from test_battle_ten import (RESULT, motions, spear, mastery, warp, PressReplay, delayed,
                             input_checks, coefficient, last_orb, refresh, approval, hit_supply,
                             hits, ordinary, projectile, isolated, casts)

OUTPUT = '211ccff720278555791c19f27e58a520b5bdec85a8c44f6d7bd49c4a4e1ca32c'
ENTRY = 0x8a15f10
RANK = 0x48589e0


class RankReplay(Replay):
    def __init__(self, image):
        super().__init__(image)
        self.u.mem_map(BASE+0x4858000, 0x1000)
        self.put(TABLE+0x1e00, int.from_bytes(image[ENTRY:ENTRY+8], 'little'))
        self.u.mem_write(BASE+0x4f70020, bytes.fromhex('ff90001e0000'))
        self.put(ACTOR+0x5720, 3, 4)

    def step(self, u, address, size, _):
        # Model each original reader independently, including zero and register clobbers.
        if address == BASE+RANK:
            address = BASE+0x4f70000
        super().step(u, address, size, _)


class ActorReplay(RankReplay):
    """Execute the two native slot lookups. Supply only the skill objects and their context."""
    def __init__(self, image):
        super().__init__(image)
        self.u.mem_write(BASE+RANK, bytes(image[RANK:0x4858aeb]))
        for page in (0x45d0000, 0x4a2b000, (0x4858a60+0x6c22698) & ~4095):
            self.u.mem_map(BASE+page, 4096)
        self.put(TABLE+0x1ec0, BASE+0x4858130)
        self.put(ACTOR+0x572c, 3, 4)

    def step(self, u, address, size, _):
        p = address-BASE
        if p not in (0x4858130, 0x45d09c0, 0x4a2b550, 0x4a216f0):
            return Replay.step(self, u, address, size, _)
        sp = u.reg_read(x.UC_X86_REG_RSP)
        rcx, edx = u.reg_read(x.UC_X86_REG_RCX), u.reg_read(x.UC_X86_REG_EDX)
        assert sp % 16 == 8
        if p == 0x4858130:
            assert rcx == ACTOR and edx in (35, 36)
            value = 0x125000+edx*16
        elif p == 0x45d09c0:
            value = 1
        elif p == 0x4a2b550:
            value = int(rcx == self.disabled)
        else:
            assert edx == 1
            value = self.get(rcx, 4)
        u.mem_write(sp+8, b'X'*32)
        u.reg_write(x.UC_X86_REG_RAX, value)
        u.reg_write(x.UC_X86_REG_RIP, self.get(sp))
        u.reg_write(x.UC_X86_REG_RSP, sp+8)


def actor_slots(image):
    t = ActorReplay(image)
    for left, right, disabled, expected in (
            (None, None, 0, 0), (22, None, 0, 22), (None, 22, 0, 22),
            (0, 22, 0, 22), (22, 5, 35, 5), (5, 22, 36, 5), (22, 22, 0, 22)):
        t.disabled = 0x125000+16*disabled
        for key, level in ((35, left), (36, right)):
            slot = ACTOR+0x5e50+24*key
            obj = 0x125000+16*key
            t.put(slot, 0 if level is None else obj)
            t.put(slot+8, obj+16)
            t.put(obj+8, 1, 4)
            t.put(obj, level or 0, 4)
        for key in (35, 36):
            t.stops = (0x4f70026,)
            for reg, value in ((x.UC_X86_REG_RSP, 0x130000), (x.UC_X86_REG_RAX, TABLE),
                               (x.UC_X86_REG_RCX, ACTOR), (x.UC_X86_REG_RDX, key)):
                t.u.reg_write(reg, value)
            t.u.emu_start(BASE+0x4f70020, 0, count=450)
            assert t.u.reg_read(x.UC_X86_REG_RIP) == BASE+0x4f70026
            assert t.u.reg_read(x.UC_X86_REG_RSP) == 0x130000
            assert t.u.reg_read(x.UC_X86_REG_EAX) == expected
    print('PASS native actor rank reader, absent/zero/disabled/populated slots, 14 cases')


def dispatch(image):
    t = RankReplay(image)
    cases = 0
    for job, growth in ((3, 3), (3, 2), (3, 4), (8, 3)):
        t.put(ACTOR+0x5720, job, 4)
        t.put(ACTOR+0x572c, growth, 4)
        for a, b in ((0, 0), (22, 0), (0, 22), (22, 5), (5, 22), (22, 22), (1, 30)):
            t.levels = {34: 2, 35: a, 36: b, 37: 6, 112: 21, 397: 1}
            for key, level in t.levels.items():
                t.run(0x4f70020, 0x4f70026, RDX=key)
                both = (job, growth) == (3, 3) and key in (35, 36)
                expected = max(a, b) if both else level
                assert t.calls == ([35, 36] if both else [key])
                assert t.u.reg_read(x.UC_X86_REG_EAX) == expected
                cases += 1
    print('PASS dynamic dispatch, original readers mocked, no recursion', cases)


def main(source, installed):
    image = bytearray(source.read_bytes())
    assert sha256(image).hexdigest() == RESULT
    assert int.from_bytes(image[ENTRY:ENTRY+8], 'little') == BASE+RANK
    with tempfile.TemporaryDirectory() as temp:
        buf = Path(temp)/'rank.bin'
        subprocess.run(['nasm', '-f', 'bin', '-o', buf, Path(__file__).with_name('battle_ten_one.asm')], check=True, timeout=30)
        block = buf.read_bytes()
    assert len(block) == 84
    for offset, width in ((0x7467e80, 6), (0x7467e97, 6), (0x7467fc0, 64), (ENTRY, 8)):
        image[offset:offset+width] = block[:width]
        block = block[width:]
    assert sha256(image).hexdigest() == OUTPUT and image == installed.read_bytes()
    dispatch(image)
    actor_slots(image)
    t = RankReplay(image)
    motions(t, 57)
    spear(t)
    mastery(t)
    warp(t)
    c = PressReplay(image)
    delayed(c)
    input_checks(c, True)
    coefficient(c, True)
    last_orb(c, True)
    for test in (refresh, approval, hit_supply, hits, ordinary, projectile, isolated):
        test(c)
    casts(c, failed_requests=1)
    print('PASS C10.1', OUTPUT)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('source', type=Path)
    parser.add_argument('installed', type=Path)
    main(**vars(parser.parse_args()))
