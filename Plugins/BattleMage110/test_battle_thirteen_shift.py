"""Offline regression for the real C13 Phase Shift instructions, with mock engine calls."""
import argparse
from pathlib import Path
from struct import pack

from unicorn import Uc, UC_ARCH_X86, UC_MODE_64, UC_HOOK_CODE
from unicorn import x86_const as x

from battle_thirteen_shift import changes, EXTRA

BASE = 0x140000000
HERO, TABLE, EFFECT, SKILL, SLOTS, VECTOR, ARGS, STACK = (
    0x100000, 0x120000, 0x124000, 0x125000, 0x126000, 0x127000, 0x128000, 0x130000)
LEVEL = 0x4a216f0
SLOT = 0x4f70000
METHODS = (0x1ec0, 0x13c8, 0x2010, 0x558, 0x1b0, 0xea8, 0x148, 0x498, 0x138, 0x2188)
CALLS = {LEVEL, 0x45d09c0, 0x4a2b550, 0x4a31d40, 0x45b3740, 0x4ab7480, 0x45b3870, 0x1af030,
         0x4973340, 0x594c970, 0x594c7a0, 0x381a6d0, 0x4a21880, 0x48a8440,
         *(SLOT + i for i in METHODS)}


class Replay:
    def __init__(self, image, patches):
        self.u = Uc(UC_ARCH_X86, UC_MODE_64)
        self.u.mem_map(HERO, 0x40000)
        for page in {0x4f7e000, 0x4f9a000, 0x4fb0000, 0x4fb1000, 0x7467000, EXTRA,
                     0x4858000, 0xb47b000,
                     *(p & ~0xfff for p in CALLS)}:
            self.u.mem_map(BASE+page, 0x1000)
            if page < len(image):
                self.u.mem_write(BASE+page, image[page:page+0x1000])
        for p, data in patches.items():
            self.u.mem_write(BASE+p, data)
        self.put(HERO, TABLE)
        self.put(EFFECT, TABLE)
        for slot in METHODS:
            self.put(TABLE+slot, BASE+SLOT+slot)
        # Follow C10.1 and native 0x48589e0 through the actor's actual 512-slot
        # skill lookup. Only the final skill getter and map services are stubs.
        self.put(TABLE+0x1e00, int.from_bytes(image[0x8a15f10:0x8a15f18], 'little'))
        self.put(SKILL+0x108, 1, 4)
        self.put(HERO+0x5e50+24*416, SKILL+0x100)
        self.put(HERO+0x5e58+24*416, SKILL+16)
        self.put(TABLE+0xb0, SLOTS)
        self.put(TABLE+0xb8, SLOTS+8)
        self.put(VECTOR+8, ARGS)
        self.put(VECTOR+16, ARGS+24)
        self.u.mem_write(ARGS, pack('<6i', 3, 100, 200, 350, 450, 7))
        self.rank, self.have, self.local, self.approved, self.alloc = 1, True, True, True, True
        self.columns = (5000, 100, 100)
        self.u.hook_add(UC_HOOK_CODE, self.step)

    def put(self, addr, value, n=8):
        self.u.mem_write(addr, value.to_bytes(n, 'little'))

    def get(self, addr, n=8):
        return int.from_bytes(self.u.mem_read(addr, n), 'little')

    def reg(self, name):
        return self.u.reg_read(getattr(x, 'UC_X86_REG_'+name))

    def step(self, u, address, size, _):
        p = address - BASE
        if p in self.stops:
            u.emu_stop()
            return
        if p not in CALLS:
            return
        a, b, c, d = [self.reg(k) for k in ('RCX', 'RDX', 'R8', 'R9')]
        sp, result = self.reg('RSP'), 0
        assert sp % 16 == 8
        if p == LEVEL:
            assert (a, b) == (SKILL, 1)
            result = self.rank & 0xffffffff
        elif p == SLOT+0x1ec0:
            assert a == HERO and b in (3, 416) and c & 255 == 1
            result = SKILL if b == 416 and self.have else (SKILL+8 if b == 3 else 0)
        elif p == SLOT+0x2188:
            result = TABLE
        elif p == SLOT+0x2010:
            assert a == HERO and self.get(b, 4) == 3
            self.events.append('approve')
            result = int(self.approved)
        elif p == SLOT+0x558:
            result = int(self.local)
        elif p == 0x45b3870:
            assert self.get(a) == HERO and self.get(a+16, 4) == 23001 and self.get(a+20, 4) == 7
            self.events.append('doll')
        elif p == SLOT+0x1b0:
            assert (a, b, c, d) == (HERO, 100, 200, 0)
            self.events.append('teleport')
        elif p == 0x594c970:
            assert (a, b, c, d) == (HERO, 0, 1, 0)
            assert self.get(sp+40, 2) == 0xffff
            self.events.append('invincible')
        elif p == 0x594c7a0:
            assert (a, b, c, d, self.get(sp+40, 4)) == (HERO, 0, 0, 0, 350)
            assert self.get(sp+48, 2) == 0xffff
            self.events.append('clear')
        elif p == 0x381a6d0:
            assert a == 98
            result = EFFECT if self.alloc else 0
            self.events.append('factory')
        elif p == 0x4a21880:
            assert (a, c, d) == (SKILL, 1, 0) and b < 3
            assert [self.get(sp+i, 4) for i in (40, 48, 56)] == [0xffffffff, 0xffffffff, 14]
            assert not any(self.get(sp+i, n) for i, n in ((64, 8), (72, 8), (80, 1)))
            u.reg_write(x.UC_X86_REG_XMM0, int.from_bytes(pack('<f', self.columns[b]), 'little'))
        elif p == SLOT+0x148:
            assert (a, b) == (EFFECT, self.columns[0])
            self.events.append('duration')
        elif p == SLOT+0x498:
            assert a == EFFECT and c == 0 and b in (10, 11)
            assert self.reg('XMM3') == int.from_bytes(pack('<f', self.columns[12-b]), 'little')
            self.events.append(b)
        elif p == SLOT+0x138:
            assert (a, b, c, d) == (EFFECT, HERO, HERO, 1)
            assert self.get(self.get(sp+40), 16) == 0
            assert [self.get(sp+i, 4) for i in (48, 56, 64, 72)] == [10, 0xffffffff, 0, 0]
            self.events.append('attach')
        u.mem_write(sp+8, b'X'*32)
        for reg in ('RCX', 'RDX', 'R8', 'R9', 'R10', 'R11'):
            u.reg_write(getattr(x, 'UC_X86_REG_'+reg), 0)
        u.reg_write(x.UC_X86_REG_RAX, result)
        u.reg_write(x.UC_X86_REG_RIP, self.get(sp))
        u.reg_write(x.UC_X86_REG_RSP, sp+8)

    def run(self, start, *ends, **kwargs):
        self.events, self.stops = [], ends
        regs = dict(RSP=STACK, RBP=STACK+0x100, R15=0xffffffff, R14=HERO, R13=VECTOR,
                    RBX=HERO, RSI=11, RDI=12, R12=0, RAX=TABLE, RCX=HERO)
        regs.update(kwargs)
        for key, value in regs.items():
            self.u.reg_write(getattr(x, 'UC_X86_REG_'+key), value)
        self.u.emu_start(BASE+start, 0, count=700)
        end = self.reg('RIP')-BASE
        assert end in ends and self.reg('RSP') == STACK
        return end


