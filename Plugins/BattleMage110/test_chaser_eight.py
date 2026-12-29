"""Replay the C8 mage instructions offline. Host calls use explicit, bounded fixtures."""
import argparse
from hashlib import sha256
from pathlib import Path
import struct
import sys

import unicorn as uc
from unicorn import x86_const as reg

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / 'Tool/Private110'))
from build_chaser_eight import REFERENCE, windows

BASE, BEGIN, END = 0x140000000, 0x4f40000, 0x4fa0000
ACTOR, ENEMY, SKILL = 0x110000, 0x140000, 0x150000
ORBS, TABLE, ARRAY, STACK, BP = 0x160000, 0x200000, 0x210000, 0x300000, 0x300600
TARGET, UNTIL = ACTOR + 0x130d8, ACTOR + 0x130e0
INPUT, CLOCK, INIT = 0x4a3aaf0, 0x5a14830, 0x4ea3a90
REFILL, CREATE, LAUNCH = 0x4f520f0, 0x4f525a0, 0x4f4c9b0
LENGTH, ITEM, CAST = 0x49566b0, 0x4956610, 0x6f4a8a4
POWER, DATA, SOURCE = 0x4a1ac80, 0x4a20080, 0x4ab7480
SUPER, PRESS = 0x4f81813, 0x4f8101b
FINISH, NEXT, SKIP = 0x4f8195c, 0x4f810ae, 0x4f81122
VT = (0x218, 0x520, 0x558, 0x1160, 0xa18, 0x1e00, 0x1ec0, 0x2188, 0x2268, 0x2010,
      0xd90, 0x590, 0x5c0, 0xca0)
MASK = 0xffffffff


