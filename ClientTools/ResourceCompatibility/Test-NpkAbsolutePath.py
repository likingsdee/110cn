"""Execute the actual wrapper in this disposable test process, never the game."""
import concurrent.futures
import ctypes as c
import hashlib
import os
from pathlib import Path
import re
import struct
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parent
CODE = bytes.fromhex(re.search(r'Code="([0-9A-F]+)"', (ROOT / "NpkAbsolutePathStub.cs").read_text(encoding="utf-8-sig")).group(1))
FAKE = bytes.fromhex("49bb333333333333333349890b498953084d8943104d894b18488b44242849894320488b44243049894328488b442438498943304989633849ff43504885c974194531c066428b144166438994430001000041ffc06685d275ea418b434865a36800000000000000498b4340c3")


class Fixture:
    def __init__(self, root):
        self.pages = []
        self.k = c.WinDLL("kernel32", use_last_error=True)
        self.k.VirtualAlloc.argtypes = [c.c_void_p, c.c_size_t, c.c_uint32, c.c_uint32]
        self.k.VirtualAlloc.restype = c.c_void_p
        self.k.VirtualProtect.argtypes = [c.c_void_p, c.c_size_t, c.c_uint32, c.POINTER(c.c_uint32)]
        self.k.VirtualProtect.restype = c.c_bool
        self.k.VirtualFree.argtypes = [c.c_void_p, c.c_size_t, c.c_uint32]
        self.k.VirtualFree.restype = c.c_bool
        self.k.GetCurrentProcess.restype = c.c_void_p
        self.k.FlushInstructionCache.argtypes = [c.c_void_p, c.c_void_p, c.c_size_t]
        self.k.FlushInstructionCache.restype = c.c_bool
        self.k.CloseHandle.argtypes = [c.c_void_p]
        self.k.CloseHandle.restype = c.c_bool
        self.k.ReadFile.argtypes = [c.c_void_p, c.c_void_p, c.c_uint32, c.POINTER(c.c_uint32), c.c_void_p]
        self.k.ReadFile.restype = c.c_bool
        try:
            self.data = self.allocate(8192)
            self.iat = self.allocate(4096)
            self.root = self.allocate(4096)
            raw = struct.pack("<I", len(root.encode("utf-16-le")) // 2) + (root + "\0").encode("utf-16-le")
            c.memmove(self.root, raw, len(raw))
            self.fake = self.executable(FAKE.replace(struct.pack("<Q", 0x3333333333333333), struct.pack("<Q", self.data)))
            bound = CODE.replace(struct.pack("<Q", 0x1111111111111111), struct.pack("<Q", self.iat))
            bound = bound.replace(struct.pack("<Q", 0x2222222222222222), struct.pack("<Q", self.root))
            self.wrapper = self.executable(bound)
            self.entry = c.WINFUNCTYPE(c.c_uint64, *([c.c_uint64] * 7), use_last_error=True)(self.wrapper)
            self.set_iat(self.fake)
        except BaseException:
            self.close()
            raise

    def allocate(self, size):
        address = self.k.VirtualAlloc(None, size, 0x3000, 0x04)
        if not address:
            raise c.WinError(c.get_last_error())
        self.pages.append(address)
        return address

    def executable(self, raw):
        address = self.allocate(4096)
        c.memmove(address, raw, len(raw))
        previous = c.c_uint32()
        if not self.k.VirtualProtect(address, 4096, 0x20, c.byref(previous)):
            raise c.WinError(c.get_last_error())
        if not self.k.FlushInstructionCache(self.k.GetCurrentProcess(), address, len(raw)):
            raise c.WinError(c.get_last_error())
        return address

    def set_iat(self, address):
        c.memmove(self.iat, struct.pack("<Q", address), 8)

    def close(self):
        for address in reversed(self.pages):
            self.k.VirtualFree(address, 0, 0x8000)
        self.pages = []

    def invoke_fake(self, name, result=0xFFFFFFFFFFFFFFFF, error=2):
        c.memset(self.data, 0, 8192)
        c.memmove(self.data + 64, struct.pack("<QI", result, error), 12)
        text = c.create_unicode_buffer(name) if name is not None else None
        pointer = c.addressof(text) if text is not None else 0
        args = (pointer, 0x8123456780000000, 0x9123456780000001,
                0xABCDEF1234567890, 0xDEADBEEF00000003, 0xBAADF00D00000080, 0xA123456712345678)
        returned = self.entry(*args)
        last_error = c.get_last_error()
        captured = struct.unpack("<8Q", c.string_at(self.data, 64))
        copied = c.wstring_at(self.data + 256) if name is not None else None
        return args, captured, copied, returned, last_error, struct.unpack("<Q", c.string_at(self.data + 80, 8))[0]

    def read_real(self, name):
        text = c.create_unicode_buffer(name)
        handle = self.entry(c.addressof(text), 0x80000000, 1, 0, 3, 0x80, 0)
        error = c.get_last_error()
        if handle == 0xFFFFFFFFFFFFFFFF:
            return None, error
        try:
            buffer = c.create_string_buffer(64)
            size = c.c_uint32()
            if not self.k.ReadFile(handle, buffer, 64, c.byref(size), None):
                raise c.WinError(c.get_last_error())
            return buffer.raw[:size.value], error
        finally:
            self.k.CloseHandle(handle)


@unittest.skipUnless(os.name == "nt" and struct.calcsize("P") == 8, "requires Windows x64")
class NpkAbsolutePathTests(unittest.TestCase):
    def test_generated_source_identity(self):
        source = (ROOT / "build_npk_absolute_path_stub.py").read_text(encoding="utf-8-sig").encode("utf-8")
        generated = (ROOT / "NpkAbsolutePathStub.cs").read_text(encoding="utf-8-sig")
        self.assertIn(hashlib.sha256(source).hexdigest().upper(), generated)

    def test_seven_arguments_and_bounds(self):
        root = "C:\\资源 𠀋根目录\\"
        fixture = Fixture(root)
        try:
            maximum = 1023 - len(root.encode("utf-16-le")) // 2
            cases = [("ImagePacks2/test.NPK", root + "ImagePacks2/test.NPK"),
                     ("iMaGePaCkS2\\汉字.NPK", root + "iMaGePaCkS2\\汉字.NPK"),
                     ("ImagePacks2/" + "a" * (maximum - 12), root + "ImagePacks2/" + "a" * (maximum - 12)),
                     ("ImagePacks2/" + "b" * (maximum - 11), "ImagePacks2/" + "b" * (maximum - 11)),
                     ("D:\\ImagePacks2\\file.NPK", "D:\\ImagePacks2\\file.NPK"),
                     ("other/file.NPK", "other/file.NPK"), ("Image", "Image"),
                     ("ImagePacks2extra.NPK", "ImagePacks2extra.NPK"), ("", ""), (None, None)]
            for name, expected in cases:
                with self.subTest(name=str(name)[:45]):
                    args, captured, path, returned, error, count = fixture.invoke_fake(name)
                    self.assertEqual(captured[1:7], args[1:])
                    self.assertEqual(captured[7] % 16, 8)
                    self.assertEqual(path, expected)
                    if expected == name:
                        self.assertEqual(captured[0], args[0])
                    self.assertEqual(returned, 0xFFFFFFFFFFFFFFFF)
                    self.assertEqual(error, 2)
                    self.assertEqual(count, 1)
            self.assertEqual(fixture.invoke_fake("ImagePacks2/a", 0x123456789ABCDEF0, 123)[3:5], (0x123456789ABCDEF0, 123))
        finally:
            fixture.close()

    def test_real_files_after_directory_change_and_concurrency(self):
        with tempfile.TemporaryDirectory(prefix="npk-path-") as temporary:
            root = Path(temporary) / "client 资源"
            (root / "ImagePacks2").mkdir(parents=True)
            other = root / "AntiCheatExpert/InGame/x64"
            other.mkdir(parents=True)
            for i in range(8):
                (root / "ImagePacks2" / (str(i) + ".NPK")).write_bytes(("frame-" + str(i)).encode())
            fixture = Fixture(str(root) + "\\")
            previous = os.getcwd()
            try:
                # Switch the same IAT slot after construction: the wrapper must
                # resolve its current target, not a cached native pointer.
                fixture.set_iat(c.cast(fixture.k.CreateFileW, c.c_void_p).value)
                os.chdir(other)
                native = c.WINFUNCTYPE(c.c_uint64, *([c.c_uint64] * 7), use_last_error=True)(c.cast(fixture.k.CreateFileW, c.c_void_p).value)
                text = c.create_unicode_buffer("ImagePacks2/0.NPK")
                self.assertEqual(native(c.addressof(text), 0x80000000, 1, 0, 3, 0x80, 0), 0xFFFFFFFFFFFFFFFF)
                self.assertEqual(c.get_last_error(), 3)
                self.assertEqual(fixture.read_real("ImagePacks2/0.NPK")[0], b"frame-0")
                self.assertEqual(fixture.read_real(str(root / "ImagePacks2/1.NPK"))[0], b"frame-1")
                self.assertEqual(fixture.read_real("ImagePacks2/missing.NPK"), (None, 2))
                self.assertEqual(fixture.read_real("other/file.NPK")[0], None)
                def task(i):
                    return fixture.read_real("ImagePacks2/" + str(i % 8) + ".NPK")[0]
                with concurrent.futures.ThreadPoolExecutor(max_workers=4) as pool:
                    values = list(pool.map(task, range(200)))
                self.assertEqual(values, [("frame-" + str(i % 8)).encode() for i in range(200)])
                self.assertEqual(os.getcwd(), str(other))
            finally:
                os.chdir(previous)
                fixture.close()


if __name__ == "__main__":
    try:
        result = unittest.TextTestRunner(stream=sys.stdout, verbosity=2).run(unittest.defaultTestLoader.loadTestsFromTestCase(NpkAbsolutePathTests))
        raise SystemExit(0 if result.wasSuccessful() and not result.skipped else 1)
    except Exception as error:
        print("NPK absolute path tests failed: " + str(error))
        raise SystemExit(1)
