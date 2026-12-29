"""Offline 362/112 regression. Run with Lab/BattleMage-C6/deps on PYTHONPATH.

With no arguments, use an in-memory overlay on Timing and Stage. replay(b,
image) accepts the actual candidate archive and EXE bytes. The 110 static
field search, additive option loop, charge code and both primary clock
operations run from the executable. Actor/equipment list construction,
other effect systems and clock ticks use controlled fixtures.
"""
from tempfile import TemporaryDirectory
import sys
from battle_362_rune import (BASE_STATIC, DRAGON, HIT, LAB, SKILL, TEXT, UNIQUE, changes,
                            decode, donor, exe_changes, labels, mapped_options, options, tokens, verify)
from battle_stage_talisman import STATE, replace_labels
from test_battle_stage_talisman import ACTOR, BASE, CTRL, IMPACT, LEAVE, OBJ, STUB, TABLE, Charges, bits, x

STATIC = 0x4a20080
# The getter applies independent actor/scene options around its own table
# lookup. Keep the player's other modifiers neutral in this fixture.
FLOAT2 = (0x4a17a30, 0x4a15d10, 0x4a13c30, 0x4a16d20, 0x4a1f770)
FLOAT3 = (0x4a259a0, 0x4a1bd90, 0x4a16850)
EMPTY = (0x4a1e130, 0x5a04740, 0x14ca70)
ROOT, MOD = 0x132000, 0x132200


class Stock(Charges):
    def __init__(self, image, values):
        self.values = values
        pages = (*FLOAT2, *FLOAT3, *EMPTY, 0x45eeab0, 0xb00200c, 0x8619580)
        super().__init__(image, {rva: b'' for rva in pages})
        self.put(TABLE+0x90, STUB+0x90)

    def reset(self):
        super().reset()
        self.reads = []
        self.inside = False
        self.install(False)

    def install(self, equipped, values=None):
        # Native ordered map of base static values and one static +1 entry.
        # No mocked "equipped" result is supplied to the native getter.
        left, root, right = ROOT+64, ROOT+128, ROOT+192
        self.put(OBJ+0x1160, ROOT)
        self.put(OBJ+0x1190, ROOT+256)
        for head, top in [(ROOT, root), (ROOT+256, ROOT+256)]:
            self.put(head+8, top)
            self.put(head+0x19, 1, 1)
        for index, (node, value) in enumerate(zip((left, root, right), values or self.values, strict=True)):
            self.put(node, left if node == root else ROOT)
            self.put(node+16, right if node == root else ROOT)
            self.put(node+0x19, 0, 1)
            self.put(node+0x1c, BASE_STATIC+index, 4)
            self.put(node+0x20, value, 4)
        self.put(OBJ+0x14c8, MOD)
        self.put(OBJ+0x14d0, MOD+16*int(equipped))
        for j, value in enumerate((0, BASE_STATIC, 0, 1)):
            self.put(MOD+j*4, value, 4)

    def step(self, u, address, size, unused):
        p = address-BASE
        read, write = u.reg_read, u.reg_write
        if p == STATIC and read(x.UC_X86_REG_RCX) == OBJ:
            field = read(x.UC_X86_REG_EDX)
            assert field in (BASE_STATIC, BASE_STATIC+1, BASE_STATIC+2)
            assert read(x.UC_X86_REG_R8) == ACTOR
            assert not self.inside and read(x.UC_X86_REG_RSP) % 16 == 8
            self.inside = True
            self.reads.append(field)
            return
        if self.inside:
            if p == 0x4a20685:
                self.inside = False
                return
            if p in FLOAT2:
                write(x.UC_X86_REG_XMM0, read(x.UC_X86_REG_XMM2))
            elif p in FLOAT3:
                write(x.UC_X86_REG_XMM0, read(x.UC_X86_REG_XMM3))
            elif p not in EMPTY and address != STUB+0x90:
                return
            sp = read(x.UC_X86_REG_RSP)
            assert sp % 16 == 8
            write(x.UC_X86_REG_RAX, int(address == STUB+0x90))
            write(x.UC_X86_REG_RIP, self.get(sp))
            write(x.UC_X86_REG_RSP, sp+8)
            return
        return super().step(u, address, size, unused)


