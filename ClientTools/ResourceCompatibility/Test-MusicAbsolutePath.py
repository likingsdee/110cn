"""Execute pinned music wrappers only in this disposable Windows test process."""
import argparse
import concurrent.futures
import ctypes as c
import datetime
import hashlib
import json
import os
from pathlib import Path
import re
import struct
import sys
import tempfile
import unittest


ROOT = Path(__file__).resolve().parent

# Fixed test machine code: preserve host nonvolatile registers/flags, provide
# seven arguments and deliberately distinctive volatile registers/flags/XMM0.
# Mock APIs capture entry, then change every volatile GPR/flags/XMM0, write the
# TEB LastError and return full RAX. They copy the filename while its stack
# storage is live. No assembler, game process, hook or native getter is used.
HARNESS = bytes.fromhex(
    "9C5355575641544155415641574883EC5049BC4444444444444444498B4424404889442420"
    "498B4424484889442428498B4424504889442430F3410F6F84240002000041FF7424389D"
    "498B0C24498B5424084D8B4424104D8B4C2418498B4424204D8B5424284D8B5C2430"
    "41FF542458498984240001000049898C240801000049899424100100004D89842418010000"
    "4D898C24200100004D899424280100004D899C2430010000F3410F7F842450010000"
    "4989A424400100009C58498984243801000065A168000000000000004189842448010000"
    "4883C450415F415E415D415C5E5F5D5B9DC3")
ANSI_NATIVE = bytes.fromhex(
    "4989A4249000000049898424A000000049898C24A800000049899424B00000004D898424"
    "B80000004D898C24C00000004D899424C80000004D899C24D0000000F3410F7F8424F000"
    "00009C584989842498000000488B44242849898424D8000000488B44243049898424E000"
    "0000488B44243849898424E800000065A16800000000000000418984247401000049FF"
    "84248000000041C7842460010000010000004885C974204531D2420FB604114388841400"
    "04000085C0740C41FFC24181FAFF07000072E348B9010000000000C0AB48BA02000000"
    "0000C0AB49B8030000000000C0AB49B9040000000000C0AB49BA050000000000C0AB49BB"
    "060000000000C0ABF3410F6F842410020000418B44247065A3680000000000000041FF"
    "7424689D498B442460C3")
WIDE_NATIVE = bytes.fromhex(
    "4989A4249000000049898424A000000049898C24A800000049899424B00000004D898424"
    "B80000004D898C24C00000004D899424C80000004D899C24D0000000F3410F7F8424F000"
    "00009C584989842498000000488B44242849898424D8000000488B44243049898424E000"
    "0000488B44243849898424E800000065A16800000000000000418984247401000049FF"
    "84248000000041C7842460010000020000004885C974214531D2420FB704516643898454"
    "0004000085C0740C41FFC24181FAFF07000072E248B9010000000000C0AB48BA02000000"
    "0000C0AB49B8030000000000C0AB49B9040000000000C0AB49BA050000000000C0AB49BB"
    "060000000000C0ABF3410F6F842410020000418B44247065A3680000000000000041FF"
    "7424689D498B442460C3")


def codes():
    text = (ROOT / "MusicAbsolutePathStub.cs").read_text(encoding="utf-8-sig")
    result = {name: bytes.fromhex(raw) for name, raw in
              re.findall(r'const string (\w+)="([0-9A-F]+)"', text)}
    if set(result) != {"AnsiCode", "WideCode"}:
        raise ValueError("expected exactly AnsiCode and WideCode")
    return result


