"""Offline replay of 110CN 406's extra-hit branches and two damage writers.

Run with python -B test_battle_362_slash.py [path-to-patched-DNF.exe].
Only maps isolated pages. The skill's own x64 code runs in Unicorn, external
game engine calls use stubs. Does not load or start any executable.
"""
from pathlib import Path
import mmap
import struct
import sys

import battle_362_slash as skill
from battle_ten import check

sys.path.insert(0, str(skill.LAB / 'BattleMage-C6/deps'))
from unicorn import Uc, UC_ARCH_X86, UC_MODE_64, UC_HOOK_CODE
from unicorn import x86_const as x
import capstone

PAGE = 0x1650000
RAW = skill.LAB / 'BattleMage-Stage/pvf/DNF.exe'
ME, OWNER, TARGET, ARG, STUB = (0x100000 + n * 0x1000 for n in range(5))
STACK, STOP = 0x201808, 0x1651FFA
START_DIRECT = 0x1651E46
PROGRAM = {
    skill.DIRECT: (0x1650AEA, STOP),
    skill.OBJECT: (0x165111E, STOP),
    skill.SET_OBJECT: (0x1651320, STOP),
    START_DIRECT: (0x1651EDE, 0x1651EDE),
}


def replay(code, image, entry, state=189, phase=1, frame=10, blocked=False, eligible=True, obj=0x6483):
    cpu = Uc(UC_ARCH_X86, UC_MODE_64)
    cpu.mem_map(PAGE, 0x2000)
    cpu.mem_write(PAGE, bytes(code))
    # Read-only float constants.
    for page in (0x748C000, 0x7491000):
        cpu.mem_map(page, 0x1000)
        cpu.mem_write(page, bytes(image[page:page + 0x1000]))
    cpu.mem_map(0x100000, 0x5000)
    cpu.mem_map(0x200000, 0x2000)

    def quad(addr, val):
        cpu.mem_write(addr, struct.pack('<Q', val))

    quad(STACK, STOP)
    quad(ME + 0x68, OWNER + 0x100)
    quad(OWNER + 0x108, 1)
    quad(ME + 0x70, OWNER + 0x30)
    quad(ME + 0x58, 406)
    quad(STACK + 0x28, int(blocked))
    cpu.reg_write(x.UC_X86_REG_RSP, STACK)
    cpu.reg_write(x.UC_X86_REG_RCX, ME)
    cpu.reg_write(x.UC_X86_REG_RDX, TARGET)
    cpu.reg_write(x.UC_X86_REG_R8, TARGET if entry == skill.OBJECT else ARG)
    cpu.reg_write(x.UC_X86_REG_R9, int(blocked))
    if entry == START_DIRECT:
        cpu.reg_write(x.UC_X86_REG_RSI, ME)
        cpu.reg_write(x.UC_X86_REG_R13, 0)
        cpu.reg_write(x.UC_X86_REG_RSP, STACK - 8)
    calls = []
    end, stop = PROGRAM[entry]
    decoder = capstone.Cs(capstone.CS_ARCH_X86, capstone.CS_MODE_64)
    engine = {pc: op for pc, n, mnemonic, op in decoder.disasm_lite(
        bytes(code[entry - PAGE:end - PAGE]), entry) if mnemonic == 'call'}

    def hook(uc, pc, size, _):
        if pc not in engine:
            return
        op = engine[pc]
        rcx = uc.reg_read(x.UC_X86_REG_RCX)
        rdx = uc.reg_read(x.UC_X86_REG_RDX)
        result = STUB  # backing storage for read-only engine handles
        if op == '0x406cf20':
            result = state
        elif op == '0x4858c20':
            check(rcx == OWNER, '406 owner')
            result = phase
        elif op == '0x406aad0':
            quad(rdx, STUB)
            quad(rdx + 8, 0)
            result = rdx
        elif op == '0x56c91c0':
            result = frame
        elif op == '0x34a5ca0':
            quad(rcx, STUB)
            quad(rcx + 8, 0)
        elif pc in (0x165069A, 0x1650713, 0x165072C, 0x1650D57, 0x1650D70):
            result = int(eligible)
        elif op == '0x381a6d0':
            calls.append(('allocate', rcx))
        elif op.endswith(' + 0x138]'):
            calls.append(('attach', pc))
        elif op == '0x4a1ac80':
            calls.append(('coefficient', rdx))
            result = 123456
        elif op == '0x4071f50':
            calls.append(('attack', rdx))
        elif pc == 0x16511B2:
            result = obj
        elif op == '0x1659f0':
            result = 0
        uc.reg_write(x.UC_X86_REG_RAX, result)
        uc.reg_write(x.UC_X86_REG_RIP, pc + size)

    cpu.hook_add(UC_HOOK_CODE, hook)
    cpu.emu_start(entry, stop, count=2000)
    check(cpu.reg_read(x.UC_X86_REG_RIP) == stop, '406 incomplete callback')
    if stop == STOP:
        check(cpu.reg_read(x.UC_X86_REG_RSP) == STACK + 8, '406 callback stack')
    if entry == skill.DIRECT:
        check(cpu.reg_read(x.UC_X86_REG_RAX) == 0, '406 direct callback result')
    power = struct.unpack('<I', cpu.mem_read(STUB + 0x10, 4))[0]
    return calls, power


