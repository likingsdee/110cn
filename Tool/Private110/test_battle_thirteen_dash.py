"""Offline C13 skill 112 tests. Run native X/Y speed, brake and deadline arithmetic."""
from argparse import ArgumentParser
from pathlib import Path
from struct import pack, unpack

from unicorn import Uc, UC_ARCH_X86, UC_MODE_64, UC_HOOK_CODE
from unicorn import x86_const as x
from battle_thirteen_dash import changes, START, IMPACT, LEAVE

BASE = 0x140000000
ACTOR, TABLE, CTRL, MOTION, STUB, SP = 0x100000, 0x120000, 0x124000, 0x125000, 0x128000, 0x135000
MOCK = (0x68f4140, 0x2a744c0, 0x2a75a20, 0x4a3fc70, 0x4973340,
        0x4970be0, 0x496cb70, 0x4f69b00, 0x4a20080, 0x5a04740)
NATIVE = {0x15d8: 0x47dc0c0, 0x1600: 0x47fb620, 0x15f8: 0x47dbb10}


class Dash:
    def __init__(self, image, edits):
        u = self.u = Uc(UC_ARCH_X86, UC_MODE_64)
        u.mem_map(ACTOR, 0x40000)
        pages = {p & ~4095 for p in (*MOCK, *NATIVE.values(), 0x47dbec0, 0x48a50e0,
                 0x47216f0, 0x4970e70, 0x748c734, 0x749ccd0, 0x7e2b4c4, *edits)}
        for page in pages:
            u.mem_map(BASE+page, 4096)
            u.mem_write(BASE+page, image[page:page+4096])
        for p, code in edits.items():
            u.mem_write(BASE+p, code)
        self.put(ACTOR, TABLE)
        self.put(ACTOR+0x148, CTRL)
        self.put(CTRL+8, MOTION)
        self.put(MOTION, TABLE)
        for slot in (0x558, 0x568, 0x2d0, 0x1df0, 0x2338, 0x15f0, 0x18, 0xe78, 0x970, 0x448, 0x440):
            self.put(TABLE+slot, STUB+slot)
        for slot, rva in NATIVE.items():
            self.put(TABLE+slot, BASE+rva)
        u.hook_add(UC_HOOK_CODE, self.step)

    def put(self, address, value, n=8):
        self.u.mem_write(address, (value % (1 << (8*n))).to_bytes(n, 'little'))

    def get(self, address, n=8):
        return int.from_bytes(self.u.mem_read(address, n), 'little')

    def step(self, u, address, size, _):
        read, write = u.reg_read, u.reg_write
        p, slot = address-BASE, address-STUB
        if p in self.stops:
            u.emu_stop()
            return
        if p not in MOCK and not 0 <= slot < 0x2400:
            return
        sp, actor, axis = map(read, (x.UC_X86_REG_RSP, x.UC_X86_REG_RCX, x.UC_X86_REG_EDX))
        assert sp % 16 == 8
        result = 0
        if slot in (0x558, 0x568, 0x2d0, 0x1df0, 0x2338, 0x15f0):
            assert actor == ACTOR
            result = {0x558: self.local, 0x568: 1, 0x2d0: self.face, 0x1df0: self.key}.get(slot, 0)
            if slot == 0x1df0:
                assert axis == 0
                self.polls += 1
        elif slot in (0xe78, 0x970, 0x448, 0x440):
            assert actor == ACTOR
            if slot == 0xe78:
                assert axis == 30 and self.speed == [0, 0]
                result = 0x5577
            if slot == 0x970:
                assert axis == 0x5577
                self.impacts += 1
        elif p == 0x496cb70:
            assert actor == CTRL and axis == 2
            result = self.z
        elif p == 0x4f69b00:
            assert actor == ACTOR
            result = self.form
        elif p in (0x4973340, 0x4970be0):
            assert actor == CTRL and axis in (0, 1)
            if p == 0x4973340:
                bits = read(x.UC_X86_REG_XMM2) & 0xffffffff
                self.speed[axis] = unpack('<f', pack('<I', bits))[0]
                self.writes.append((axis, self.speed[axis]))
            else:
                accel = read(x.UC_X86_REG_R8D)
                self.put(MOTION+0x2c+axis*4, accel, 4)
                self.put(MOTION+0x38+axis*4, -1, 4)
        elif slot == 0x18:
            assert actor == MOTION
            write(x.UC_X86_REG_XMM0, unpack('<I', pack('<f', self.speed[axis]))[0])
        else:
            assert p in MOCK
        u.mem_write(sp+8, b'X'*32)
        for r in ('RCX', 'RDX', 'R8', 'R9', 'R10', 'R11'):
            write(getattr(x, 'UC_X86_REG_'+r), 0)
        write(x.UC_X86_REG_RAX, result)
        write(x.UC_X86_REG_RIP, self.get(sp))
        write(x.UC_X86_REG_RSP, sp+8)

    def run(self, entry, *stops):
        self.stops = stops
        u = self.u
        for name, val in dict(RSP=SP, RBP=SP+0x100, R14D=0xffffffff, R15D=0, R12=ACTOR,
                              RCX=ACTOR if entry == LEAVE else 3, RSI=ACTOR, RDI=0xdead).items():
            u.reg_write(getattr(x, 'UC_X86_REG_'+name), val)
        u.emu_start(BASE+entry, 0, count=8000)
        assert u.reg_read(x.UC_X86_REG_RIP)-BASE in stops
        assert u.reg_read(x.UC_X86_REG_RSP) == SP
        assert u.reg_read(x.UC_X86_REG_R12) == ACTOR

    def cast(self, face=1, key=1, z=0, local=1, form=0, job=3, prior=4):
        self.face, self.key, self.z, self.local, self.form = face, key, z, local, form
        self.polls, self.writes, self.speed, self.impacts = 0, [], [0, 0], 0
        self.put(ACTOR+0x12a8c, 12345, 4)
        self.put(ACTOR+0x9c8, 0, 4)
        self.u.mem_write(ACTOR+0x4200, bytes(0x60))
        for offset, value in [(0x572c, job), (0x4250, 1000), (0x4240, prior), (0x4244, 4)]:
            self.put(ACTOR+offset, value, 4)
        self.put(MOTION+0x38, -1, 4)
        self.run(START, 0x4fa6d41 if form else 0x4fa6d75)
        assert self.u.reg_read(x.UC_X86_REG_R8D) == (373 if form else 57)
        assert self.polls == int(job == 3 and local and not z and face in (0, 1))
        moving = self.polls and key == face
        sign = (1 if face else -1) if moving else 0
        assert self.speed == [sign*500, 0], self.speed
        assert self.get(MOTION+0x2c, 4) == (-sign*800) & 0xffffffff
        assert self.get(MOTION+0x38, 4) == (625 if sign else 0xffffffff)

    def stop(self, entry):
        n = self.polls
        if entry == IMPACT:
            self.run(IMPACT, 0x4fa765c if self.form else 0x4fa76df)
            assert self.u.reg_read(x.UC_X86_REG_R8D) == (375 if self.form else 58)
            assert self.impacts == 1 and self.get(ACTOR+0x9c8, 4) == 12345
        else:
            self.run(LEAVE, 0x4f6dc1a)
            assert bool(self.u.reg_read(x.UC_X86_REG_EFLAGS) & 64) == (not self.get(ACTOR+0x129f8, 4))
        assert self.u.reg_read(x.UC_X86_REG_RCX) == ACTOR
        assert self.polls == n


