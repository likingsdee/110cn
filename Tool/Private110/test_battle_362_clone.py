"""Offline x64 replay of the 362 awakening copy object. No game launch.

Run with Lab/BattleMage-C6/deps on PYTHONPATH. Uses original Stage world
iteration, type/priority, weak references, XYZ and object flags. Map nodes,
RTTI, collision, allocation, animation and render registration are fixtures.
"""
from unicorn import Uc, UC_ARCH_X86, UC_MODE_64, UC_HOOK_CODE
from unicorn import x86_const as x

import battle_362_clone as clone

BASE, STUB, SP = 0x140000000, 0x110000, 0x11FFF8
STATE, ACTOR, MAP, COPY, VT = 0x100000, 0x101000, 0x102000, 0x103000, 0x104000
A, B, C, D, E, F = TARGETS = tuple(range(0x106000, 0x10C000, 0x1000))
ROOT, CTRL, SRC, DEST, TMP = 0x10C000, 0x10C400, 0x10C500, 0x10C600, 0x10C700
PROXY, DATA, POS = 0x10C800, 0x10D020, (311, 127, 72)
NATIVE = {
    0x406E4D0, 0x1E58E0, 0x406B540, 0x406DD10, 0x406DCD0, 0x4948CE0, 0x406DD90,
    0x3DE36F0, 0x4720D70, 0x472AAE0, 0x472A9D0, 0x5A14F20, 0x4B1260,
    0x4069F10, 0x147660, 0x406B1B0,
}
EXTERNAL = (set(clone.CALLS) - NATIVE - {0x406C990}) | {
    0x5A03AC0, 0x1486310, 0x47201D0, 0x47216C0, 0x4721600, 0x4722E50,
    0x1C8810, 0x6F4A8A4, 0x496CB70,
}
VIRTUAL = (
    0x558, 0x130, 0x618, 0x80, 0x2D0, 0x7F0, 0xA18, 0x1860,
    0xB68, 0xB00, 0xD90, 0x11E0, 0x11D0, 0x378, 0x2C8, 0x1B8, 0x460, 0, 8,
)


