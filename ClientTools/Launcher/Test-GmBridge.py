"""Replay generated LocalGMText/v1 x64 code in Unicorn; never run the game."""
import hashlib
import importlib.util
from pathlib import Path
import re
import struct
import unittest

from unicorn import Uc, UC_ARCH_X86, UC_MODE_64, UC_HOOK_CODE
from unicorn.x86_const import *

ROOT = Path(__file__).resolve().parent
BASE = 0x140000000
CODE = BASE + 0x20000000
TRAMPOLINE = CODE + 0x1000
STACK = 0x400000000
TEXT = 0x500000000
CONTEXT = 0x600000000
RETURN = 0x700000000
SITE = 0x40455A0
EXPECTED = bytes.fromhex("488BC45541564157488D68A14881ECA0000000")
GPRS = [UC_X86_REG_RAX, UC_X86_REG_RCX, UC_X86_REG_RDX, UC_X86_REG_R8,
        UC_X86_REG_R9, UC_X86_REG_R10, UC_X86_REG_R11, UC_X86_REG_RBX,
        UC_X86_REG_RBP, UC_X86_REG_RSI, UC_X86_REG_RDI, UC_X86_REG_R12,
        UC_X86_REG_R13, UC_X86_REG_R14, UC_X86_REG_R15]
VOLATILE = GPRS[:7]
APIS = {BASE + 0x4FB0260: "getter", BASE + 0x4FB0330: "begin",
        BASE + 0x4FB26C0: "u32", BASE + 0x4FB25B0: "raw",
        BASE + 0x4FB1C00: "send"}


def generated():
    source = (ROOT / "LocalGmStub.cs").read_text(encoding="utf-8-sig")
    code = bytes.fromhex(re.search(r'const string Code="([0-9A-F]+)"', source)[1])
    assert hashlib.sha256(code).hexdigest().upper() == re.search(
        r'const string CodeHash="([0-9A-F]+)"', source)[1]
    return code


class Replay:
    def __init__(self, text, getter=CONTEXT, begin=1):
        self.uc = Uc(UC_ARCH_X86, UC_MODE_64)
        self.calls = []
        self.body = bytearray()
        self.fallback = False
        self.getter = getter
        self.begin = begin
        for at, size in [(CODE, 0x2000), (STACK, 0x10000), (TEXT, 0x2000),
                         (CONTEXT, 0x1000), (RETURN, 0x1000),
                         (BASE + SITE & ~0xFFF, 0x1000)]:
            self.uc.mem_map(at, size)
        for at in APIS:
            page = at & ~0xFFF
            try:
                self.uc.mem_map(page, 0x1000)
            except Exception:
                pass  # several pinned API entries share the same mapped page
            self.uc.mem_write(at, b"\xC3")
        code = generated()
        assert code.count(struct.pack("<Q", 0x1111111111111111)) == 1
        assert code.count(struct.pack("<Q", 0x2222222222222222)) == 1
        code = code.replace(struct.pack("<Q", 0x1111111111111111), struct.pack("<Q", BASE))
        code = code.replace(struct.pack("<Q", 0x2222222222222222), struct.pack("<Q", TRAMPOLINE))
        self.uc.mem_write(CODE, code)
        self.uc.mem_write(TRAMPOLINE, EXPECTED + bytes.fromhex("FF2500000000") + struct.pack("<Q", BASE + SITE + 19))
        self.uc.mem_write(TEXT, ((text or "") + "\0").encode("utf-16-le"))
        self.initial = {reg: 0x1234567800000100 + i * 0x100 for i, reg in enumerate(GPRS)}
        self.initial[UC_X86_REG_RCX] = TEXT if text is not None else 0
        for reg, value in self.initial.items():
            self.uc.reg_write(reg, value)
        self.initial_rsp = STACK + 0x8008
        self.uc.reg_write(UC_X86_REG_RSP, self.initial_rsp)
        self.uc.mem_write(self.initial_rsp, struct.pack("<Q", RETURN))
        self.uc.reg_write(UC_X86_REG_EFLAGS, 0x246)
        self.xmm = {UC_X86_REG_XMM0 + i: int.from_bytes(bytes([i + 1]) * 16, "little") for i in range(16)}
        for reg, value in self.xmm.items():
            self.uc.reg_write(reg, value)
        self.uc.hook_add(UC_HOOK_CODE, self.hook)

    def hook(self, uc, at, size, user):
        if at in (RETURN, BASE + SITE + 19):
            uc.emu_stop()
            return
        if at == TRAMPOLINE:
            self.fallback = True
            self.fallback_registers = {reg: uc.reg_read(reg) for reg in GPRS}
            self.fallback_rsp = uc.reg_read(UC_X86_REG_RSP)
            self.fallback_flags = uc.reg_read(UC_X86_REG_EFLAGS)
            self.fallback_xmm = {reg: uc.reg_read(reg) for reg in self.xmm}
        if at not in APIS:
            return
        rsp = uc.reg_read(UC_X86_REG_RSP)
        assert rsp % 16 == 8, f"Win64 API entry stack misaligned: {rsp:X}"
        # Every API is allowed to overwrite its complete 32-byte shadow area.
        uc.mem_write(rsp + 8, bytes.fromhex("A5") * 32)
        name = APIS[at]
        rcx, rdx, r8 = (uc.reg_read(reg) for reg in (UC_X86_REG_RCX, UC_X86_REG_RDX, UC_X86_REG_R8))
        self.calls.append((name, rcx, rdx, r8))
        if name == "begin":
            assert rcx == CONTEXT and rdx == 176
        elif name == "u32":
            assert rcx == CONTEXT
            self.body.extend(struct.pack("<I", rdx & 0xFFFFFFFF))
        elif name == "raw":
            assert rcx == CONTEXT
            self.body.extend(uc.mem_read(rdx, r8))
        for index, reg in enumerate(VOLATILE):
            uc.reg_write(reg, 0xBAD00000 + index)
        for i in range(6):
            uc.reg_write(UC_X86_REG_XMM0 + i, (1 << 128) - i - 1)
        uc.reg_write(UC_X86_REG_EFLAGS, 0x202)
        uc.reg_write(UC_X86_REG_RAX, self.getter if name == "getter" else self.begin if name == "begin" else 1)

    def run(self):
        self.uc.emu_start(CODE, RETURN + 1, count=20000)
        assert self.uc.reg_read(UC_X86_REG_RIP) in (RETURN, BASE + SITE + 19), "replay did not complete"
        return self


