"""Offline checks of the paired C8 -> C8.1 delta and its two approved call sites."""
import argparse
from hashlib import sha256
from pathlib import Path

from test_chaser_eight import (ACTOR, BASE, BP, CREATE, FINISH, NEXT, ORBS, PRESS, REFILL,
                               SKILL, SKIP, STACK, SUPER, TARGET, Replay, casts, hits,
                               ordinary, projectile, reg, windows)
from build_chaser_eight import PAIRED, REVISION

CACHE = ACTOR + 0x13170
OK, NO = 0x48bef20, 0x48bf91e
RSP, RIP = reg.UC_X86_REG_RSP, reg.UC_X86_REG_RIP
RAX, RBX = reg.UC_X86_REG_RAX, reg.UC_X86_REG_RBX
RCX, RDX = reg.UC_X86_REG_RCX, reg.UC_X86_REG_RDX
RDI, R14 = reg.UC_X86_REG_RDI, reg.UC_X86_REG_R14
RBP = reg.UC_X86_REG_RBP


class Revision(Replay):
    def __init__(self, image):
        super().__init__(image)
        self.copy = ((0x4fb0de0, 0x4fb0ea8), (0x4800d70, 0x4800e47), (0x48bdb50, 0x48bdbbc),
                     (0x48bef10, 0x48bef30), (0x155030, 0x155091), (0x489870, 0x4898b0),
                     (0x4741460, 0x4741498), (0x48f22b0, 0x48f22d2))
        for a, b in self.copy:
            self.cpu.mem_write(BASE+a, bytes(image[a:b]))
        self.cpu.mem_map(BASE+0xb00d000, 0x1000)
        self.cpu.mem_map(BASE+0x8a11000, 0x1000)
        self.cpu.mem_write(BASE+0x8a11c20, bytes(image[0x8a11c20:0x8a11c34]))

    def reset(self, count=0):
        super().reset(count)
        self.put(CACHE, 9, 4)
        self.commits = []
        self.has_room = None
        self.supervised = False
        self.refill_limit = 2
        self.level.update({40: 1, 395: 1})
        self.put(ACTOR+0x127b4, 4, 4)

    def step(self, cpu, address, size, unused):
        p = address-BASE
        if p in self.stops:
            cpu.emu_stop()
            return
        read, write = cpu.reg_read, cpu.reg_write
        if p == 0x2010:
            assert read(RCX) == ACTOR
            self.caller = cpu.context_save()
            self.auth.append(self.get(read(RDX), 4))
            self.supervised = True
            write(RIP, BASE+0x4fb0de0)
        elif p == 0x4fb0dfb:
            # Native prologs, call instructions, cast record and saved PCs.
            # External conditions up to the approval gate are modeled explicitly.
            write(RIP, BASE+0x4fb0e9c)
        elif p == 0x4800d8a:
            write(RIP, BASE+0x4800e3b)
        elif p == 0x48bdbbb:
            assert read(R14) == ACTOR and self.get(read(RSP)+0x54, 4) == self.auth[-1]
            write(RAX, 0)
            write(RBX, int(self.approve))
            write(RIP, BASE+0x48bef10)
        elif p in (OK, NO):
            assert self.supervised
            if p == OK:
                self.commits.append((self.auth[-1], self.count))
            self.supervised = False
            cpu.context_restore(self.caller)
            write(RAX, int(p == OK))
            write(RIP, self.get(read(RSP)))
            write(RSP, read(RSP)+8)
        elif p == REFILL:
            assert self.supervised or self.creates
            assert not self.commits and self.approve
            assert (read(RCX), read(RDX), read(reg.UC_X86_REG_R8),
                    read(reg.UC_X86_REG_R9)) == (ACTOR, 4, 0, 100)
            assert self.get(read(RSP)+40, 4) == self.get(read(RSP)+48, 4) == 0xffffffff
            assert self.get(CACHE, 4) == self.count
            if self.supervised:
                self.refills += 1
            self.generation = cpu.context_save()
        elif p == 0x4f52198:
            # Substitute the sorted vector of this actor's ready objects. The
            # independent 0x4f64510 walk is exercised before the generation call.
            frame = read(RBP)
            self.put(frame-0x51, 0x210000)
            self.put(frame-0x49, 0x210000+8*self.count)
            write(RIP, BASE+0x4f523bf)
        elif p == 0x4d5fb80:
            self.reply(self.count-1)
        elif p == CREATE:
            assert self.get(CACHE, 4) == self.count
            self.creates += 1
        elif p == 0x51ed6a0:
            self.reply(999)
        elif p == 0x4a21880:
            assert read(RCX) == SKILL+40
            write(reg.UC_X86_REG_XMM0, 0)
            self.reply(0)
        elif p == 0x4f64250:
            self.put(read(reg.UC_X86_REG_R9), -1, 4)
            self.reply(100)
        elif p in (0x4f69b00, 0x4a2c570):
            self.reply(0)
        elif p == 0x4a20080 and read(RCX) == SKILL+320:
            assert read(reg.UC_X86_REG_R8) == ACTOR
            self.reply({0: 9, 4: 130, 9: 1}[read(RDX)])
        elif p in (0x4f52ace, 0x4f52e61):
            self.has_room = p == 0x4f52ace
            cpu.context_restore(self.generation)
            if self.has_room and self.supply and self.refills <= self.refill_limit:
                self.count += 1
            write(RIP, self.get(read(RSP)))
            write(RSP, read(RSP)+8)
        elif any(a <= p < b for a, b in self.copy):
            return
        else:
            super().step(cpu, address, size, unused)

    def reply(self, value):
        sp = self.cpu.reg_read(RSP)
        self.cpu.reg_write(RAX, value)
        self.cpu.reg_write(RIP, self.get(sp))
        self.cpu.reg_write(RSP, sp+8)


