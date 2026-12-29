"""Offline 320 / 123 branch tests. Optional argument is the final test DNF.exe.

Replay only the relevant code pages. The old 174 calculation runs as compiled;
game session, owner, skill level, eligibility, static data and rates are stubs.
"""
from mmap import mmap, ACCESS_READ
from pathlib import Path
import struct
import sys

import battle_362_chaser as bm
from battle_ten import check

sys.path.insert(0, str(bm.LAB / 'BattleMage-C6/deps'))
from unicorn import Uc, UC_ARCH_X86, UC_MODE_64, UC_HOOK_CODE
from unicorn import x86_const as x

RAW = bm.LAB / 'BattleMage-Stage/pvf/DNF.exe'
ACTOR, VTABLE, SKILL, STACK = 0x100000, 0x200000, 0x300000, 0x402800
LEVEL, GET, ELIGIBLE, RATE = 0x500000, 0x500010, 0x500020, 0x500030
POWER, STATIC, ALTERNATE, STATUS = 0x4a1ac80, 0x4a20080, 0x45d3c10, 0x4857100


def bits(n):
    return struct.unpack('<I', struct.pack('<f', n))[0]


def f32(n):
    return struct.unpack('<f', struct.pack('<f', n))[0]


def replay(image, edits, *, raw=247, rate=10253, active=1, mode=1, eligible=True, blocked=False,
           job=3, growth=3, pvp=0, count=None, per_orb=1):
    cpu = Uc(UC_ARCH_X86, UC_MODE_64)
    for page, size in ((ACTOR,0x13000), (VTABLE,0x3000), (SKILL,0x1000),
                       (0x400000,0x3000), (LEVEL,0x1000)):
        cpu.mem_map(page, size)
    pages = {addr & ~4095 for addr in (bm.SPAWN, bm.EXTRA, bm.AREA, bm.MASTERY, 0x4f4d065,
                                      0xb47b0f8, 0x74a5f60, 0x7498140, POWER, STATIC, ALTERNATE, STATUS)}
    for page in pages:
        cpu.mem_map(page, 4096)
        if page != bm.AREA:
            cpu.mem_write(page, image[page:page+4096])
    for addr, _, after in edits:
        cpu.mem_write(addr, after)
    def quad(addr, val):
        cpu.mem_write(addr, struct.pack('<Q', val))
    quad(ACTOR, VTABLE)
    quad(ACTOR+0x5720, job)
    quad(ACTOR+0x572c, growth)
    quad(ACTOR+0xff0d, pvp)
    for index, func in ((0x1e00,LEVEL), (0x1ec0,GET), (0x2040,ELIGIBLE), (0x2048,RATE)):
        quad(VTABLE+index, func)
    ordinary = count is None
    start = bm.SPAWN if ordinary else bm.EXTRA
    cpu.reg_write(x.UC_X86_REG_RSP, STACK)
    cpu.reg_write(x.UC_X86_REG_RDI, ACTOR if ordinary else count)
    cpu.reg_write(x.UC_X86_REG_R15, ACTOR)
    cpu.reg_write(x.UC_X86_REG_RCX, SKILL)
    cpu.reg_write(x.UC_X86_REG_EDX, 1)
    cpu.reg_write(x.UC_X86_REG_XMM2, bits(1.5))
    events = []

    def dispatch(c, addr, _size, _):
        if addr not in (LEVEL, GET, ELIGIBLE, RATE, POWER, STATIC, ALTERNATE, STATUS):
            return
        events.append(addr)
        sp = c.reg_read(x.UC_X86_REG_RSP)
        check(sp % 16 == 8, 'Windows x64 shadow space alignment')
        rcx = c.reg_read(x.UC_X86_REG_RCX)
        edx = c.reg_read(x.UC_X86_REG_EDX)
        owner = c.reg_read(x.UC_X86_REG_R8)
        if addr == POWER:
            check(rcx == SKILL and edx == 1, '320 level column')
            out = raw
            check(c.reg_read(x.UC_X86_REG_XMM2) & 0xffffffff ==
                  bits(1.0 if (job, growth, pvp) == (3, 3, 0) else 1.5), '320 factor')
        elif addr == STATIC:
            check(rcx == SKILL and owner == ACTOR and edx == (0 if ordinary else 1), 'Static read')
            out = mode if ordinary else per_orb
        elif addr == ALTERNATE:
            out = blocked
        elif addr == STATUS:
            check(rcx == ACTOR, 'Status owner')
            out = 0
        else:
            check(rcx == ACTOR and edx == (174 if addr in (LEVEL, GET) else 8), 'Mastery lookup')
            out = {LEVEL: active, GET: SKILL, ELIGIBLE: int(eligible), RATE: rate}[addr]
        for reg in (x.UC_X86_REG_RCX, x.UC_X86_REG_RDX, x.UC_X86_REG_R8, x.UC_X86_REG_R9,
                    x.UC_X86_REG_XMM2):
            c.reg_write(reg, 0xdeadbeef)
        c.reg_write(x.UC_X86_REG_EAX, int(out))
        c.reg_write(x.UC_X86_REG_RIP, int.from_bytes(c.mem_read(sp,8), 'little'))
        c.reg_write(x.UC_X86_REG_RSP, sp+8)

    cpu.hook_add(UC_HOOK_CODE, dispatch)
    cpu.emu_start(start, start+5, count=500)
    check(cpu.reg_read(x.UC_X86_REG_RIP) == start+5 and cpu.reg_read(x.UC_X86_REG_RSP) == STACK,
          'Resume PC and stack')
    check(cpu.reg_read(x.UC_X86_REG_RDI) == (ACTOR if ordinary else count) and
          cpu.reg_read(x.UC_X86_REG_R15) == ACTOR, 'Preserved owner/count')
    if ordinary:
        check(events.count(POWER) == 1 and events.count(RATE) <= 1, 'No double scaling')
        return cpu.reg_read(x.UC_X86_REG_EAX)
    check(cpu.reg_read(x.UC_X86_REG_RCX) == SKILL and events in ([], [STATIC]), '123 skill and lookup')
    return cpu.reg_read(x.UC_X86_REG_XMM2) & 0xffffffff


