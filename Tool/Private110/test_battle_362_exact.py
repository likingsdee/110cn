"""Offline replay of the shared PvE getter and timer branch, with an optional final DNF.exe.

Only the instructions around the two changed sites and the test extension are
mapped. The actor, rank array, owner lifetime, 320 level and fallback are stubs.
This does not simulate a full character, combat, network events or the UI.
"""
from mmap import ACCESS_READ, mmap
from pathlib import Path
from struct import pack, unpack_from
import sys

import battle_362_exact as bm
from battle_stage import LAB, WORK
from battle_ten import check

sys.path.insert(0, str(LAB / 'BattleMage-C6/deps'))
from unicorn import Uc, UC_ARCH_X86, UC_MODE_64, UC_HOOK_CODE
from unicorn.x86_const import (
    UC_X86_REG_RAX as RAX, UC_X86_REG_RCX as RCX, UC_X86_REG_RDX as RDX,
    UC_X86_REG_XMM2 as XMM2, UC_X86_REG_R14 as R14,
    UC_X86_REG_R15 as R15, UC_X86_REG_RBX as RBX, UC_X86_REG_RDI as RDI,
    UC_X86_REG_RSI as RSI, UC_X86_REG_RBP as RBP, UC_X86_REG_RSP as RSP,
    UC_X86_REG_XMM0 as XMM0, UC_X86_REG_XMM6 as XMM6, UC_X86_REG_RIP as RIP,
)

BASE = 0x140000000
ACTOR, SKILL, VTABLE, STACK = 0x100000, 0x120000, 0x124000, 0x129000
LEVEL, ROW, WEAK = 0x12a000, 0x12b000, 0x12c000
PASSIVE, POWER = BASE + 0x406cb60, BASE + 0x4a1ac80


def bits(value):
    return int.from_bytes(pack('<f', value), 'little')