def hit_supply(t):
    for buff in (0, 0x240000):
        for n in (0, 1, 8, 9):
            t.reset(n)
            t.level[40] = 1 if buff else 0
            t.put(ACTOR+0x12788, buff)
            t.put(ACTOR+0x41bc, 8, 4)
            t.run(0x4f71688, 0x4f71b0d)
            assert t.creates == 1 and t.count == min(n+1, 9)
            assert t.has_room is (True if n < 9 else None)
    t.put(ACTOR+0x12788, 0)
    print('PASS hit through native generation threshold and capacity, 40 on/off fixtures')


def approval(t):
    for n in range(11):
        for action, end, skill, minimum in ((PRESS, NEXT, 10, 1), (SUPER, FINISH, 123, 2)):
            t.reset(n)
            t.run(action, end)
            assert t.commits == [(skill, max(n, minimum))]
            assert t.refills == max(0, minimum-n)
            assert t.get(CACHE, 4) == max(n, minimum)
            t.reset(n)
            t.approve = False
            t.run(action, FINISH if action == SUPER else SKIP)
            assert not t.commits and not t.refills and not t.launches
    for action, n, limit in ((SUPER, 1, 0), (SUPER, 0, 0), (SUPER, 0, 1), (PRESS, 0, 0)):
        t.reset(n)
        t.refill_limit = limit
        t.run(action, FINISH if action == SUPER else SKIP)
        assert not t.launches and not t.commits and t.refills == limit+1
        assert t.get(TARGET) != 0
        t.refill_limit = 4
        t.run(action, FINISH if action == SUPER else NEXT)
        assert len(t.commits) == 1
    print('PASS approved inventory first, no commit on refusal/delayed/partial spawn, retry')