def test_chaser(candidate=None):
    with RAW.open('rb') as f, mmap(f.fileno(),0,access=ACCESS_READ) as image:
        # Supply only the added blank region; avoid copying the 222 MiB image.
        class Extended:
            def __len__(self):
                return bm.AREA+0x1000
            def __getitem__(self, sl):
                return bytes(sl.stop-sl.start) if sl.start >= bm.AREA else image[sl]
        edits = bm.exe_changes(Extended())
        if candidate:
            with Path(candidate).open('rb') as out:
                for addr, _, data in edits:
                    out.seek(addr)
                    check(out.read(len(data)) == data, 'Unexpected executable fragment ' + hex(addr))
        def case(expected, **opts):
            got = replay(image, edits, **opts)
            check(got == expected, f'{opts} expected {expected}, got {got}')
        levels = bm.old.matrix(bm.source('skill/mage/chaser.skl')[bm.LEVEL])
        for _, raw, *_ in levels[:11]:
            for rate in (900,1000,4555,10253,12001):
                factor = f32(rate * f32(.1))
                expected = raw if factor < 100 else int(f32(f32(f32((raw+100)*factor)*f32(.01))-100))
                case(expected, raw=raw, rate=rate)
        for params in (dict(active=0), dict(eligible=False), dict(blocked=True),
                       dict(job=4), dict(growth=0), dict(pvp=1)):
            case(247, **params)
        case(247+1025, mode=0)
        for count in range(1,10):
            case(bits(1+f32(max(count-2,0)*f32(.01))), count=count)
        case(bits(1.14), count=9, per_orb=2)
        for params in (dict(job=4), dict(growth=0), dict(pvp=1)):
            case(bits(27*f32(.05)), count=9, **params)
    print('PASS 320: 11 levels x 5 rates, additive and 6 bypasses. 123: 1..9, static modifier, 3 bypasses.')


if __name__ == '__main__':
    test_chaser(*sys.argv[1:])
