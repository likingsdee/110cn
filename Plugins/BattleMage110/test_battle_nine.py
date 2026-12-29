"""Run original C9 call sites against mock actor/level methods. No game or network."""
import argparse
from hashlib import sha256
from pathlib import Path

from unicorn import Uc, UC_ARCH_X86, UC_MODE_64, UC_HOOK_CODE
from unicorn import x86_const as x

from build_battle_nine import SOURCE, blocks
from test_chaser_eight_three import PressReplay, delayed, input_checks, coefficient, last_orb
from test_chaser_eight_one import approval, casts, hit_supply, hits, isolated, ordinary, projectile, refresh

BASE = 0x140000000
ACTOR, TABLE, SLOTS, STACK = 0x100000, 0x120000, 0x125000, 0x130000
TARGET = '7d954cd1fd93e9d8237f67b8a56d29c10f7e067332226d550663c8985d06c026'


class Replay:
    def __init__(self, image):
        self.u = Uc(UC_ARCH_X86, UC_MODE_64)
        self.u.mem_map(ACTOR, 0x40000)
        for start, size in ((0x4f70000, 0x50000), (0x7467000, 0x1000), (0x4a21000, 0x2000)):
            self.u.mem_map(BASE + start, size)
            self.u.mem_write(BASE + start, bytes(image[start:start+size]))
        self.put(ACTOR, TABLE)
        self.put(TABLE+0x1e00, BASE+0x4f70000)
        self.put(TABLE+0xb0, SLOTS)
        self.put(TABLE+0xb8, SLOTS+8)
        self.u.hook_add(UC_HOOK_CODE, self.step)

    def put(self, p, v, n=8):
        self.u.mem_write(p, v.to_bytes(n, 'little'))

    def get(self, p, n=8):
        return int.from_bytes(self.u.mem_read(p, n), 'little')

    def step(self, u, address, size, _):
        p = address - BASE
        if p in self.stops:
            u.emu_stop()
            return
        if p not in (0x4f70000, 0x4a21880, 0x4a221c0):
            return
        read, write = u.reg_read, u.reg_write
        sp = read(x.UC_X86_REG_RSP)
        assert sp % 16 == 8
        col = read(x.UC_X86_REG_EDX)
        if p == 0x4f70000:
            assert read(x.UC_X86_REG_RCX) == ACTOR
            self.calls.append(col)
            write(x.UC_X86_REG_EAX, self.levels[col])
            # Native callees own shadow space and may destroy volatile registers.
            u.mem_write(sp+8, b'X' * 32)
            for reg in ('RCX', 'RDX', 'R8', 'R9', 'R10', 'R11'):
                write(getattr(x, 'UC_X86_REG_'+reg), 0)
        else:
            assert read(x.UC_X86_REG_RCX) == SLOTS
            if p == 0x4a21880:
                assert read(x.UC_X86_REG_R9) == ACTOR
                assert read(x.UC_X86_REG_R8D) == max(self.levels.values())
                assert [self.get(sp+i, 4) for i in (40, 48, 56)] == [0xffffffff, 0xffffffff, 14]
                assert not any(self.get(sp+i, n) for i, n in [(64, 8), (72, 8), (80, 1)])
            self.calls.append((p, col))
            write(x.UC_X86_REG_XMM0, 0x40500000)
        write(x.UC_X86_REG_RIP, self.get(sp))
        write(x.UC_X86_REG_RSP, sp+8)

    def run(self, start, *ends, **kwargs):
        self.calls, self.stops = [], ends
        regs = dict(RSP=STACK, RBP=STACK+0x100, R15=ACTOR, R14=ACTOR, RBX=ACTOR,
                    RSI=ACTOR, RDI=ACTOR, R12=ACTOR, RAX=TABLE, RCX=ACTOR, R8=ACTOR)
        regs.update(kwargs)
        for key, value in regs.items():
            self.u.reg_write(getattr(x, 'UC_X86_REG_'+key), value)
        self.u.emu_start(BASE+start, 0, count=130)
        end = self.u.reg_read(x.UC_X86_REG_RIP)-BASE
        assert end in ends and self.u.reg_read(x.UC_X86_REG_RSP) == STACK
        return end