def isolated(t):
    for skill in (*range(512), 0x1000a, 0x1007b, 0xffffffff):
        for approved in (0, 1):
            t.reset()
            t.put(STACK+0x54, skill, 4)
            t.cpu.reg_write(RBX, approved)
            for off, pc in ((0x5a8, 0x4800e46), (0x618, 0x4fb0ea7),
                            (0x658, 0x4f8103f if skill == 10 else 0x4f818c0)):
                t.cpu.reg_write(RAX, 0)
                t.put(BP+off, BASE+pc+1)
                t.run(0x48bef10, OK if approved else NO)
                t.put(BP+off, BASE+pc)
            if skill not in (10, 123):
                t.cpu.reg_write(RAX, 0)
                t.run(0x48bef10, OK if approved else NO)
            assert not t.refills and t.get(CACHE, 4) == 9
    print('PASS 515 skill IDs x 2 decisions, each foreign caller frame, high-bit aliases')


def refresh(t):
    for n in (0, 1, 4, 9):
        t.reset(n)
        t.cpu.reg_write(reg.UC_X86_REG_R12, ACTOR)
        t.put(BP+7, 0x220000)
        t.put(BP+15, 0x220000+n*8)
        t.run(0x4f62270, 0x4f622c8)
        assert t.get(CACHE, 4) == n and t.ui == [(10, 1), (123, 1)]
        t.cpu.reg_write(RBX, ACTOR)
        t.cpu.reg_write(RAX, n)
        t.run(0x4f62a9b, 0x4f62aae)
        assert t.ui[-1] == (10, 1)
    for start, end in ((0x4f4d0a4, 0x4f4d0ea), (0x4f622c8, 0x4f62312)):
        t.reset()
        t.run(start, end)
    print('PASS last orb / skill-list refresh / original empty vector cleanup')


def coefficient(t, revised):
    for power in (0, 5732, 6023, 7773):
        t.reset()
        t.cpu.reg_write(RCX, ORBS)
        t.cpu.reg_write(RDX, ORBS+0x1f88)
        t.run(0x4741460, 0x48989f)
        assert t.get(ORBS+0x9c8, 4) == 456
        t.cpu.reg_write(RSP, STACK)
        t.cpu.reg_write(RBP, BP)
        t.cpu.reg_write(RBX, ORBS)
        t.put(BP+0x7f, power, 4)
        t.put(ORBS+0x9cc, 0x12121212, 4)
        t.run(0x4f4d03d, 0x4f4ce7e)
        assert t.get(ORBS+0x1f98, 4) == (power or 456)
        assert t.get(ORBS+0x9c8, 4) == ((power or 456) if revised else 456)
        assert t.get(ORBS+0x9cc, 4) == 0x12121212
    print('PASS native publication and', 'C8.1 updated live copy' if revised else 'C8 stale live copy reproduced')


def last_orb(t, revised):
    # Begin at the cap. An empty vector must replace the previous cached count
    # before the same skill-320 limit test is attempted with index zero.
    t.reset()
    t.cpu.reg_write(reg.UC_X86_REG_R12, ACTOR)
    t.run(0x4f62270, 0x4f622c8)
    assert t.get(CACHE, 4) == (0 if revised else 9)
    t.put(STACK+0x1d0, 0, 4)
    t.cpu.reg_write(RDI, ACTOR)
    t.run(0x4f52a93, 0x4f52ace if revised else 0x4f52e61)
    print('PASS empty inventory', 'C8.1 permits generation' if revised else 'C8 stale-cap refusal reproduced')


def main(source, installed):
    if not __debug__:
        raise RuntimeError('Assertions required')
    image = bytearray(source.read_bytes())
    assert sha256(image).hexdigest() == PAIRED
    before = Revision(image)
    coefficient(before, False)
    last_orb(before, False)
    for start, block in windows(REVISION):
        image[start:start+len(block)] = block
    if installed:
        assert image == installed.read_bytes()
    print('C8.1', sha256(image).hexdigest())
    t = Revision(image)
    coefficient(t, True)
    last_orb(t, True)
    for test in (refresh, approval, hit_supply, hits, ordinary, projectile, isolated):
        test(t)
    casts(t, failed_requests=1)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('source', type=Path)
    parser.add_argument('--installed', type=Path)
    main(**vars(parser.parse_args()))