def configuration(b, item, lit):
    if item is None:
        return False, 50000
    d = decode(b, tokens(b, DRAGON[item][0]))
    split = d.index('[add talisman option]')
    groups = options(d[:split])+(options(d[split:]) if lit else [])
    assert options(d) == mapped_options(item)
    active = cd = 0
    attacks = []
    for group in groups:
        for _, _, _, tag, index, op, value in group:
            if tag == '[static]':
                assert (index, op) == (BASE_STATIC, '+')
                active += value
            elif tag == '[cooltime]':
                assert index == 0 and op == '%'
                cd += value
            elif tag == '[level]':
                assert (index, op) == (HIT, '%')
                attacks.append(value)
            else:
                assert item not in UNIQUE and tag == '[skill attack data]'
    if item in UNIQUE:
        assert active == 1 and attacks == [-42.5]+([UNIQUE[item]] if lit else [])
        assert cd == (-10 if lit else 0)
    else:
        assert active == 0 and not attacks and cd == (-11 if lit else 0)
    return bool(active), int(500*(100+cd))


def exercise(t):
    n = 0
    for ms, rate in [(50000, 1), (45000, 1), (40000, 1.25), (28000, 2), (50000, .5)]:
        period = int(ms/2/rate)
        for form in (0, 1):
            for event in (IMPACT, LEAVE):
                for delta in (800, 3200, period-400):
                    start = 100000
                    t.reset()
                    t.install(True)
                    t.release(start, ms, rate, form, event)
                    assert t.credits == [ms] and t.remaining(start+delta) <= 0
                    t.release(start+delta, ms, rate, 1-form, event)
                    assert t.remaining(start+period) > 0
                    # At half speed the legacy integer timer advances only
                    # every second millisecond. Never release a tick early.
                    tick = 2 if rate == .5 else 1
                    assert t.remaining(start+period+tick) <= 0
                    t.release(start+period+tick, ms, rate, form, event)
                    assert t.remaining(start+2*period+1) > 0
                    assert t.remaining(start+2*period+2) <= 0
                    t.release(start+3*period+1000, ms, rate, 1-form, event)
                    assert len(t.credits) == 4 and t.credits[-1] == ms
                    assert t.reads == [21, 22, 23]*4
                    n += 1
    for bad in ([0, 3, 25000], [0, 2, 0], [0, 2, 25001]):
        t.reset()
        t.install(True, bad)
        t.release(100000, 50000)
        assert not t.credits
    t.reset()
    t.install(True, [0, 2, 20000])
    t.release(100000, 50000)
    t.release(105000, 50000)
    assert t.remaining(120000) == 1 and t.remaining(120001) == 0
    # 20% of the first refill completed before a change to 22500 ms.
    t.reset()
    t.install(True)
    t.release(100000, 50000)
    t.release(105000, 45000)
    assert t.remaining(123000) == 1 and t.remaining(123001) == 0
    t.reset()
    t.install(True)
    t.release(100000, 50000)
    t.release(100000, 50000)
    assert t.credits == [50000]
    guards = ('missing', 'id', 'catalogue', 'off', 'job', 'class', 'mode', 'remote',
              'air', 'stale', 'pause', 'zero-rate', 'credit', 'owner', 'special')
    for case in guards:
        t.reset()
        t.install(case != 'off')
        if case == 'class':
            t.put(ACTOR+0x5720, 2, 4)
        if case == 'mode':
            t.put(ACTOR+0xff0d, 1, 1)
        t.cast(job=2 if case == 'job' else 3, local=int(case != 'remote'), z=int(case == 'air'))
        t.timer(t.now, -1 if case == 'special' else 50000)
        t.now += 6500 if case == 'stale' else 200
        if case == 'missing':
            t.obj = 0
        if case == 'owner':
            t.put(BASE+STATE+8, CTRL+0x100)
        for key, offset, value in [('id', 0xa8, 66), ('catalogue', 0x1b00, 4), ('pause', 0x1b58, t.now),
                                   ('zero-rate', 0x1bec, 0), ('credit', 0x1a88, 250)]:
            if key == case:
                t.put(OBJ+offset, value, 4)
        before = bytes(t.u.mem_read(OBJ, 0x2000))
        t.close(IMPACT)
        t.stop(LEAVE)
        assert not t.credits and bytes(t.u.mem_read(OBJ, 0x2000)) == before, case
    print('PASS 112:', n, 'sequences, strict > period, duplicate, rate change,', len(guards), 'guards')