class GmBridgeTests(unittest.TestCase):
    def forward(self, text, expected=None):
        replay = Replay(text).run()
        self.assertFalse(replay.fallback)
        self.assertEqual([name for name, *_ in replay.calls], ["getter", "begin", "u32", "raw", "send"])
        raw = (text if expected is None else expected).encode("ascii")
        self.assertEqual(bytes(replay.body), struct.pack("<I", len(raw)) + raw)
        self.assertEqual(replay.uc.reg_read(UC_X86_REG_RSP), replay.initial_rsp + 8)
        self.assertEqual(replay.uc.reg_read(UC_X86_REG_EFLAGS), 0x246)
        for reg, value in replay.initial.items():
            self.assertEqual(replay.uc.reg_read(reg), (value & ~255) | 1 if reg == UC_X86_REG_RAX else value)
        for i in range(6, 16):
            self.assertEqual(replay.uc.reg_read(UC_X86_REG_XMM0 + i), replay.xmm[UC_X86_REG_XMM0 + i])
        return replay

    def fallback(self, text, getter=CONTEXT, begin=1):
        replay = Replay(text, getter, begin).run()
        self.assertTrue(replay.fallback)
        self.assertEqual(replay.fallback_registers, replay.initial)
        self.assertEqual(replay.fallback_rsp, replay.initial_rsp)
        self.assertEqual(replay.fallback_flags, 0x246)
        if not replay.calls:
            self.assertEqual(replay.fallback_xmm, replay.xmm)
        # The relocated original 19 bytes execute exactly their native prologue.
        self.assertEqual(replay.uc.reg_read(UC_X86_REG_RAX), replay.initial_rsp)
        self.assertEqual(replay.uc.reg_read(UC_X86_REG_RBP), replay.initial_rsp - 0x5F)
        self.assertEqual(replay.uc.reg_read(UC_X86_REG_RSP), replay.initial_rsp - 24 - 0xA0)
        self.assertEqual(struct.unpack("<Q", replay.uc.mem_read(replay.initial_rsp - 8, 8))[0], replay.initial[UC_X86_REG_RBP])
        self.assertEqual(struct.unpack("<Q", replay.uc.mem_read(replay.initial_rsp - 16, 8))[0], replay.initial[UC_X86_REG_R14])
        self.assertEqual(struct.unpack("<Q", replay.uc.mem_read(replay.initial_rsp - 24, 8))[0], replay.initial[UC_X86_REG_R15])
        return replay

    def test_five_commands_and_spaces(self):
        for name in ("//item", "//quest", "//questclear2", "//kill", "//apc"):
            for suffix in ("", " ", " 1", " 123 4", "   999  "):
                with self.subTest(text=name + suffix):
                    self.forward(name + suffix)

    def test_exact_boundaries_and_unsupported(self):
        for text in (None, "", "/", "//", "hello", " //kill", "//avatar 1", "//itemx 1",
                     "//questclear 1", "//questclear20 1", "//killall", "//Item 1", "//kill\t1",
                     "//questx 1", "//questclear2x", "//questclear2\t1", "//questclear", "//questcl"):
            with self.subTest(text=text):
                replay = self.fallback(text)
                self.assertEqual(replay.calls, [])

    def test_limit_and_unicode(self):
        for name in ("//item", "//quest", "//questclear2", "//kill", "//apc"):
            with self.subTest(command=name):
                self.forward(name + " " + "1" * (256 - len(name) - 1))
                self.assertEqual(self.fallback(name + " " + "1" * (257 - len(name) - 1)).calls, [])
                self.assertEqual(self.fallback(name + " 中文").calls, [])

    def test_apc_chinese_factions(self):
        for name, number in (("友方", "0"), ("中立", "1"), ("敌方", "2")):
            self.forward("//apc 5409 -1 " + name, "//apc 5409 -1 " + number)
            self.assertEqual(self.fallback("//item 1 " + name).calls, [])
        self.assertEqual(self.fallback("//apcx 5409").calls, [])

    def test_native_getter_unavailable(self):
        replay = self.fallback("//item 1", getter=0)
        self.assertEqual([name for name, *_ in replay.calls], ["getter"])

    def test_native_begin_rejection(self):
        for result in (0, 0x80000054):
            with self.subTest(result=result):
                replay = self.fallback("//quest 1", begin=result)
                self.assertEqual([name for name, *_ in replay.calls], ["getter", "begin"])
                self.assertEqual(replay.body, b"")

    def test_generated_source_is_current(self):
        spec = importlib.util.spec_from_file_location("gm_builder", ROOT / "build_gm_stub.py")
        builder = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(builder)
        self.assertEqual((ROOT / "LocalGmStub.cs").read_text(encoding="utf-8-sig").replace("\r\n", "\n"),
                         builder.render(ROOT / "build_gm_stub.py"))


if __name__ == "__main__":
    unittest.main(verbosity=2)