class Replay:
    def __init__(self, image):
        self.cpu = cpu = uc.Uc(uc.UC_ARCH_X86, uc.UC_MODE_64)
        cpu.mem_map(BASE, 0x7000000)
        cpu.mem_map(0x100000, 0x220000)
        cpu.mem_write(BASE + BEGIN, bytes(image[BEGIN:END]))
        cpu.mem_write(BASE + 0x154fc0, bytes(image[0x154fc0:0x155020]))
        for offset in VT:
            self.put(TABLE + offset, BASE + offset)
        self.put(ACTOR, TABLE)
        self.put(ENEMY, TABLE)
        self.put(ACTOR+0x168, TABLE+0x3000)
        self.put(TABLE+0x3008, 1)
        self.put(ACTOR+0x170, ARRAY)
        for i in range(12):
            self.put(ARRAY + i*8, ORBS + i*0x4000)
            self.put(ORBS + i*0x4000, TABLE)
        cpu.hook_add(uc.UC_HOOK_CODE, self.step)

    def put(self, address, value, width=8):
        self.cpu.mem_write(address, (value % (1 << (8*width))).to_bytes(width, 'little'))

    def get(self, address, width=8):
        return int.from_bytes(self.cpu.mem_read(address, width), 'little')

    def reset(self, count=0):
        self.cpu.mem_write(STACK-0x100, bytes(0x2000))
        self.count, self.refills, self.creates = count, 0, 0
        self.state, self.job, self.key, self.level = 8, 3, 123, {39: 1, 320: 1}
        self.launches, self.auth, self.inputs, self.effects, self.ui = [], [], [], [], []
        self.approve = self.valid = self.eligible = self.local = self.supply = True
        self.put(TARGET, ENEMY)
        self.put(UNTIL, 1001, 4)
        self.put(ORBS+0x1f98, 456, 4)
        self.put(ORBS+0x2a60, 0x3f800000, 4)
        for k, v in dict(RSP=STACK, RBP=BP, R15=ACTOR, R12=0, RCX=ACTOR, RDX=ENEMY,
                         RSI=0, RDI=0, R9=0, R14=0, RBX=0, R13=ACTOR+0x41bc).items():
            self.cpu.reg_write(getattr(reg, 'UC_X86_REG_'+k), v)

    def run(self, start, *ends):
        self.stops = ends
        self.cpu.emu_start(BASE + start, BASE+END, count=2400)
        pc = self.cpu.reg_read(reg.UC_X86_REG_RIP)-BASE
        assert pc in ends, hex(pc)
        return pc

    def step(self, cpu, address, size, unused):
        p = address-BASE
        if p in self.stops:
            cpu.emu_stop()
            return
        if p not in VT + (INPUT, CLOCK, INIT, LENGTH, ITEM, CAST, REFILL, CREATE, LAUNCH, POWER, DATA,
                          SOURCE, 0x48a8440, 0x4a31d40):
            assert BEGIN <= p < END or 0x154fc0 <= p < 0x155020, hex(p)
            return
        c, d, r8, r9, sp = (cpu.reg_read(k) for k in (reg.UC_X86_REG_RCX, reg.UC_X86_REG_RDX,
                                      reg.UC_X86_REG_R8, reg.UC_X86_REG_R9, reg.UC_X86_REG_RSP))
        assert sp % 16 == 8, hex(p)
        result = 0
        if p == INPUT:
            assert r8 == (0 if d == 123 else ACTOR+0x14040) and r9 == 0 and self.get(sp+40, 1) == 1
            self.inputs.append(d)
            result = 0 if d == self.key else MASK
        elif p == CLOCK:
            assert c == ACTOR+0xf0
            result = 1000
        elif p == INIT:
            self.put(c, d, 4)
        elif p == 0x2010:
            assert c == ACTOR
            self.auth.append(self.get(d, 4))
            result = self.approve
        elif p == 0x1ec0:
            assert c == ACTOR and (r8 & 255) == 1
            result = SKILL+d
        elif p == DATA:
            assert c == SKILL+39 and d == 0 and r8 == ACTOR
            result = 1500
        elif p == 0x1e00:
            result = self.level[d]
        # Run both native count functions. Include a teammate's orb, a different
        # action and an unrelated object on every inventory walk.
        elif p == LENGTH:
            assert c == ARRAY
            result = self.count+3
        elif p == ITEM:
            assert c == ARRAY and d < self.count+3
            result = self.get(ARRAY+8*d) if d < self.count+2 else 0
        elif p == CAST:
            result = c
        elif p == 0x218 and c != ACTOR:
            result = 3 if c == ORBS+(self.count+1)*0x4000 else 2
        elif p == 0x520:
            result = ENEMY if c == ORBS+self.count*0x4000 else ACTOR
        elif p == REFILL:
            assert (c, d, r8, r9) == (ACTOR, 4, 0, 100)
            assert self.get(sp+40, 4) == self.get(sp+48, 4) == MASK
            self.refills += 1
            self.count += int(self.supply)
        elif p == CREATE:
            assert c == ACTOR and d == 1000
            self.creates += 1
        elif p == POWER:
            assert c == SKILL+123 and d == 0 and r9 & MASK == MASK
            assert self.get(sp+40) == ACTOR and self.get(sp+48, 4) == MASK
            value = cpu.reg_read(reg.UC_X86_REG_XMM2) & MASK
            self.scale = struct.unpack('<f', struct.pack('<I', value))[0]
            result = int(5832 * self.scale)-100
        elif p == LAUNCH:
            assert (c, d, r8) == (ACTOR, ENEMY, 0)
            self.launches.append((r9, self.get(sp+40, 4)))
        elif p == SOURCE:
            result = c-SKILL
        elif p in (0x590, 0x5c0, 0xca0):
            self.effects.append((p, c, d))
            if p == 0xca0:
                assert r8 == BP-0x29 and r9 == 0
        elif p in (0x48a8440, 0x4a31d40):
            self.ui.append((d, r8 & 255) if p == 0x48a8440 else (c-SKILL, d & 255))
        else:
            assert c == (ENEMY if p == 0xd90 else ACTOR)
            result = {0x218: self.state, 0x558: self.local, 0x1160: self.job, 0xa18: self.valid,
                      0x2268: self.eligible, 0xd90: self.valid, 0x2188: TABLE}[p]
        cpu.reg_write(reg.UC_X86_REG_RAX, int(result))
        cpu.reg_write(reg.UC_X86_REG_RIP, self.get(sp))
        cpu.reg_write(reg.UC_X86_REG_RSP, sp+8)
        for k in (reg.UC_X86_REG_RCX, reg.UC_X86_REG_RDX, reg.UC_X86_REG_R8, reg.UC_X86_REG_R9):
            cpu.reg_write(k, 0xdeadbeef)


def casts(t, failed_requests=2):
    for n in range(11):
        t.reset(n)
        t.run(SUPER, FINISH)
        used = min(9, max(2, n))
        assert t.launches == [(used, int(5832*t.scale)-100)] and t.auth == [123]
        assert abs(t.scale-(18+used)/20) < 1e-6 and t.refills == max(0, 2-n)
        assert t.get(TARGET) == 0 and t.get(UNTIL, 4) == MASK
        t.run(SUPER, FINISH)
        assert len(t.launches) == len(t.auth) == 1
        t.reset(n)
        t.run(PRESS, NEXT)
        assert t.refills == int(n == 0) and t.auth == [10] and not t.launches
    for attr in ('eligible', 'valid', 'approve', 'key', 'target', 'expired', 'none', 'supply'):
        t.reset()
        if attr in ('expired', 'none'):
            t.put(UNTIL, 1000 if attr == 'expired' else MASK, 4)
        elif attr == 'target':
            t.put(TARGET, 0)
        else:
            setattr(t, attr, False)
        t.run(SUPER, FINISH, 0x4f81961)
        assert not t.launches and t.refills == (failed_requests if attr == 'supply' else 0)
        assert t.auth == ([123] if attr in ('approve', 'supply') else [])
    for attr in ('approve', 'supply'):
        t.reset()
        setattr(t, attr, False)
        t.run(PRESS, SKIP)
        assert not t.launches and t.refills == int(attr == 'supply')
    print('PASS Super and Press 0..10, native owner/action filters, single use, denied, expired, failed refill')