def run(original, patched=None):
    changes = skill.exe_changes(original)
    before = original[PAGE:PAGE + 0x2000]
    if patched is None:
        after = bytearray(before)
        for addr, old, new in changes:
            after[addr - PAGE:addr - PAGE + len(old)] = new
    else:
        skill.verify_exe(patched)
        after = patched[PAGE:PAGE + 0x2000]
    # These two reproductions must actually reach the legacy effect calls.
    cases = [
        (skill.DIRECT, {}, [('allocate', 0x181), ('attach', 0x1650972),
                            ('allocate', 0x8F), ('attach', 0x1650A3C)]),
        (skill.OBJECT, {'phase': 3}, [('allocate', 0x93), ('coefficient', 1), ('attach', 0x1651018)]),
        (skill.OBJECT, {'phase': 3, 'frame': 9}, []),
    ]
    for route, other, phase in ((skill.DIRECT, 3, 1), (skill.OBJECT, 1, 3)):
        cases.append((route, {'phase': other}, []))
        for options in ({'state': 188}, {'eligible': False}, {'blocked': True}):
            cases.append((route, dict(options, phase=phase), []))
    for entry, kwargs, old_effects in cases:
        check(replay(before, original, entry, **kwargs)[0] == old_effects, '406 legacy ' + str(kwargs))
        check(replay(after, original, entry, **kwargs)[0] == [], '406 extra effect ' + str(kwargs))
    for code in (before, after):
        check(replay(code, original, START_DIRECT) == ([('attack', 55), ('coefficient', 0)], 123456),
              '406 direct attack coefficient')
        check(replay(code, original, skill.SET_OBJECT) == ([('coefficient', 0)], 123456),
              '406 object attack coefficient')
        check(replay(code, original, skill.SET_OBJECT, obj=0x6484) == ([], 0), '406 unrelated object')
    return len(cases) + 3


def negative_tests(private):
    changes = skill.exe_changes(private)
    for rva, old, new in changes:
        private[rva] ^= 1
        try:
            skill.exe_changes(private)
        except ValueError as error:
            check(str(error) == '406 branch ' + hex(rva), '406 unrelated preimage failure')
        else:
            raise AssertionError('406 changed preimage accepted')
        finally:
            private[rva] ^= 1
    for rva, old, new in changes:
        private[rva:rva + len(old)] = new
    skill.verify_exe(private)


if __name__ == '__main__':
    with RAW.open('rb') as src, mmap.mmap(src.fileno(), 0, access=mmap.ACCESS_COPY) as baseline:
        if len(sys.argv) > 1:
            with Path(sys.argv[1]).open('rb') as fp, mmap.mmap(fp.fileno(), 0, access=mmap.ACCESS_READ) as result:
                count = run(baseline, result)
        else:
            count = run(baseline)
        negative_tests(baseline)
    print('406 x64 replay passed:', count, 'paired cases, two negative preimage tests')