class Fixture:
    def __init__(self, root, root_units=None):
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
            self.iat_a = self.allocate(4096)
            self.iat_w = self.allocate(4096)
            self.root = self.allocate(8192)
            units = len(root.encode("utf-16-le")) // 2 if root_units is None else root_units
            raw = struct.pack("<I", units) + (root + "\0").encode("utf-16-le")
            if len(raw) > 8192:
                raise ValueError("fixture root exceeds local storage")
            c.memmove(self.root, raw, len(raw))
            self.fake_a = self.executable(ANSI_NATIVE)
            self.fake_w = self.executable(WIDE_NATIVE)
            self.alternate_a = self.executable(ANSI_NATIVE.replace(
                bytes.fromhex("41C784246001000001000000"), bytes.fromhex("41C78424600100000B000000")))
            self.alternate_w = self.executable(WIDE_NATIVE.replace(
                bytes.fromhex("41C784246001000002000000"), bytes.fromhex("41C784246001000016000000")))
            self.harness = self.executable(HARNESS.replace(
                struct.pack("<Q", 0x4444444444444444), struct.pack("<Q", self.data)))
            self.wrappers = {}
            for name, code in codes().items():
                slot = self.iat_a if name == "AnsiCode" else self.iat_w
                bound = code.replace(struct.pack("<Q", 0x1111111111111111), struct.pack("<Q", slot))
                bound = bound.replace(struct.pack("<Q", 0x2222222222222222), struct.pack("<Q", self.root))
                bound = bound.replace(struct.pack("<Q", 0x3333333333333333), struct.pack("<Q", self.iat_w))
                self.wrappers[name] = self.executable(bound)
            signature = c.WINFUNCTYPE(c.c_uint64, *([c.c_uint64] * 7), use_last_error=True)
            self.entries = {name: signature(address) for name, address in self.wrappers.items()}
            self.entry = c.WINFUNCTYPE(c.c_uint64, use_last_error=True)(self.harness)
            self.set_iat(self.fake_a, self.fake_w)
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
        if len(raw) > 4096:
            raise ValueError("fixture code exceeds one page")
        address = self.allocate(4096)
        c.memmove(address, raw, len(raw))
        previous = c.c_uint32()
        if not self.k.VirtualProtect(address, 4096, 0x20, c.byref(previous)):
            raise c.WinError(c.get_last_error())
        if not self.k.FlushInstructionCache(self.k.GetCurrentProcess(), address, len(raw)):
            raise c.WinError(c.get_last_error())
        return address

    def write64(self, offset, value):
        c.memmove(self.data + offset, struct.pack("<Q", value), 8)

    def read64(self, offset):
        return struct.unpack("<Q", c.string_at(self.data + offset, 8))[0]

    def set_iat(self, ansi, wide):
        c.memmove(self.iat_a, struct.pack("<Q", ansi), 8)
        c.memmove(self.iat_w, struct.pack("<Q", wide), 8)

    def invoke(self, name, kind, wrapped=True, result=0x12345678FFFFFFFF, error=0x1234):
        c.memset(self.data, 0, 8192)
        if name is None:
            text, pointer = None, 0
        else:
            text = c.create_string_buffer(name) if kind == "AnsiCode" else c.create_unicode_buffer(name)
            pointer = c.addressof(text)
        entry = self.wrappers[kind] if wrapped else self.fake_a if kind == "AnsiCode" else self.fake_w
        initial = [pointer, 0x8123456780000000, 0x9123456780000001,
                   0xABCDEF1234567890, 0xDEADBEEF12345678, 0x1122334455667788,
                   0x8877665544332211, 0xA57, 0xDEADBEEF00000003,
                   0xBAADF00D00000080, 0xA123456712345678, entry]
        for i, value in enumerate(initial):
            self.write64(i * 8, value)
        self.write64(0x60, result)
        self.write64(0x68, 0xAD7)
        self.write64(0x70, error)
        c.memmove(self.data + 0x200, b"entry_xmm_state!", 16)
        c.memmove(self.data + 0x210, b"native_xmm_ret!!", 16)
        c.set_last_error(0x5678)
        self.entry()
        last_error = c.get_last_error()
        tag = self.read64(0x160) & 0xFFFFFFFF
        captured_name = None if name is None else (
            c.string_at(self.data + 0x400) if tag in (1, 11) else c.wstring_at(self.data + 0x400))
        return {"original_pointer": pointer, "filename": captured_name, "api_tag": tag,
                "entry_registers": struct.unpack("<7Q", c.string_at(self.data + 0xA0, 0x38)),
                "entry_flags": self.read64(0x98), "entry_rsp": self.read64(0x90),
                "entry_xmm0": c.string_at(self.data + 0xF0, 16),
                "stack_arguments": struct.unpack("<3Q", c.string_at(self.data + 0xD8, 0x18)),
                "entry_teb_error": self.read64(0x174) & 0xFFFFFFFF,
                "post_registers": struct.unpack("<7Q", c.string_at(self.data + 0x100, 0x38)),
                "post_flags": self.read64(0x138), "post_rsp": self.read64(0x140),
                "post_xmm0": c.string_at(self.data + 0x150, 16),
                "post_teb_error": self.read64(0x148) & 0xFFFFFFFF,
                "last_error": last_error, "calls": self.read64(0x80)}

    def read_real(self, name, kind):
        text = c.create_string_buffer(name) if kind == "AnsiCode" else c.create_unicode_buffer(name)
        handle = self.entries[kind](c.addressof(text), 0x80000000, 1, 0, 3, 0x80, 0)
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

    def close(self):
        for address in reversed(self.pages):
            self.k.VirtualFree(address, 0, 0x8000)
        self.pages = []


