"""离线模拟两次原生文本赋值。可传入已构建的 DNF.exe 核对实际发行字节。"""
import itertools
from pathlib import Path
import struct
import sys
import unittest

from unicorn import Uc, UC_ARCH_X86, UC_MODE_64, UC_HOOK_CODE, UC_PROT_READ, UC_PROT_EXEC
from unicorn import x86_const as x86

from legion_selector import CARD, DETAIL, MODULE, assemble, call

BASE = 0x7ff648100000
MANAGER = BASE + 0xb498e78
STACK, PAGE, COUNTS = 0x204000, 0x205000, 0x206000
VALUE, CAPTION, VTABLE, TEXT, ORIGINAL = 0x207000, 0x207100, 0x207200, 0x208000, 0x209000
LABELS = {101: ('火龙', '真龙', '金龙', '黑龙'), 102: ('一阶段', '二阶段', '三阶段'),
          103: ('一阶段', '二阶段', '三阶段')}
BINARY = None


def reg(name):
    return getattr(x86, 'UC_X86_REG_' + name)


class Selector(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        engine = cls.engine = Uc(UC_ARCH_X86, UC_MODE_64)
        engine.mem_map(STACK - 0x1000, 0x7000)
        engine.mem_map(MANAGER & ~0xfff, 0x1000, UC_PROT_READ)
        engine.mem_write(TEXT, b'\xc3')
        for widget in VALUE, CAPTION:
            engine.mem_write(widget, struct.pack('<Q', VTABLE))
        engine.mem_write(VTABLE + 0x210, struct.pack('<Q', TEXT))
        engine.mem_write(ORIGINAL, '原始次数\0'.encode('utf-16-le'))
        engine.mem_write(PAGE + 0x490, struct.pack('<Q', VALUE))
        parts = {MODULE: assemble(), CARD: call(CARD, MODULE), DETAIL: call(DETAIL, MODULE + 0x20)}
        for offset, code in parts.items():
            if BINARY:
                with BINARY.open('rb') as image:
                    image.seek(offset)
                    actual = image.read(len(code))
                    if actual != code:
                        raise ValueError(f'输出客户端与重建代码不匹配 {offset:#x}')
                    code = actual
            engine.mem_map((BASE + offset) & ~0xfff, 0x1000, UC_PROT_EXEC | UC_PROT_READ)
            engine.mem_write(BASE + offset, code)
        cls.calls = []
        engine.hook_add(UC_HOOK_CODE, cls.capture, begin=TEXT, end=TEXT)

    @classmethod
    def capture(cls, engine, address, size, data):
        sp = engine.reg_read(reg('RSP'))
        ptr = engine.reg_read(reg('RDX'))
        text = bytes(engine.mem_read(ptr, 104)).decode('utf-16-le', errors='replace').split('\0')[0]
        cls.calls.append((engine.reg_read(reg('RCX')), text, sp % 16))
        # 模拟真实控件对易失寄存器及影子空间的使用，第二行应继续正确。
        engine.mem_write(sp + 8, b'\xab' * 32)
        for register in ('RAX', 'RCX', 'RDX', 'R8', 'R9', 'R10', 'R11'):
            engine.reg_write(reg(register), 0xcccccccc)

    def render(self, site, legion, available, used, *, index=None, manager=True, entry_used=None,
               caption=CAPTION):
        engine = self.engine
        index = {101: 2, 102: 1, 103: 0}.get(legion, 3) if index is None else index
        engine.mem_write(MANAGER, struct.pack('<Q', COUNTS if manager else 0))
        engine.mem_write(PAGE + 0x480, struct.pack('<Q', caption))
        engine.mem_write(PAGE + 0x4a8, struct.pack('<i', index))
        if 0 <= index <= 4:
            engine.mem_write(PAGE + 0x138 + index * 200, struct.pack('<I', legion))
        if legion in LABELS:
            row = COUNTS + 0x20 + 20 * (legion - 101)
            values = (6 - available if entry_used is None else entry_used, *used)
            engine.mem_write(row, struct.pack('<10H', *values, *([65535] * (10-len(values)))))
        saved = dict(RSP=STACK, RBP=0x100, RBX=0x200, R12=0x300,
                     R13=index*200 if site == CARD else 0x380, R14=0x400, R15=0x500,
                     RDI=PAGE if site == CARD else available, RSI=available if site == CARD else PAGE)
        for key, value in dict(saved, RAX=VTABLE, RCX=VALUE, RDX=ORIGINAL).items():
            engine.reg_write(reg(key), value)
        self.calls.clear()
        engine.emu_start(BASE + site, BASE + site + 6, count=1200)
        self.assertEqual(engine.reg_read(reg('RIP')), BASE + site + 6)
        self.assertEqual({key: engine.reg_read(reg(key)) for key in saved}, saved)
        return list(self.calls)

    def check_counts(self, legion, available, used, **kw):
        left = [max(0, 2 - n) for n in used]
        span = str(min(left)) if len(set(left)) == 1 else f'{min(left)}～{max(left)}'
        entry = f'入场剩余  {available}/6'
        gap = '   ' if legion == 101 else '    '
        detail = gap.join(f'{name} {n}/2' for name, n in zip(LABELS[legion], left, strict=True))
        self.assertEqual(self.render(CARD, legion, available, used, **kw),
                         [(VALUE, entry + '\n奖励剩余  ' + span + '/2', 8)])
        self.assertEqual(self.render(DETAIL, legion, available, used, **kw),
                         [(VALUE, entry, 8), (CAPTION, '奖励剩余  ' + detail, 8)])

    def test_all_weekly_counts(self):
        for legion, labels in LABELS.items():
            for available in range(7):
                for used in itertools.product(range(3), repeat=len(labels)):
                    self.check_counts(legion, available, used)

    def test_switch_and_clamp(self):
        self.check_counts(101, 4, (2, 1, 0, 1))
        self.check_counts(103, 0, (1, 1, 1))
        self.check_counts(102, 6, (0, 0, 0))
        self.check_counts(101, 1, (65535, 0, 3, 2), index=4)

    def test_missing_or_unknown_clears_previous_details(self):
        self.check_counts(101, 4, (2, 1, 0, 1))
        self.assertEqual(self.render(DETAIL, 102, 4, (1, 0, 0), caption=0),
                         [(VALUE, '原始次数', 8)])
        for legion, kw in ((100, {}), (104, {}), (101, dict(manager=False)), (102, dict(entry_used=1))):
            self.assertEqual(self.render(CARD, legion, 4, (0, 0, 0), **kw), [(VALUE, '原始次数', 8)])
            self.assertEqual(self.render(DETAIL, legion, 4, (0, 0, 0), **kw),
                             [(VALUE, '原始次数', 8), (CAPTION, '', 8)])
        for index in (-1, 5):
            self.assertEqual(self.render(DETAIL, 101, 4, (1, 1, 1, 1), index=index),
                             [(VALUE, '原始次数', 8), (CAPTION, '', 8)])


if __name__ == '__main__':
    if len(sys.argv) > 1 and sys.argv[1].lower().endswith('.exe'):
        BINARY = Path(sys.argv.pop(1))
    unittest.main()
