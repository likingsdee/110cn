"""Replay the checked-in receive stub; no game process or client files are used."""
from pathlib import Path
import re
import struct
import unittest
from unicorn import Uc, UC_ARCH_X86, UC_MODE_64, UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_R8, UC_X86_REG_R9, UC_X86_REG_RSP


class SkillLockDispatch(unittest.TestCase):
    def dispatch(self, frame):
        source = Path(__file__).with_name("Stubs.cs").read_text(encoding="utf-8-sig")
        code = bytes.fromhex(re.search(r'const string NameResponse="([0-9A-F]+)"', source)[1])
        dispatch = 0x200000
        code = code.replace(struct.pack("<Q", 0x1111111111111111), struct.pack("<Q", dispatch))
        uc = Uc(UC_ARCH_X86, UC_MODE_64)
        for address in (0x100000, dispatch, 0x300000, 0x400000):
            uc.mem_map(address, 0x1000)
        uc.mem_write(0x100000, code)
        uc.mem_write(0x300000, bytes(frame))
        uc.reg_write(UC_X86_REG_R8, 0x300000)
        uc.reg_write(UC_X86_REG_R9, len(frame))
        uc.reg_write(UC_X86_REG_RSP, 0x400ff8)
        calls = []

        def receive(engine, address, size, data):
            if address == dispatch:
                calls.append(bytes(engine.mem_read(engine.reg_read(UC_X86_REG_R8), engine.reg_read(UC_X86_REG_R9))))
                engine.emu_stop()

        uc.hook_add(UC_HOOK_CODE, receive)
        uc.emu_start(0x100000, dispatch + 1, count=1000)
        self.assertEqual(1, len(calls))
        return calls[0]

    def test_scene_index_and_native_skill_configuration_remain_distinct(self):
        for packet_class, length, expected in [(0, 19, 362), (0, 532, 376), (0, 18, 376), (0, 20, 376), (1, 532, 376)]:
            with self.subTest(packet_class=packet_class, length=length):
                frame = bytearray(length)
                struct.pack_into("<BHI", frame, 0, packet_class, 376, length)
                if length == 532:
                    struct.pack_into("<I", frame, 16, 512)
                    frame[20:] = b"\xff" * 512
                    frame[206:208] = b"\0\0"
                received = self.dispatch(frame)
                struct.pack_into("<H", frame, 1, expected)
                self.assertEqual(bytes(frame), received)

    def test_native_chat_and_overseer_notices_keep_distinct_opcodes(self):
        def string(value):
            return struct.pack("<I", len(value)) + value

        header = struct.pack("<BBBBH", 61, 1, 0, 19, 1)
        links = b"\x01" + bytes(206)
        linked_body = header + string(b"Player") + string(b"\x7f\x7f[Item]\x7f") + links + string(b"")
        plain_body = header + string(b"Player") + string(b"plain") + string(b"")
        for packet_class, opcode, body in [(0, 358, linked_body), (0, 344, b"\x01"), (0, 118, plain_body), (1, 416, b"\x01")]:
            with self.subTest(opcode=opcode):
                frame = struct.pack("<BHI", packet_class, opcode, 16 + len(body)) + bytes(9) + body
                self.assertEqual(frame, self.dispatch(frame))


if __name__ == '__main__':
    unittest.main()