def mastery(t):
    for growth in (2, 3, 4):
        t.put(ACTOR+0x572c, growth, 4)
        for a, b in ((0, 0), (8, 0), (0, 9), (4, 5), (7, 7)):
            t.levels = {35: a, 36: b}
            for p in (0x4f8620d, 0x4f86ed5, 0x4f87624, 0x4f8b3d7, 0x4f8e936,
                      0x4f9949c, 0x4f99c86, 0x4fa0740, 0x4fa932a, 0x4f8648e):
                skill = 35 if p in (0x4f8b3d7, 0x4fa0740, 0x4fa932a, 0x4f8648e) else 36
                t.run(p-8, p+(7 if p == 0x4f8648e else 6))
                assert t.calls == ([35, 36] if growth == 3 else [skill])
                assert t.u.reg_read(x.UC_X86_REG_EAX) == (max(a, b) if growth == 3 else t.levels[skill])
            for p, col in ((0x4f86290, 3), (0x4f862ea, 5), (0x4f86331, 6),
                           (0x4f86510, 2), (0x4f86569, 5)):
                t.run(p-5, p+5, RCX=SLOTS)
                assert t.calls == ([35, 36, (0x4a21880, col)] if growth == 3 else [(0x4a221c0, col)])
                assert t.u.reg_read(x.UC_X86_REG_XMM0) == 0x40500000
    print('PASS 10 mastery queries and 5 effect columns, 225 combinations')


def warp(t):
    skip, input_ok = 0x4f7e6e3, 0x4f7e6b4
    for growth in range(6):
        t.put(ACTOR+0x572c, growth, 4)
        for state in (0, 1, 3, 4, 8, 31, 57):
            t.put(ACTOR+0x41bc, state, 4)
            ok = growth == 3 and state == 0
            assert (t.run(0x4f7e62f, skip, 0x4f7e637, RBX=0) != skip) == ok
            assert (t.run(0x4fb0fa8, 0x4fb0fba, 0x4fb145f) == 0x4fb0fba) == (ok or state in (3, 4))
            if state in (3, 4):
                assert t.run(0x4f7e6ac, skip, input_ok) == input_ok
        t.run(0x4f9a5cd, 0x4f9a5d4, RAX=450)
        assert t.get(ACTOR+0x1297c, 4) == (0 if growth == 3 else 450)
    t.put(ACTOR+0x41bc, 0, 4)
    t.put(ACTOR+0x572c, 3, 4)
    for slot in [*range(15), 65535]:
        t.put(SLOTS+6, slot, 2)
        assert t.run(0x4f7e6ac, skip, input_ok) == skip
        if slot < 14:
            key = TABLE+(0x6f if slot < 7 else 0x7d)+slot % 7
            t.put(key, 1, 1)
            assert t.run(0x4f7e6ac, skip, input_ok) == input_ok
            assert t.get(STACK+32, 1) == 1
            t.put(key, 0, 1)
    print('PASS 6 growth types, standing/hurt/down/busy, 14 shortcut keys and unassigned')


def spear(t):
    for allocated in (False, True):
        t.put(STACK+0x127, SLOTS)
        t.put(STACK+0x12f, SLOTS+(8 if allocated else 0))
        end = t.run(0x4f8bc06, 0x4f8bc2c, 0x4f8bc31)
        if allocated:
            assert end == 0x4f8bc31 and t.get(SLOTS, 4) == 3 and t.get(STACK+0x127) == SLOTS+4
        else:
            assert end == 0x4f8bc2c and t.get(t.u.reg_read(x.UC_X86_REG_R8), 4) == 3
        t.run(0x4f8bc31, 0x4f8bc56)
        assert t.u.reg_read(x.UC_X86_REG_EDX) == 57
    t.run(0x4fa6c60, 0x4fa6c68, RAX=44364)
    t.run(0x4fa757c, 0x4fa7585, RCX=3)
    t.run(0x4fa75a1, 0x4fa75b1)
    assert t.get(ACTOR+0x9c8, 4) == 44364
    print('PASS both phase-3 payloads, action 57, cached final power')


def main(source, installed):
    image = bytearray(source.read_bytes())
    assert sha256(image).hexdigest() == SOURCE
    for offset, data in list(blocks(image)):
        image[offset:offset+len(data)] = data
    assert sha256(image).hexdigest() == TARGET
    if installed:
        assert installed.read_bytes() == image
    replay = Replay(image)
    spear(replay)
    mastery(replay)
    warp(replay)
    chaser = PressReplay(image)
    delayed(chaser)
    input_checks(chaser, True)
    coefficient(chaser, True)
    last_orb(chaser, True)
    for test in (refresh, approval, hit_supply, hits, ordinary, projectile, isolated):
        test(chaser)
    casts(chaser, failed_requests=1)
    print('PASS C9', TARGET)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('source', type=Path)
    parser.add_argument('--installed', type=Path)
    main(**vars(parser.parse_args()))
