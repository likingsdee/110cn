"""Offline 112 re-entry regression, native client code with synthetic actors and ticks."""
from hashlib import sha256
import sys
from unittest.mock import patch

from battle_362_stock import FINAL, OUT, OLD_EXE, ROOT, readback
from test_battle_362_rune import Stock, BASE, ACTOR, OBJ, IMPACT, LEAVE, STATE, bits, x, donor
from test_battle_thirteen_dash import SP, STUB

QUEUE = BASE+STATE+16
OTHER = 0x138000
IGNORE = (0x4a34ec0, 0x4a52cf0, 0xc88e10, 0x5a14ad0)


class Reentry(Stock):
    def __init__(self, image):
        super().__init__(image, donor()[0])
        # Native reset of the 512 regular slots, timer start, gate and 112
        # bookkeeping run in one address space. No copying timers between casts.
        for page in (0x4894000, 0x4a31000, 0x4a33000, 0x4a34000,
                     0x4a35000, 0x4a52000, 0xc88000, 0xb498000, 0xde14000):
            self.u.mem_map(BASE+page, 4096)
            self.u.mem_write(BASE+page, image[page:page+4096])

    def step(self, cpu, address, size, unused):
        if address-BASE in IGNORE:
            # External effect notifications, scene lookup and auxiliary clock.
            sp = cpu.reg_read(x.UC_X86_REG_RSP)
            assert sp % 16 == 8
            cpu.reg_write(x.UC_X86_REG_RAX, 0)
            cpu.reg_write(x.UC_X86_REG_RIP, self.get(sp))
            cpu.reg_write(x.UC_X86_REG_RSP, sp+8)
            return
        super().step(cpu, address, size, unused)

    def setup(self, equipped=True, ms=47000, rate=1):
        self.reset()
        self.install(equipped)
        self.ms = ms
        self.put(OBJ+0x2ac, 1, 4)
        self.put(OBJ+0x1bec, bits(rate), 4)
        self.put(ACTOR+0x5e58+112*24-8, STUB+0x800)
        self.put(STUB+0x808, 1, 4)
        self.put(ACTOR+0x5e58+112*24, OBJ+16)
        self.u.mem_write(OTHER, bytes(0x2000))

    def native(self, rva, obj=OBJ, d=0, r8=0, end=None):
        sp = SP-8
        self.stops = ()
        self.put(sp, STUB+0x308)
        for i, arg in enumerate((self.ms, 0, 0)):
            self.put(sp+40+i*8, arg)
        for reg, value in ((x.UC_X86_REG_RSP, sp), (x.UC_X86_REG_RCX, obj),
                           (x.UC_X86_REG_RDX, d), (x.UC_X86_REG_R8, r8),
                           (x.UC_X86_REG_XMM3, bits(1))):
            self.u.reg_write(reg, value)
        stop = BASE+end if end else STUB+0x308
        self.u.emu_start(BASE+rva, stop, count=18000)
        assert self.u.reg_read(x.UC_X86_REG_RIP) == stop
        if not end:
            assert self.u.reg_read(x.UC_X86_REG_RSP) == SP
        return self.u.reg_read(x.UC_X86_REG_EAX)

    def clear(self):
        self.native(0x4894de0, ACTOR, end=0x4894e51)
        assert not any(self.get(OBJ+off) for off in (0x1a70, 0x1a88, 0x1be4))

    def blocked(self, now):
        self.now = now
        return bool(self.native(0x4a2c290))

    def use(self, now, form=0, event=IMPACT):
        assert not self.blocked(now)
        self.cast(form=form)
        self.native(0x4a33980, OBJ, ACTOR, 1)
        assert self.blocked(now) and self.get(OBJ+0x1a70, 4) == self.ms
        self.now += 240
        self.close(event)
        self.stop(LEAVE)
        return self.get(OBJ+0x1a88, 4)


def original(t):
    for used, wait, expected in ((2, 2000, 47000), (1, 2000, 21501),
                                 (0, 2000, 0), (1, 25000, 0)):
        t.setup()
        for i in range(used):
            t.use(100000+1000*i)
        t.clear()
        left = t.ms-t.use(100000+wait)
        assert left == expected, (used, wait, left)
        print('original: prior uses', used, 'since first cast', wait, 'ms, new first CD', left, 'ms')