def check(t):
    speed = ['factory', 'duration', 11, 10, 'attach']
    for job, growth, rank, have in [(3, g, 1, True) for g in range(6)] + [
            (4, 3, 1, True), (3, 3, 0, True), (3, 3, -1, True), (3, 3, 1, False),
            (3, 3, 0, False), (3, 3, 2, True)]:
        t.put(HERO+0x5720, job, 4)
        t.put(HERO+0x572c, growth, 4)
        t.rank, t.have = rank, have
        t.put(HERO+0x5e50+24*416, SKILL+0x100 if have or rank else 0)
        enabled = job == growth == 3 and rank > 0 and have
        for state in (0, 1, 3, 4, 8, 31, 57):
            t.put(HERO+0x41bc, state, 4)
            active = enabled and state == 0
            ready = active or state in (3, 4)
            assert (t.run(0x4f7e62f, 0x4f7e6e3, 0x4f7e637,
                          RBX=int(state in (3, 4)), R15=HERO) == 0x4f7e637) == ready
            for t.approved in (True, False):
                assert (t.run(0x4fb0fa8, 0x4fb105e, 0x4fb145f) == 0x4fb105e) == (ready and t.approved)
                assert t.events == (['approve'] if ready else [])
        for t.local in (False, True):
            t.put(HERO+0x1297c, 123, 4)
            t.run(0x4f9a2d7, 0x4f9a5d4)
            expected = (speed if enabled else ['doll']) if t.local else []
            assert t.events == expected + ['teleport'] + ([] if enabled else ['invincible', 'clear'])
            assert t.get(HERO+0x1297c, 4) == (0 if enabled else 450)
    print('PASS 12 learned/class profiles, 7 states, approval/denial and local/remote state paths')
    t.put(HERO+0x41bc, 0, 4)
    t.rank = 1
    for slot in [*range(15), 65535]:
        t.put(SLOTS+6, slot, 2)
        assert t.run(0x4f7e62f, 0x4f7e6be, 0x4f7e6e3, RBX=0, R15=HERO) == 0x4f7e6e3
        if slot < 14:
            key = TABLE+(0x6f if slot < 7 else 0x7d)+slot % 7
            t.put(key, 1, 1)
            assert t.run(0x4f7e62f, 0x4f7e6be, 0x4f7e6e3, RBX=0, R15=HERO) == 0x4f7e6be
            t.put(key, 0, 1)
    t.columns = (4300, 77, 91)
    t.run(0x4f9a2d7, 0x4f9a5d4)
    assert t.events == speed + ['teleport']
    t.alloc = False
    t.run(0x4f9a2d7, 0x4f9a5d4)
    assert t.events == ['factory', 'teleport']
    t.put(VECTOR+16, ARGS+20)
    t.run(0x4f9a2d7, 0x4f9a856)
    assert not t.events
    print('PASS 14 shortcuts, unassigned key, variable effect data, null factory and short vector')


def verify(image, candidate=None):
    patches = changes(image)
    invalid = bytearray(image[:0x4fc0000])
    invalid[0x4f9a564] ^= 1
    try:
        changes(invalid)
    except ValueError as e:
        assert '0x4f9a564' in str(e)
    else:
        raise AssertionError('Incorrect Shift source accepted')
    if candidate is not None:
        for pos,block in patches.items():
            assert candidate[pos:pos+len(block)]==block
        check(Replay(candidate, {}))
    else:
        check(Replay(image, patches))


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('c12', type=Path)
    parser.add_argument('--candidate', type=Path)
    args=parser.parse_args()
    verify(args.c12.read_bytes(),args.candidate.read_bytes() if args.candidate else None)