def run(image, case):
    u = Uc(UC_ARCH_X86, UC_MODE_64)
    u.mem_map(STATE, 0x20000)
    # The original priority selector straddles a page boundary.
    for page in {p & ~4095 for p in NATIVE | EXTERNAL | {clone.ENTRY, clone.ENTRY + 4096, 0x406A000}}:
        u.mem_map(BASE + page, 4096)
        u.mem_write(BASE + page, bytes(image[page:page + 4096]))

    def get(addr, n=8):
        return int.from_bytes(u.mem_read(addr, n), 'little')

    def put(addr, value, n=8):
        u.mem_write(addr, value.to_bytes(n, 'little'))

    def pair(addr, obj, control):
        put(addr, obj)
        put(addr + 8, control)
        return addr

    for addr in (STATE, ACTOR, COPY, SRC, DEST, TMP, *TARGETS):
        put(addr, VT)
    for slot in VIRTUAL:
        put(VT + slot, STUB + slot)
    put(VT + 0x78, BASE + 0x4B1260)
    for slot in (0x540, 0x7D8, 0x7E0):
        put(VT + slot, BASE + clone.STATE_SLOTS[slot])
    put(STATE + 0x68, CTRL)
    put(STATE + 0x70, ACTOR + 0x30)
    put(STATE + 0x80, CTRL)
    put(STATE + 0x88, ACTOR + 0x30)
    put(CTRL + 8, int(case != 'expired'), 4)
    put(CTRL + 12, 1, 4)
    put(COPY + 0x38, CTRL + 0x20)
    pair(CTRL + 0x20, COPY, CTRL)
    if case == 'busy':
        put(STATE + 0x288, COPY + 0x30)
    put(MAP + 0x1E0, ROOT)
    put(ROOT, ROOT)
    if case != 'empty':
        for i, t in enumerate(TARGETS, 1):
            node = ROOT + 64*i
            put(node-64, node)
            put(node, ROOT)
            put(node + 0x20, CTRL)
            put(node + 0x28, t + 0x30)
            put(t + 0x148, t + 0x500)
    put(SRC + 8, 1, 4)
    pair(SRC + 0x20, 0 if case == 'no_animation' else SRC + 0x40, SRC)
    calls, freed, drops = [], [], []
    capacity = 4096 if case == 'large' else 64
    choice = B if case in ('equal', 'signed') else C

    def fixture(p, a, b, c, d, sp):
        calls.append(p)
        if p == 0x558: return int(case != 'remote')
        if p == 0x130: return 0 if case == 'no_map' else MAP
        if p == 0x618:
            assert (a, b) == (STATE, 5)
            return 1000
        if p == 0x5A03AC0:
            assert a == 16
            return PROXY
        if p == 0x80:
            assert b == 17
            return int(a != COPY)
        if p == 0x4721600: return 123
        if p == 0x47216C0: return 234
        if p in (0x1486310, 0x47201D0): return 32
        if p == 0x2D0: return 1
        if p == 0x4722E50:
            assert (a, b, c, d) == (123, 234, 123, 234)
            assert get(sp + 0x30) == 1000 and get(sp + 0x48, 1) == 0
            return 1
        if p == 0xA18:
            assert a == ACTOR
            return int(b != F)
        if p == 0x1C8810:
            assert get(a) == PROXY and get(c) == A
            put(DATA - 8, DATA - 0x20)
            put(DATA, A)
            put(a + 8, DATA)
            put(a + 16, DATA + 8)
            put(a + 24, DATA + capacity)
            return DATA
        if p == 0x5A4EE40:
            freed.append((a, b))
            return 0
        if p == 0x7F0:
            assert b == ACTOR
            return int(a in (D, E))
        if p == 0x6F4A8A4: return 0 if a == A else a
        if p == 0x1860: return 1
        if p == 0xB68:
            assert a in (B, C)
            return 1 if a == B or case == 'equal' else (2**64-1 if case == 'signed' else 2**34)
        if p == 0xB00:
            assert a == choice and b == 13
            return int(case == 'blocked')
        if p == 0xD90:
            assert (a, b, c) == (choice, 0, 1)
            return int(case != 'ineligible')
        if p in (0x11E0, 0x11D0):
            assert a == choice and (p != 0x11E0 or c == 0)
            put(SRC + 8, get(SRC + 8, 4) + 1, 4)
            valid = case not in ('borrow', 'no_animation') and (p == 0x11D0 or case != 'fallback')
            return pair(b, SRC + 0x40 if valid else 0, SRC)
        if p == 0x378: return SRC + 0x20
        if p == 0x34A5F20:
            put(DEST + 8, 1, 4)
            put(DEST + 12, 1, 4)
            return pair(a, DEST + 0x40, DEST)
        if p == 0x56C7E80:
            assert (a, get(c), get(c+8), d) == (DEST + 0x40, SRC + 0x40, SRC, 1)
            assert get(SRC + 8, 4) == 3
            put(SRC + 8, 2, 4)
            put(TMP + 8, 1, 4)
            put(TMP + 12, 1, 4)
            return pair(b, TMP + 0x40, TMP)
        if p in (0, 8):
            drops.append((p, a))
            return 0
        if p == 0x5A4ED80:
            assert a == 0x768
            return 0 if case == 'allocation' else COPY
        if p == 0x4711D70:
            assert (a, get(b), get(b+8), c, d) == (COPY, DEST+0x40, DEST, 0, 0)
            assert get(DEST + 8, 4) == 2
            return COPY  # retains the passed shared_ptr
        if p == 0x2C8:
            assert (a, b) == (COPY, 1)
            return 0
        if p == 0x496CB70:
            assert a == choice + 0x500
            return POS[b]
        if p == 0x1B8:
            assert a == COPY and tuple(get(b+i, 4) for i in (0, 4, 8)) == POS
            return 0
        if p == 0x49492B0:
            assert (a, b, c, d) == (MAP, ACTOR, 2, 0)
            assert tuple(get(sp+i) for i in (40, 48, 56, 64)) == (COPY, 0, 0, 1)
            return 0
        if p == 0x40734C0:
            assert (a, b, c) == (STATE, COPY, 1)
            return 0
        if p == 0x460:
            assert (a, b, c, d) == (COPY, 1, 0xFFFFFFFF, 0)
            return 0
        raise AssertionError((case, hex(p)))

    def hook(uc, addr, size, _):
        p = addr - BASE
        if STUB <= addr < STUB + 0x2000:
            p = addr - STUB
        elif p not in EXTERNAL:
            return
        sp = uc.reg_read(x.UC_X86_REG_RSP)
        assert sp % 16 == 8
        regs = (x.UC_X86_REG_RCX, x.UC_X86_REG_RDX, x.UC_X86_REG_R8, x.UC_X86_REG_R9)
        result = fixture(p, *map(uc.reg_read, regs), sp)
        for reg in regs:
            uc.reg_write(reg, 0xBADBEEF)
        uc.reg_write(x.UC_X86_REG_RAX, result)
        uc.reg_write(x.UC_X86_REG_RIP, get(sp))
        uc.reg_write(x.UC_X86_REG_RSP, sp+8)

    u.hook_add(UC_HOOK_CODE, hook)
    put(SP, STUB-8)
    u.reg_write(x.UC_X86_REG_RCX, STATE)
    u.reg_write(x.UC_X86_REG_RSP, SP)
    u.emu_start(BASE + clone.ENTRY, STUB-8, count=5000)
    assert u.reg_read(x.UC_X86_REG_RSP) == SP+8
    success = case in ('direct', 'fallback', 'borrow', 'equal', 'signed', 'large')
    assert u.reg_read(x.UC_X86_REG_RAX) == int(success), case
    assert calls.count(0x49492B0) == calls.count(0x40734C0) == int(success)
    assert get(SRC + 8, 4) == 1 and get(DEST + 8, 4) == int(success)
    assert get(CTRL + 12, 4) == 1 + int(success)
    assert freed == ([(DATA - 32, 4096+39)] if case == 'large' else
                     [(DATA, 64)] if 0x1C8810 in calls else []) + ([(PROXY, 16)] if 0x5A03AC0 in calls else [])
    assert drops == ([(0, TMP), (8, TMP)] if 0x56C7E80 in calls else []) + (
        [(0, DEST), (8, DEST)] if case == 'allocation' else [])
    if success:
        assert tuple(get(STATE + o) for o in (0x278, 0x280, 0x288)) == (COPY, CTRL, COPY+0x30)
        assert all(get(COPY + o, 1) == 1 for o in (0x140, 0x375, 0xCD))
    elif case != 'busy':
        assert u.mem_read(STATE+0x278, 24) == bytes(24)


def replay(image):
    assert __debug__
    clone.verify_exe(image)
    cases = ('direct', 'fallback', 'borrow', 'equal', 'signed', 'large', 'remote', 'expired',
             'no_map', 'empty', 'blocked', 'ineligible', 'no_animation', 'allocation', 'busy')
    for case in cases:
        run(image, case)
    return len(cases)


if __name__ == '__main__':
    from battle_stage import WORK
    with (WORK / 'pvf/DNF.exe').open('rb') as f:
        candidate = bytearray(f.read())
    candidate.extend(bytes(clone.ENTRY + clone.SIZE - len(candidate)))
    for rva, before, after in clone.exe_changes(candidate):
        candidate[rva:rva + len(after)] = after
    print('362 clone replay:', replay(candidate))