def corrected(t):
    n = 0
    for ms, rate in ((47000, 1), (50000, 1), (45000, 1), (40000, 1.25)):
        for used, wait in ((2, 2000), (1, 2000), (0, 2000), (1, 25000), (2, 26000)):
            for form in (0, 1):
                for event in (IMPACT, LEAVE):
                    t.setup(True, ms, rate)
                    for i in range(used):
                        t.use(100000+i*1000, 1-form)
                    t.clear()
                    start = 100000+wait
                    assert t.use(start, form, event) == ms
                    assert not t.blocked(start+1000)
                    t.use(start+1000, 1-form, event)
                    period = int(ms/2/rate)
                    assert t.blocked(start+1001) and t.blocked(start+period)
                    assert not t.blocked(start+period+1)
                    t.use(start+period+1)
                    assert t.blocked(start+2*period+1) and not t.blocked(start+2*period+2)
                    n += 1
    print('PASS', n, 're-entry sequences, both forms, impact/exit, normal refill after re-entry')

    t.setup()
    for i in range(8):
        start = 100000+3000*i
        assert t.use(start) == t.ms
        t.use(start+900)
        assert t.blocked(start+2000)
        t.clear()
    t.setup()
    t.use(100000)
    t.clear()
    assert t.use(100000) == t.ms  # same numerical stamp, new clock
    t.setup()
    t.use(100000)
    t.native(0x4a321c0, OBJ, 0)
    assert t.use(102000) == t.ms
    t.setup(False)
    assert t.use(100000) == 0
    t.clear()
    assert t.use(102000) == 0 and t.blocked(102001)
    t.setup()
    t.use(100000)
    t.clear()
    t.install(False)
    assert t.use(102000) == 0 and t.blocked(102001)
    print('PASS repeated resets, same stamp, zero-duration start, no stone and removal')

    t.setup()
    t.use(100000)
    saved = bytes(t.u.mem_read(QUEUE, 48))
    for code in (112, 397):
        t.put(OTHER+0xa8, code, 4)
        t.put(OTHER+0x1b00, 3, 4)
        t.put(OTHER+0x1a70, 0, 4)
        t.native(0x4a321c0, OTHER, 50000)
        assert t.get(OTHER+0x1a70, 4) == 50000
        assert bytes(t.u.mem_read(QUEUE, 48)) == saved
    # A secondary clock and a form change are not a full reset.
    t.native(0x4a321c0, OBJ, 45000, 1)
    assert bytes(t.u.mem_read(QUEUE, 48)) == saved and t.get(OBJ+0x1a7c, 4) == 45000
    assert t.use(102000, 1) != t.ms and t.blocked(102001)
    assert t.blocked(123500) and not t.blocked(123501)
    for skill, job in ((39, 3), (112, 4)):
        t.clear()
        t.put(OBJ+0xa8, skill, 4)
        t.put(OBJ+0x1b00, job, 4)
        saved = bytes(t.u.mem_read(QUEUE, 48))
        t.native(0x4a321c0, OBJ, 5000)
        assert bytes(t.u.mem_read(QUEUE, 48)) == saved
    print('PASS other instance, skill, class and secondary clock, no refill on form change')


def main():
    if not __debug__:
        raise RuntimeError('assertions required')
    old, before = readback((FINAL/'changes.bin').read_bytes())
    assert sha256(old).hexdigest() == OLD_EXE
    original(Reentry(old))
    del old
    new, after = readback((OUT/'stock.bin').read_bytes())
    assert before.items() <= after.items() and after.keys()-before.keys() == {0xde1407d, 0xde14200}
    print('installed image', sha256(new).hexdigest())
    corrected(Reentry(new))
    from test_battle_362_rune import exercise, handoff
    t = Stock(new, donor()[0])
    exercise(t)
    handoff(new, t)
    sys.path.insert(0, str(ROOT/'Plugins/BattleMage110'))
    try:
        import test_battle_thirteen_timer as timer
        import test_battle_fourteen_chaser as chaser
        timer.verify(new)

        class Cooldown362(chaser.Cooldown):
            def __init__(self, image):
                super().__init__(image)
                # The old fixture stops before the 362 per-orb code page.
                self.cpu.mem_map(BASE+0xde18000, 4096)
                self.cpu.mem_write(BASE+0xde18000, image[0xde18000:0xde19000])
                self.copy += ((0xde18000, 0xde19000),)

        with patch.object(chaser, 'Cooldown', Cooldown362):
            chaser.run(new, True)
    finally:
        sys.path.pop(0)


if __name__ == '__main__':
    main()