def main(source, installed=None):
    image = source.read_bytes()
    edits = changes(image)
    if installed:
        with installed.open('rb') as f:
            for at, code in edits.items():
                f.seek(at)
                assert f.read(len(code)) == code, hex(at)
    t = Dash(image, edits)
    for form in (0, 1):
        for face in (0, 1):
            for key in (0, 1, 2, 3, 4):
                for prior in (face, 1-face, 4):
                    for event in (IMPACT, LEAVE):
                        t.cast(face, key, form=form, prior=prior)
                        t.form, t.key = (1-form if prior == 4 else form), 1-key
                        t.put(ACTOR+0x129f8, 3 if event == IMPACT else 0, 4)
                        before = len(t.writes)
                        t.stop(event)
                        assert t.impacts == int(event == IMPACT)
                        assert t.speed == [0, 0] and not t.get(MOTION+0x2c, 4)
                        assert not t.get(ACTOR+0x4218, 1)
                        assert bool(len(t.writes)-before) == (face == key)
                        after = len(t.writes)
                        t.stop(LEAVE)
                        assert len(t.writes) == after
    for args in ({'z': 1}, {'z': -1}, {'face': 4, 'key': 4}, {'job': 2}, {'local': 0}):
        t.cast(**args)
        assert t.speed == [0, 0] and not t.polls
    t.cast()
    t.put(ACTOR+0x4210, -1500, 4)
    t.stop(LEAVE)
    assert t.speed == [500, 0]
    print('PASS 112 directional motion: 120 cast/impact/interrupt combinations, '
          'native speeds +500/-500, 625 ms limit, Y=0, no secondary key poll, '
          'airborne/remote/non-BM unchanged, distinct motion preserved')


if __name__ == '__main__':
    parser = ArgumentParser()
    parser.add_argument('source', type=Path)
    parser.add_argument('installed', type=Path, nargs='?')
    main(**vars(parser.parse_args()))