@unittest.skipUnless(os.name == "nt" and struct.calcsize("P") == 8, "requires Windows x64")
class MusicAbsolutePathTests(unittest.TestCase):
    def test_generated_source_and_exact_bindings(self):
        source = (ROOT / "build_music_absolute_path_stub.py").read_text(encoding="utf-8").encode("utf-8")
        generated = (ROOT / "MusicAbsolutePathStub.cs").read_text(encoding="utf-8")
        self.assertIn("// Generated by build_music_absolute_path_stub.py SHA256: " +
                      hashlib.sha256(source).hexdigest().upper(), generated)
        for kind, code in codes().items():
            with self.subTest(kind=kind):
                for marker in (0x1111111111111111, 0x2222222222222222):
                    self.assertEqual(code.count(struct.pack("<Q", marker)), 1)
                self.assertEqual(code.count(struct.pack("<Q", 0x3333333333333333)),
                                 1 if kind == "AnsiCode" else 0)

    def assert_abi(self, baseline, observed, expected, tag):
        self.assertEqual(observed["filename"], expected)
        self.assertEqual(observed["api_tag"], tag)
        # RCX is the sole allowed input change on a matched request.
        self.assertEqual(observed["entry_registers"][0], baseline["entry_registers"][0])
        self.assertEqual(observed["entry_registers"][2:], baseline["entry_registers"][2:])
        for key in ("entry_flags", "entry_xmm0", "stack_arguments", "entry_teb_error",
                    "post_registers", "post_flags", "post_rsp", "post_xmm0",
                    "post_teb_error", "last_error", "calls"):
            self.assertEqual(observed[key], baseline[key], key)
        self.assertEqual(observed["entry_rsp"] % 16, 8)
        self.assertEqual(observed["calls"], 1)
        self.assertEqual(observed["last_error"], 0x1234)
        self.assertEqual(observed["post_registers"][0], 0x12345678FFFFFFFF)

    def test_ansi_ascii_match_and_exact_fallback_abi(self):
        root = "C:\\资源 𠀋根目录\\"
        fixture = Fixture(root)
        try:
            maximum = 1023 - len(root.encode("utf-16-le")) // 2
            cases = [(b"Music/test.ogg", root + "Music/test.ogg", 2),
                     (b"mUsIc\\track.ogg", root + "mUsIc\\track.ogg", 2),
                     (b"Music/" + b"a" * (maximum - 6), root + "Music/" + "a" * (maximum - 6), 2),
                     (b"Music/" + b"b" * (maximum - 5), b"Music/" + b"b" * (maximum - 5), 1),
                     (b"Music/\x80track.ogg", b"Music/\x80track.ogg", 1),
                     (b"Music/ascii-tail-\xff.ogg", b"Music/ascii-tail-\xff.ogg", 1),
                     (b"D:\\Music\\file.ogg", b"D:\\Music\\file.ogg", 1),
                     (b"other/file.ogg", b"other/file.ogg", 1), (b"Musi", b"Musi", 1),
                     (b"Music", b"Music", 1), (b"MusicExtra/test.ogg", b"MusicExtra/test.ogg", 1),
                     (b"Music:\\test.ogg", b"Music:\\test.ogg", 1), (b"", b"", 1), (None, None, 1)]
            for name, expected, tag in cases:
                with self.subTest(name=str(name)[:55]):
                    baseline = fixture.invoke(name, "AnsiCode", False)
                    observed = fixture.invoke(name, "AnsiCode")
                    self.assert_abi(baseline, observed, expected, tag)
                    if tag == 1:
                        self.assertEqual(observed["entry_registers"][1], observed["original_pointer"])
            # Native result and LastError are forwarded, including successful
            # full-width handles and errors unrelated to filename matching.
            observed = fixture.invoke(b"Music/a", "AnsiCode", result=0x123456789ABCDEF0, error=87)
            self.assertEqual((observed["post_registers"][0], observed["last_error"]),
                             (0x123456789ABCDEF0, 87))
        finally:
            fixture.close()

    def test_wide_unicode_match_and_exact_fallback_abi(self):
        root = "C:\\资源 𠀋根目录\\"
        fixture = Fixture(root)
        try:
            maximum = 1023 - len(root.encode("utf-16-le")) // 2
            cases = [("Music/track.ogg", root + "Music/track.ogg", True),
                     ("mUsIc\\汉字𠀋.ogg", root + "mUsIc\\汉字𠀋.ogg", True),
                     ("Music/" + "a" * (maximum - 6), root + "Music/" + "a" * (maximum - 6), True),
                     ("Music/" + "b" * (maximum - 5), "Music/" + "b" * (maximum - 5), False),
                     ("D:\\Music\\file.ogg", "D:\\Music\\file.ogg", False),
                     ("other/file.ogg", "other/file.ogg", False), ("Music", "Music", False),
                     ("MusicExtra/test.ogg", "MusicExtra/test.ogg", False), ("Musi", "Musi", False),
                     ("Music:\\test.ogg", "Music:\\test.ogg", False), ("", "", False), (None, None, False)]
            for name, expected, matched in cases:
                with self.subTest(name=str(name)[:55]):
                    baseline = fixture.invoke(name, "WideCode", False)
                    observed = fixture.invoke(name, "WideCode")
                    self.assert_abi(baseline, observed, expected, 2)
                    if not matched:
                        self.assertEqual(observed["entry_registers"][1], observed["original_pointer"])
        finally:
            fixture.close()

    def test_invalid_root_bounds_fall_back(self):
        for root, units in (("", None), ("a" * 1023, None), ("C:\\", 0xFFFFFFFF)):
            fixture = Fixture(root, units)
            try:
                for kind, name, tag in (("AnsiCode", b"Music/a.ogg", 1), ("WideCode", "Music/a.ogg", 2)):
                    with self.subTest(kind=kind, root_units=units):
                        observed = fixture.invoke(name, kind)
                        self.assertEqual(observed["filename"], name)
                        self.assertEqual(observed["api_tag"], tag)
                        self.assertEqual(observed["entry_registers"][1], observed["original_pointer"])
                        self.assertEqual(observed["calls"], 1)
            finally:
                fixture.close()

    def test_dynamic_original_and_wide_iat_targets(self):
        fixture = Fixture("C:\\资源 𠀋\\")
        try:
            self.assertEqual(fixture.invoke(b"Music/a.ogg", "AnsiCode")["api_tag"], 2)
            fixture.set_iat(fixture.alternate_a, fixture.alternate_w)
            for kind, name, tag in (("AnsiCode", b"Music/a.ogg", 22),
                                   ("AnsiCode", b"other/a.ogg", 11),
                                   ("AnsiCode", b"Music/\x80.ogg", 11),
                                   ("WideCode", "Music/a.ogg", 22),
                                   ("WideCode", "other/a.ogg", 22)):
                with self.subTest(kind=kind, name=name):
                    self.assertEqual(fixture.invoke(name, kind)["api_tag"], tag)
        finally:
            fixture.close()

    def test_real_cwd_drift_io_and_concurrency(self):
        with tempfile.TemporaryDirectory(prefix="music-path-") as temporary:
            root = Path(temporary) / "client 资源𠀋"
            (root / "Music").mkdir(parents=True)
            wrong_cwd = root / "AntiCheatExpert/InGame/x64"
            wrong_cwd.mkdir(parents=True)
            for i in range(8):
                (root / "Music" / (str(i) + ".ogg")).write_bytes(("music-" + str(i)).encode("ascii"))
            fixture = Fixture(str(root) + "\\")
            previous = os.getcwd()
            try:
                ansi = c.cast(fixture.k.CreateFileA, c.c_void_p).value
                wide = c.cast(fixture.k.CreateFileW, c.c_void_p).value
                fixture.set_iat(ansi, wide)
                os.chdir(wrong_cwd)
                signature = c.WINFUNCTYPE(c.c_uint64, *([c.c_uint64] * 7), use_last_error=True)
                for kind, path, address in (("AnsiCode", b"Music/0.ogg", ansi),
                                            ("WideCode", "Music/0.ogg", wide)):
                    with self.subTest(kind=kind):
                        text = c.create_string_buffer(path) if kind == "AnsiCode" else c.create_unicode_buffer(path)
                        native = signature(address)
                        self.assertEqual(native(c.addressof(text), 0x80000000, 1, 0, 3, 0x80, 0),
                                         0xFFFFFFFFFFFFFFFF)
                        self.assertEqual(c.get_last_error(), 3)
                        self.assertEqual(fixture.read_real(path, kind)[0], b"music-0")
                self.assertEqual(fixture.read_real(str(root / "Music/1.ogg"), "WideCode")[0], b"music-1")
                self.assertEqual(fixture.read_real(b"Music/missing.ogg", "AnsiCode"), (None, 2))
                self.assertEqual(fixture.read_real("Music/missing.ogg", "WideCode"), (None, 2))
                self.assertEqual(fixture.read_real(b"other/file.ogg", "AnsiCode")[0], None)
                self.assertEqual(fixture.read_real("other/file.ogg", "WideCode")[0], None)
                def task(i):
                    path = "Music/" + str(i % 8) + ".ogg"
                    kind = "AnsiCode" if i % 2 else "WideCode"
                    return fixture.read_real(path.encode("ascii") if kind == "AnsiCode" else path, kind)[0]
                with concurrent.futures.ThreadPoolExecutor(max_workers=4) as pool:
                    values = list(pool.map(task, range(200)))
                self.assertEqual(values, [("music-" + str(i % 8)).encode("ascii") for i in range(200)])
                self.assertEqual(os.getcwd(), str(wrong_cwd))
            finally:
                os.chdir(previous)
                fixture.close()


def main():
    try:
        parser = argparse.ArgumentParser(description=__doc__)
        parser.add_argument("--report", help="optional JSON output; never reads a game process")
        arguments = parser.parse_args()
        result = unittest.TextTestRunner(stream=sys.stdout, verbosity=2).run(
            unittest.defaultTestLoader.loadTestsFromTestCase(MusicAbsolutePathTests))
        passed = result.wasSuccessful() and not result.skipped
        if arguments.report:
            report = {"schema": 1, "captured_utc": datetime.datetime.now(datetime.timezone.utc).isoformat(),
                      "status": "PASS" if passed else "FAIL", "tests_run": result.testsRun,
                      "failures": len(result.failures), "errors": len(result.errors), "skipped": len(result.skipped),
                      "process_scope": "disposable test Python process only; no game reads/writes/hooks",
                      "code": {name: {"size": len(code), "sha256": hashlib.sha256(code).hexdigest()}
                               for name, code in codes().items()}}
            destination = Path(arguments.report)
            destination.parent.mkdir(parents=True, exist_ok=True)
            destination.write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
        return 0 if passed else 1
    except Exception as error:
        print("Music absolute path tests failed: " + str(error))
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
