"""Replay the Press input across updates, separating a posted orb from a ready one."""
import argparse
from hashlib import sha256
from pathlib import Path

from test_chaser_eight import (ACTOR, ARRAY, BASE, BP, CLOCK, FINISH, INPUT, MASK,
                              NEXT, SKIP, STACK, SUPER, TABLE, reg)
from test_chaser_eight_one import (CACHE, RCX, RDI, RDX, RIP, RSP, approval, casts,
                                   coefficient, hit_supply, hits, isolated, last_orb,
                                   ordinary, projectile, refresh)
from test_chaser_eight_two import InputGate, input_checks
from build_chaser_eight import C82, press_windows

SLOT = BASE + 0xca55400
POLL = 0x4f80fca
RESULT = '9b4ca9ca4f914e5302edc571a83ba2e6b295d5872c73f3872db5703d93dd66a5'


class PressReplay(InputGate):
    def __init__(self, image):
        super().__init__(image)
        self.cpu.mem_map(BASE+0x7467000, 0x1000)
        self.cpu.mem_write(BASE+0x7467000, bytes(image[0x7467000:0x7468000]))
        self.cpu.mem_map(BASE+0xca55000, 0x1000)
        self.copy += ((0x7467c20, 0x7467e60),)

    def reset(self, count=0):
        super().reset(count)
        self.cpu.mem_write(SLOT, bytes(48))
        self.put(ACTOR+0x170, ARRAY)
        self.put(ACTOR+0x168, TABLE+0x3000)
        self.put(ACTOR+0x41bc, 8, 4)
        self.now, self.late, self.lose = 1000, False, False

    def step(self, cpu, address, size, unused):
        p = address-BASE
        read, write = cpu.reg_read, cpu.reg_write
        if p == INPUT and read(RDX) == 10:
            assert read(RCX) == TABLE and read(reg.UC_X86_REG_R8) == 0
            assert read(reg.UC_X86_REG_R9) == 0 and self.get(read(RSP)+40, 1) == 1
            self.inputs.append(10)
            self.reply(0 if self.key == 10 else MASK)
        elif p == CLOCK:
            assert read(RCX) == ACTOR+0xf0
            self.reply(self.now & MASK)
        elif p == 0x4f52ace and self.late:
            # Model successful submission, execute the native cache/UI update.
            # Deliberately keep the new object out of the scene's ready set.
            assert read(RDI) == ACTOR and not self.supply
            write(RIP, BASE+0x4f52e17)
        elif p == 0x4f52e50 and self.late:
            super().step(cpu, BASE+0x4f52ace, size, unused)
        else:
            if p == 0x2010 and self.lose:
                self.count = 0
            super().step(cpu, address, size, unused)

    def press(self, key=False, elapsed=16):
        self.now += elapsed
        self.key = 10 if key else 0
        self.cpu.reg_write(RSP, STACK)
        self.cpu.reg_write(reg.UC_X86_REG_RBP, BP)
        self.cpu.reg_write(reg.UC_X86_REG_R15, ACTOR)
        self.cpu.reg_write(reg.UC_X86_REG_RSI, 0)
        return self.run(POLL, SKIP, NEXT)

    def post(self, revised=True, now=1000):
        self.reset()
        self.late, self.supply, self.now = True, False, now
        assert self.press(True, 0) == SKIP and self.get(CACHE, 4) == 1
        assert self.count == 0 and self.auth == [10] and not self.commits
        assert self.get(SLOT) == (ACTOR if revised else 0)
        if revised:
            assert self.get(SLOT+28, 4) == now and self.get(SLOT+32, 4) == 32


def delayed(t):
    for delay in (0, 1, 16, 70, 249):
        for start in (1000, MASK-7):
            t.post(now=start)
            t.count = 1
            assert t.press(False, delay) == NEXT
            assert t.press() == SKIP and not t.get(SLOT)
            assert t.refills == 1 and t.commits == [(10, 1)] and t.auth == [10, 10]
    t.post()
    for key in (False, True, True, False):
        assert t.press(key) == SKIP and t.get(SLOT) == ACTOR
    t.count = 1
    assert t.press(True) == NEXT and not t.get(SLOT)
    assert t.press() == SKIP and t.commits == [(10, 1)] and t.refills == 1
    print('PASS one input across delayed readiness, tick wrap, repeated inputs, single commit')

    for condition in ('state', 'scene', 'handle', 'eligible', 'local', 'timeout', 'paused',
                      'denied', 'lost', 'reversed'):
        t.post()
        if condition == 'state':
            t.put(ACTOR+0x41bc, 9, 4)
        elif condition == 'scene':
            t.put(ACTOR+0x170, 0)
        elif condition == 'handle':
            t.put(ACTOR+0x168, 0)
        elif condition == 'eligible':
            t.eligible = False
        elif condition == 'local':
            t.local = False
        elif condition == 'paused':
            for _ in range(32):
                assert t.press(False, 0) == SKIP
        elif condition == 'denied':
            t.approve = False
        elif condition == 'lost':
            t.lose = True
        t.count = 1
        assert t.press(False, {'timeout': 250, 'reversed': -1}.get(condition, 1)) == SKIP
        assert not t.get(SLOT) and not t.commits and t.refills == 1, condition
        t.approve = t.eligible = t.local = True
        assert t.press() == SKIP and not t.commits
    t.post()
    t.put(SLOT, ACTOR+8)
    t.count = 1
    assert t.press() == SKIP and t.get(SLOT) == ACTOR+8 and not t.commits
    t.post()
    t.count = 1
    assert t.press(True, 251) == NEXT and t.commits == [(10, 1)]
    print('PASS action, scene, owner, eligibility, timeout, frozen clock, expired fresh key, refusal, lost orb')

    t.reset()
    t.supply = False
    assert t.press(True) == SKIP and not t.get(SLOT)
    t.count = 1
    assert t.press() == SKIP and not t.commits
    t.reset()
    t.late, t.supply = True, False
    t.run(SUPER, FINISH)
    assert not t.get(SLOT) and not t.commits and not t.launches
    for n in range(11):
        t.reset(n)
        assert t.press() == SKIP and not t.auth
        assert t.press(True) == NEXT and t.commits == [(10, max(n, 1))]
        assert t.refills == int(n == 0) and not t.get(SLOT)
    print('PASS no post, no Super retry, immediate Press with 0..10 ready')


def main(source, installed):
    if not __debug__:
        raise RuntimeError('Assertions required')
    image = bytearray(source.read_bytes())
    assert sha256(image).hexdigest() == C82
    old = PressReplay(image)
    old.post(False)
    old.count = 1
    assert old.press() == SKIP and not old.commits
    assert old.press(True) == NEXT and old.commits == [(10, 1)]
    print('PASS C8.2 second press reproduced with delayed ready object')
    for addr, data in press_windows(image):
        image[addr:addr+len(data)] = data
    assert sha256(image).hexdigest() == RESULT
    if installed:
        assert image == installed.read_bytes()
    t = PressReplay(image)
    delayed(t)
    input_checks(t, True)
    coefficient(t, True)
    last_orb(t, True)
    for test in (refresh, approval, hit_supply, hits, ordinary, projectile, isolated):
        test(t)
    casts(t, failed_requests=1)
    print('PASS C8.3', RESULT)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('source', type=Path)
    parser.add_argument('--installed', type=Path)
    main(**vars(parser.parse_args()))