def replay(image):
    periods, columns = bm.verify_image(image)
    cpu = Uc(UC_ARCH_X86, UC_MODE_64)
    cpu.mem_map(ACTOR, 0x30000)
    for page, size in [(bm.LOAD & ~4095, 0x1000), (bm.TIMER & ~4095, 0x1000), (bm.AREA, 0x3000),
                       (0x590f000, 0x1000), (0x4f63000, 0x1000), (0x2a30000, 0x1000),
                       (0x748c000, 0x1000), (0x406c000, 0x1000), (0x4a1a000, 0x1000)]:
        cpu.mem_map(BASE + page, size)
        cpu.mem_write(BASE + page, bytes(image[page:page+size]))
    write, read, put = cpu.reg_write, cpu.reg_read, cpu.mem_write
    put(ACTOR, pack('<Q', VTABLE))
    put(VTABLE + 0x300, pack('<Q', LEVEL))
    put(SKILL + 0x98, pack('<QQ', WEAK, ACTOR + 0x30))
    put(WEAK + 8, pack('<I', 1))
    put(LEVEL, b'\xc3')
    put(PASSIVE, b'\xc3')
    put(POWER, b'\xc3')

    def actor(job=3, growth=3, pvp=0):
        put(ACTOR + 0x5720, pack('<I', job))
        put(ACTOR + 0x572c, pack('<I', growth))
        put(ACTOR + 0xff0d, bytes([pvp]))

    def run(site, size):
        write(RSP, STACK)
        end = BASE + site + size
        cpu.emu_start(BASE + site, end, count=100)
        check((read(RIP), read(RSP)) == (end, STACK), 'Return site or stack')

    def sample(skill, col, rank, raw, target, owner=ACTOR, alternate=False):
        put(SKILL + 0xa8, pack('<I', skill))
        put(ROW + rank * 4, pack('<f', raw))
        put(STACK + 0x3f, pack('<I', col))
        keep = {RBP: STACK, RDI: SKILL + 0x1170, RSI: SKILL, R14: owner,
                RBX: SKILL + (0x1268 if alternate else 0x1170), R15: rank, RDX: ROW}
        for reg, value in keep.items():
            write(reg, value)
        run(bm.LOAD, 6)
        check(read(XMM6) == bits(target) and all(read(r) == v for r, v in keep.items()),
              f'Rank readback {skill} {col} {rank} {target}')

    actor()
    docs = bm.references()
    tested = 0
    for skill, cols in bm.COLUMNS.items():
        late = bm.old.matrix(docs[skill][2][bm.LEVEL])
        for col in cols:
            base = bm.SLOTS + (columns[skill * 32 + col] - 1) * 4 * bm.RANKS
            for rank, diff in enumerate(unpack_from('<70f', columns, base)):
                target = late[rank][col]
                sample(skill, col, rank, target - diff, target)
                tested += 1
    for skill in (0, 3, 5, 35, 36, 39, 40, 112, 123, 174, 320, 398, 406, 0xffffffff):
        sample(skill, 0, 0, 1244, 1244)
    for col, rank in ((1, 0), (32, 0), (0xffffffff, 0), (0, 70)):
        sample(4, col, rank, 1244, 1244)
    sample(4, 0, 0, 1244, 1244, alternate=True)
    sample(4, 0, 0, 1244, 1306, owner=0)
    put(WEAK + 8, bytes(4))
    sample(4, 0, 0, 1244, 1244, owner=0)
    for state in ((3, 3, 1), (3, 2, 0), (4, 3, 0)):
        actor(*state)
        sample(4, 0, 0, 1244, 1244)
    actor()
    timer = ACTOR + 0x1279c
    put(STACK + 0x58, pack('<Q', ACTOR))
    put(ACTOR + 0x12788, pack('<Q', SKILL))

    def refresh(level, expected):
        write(RAX, level & 0xffffffff)
        run(bm.TIMER, (0x4f7b4ee - bm.TIMER) if level <= 0 else 8)
        check(unpack_from('<I', cpu.mem_read(timer, 4))[0] == expected and
              read(RAX) == (level & 0xffffffff), f'Timer period or level {level}')

    for level, period in enumerate(bm.PERIODS, 1):
        put(timer, bytes(24))
        write(RDI, ACTOR)
        write(RBP, 0)
        write(XMM0, bits(5650))
        run(0x4f63598, 0x4f635b4 - 0x4f63598)
        check(cpu.mem_read(timer, 8) == pack('<Ii', 5650, -1), 'Legacy timer config')
        for tick, expect in ((0, 0), (period - 1, 0), (period, 1), (period * 2 - 1, 0), (period * 2, 1)):
            refresh(level, period)
            write(RCX, timer)
            write(RDX, 1000000 + tick)
            run(0x4f7b349, 5)
            check(read(RAX) & 255 == expect, f'Poll at {tick} for {period}')
        check(cpu.mem_read(timer + 0x10, 4) == pack('<I', 2), 'Timer count')
    put(timer, pack('<I', 5650))
    for level in (0, -1, 12, 1000):
        refresh(level, 5650)
    put(ACTOR + 0x12788, bytes(8))
    refresh(1, 5650)
    put(ACTOR + 0x12788, pack('<Q', SKILL))
    for state in ((3, 3, 1), (3, 2, 0), (4, 3, 0)):
        actor(*state)
        refresh(1, 5650)
    actor()

    # Replay the legacy 301 branch with the two equal columns of 305.
    events = []

    def dispatch(c, addr, _size, _data):
        check(read(RSP) % 16 == 8, 'Bad x64 call alignment')
        events.append(addr)
        if addr == PASSIVE:
            check(read(RDX) == 301, '305 type selector')
            write(RAX, passive)
        elif addr == LEVEL:
            write(RAX, SKILL)
        else:
            check(read(RCX) == SKILL and read(RDX) == passive and read(XMM2) == bits(1.0),
                  '305 column selection or factor')
            write(RAX, attack)

    for address in (LEVEL, PASSIVE, POWER):
        cpu.hook_add(UC_HOOK_CODE, dispatch, begin=address, end=address)
    for passive in (0, 1):
        for attack, in bm.old.matrix(docs[305][2][bm.LEVEL]):
            events.clear()
            write(R14, ACTOR)
            write(RSI, ROW)
            write(RDI, 0xffffffffffffffff)
            run(0x2a30980, 0x80)
            check(events == [PASSIVE, LEVEL, POWER] and cpu.mem_read(ROW + 0x10, 4) == pack('<I', attack)
                  and cpu.mem_read(ROW + 0xe0, 4) == pack('<I', passive), '305 attack coefficient')
    check(tested == 2100, 'Incomplete shared rank replay')
    return {'matched_cells': tested, 'timer_ms': list(unpack_from('<11I', periods)),
            'timer_polls': 55, 'fallbacks': 8, 'quasar_branches': 140}


if __name__ == '__main__':
    if len(sys.argv) > 1:
        with Path(sys.argv[1]).open('rb') as fp, mmap(fp.fileno(), 0, access=ACCESS_READ) as image:
            print(replay(image))
    else:
        image = bytearray((WORK / 'pvf/DNF.exe').read_bytes())
        image.extend(bytes(bm.LIMIT - len(image)))
        for pos, before, data in bm.exe_changes(image):
            check(image[pos:pos+len(data)] == before, 'Original site')
            image[pos:pos+len(data)] = data
        print(replay(image))
