"""Offline x64 replay of the two room types, with no game process or voice SDK."""
from hashlib import sha256
from pathlib import Path
from struct import pack, unpack_from
import sys

from unicorn import Uc, UC_ARCH_X86, UC_MODE_64, UC_HOOK_CODE
from unicorn import x86_const as x

import party_voice_off as voice

BASE = 0x140000000
STACK = 0x108008
RETURN = 0x200000
PRESERVED = (x.UC_X86_REG_RBX, x.UC_X86_REG_RBP, x.UC_X86_REG_RSI, x.UC_X86_REG_RDI,
             x.UC_X86_REG_R12, x.UC_X86_REG_R13, x.UC_X86_REG_R14, x.UC_X86_REG_R15)
CALLERS = (0xA4F09F, 0x1D73052, 0x1D766E4, 0x2B27A67, 0x39A87D2, 0x39B7C22, 0x3FF7A44, 0x44CA770)


def replay(image, raid, disabled):
    cpu = Uc(UC_ARCH_X86, UC_MODE_64)
    # Execute the original frame setup and cleanup. No game objects are mapped.
    for pos in (voice.JOIN, 0x6DB8740, 0xB00D1D8):
        page = pos & ~4095
        cpu.mem_map(BASE + page, 4096)
        cpu.mem_write(BASE + page, image[page:page + 4096])
    cpu.mem_map(0x100000, 65536)
    cpu.mem_map(RETURN, 4096)
    cpu.mem_write(BASE + 0xB00D1D8, pack("<Q", 0x712345678ABC))
    trace = []
    cpu.hook_add(UC_HOOK_CODE, lambda _, addr, size, data: trace.append(addr - BASE))
    for party in (1, 65535, 77):
        trace.clear()
        cpu.mem_write(STACK, pack("<Q", RETURN))
        cpu.mem_write(STACK + 40, pack("<QQ", 0xFFFFFFFF if raid else party, raid))
        cpu.reg_write(x.UC_X86_REG_RSP, STACK)
        cpu.reg_write(x.UC_X86_REG_RCX, 0xDEAD0000)
        cpu.reg_write(x.UC_X86_REG_RDX, 1)
        cpu.reg_write(x.UC_X86_REG_R8, 1076)
        cpu.reg_write(x.UC_X86_REG_R9, party if raid else 0)
        for i, reg in enumerate(PRESERVED):
            cpu.reg_write(reg, i + 100)
        # Baseline stops at the start of the matching room builder.
        stop = RETURN if disabled else BASE + (0x2B27B49 if raid else 0x2B27C14)
        cpu.emu_start(BASE + voice.JOIN, stop, count=96)
        assert cpu.reg_read(x.UC_X86_REG_RIP) == stop
        assert voice.SELECT_ROOM in trace
        if disabled:
            assert trace[trace.index(voice.SELECT_ROOM) + 1] == voice.LEAVE_FUNCTION
            assert not any(voice.SELECT_ROOM < p < voice.LEAVE_FUNCTION for p in trace)
            assert cpu.reg_read(x.UC_X86_REG_RSP) == STACK + 8
            assert all(cpu.reg_read(reg) == i + 100 for i, reg in enumerate(PRESERVED))


def verify(original, target):
    if not __debug__:
        raise RuntimeError("Tests require assertions")
    assert sha256(original).hexdigest().upper() == voice.SOURCE
    assert len(original) == len(target)
    a, b = memoryview(original), memoryview(target)
    assert a[:0x2B27B3B] == b[:0x2B27B3B] and a[0x2B27B43:] == b[0x2B27B43:]
    for rva in CALLERS:
        assert target[rva] == 0xE8 and rva + 5 + unpack_from("<i", target, rva + 1)[0] == voice.JOIN
    for raid in (False, True):
        replay(original, raid, False)
        replay(target, raid, True)
    try:
        voice.build(target)
    except ValueError:
        pass
    else:
        raise AssertionError("A second application must fail")
    print("PASS 8 callers, 6 original and 6 disabled cases, stack and registers, unchanged outside 8 bytes, wrong input rejected")


if __name__ == "__main__":
    verify(*(Path(p).read_bytes() for p in sys.argv[1:]))