def handoff(image, t):
    """Run 110 slot lookup, native timer initialization and use gate in a second emulator."""
    sys.path.insert(0, str(LAB.parent/'server/Plugins/BattleMage110'))
    try:
        import test_battle_fourteen_chaser as clocks
    finally:
        sys.path.pop(0)
    gate = clocks.Cooldown(image)
    actor, skill = clocks.ACTOR, 0x24c000
    for ms in (50000, 45000):
        gate.reset()
        gate.cpu.mem_write(skill, bytes(0x2000))
        slot = actor+0x8e48+112*24
        gate.put(slot+8, clocks.TABLE+0x3000)
        gate.put(slot+16, skill+16)
        for off, v in ((0xa8, 112), (0x1b00, 3), (0x2ac, 1), (0x1bec, bits(1))):
            gate.put(skill+off, v, 4)
        gate.put(actor+0x5720, 3, 4)
        gate.put(actor+0x572c, 3, 4)
        assert gate.skill(112) == skill
        t.reset()
        t.install(True)
        tick = ms//2+1
        for start, ready in ((100000, 100000), (105000, 100000+tick), (100000+tick, 100000+2*tick)):
            gate.now = start
            assert not gate.blocked(112)
            gate.native(0x4a33980, skill, actor, ms)
            assert gate.blocked(112) and gate.get(skill+0x1a88, 4) == 0
            t.cast()
            for off in (0x1a70, 0x1a74, 0x1a88, 0x1b58, 0x1be4, 0x1be8, 0x1bec):
                t.put(OBJ+off, gate.get(skill+off, 4), 4)
            t.now = start+240
            t.close(IMPACT)
            gate.put(skill+0x1a88, t.get(OBJ+0x1a88, 4), 4)
            if ready > start:
                for now in (start+500, ready-1):
                    gate.now = now
                    assert gate.blocked(112)
            gate.now = ready
            assert not gate.blocked(112)
    print('PASS 112: 110 skill lookup, primary timer start, third use blocked until >25s / >22.5s')


def replay(b, image):
    if not __debug__:
        raise RuntimeError('Run replay without -O')
    original = (LAB/'BattleMage-Stage/pvf/DNF.exe').read_bytes()
    for rva, _, code in exe_changes(original):
        assert image[rva:rva+len(code)] == code
    d = decode(b, tokens(b, SKILL))
    end = d.index('[/static data]')
    values = d[end-3:end]
    assert values == donor()[0]
    t = Stock(image, values)
    exercise(t)
    handoff(image, t)
    n = 0
    for item in [None, *DRAGON]:
        for lit in ([False, True] if item else [False]):
            active, ms = configuration(b, item, lit)
            for form in (0, 1):
                t.reset()
                t.install(active)
                t.release(100000, ms, form=form)
                n += 1
                if not active:
                    assert t.reads == [21] and not t.credits and t.remaining(105000) == ms-5000
                    continue
                assert t.remaining(105000) <= 0
                t.release(105000, ms, form=1-form)
                edge = 100000+ms//2
                assert t.remaining(edge) == 1 and t.remaining(edge+1) == 0
                t.install(False)
                t.release(edge+1, 50000, form=form)
                assert len(t.credits) == 2 and t.remaining(edge+5001) == 45000
                t.install(True)
                t.release(edge+50001, ms, form=1-form)
                assert t.credits[-1] == ms
    print('PASS 112:', n, 'equipment/form combinations, native static reader and primary timer, removal and re-equip')


if __name__ == '__main__':
    from battle_review import load
    _, _, source = load()
    class Overlay:
        edits = changes(source) | {TEXT: replace_labels(source.raw(TEXT), labels(source))}
        def __getattr__(self, key):
            return getattr(source, key)
        def raw(self, i):
            return self.edits[i] if i in self.edits else source.raw(i)
    candidate = Overlay()
    with TemporaryDirectory() as folder:
        verify(source, candidate, folder)
    binary = bytearray((LAB/'BattleMage-Stage/pvf/DNF.exe').read_bytes())
    for offset, before, after in exe_changes(binary):
        assert binary[offset:offset+len(before)] == before
        binary[offset:offset+len(before)] = after
    replay(candidate, bytes(binary))