def hits(t):
    for state in (7, 8, 15, 32, 35, 38, 60, 98, 103, 104, 174, 181, 183, 189, 294):
        t.reset()
        t.put(ACTOR+0x41bc, state, 4)
        t.run(0x4f71688, 0x4f71b0d)
        blocked = state in (38, 60, 98, 104, 181, 183, 189)
        assert t.creates == int(not blocked)
        assert t.get(TARGET) == (0 if blocked else ENEMY)
        assert t.get(UNTIL, 4) == (MASK if blocked else 2500)
    for attr in ('local', 'valid', 'job', 'learned', 'flag', 'empty', 'no_launch'):
        t.reset()
        t.put(ACTOR+0x41bc, 8, 4)
        if attr == 'flag':
            t.cpu.reg_write(reg.UC_X86_REG_R9, 1)
        elif attr == 'empty':
            t.cpu.reg_write(reg.UC_X86_REG_RDX, 0)
        elif attr in ('learned', 'no_launch'):
            t.level[320 if attr == 'learned' else 39] = 0
        else:
            setattr(t, attr, False)
        t.run(0x4f71688, 0x4f7176d if attr in ('learned', 'job') else 0x4f71b0d)
        assert t.creates == int(attr == 'no_launch') and t.get(UNTIL, 4) == 1001
    print('PASS hit callback, native target lifetime, owner, rank, exclusion and legacy branches')


def ordinary(t):
    for state in [*range(256), 295, 0x10025, MASK]:
        t.reset()
        t.state = state
        t.cpu.reg_write(reg.UC_X86_REG_RDI, 1)
        t.run(0x4f80687, 0x4f806f6)
        assert t.cpu.reg_read(reg.UC_X86_REG_RDI) == int(state in (39, 57, 37, 97, 102, 100))
    for key, held in ((39, 0), (320, 0), (0, 0), (0, 1), (320, 1)):
        t.reset()
        t.key = key
        t.cpu.reg_write(reg.UC_X86_REG_RDI, held)
        t.run(0x4f80745, 0x4f8077a if key or held else 0x4f807fe)
        assert t.inputs == ([39] if held or key == 39 else [39, 320])
    for mode in (0, 1):
        t.reset()
        t.cpu.reg_write(reg.UC_X86_REG_R12, ACTOR)
        t.cpu.reg_write(reg.UC_X86_REG_RBX, ACTOR)
        t.run(0x4f6228c, 0x4f622c7)
        t.run(0x4f62874, 0x4f62888)
        t.cpu.reg_write(reg.UC_X86_REG_RSI, mode)
        t.run(0x4f9162b, 0x4f9163f)
        t.cpu.reg_write(reg.UC_X86_REG_RDI, mode)
        t.run(0x4f9174b, 0x4f9177c)
        assert t.ui == [(10, 1), (123, 1), (123, 1), (10, mode), (123, mode)]
    print('PASS 259 held-action states, launch key priority, shared 39 route and UI modes')


def projectile(t):
    for n in range(1, 10):
        t.reset(n)
        power = 0 if n == 1 else 6000
        t.put(BP+0x7f, power, 4)
        t.cpu.reg_write(reg.UC_X86_REG_RBX, 3)
        t.run(0x4f4cc86, 0x4f4cca0)
        assert t.get(BP-9) == (1 if power else 3)
        t.cpu.reg_write(reg.UC_X86_REG_RBX, ARRAY)
        t.cpu.reg_write(reg.UC_X86_REG_R12, ACTOR)
        t.run(0x4f4ce6b, 0x4f4ce9a)
        assert t.effects == [(0x5c0, ORBS, 123 if power else 39)]
        assert t.get(ORBS+0x1f98, 4) == (power or 456)
        assert t.get(ORBS+0x2a60, 4) == (0x3fc00000 if power else 0x3f800000)
        t.put(BP-0x41, ARRAY)
        t.put(BP-0x39, ARRAY+8*n)
        t.cpu.reg_write(reg.UC_X86_REG_R14, n)
        t.cpu.reg_write(reg.UC_X86_REG_RDI, 0)
        t.run(0x4f4cfa5, 0x4f4d028)
        assert t.effects[1:] == [(0x590, ORBS+i*0x4000, 0) for i in range(1, n)] + [(0xca0, ORBS, 3)]
        t.run(0x4f4d02f, 0x4f4d081)
    print('PASS ordinary power unchanged, super source and scale, 1..9 consumption, one projectile')


def main(source, installed):
    if not __debug__:
        raise RuntimeError('Assertions required')
    image = bytearray(source.read_bytes())
    assert sha256(image).hexdigest() == REFERENCE
    for offset, data in windows():
        image[offset:offset+len(data)] = data
    if installed:
        assert image == installed.read_bytes()
    print('C8', sha256(image).hexdigest())
    t = Replay(image)
    for test in (casts, hits, ordinary, projectile):
        test(t)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('source', type=Path)
    parser.add_argument('--installed', type=Path)
    main(**vars(parser.parse_args()))
