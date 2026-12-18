"""Run pinned SoundPacks machine code only inside this disposable test process."""
import argparse
import concurrent.futures
import ctypes as c
import datetime
import hashlib
import json
import os
from pathlib import Path
import re
import runpy
import struct
import sys
import tempfile
import time
import unittest


ROOT = Path(__file__).resolve().parent
# Reuse the existing fixed Win64 register/flags/XMM0 capture harness, not its
# production wrapper. All VirtualAlloc and execution occur in this process.
MUSIC_FIXTURE = runpy.run_path(str(ROOT / "Test-MusicAbsolutePath.py"))
HARNESS = MUSIC_FIXTURE["HARNESS"]
BaseFixture = MUSIC_FIXTURE["Fixture"]
WIDE_NATIVE = MUSIC_FIXTURE["WIDE_NATIVE"]
# Add direct accesses to the current thread's UCRT errno storage. MOV preserves
# flags; these instructions precede the mock's distinctive native outputs.
ERRNO_CAPTURE = bytes.fromhex("498B8424780100008B004189842480010000")
ERRNO_RETURN = bytes.fromhex("498B842478010000418B5424788910")
NATIVE = WIDE_NATIVE.replace(bytes.fromhex("41C784246001000002000000"),
                            bytes.fromhex("41C784246001000002000000") + ERRNO_CAPTURE)
NATIVE = NATIVE.replace(bytes.fromhex("48B9010000000000C0AB"),
                        ERRNO_RETURN + bytes.fromhex("48B9010000000000C0AB"))


def codes():
    generated = (ROOT / "SoundAbsolutePathStub.cs").read_text(encoding="utf-8-sig")
    result = {name: bytes.fromhex(raw) for name, raw in
              re.findall(r'const string (\w+)="([0-9A-F]+)"', generated)}
    if set(result) != {"DirectoryCode", "ArchiveCode", "FileCode"}:
        raise ValueError("expected exactly three sound wrappers")
    return result


class Fixture(BaseFixture):
    def __init__(self, root):
        self.pages = []
        self.k = c.WinDLL("kernel32", use_last_error=True)
        for name, arguments, result in (
            ("VirtualAlloc", [c.c_void_p, c.c_size_t, c.c_uint32, c.c_uint32], c.c_void_p),
            ("VirtualProtect", [c.c_void_p, c.c_size_t, c.c_uint32, c.POINTER(c.c_uint32)], c.c_bool),
            ("VirtualFree", [c.c_void_p, c.c_size_t, c.c_uint32], c.c_bool),
            ("GetCurrentProcess", [], c.c_void_p),
            ("FlushInstructionCache", [c.c_void_p, c.c_void_p, c.c_size_t], c.c_bool),
            ("CloseHandle", [c.c_void_p], c.c_bool),
            ("ReadFile", [c.c_void_p, c.c_void_p, c.c_uint32, c.POINTER(c.c_uint32), c.c_void_p], c.c_bool),
        ):
            function = getattr(self.k, name)
            function.argtypes, function.restype = arguments, result
        self.crt = c.CDLL("ucrtbase", use_last_error=True)
        self.crt._errno.argtypes, self.crt._errno.restype = [], c.POINTER(c.c_int)
        self.crt._wfopen.argtypes, self.crt._wfopen.restype = [c.c_wchar_p, c.c_wchar_p], c.c_void_p
        self.crt.fread.argtypes = [c.c_void_p, c.c_size_t, c.c_size_t, c.c_void_p]
        self.crt.fread.restype = c.c_size_t
        self.crt.fclose.argtypes, self.crt.fclose.restype = [c.c_void_p], c.c_int
        try:
            self.data, self.iat, self.root = self.allocate(8192), self.allocate(4096), self.allocate(4096)
            self.directory_root = self.allocate(4096)
            raw = struct.pack("<I", len(root.encode("utf-16-le")) // 2) + (root + "\0").encode("utf-16-le")
            directory = (root + "SoundPacks\\\0").encode("utf-16-le")
            if max(len(raw), len(directory)) > 4096:
                raise ValueError("fixture root exceeds local storage")
            c.memmove(self.root, raw, len(raw))
            c.memmove(self.directory_root, directory, len(directory))
            self.fake = self.executable(NATIVE)
            self.alternate = self.executable(NATIVE.replace(
                bytes.fromhex("41C784246001000002000000"), bytes.fromhex("41C784246001000016000000")))
            self.harness = self.executable(HARNESS.replace(
                struct.pack("<Q", 0x4444444444444444), struct.pack("<Q", self.data)))
            self.wrappers, self.entries = {}, {}
            for kind in codes():
                self.bind(kind, self.fake)
            self.entry = c.WINFUNCTYPE(c.c_uint64, use_last_error=True)(self.harness)
            self.set_iat(self.fake)
        except BaseException:
            self.close()
            raise

    def bind(self, kind, target):
        code = codes()[kind]
        if kind == "ArchiveCode":
            code = code.replace(struct.pack("<Q", 0x1111111111111111), struct.pack("<Q", self.iat))
        else:
            code = code.replace(struct.pack("<Q", 0x3333333333333333), struct.pack("<Q", target))
        prefix = self.directory_root if kind == "DirectoryCode" else self.root
        code = code.replace(struct.pack("<Q", 0x2222222222222222), struct.pack("<Q", prefix))
        self.wrappers[kind] = self.executable(code)
        signature = (c.WINFUNCTYPE(c.c_uint64, *([c.c_uint64] * 7), use_last_error=True)
                     if kind == "ArchiveCode" else
                     c.WINFUNCTYPE(c.c_void_p, c.c_void_p, c.c_void_p, use_last_error=True))
        self.entries[kind] = signature(self.wrappers[kind])

    def set_iat(self, target):
        c.memmove(self.iat, struct.pack("<Q", target), 8)

    def invoke(self, name, kind, wrapped=True, result=0x12345678FFFFFFFF, error=0x1234, native_errno=13):
        c.memset(self.data, 0, 8192)
        text = c.create_unicode_buffer(name) if name is not None else None
        pointer = c.addressof(text) if text is not None else 0
        mode = c.create_unicode_buffer("rb")
        second = 1 if kind == "DirectoryCode" else c.addressof(mode) if kind == "FileCode" else 0x8123456780000000
        initial = [pointer, second, 0x9123456780000001, 0xABCDEF1234567890,
                   0xDEADBEEF12345678, 0x1122334455667788, 0x8877665544332211,
                   0xA57, 0xDEADBEEF00000003, 0xBAADF00D00000080,
                   0xA123456712345678, self.wrappers[kind] if wrapped else self.fake]
        for index, value in enumerate(initial):
            self.write64(index * 8, value)
        self.write64(0x60, result)
        self.write64(0x68, 0xAD7)
        self.write64(0x70, error)
        self.write64(0x78, native_errno)
        errno = self.crt._errno()
        errno.contents.value = 0x2345
        self.write64(0x178, c.cast(errno, c.c_void_p).value)
        c.memmove(self.data + 0x200, b"entry_xmm_state!", 16)
        c.memmove(self.data + 0x210, b"native_xmm_ret!!", 16)
        c.set_last_error(0x5678)
        self.entry()
        last_error, final_errno = c.get_last_error(), errno.contents.value
        captured_pointer = self.read64(0xA8)
        return {"original_pointer": pointer, "original_second": second,
                "filename": c.wstring_at(self.data + 0x400) if captured_pointer else None,
                "api_tag": self.read64(0x160) & 0xFFFFFFFF,
                "entry_registers": struct.unpack("<7Q", c.string_at(self.data + 0xA0, 0x38)),
                "entry_flags": self.read64(0x98), "entry_rsp": self.read64(0x90),
                "entry_xmm0": c.string_at(self.data + 0xF0, 16),
                "stack_arguments": struct.unpack("<3Q", c.string_at(self.data + 0xD8, 0x18)),
                "entry_teb_error": self.read64(0x174) & 0xFFFFFFFF,
                "entry_errno": self.read64(0x180) & 0xFFFFFFFF,
                "post_registers": struct.unpack("<7Q", c.string_at(self.data + 0x100, 0x38)),
                "post_flags": self.read64(0x138), "post_rsp": self.read64(0x140),
                "post_xmm0": c.string_at(self.data + 0x150, 16),
                "post_teb_error": self.read64(0x148) & 0xFFFFFFFF,
                "last_error": last_error, "errno": final_errno, "calls": self.read64(0x80),
                "mode": c.wstring_at(self.read64(0xB0)) if kind == "FileCode" else None}

    def read_archive(self, name):
        return self.read_real(name, "ArchiveCode")

    def read_file(self, name):
        text, mode = c.create_unicode_buffer(name), c.create_unicode_buffer("rb")
        errno = self.crt._errno()
        errno.contents.value = 0
        file = self.entries["FileCode"](c.addressof(text), c.addressof(mode))
        error = errno.contents.value
        if not file:
            return None, error
        try:
            buffer = c.create_string_buffer(64)
            size = self.crt.fread(buffer, 1, len(buffer), file)
            return buffer.raw[:size], error
        finally:
            if self.crt.fclose(file) != 0:
                raise OSError("fixture fclose failed")


@unittest.skipUnless(os.name == "nt" and struct.calcsize("P") == 8, "requires Windows x64")
class SoundAbsolutePathTests(unittest.TestCase):
    def test_generated_source_and_bindings(self):
        generated = (ROOT / "SoundAbsolutePathStub.cs").read_text(encoding="utf-8")
        for filename, label in (("build_sound_absolute_path_stub.py", "Generated by build_sound_absolute_path_stub.py"),
                                ("build_npk_absolute_path_stub.py", "NPK generator")):
            self.assertIn("// " + label + " SHA256: " + hashlib.sha256((ROOT / filename).read_text(encoding="utf-8-sig").encode("utf-8")).hexdigest().upper(), generated)
        for kind, code in codes().items():
            with self.subTest(kind=kind):
                for marker, count in ((0x1111111111111111, int(kind == "ArchiveCode")),
                                      (0x2222222222222222, 1),
                                      (0x3333333333333333, int(kind != "ArchiveCode"))):
                    self.assertEqual(code.count(struct.pack("<Q", marker)), count)

    def assert_abi(self, baseline, observed, expected, kind):
        self.assertEqual(observed["filename"], expected)
        self.assertEqual(observed["entry_registers"][0], baseline["entry_registers"][0])
        # File-mode buffers differ between invocations: compare their values.
        if kind == "FileCode":
            self.assertEqual(observed["entry_registers"][2], observed["original_second"])
            self.assertEqual(observed["mode"], baseline["mode"])
            self.assertEqual(observed["mode"], "rb")
            self.assertEqual(observed["entry_registers"][3:], baseline["entry_registers"][3:])
        else:
            self.assertEqual(observed["entry_registers"][2:], baseline["entry_registers"][2:])
        for key in ("entry_flags", "entry_xmm0", "entry_teb_error", "entry_errno",
                    "post_registers", "post_flags", "post_rsp", "post_xmm0",
                    "post_teb_error", "last_error", "errno", "calls"):
            self.assertEqual(observed[key], baseline[key], key)
        if kind == "ArchiveCode":
            self.assertEqual(observed["stack_arguments"], baseline["stack_arguments"])
        self.assertEqual(observed["entry_rsp"] % 16, 8)
        self.assertEqual(observed["calls"], 1)
        self.assertEqual((observed["entry_teb_error"], observed["last_error"]), (0x5678, 0x1234))
        self.assertEqual((observed["entry_errno"], observed["errno"]), (0x2345, 13))
        self.assertEqual(observed["post_registers"][0], 0x12345678FFFFFFFF)

    def test_directory_fixed_absolute_path_and_abi(self):
        root = "C:\\资源 𠀋根目录\\"
        fixture = Fixture(root)
        try:
            for path in ("SoundPacks", "other", "D:\\existing\\", "", None):
                with self.subTest(path=path):
                    baseline = fixture.invoke(path, "DirectoryCode", False)
                    observed = fixture.invoke(path, "DirectoryCode")
                    self.assert_abi(baseline, observed, root + "SoundPacks\\", "DirectoryCode")
                    self.assertEqual(observed["entry_registers"][1], fixture.directory_root)
                    self.assertEqual(observed["entry_registers"][2], 1)
            for result, error, errno in ((0, 87, 22), (0x123456789ABCDEF0, 5, 34)):
                observed = fixture.invoke("SoundPacks", "DirectoryCode", result=result, error=error, native_errno=errno)
                self.assertEqual((observed["post_registers"][0], observed["last_error"], observed["errno"]), (result, error, errno))
        finally:
            fixture.close()

    def test_exact_prefix_utf16_boundaries_and_abi(self):
        for root in ("C:\\资源 𠀋根目录\\", "C:\\" + "界" * 508 + "\\"):
            fixture = Fixture(root)
            try:
                maximum = 1023 - len(root.encode("utf-16-le")) // 2
                cases = [("SoundPacks/test.ogg", root + "SoundPacks/test.ogg"),
                         ("sOuNdPaCkS\\汉字𠀋.wav", root + "sOuNdPaCkS\\汉字𠀋.wav"),
                         ("SoundPacks/" + "a" * (maximum - 11), root + "SoundPacks/" + "a" * (maximum - 11)),
                         ("SoundPacks/" + "b" * (maximum - 10), "SoundPacks/" + "b" * (maximum - 10)),
                         ("SoundPacks/" + "a" * (maximum - 13) + "𠀋", root + "SoundPacks/" + "a" * (maximum - 13) + "𠀋"),
                         ("D:\\SoundPacks\\file.ogg", "D:\\SoundPacks\\file.ogg"),
                         ("\\\\server\\SoundPacks\\file.ogg", "\\\\server\\SoundPacks\\file.ogg"),
                         ("\\SoundPacks\\file.ogg", "\\SoundPacks\\file.ogg"),
                         ("SoundPacks", "SoundPacks"), ("SoundPack", "SoundPack"),
                         ("SoundPacksExtra/a", "SoundPacksExtra/a"),
                         ("SoundPacks:\\a", "SoundPacks:\\a"),
                         ("./SoundPacks/a", "./SoundPacks/a"),
                         ("Music/a", "Music/a"), ("ImagePacks2/a", "ImagePacks2/a"),
                         ("", ""), (None, None)]
                for kind in ("ArchiveCode", "FileCode"):
                    for path, expected in cases:
                        with self.subTest(kind=kind, root_units=len(root.encode("utf-16-le")) // 2, path=str(path)[:45]):
                            baseline = fixture.invoke(path, kind, False)
                            observed = fixture.invoke(path, kind)
                            self.assert_abi(baseline, observed, expected, kind)
                            if expected == path:
                                self.assertEqual(observed["entry_registers"][1], observed["original_pointer"])
                    for result, error, errno in ((0, 87, 22), (0x123456789ABCDEF0, 5, 34), (0xFFFFFFFFFFFFFFFF, 2, 0)):
                        observed = fixture.invoke("SoundPacks/a", kind, result=result, error=error, native_errno=errno)
                        self.assertEqual((observed["post_registers"][0], observed["last_error"], observed["errno"]), (result, error, errno))
            finally:
                fixture.close()

    def test_archive_live_iat_and_file_directory_direct_target(self):
        fixture = Fixture("C:\\资源𠀋\\")
        try:
            fixture.set_iat(fixture.alternate)
            for kind, tag in (("ArchiveCode", 22), ("FileCode", 2), ("DirectoryCode", 2)):
                self.assertEqual(fixture.invoke("SoundPacks/a", kind)["api_tag"], tag)
            fixture.bind("FileCode", fixture.alternate)
            fixture.bind("DirectoryCode", fixture.alternate)
            fixture.set_iat(fixture.fake)
            for kind, tag in (("ArchiveCode", 2), ("FileCode", 22), ("DirectoryCode", 22)):
                self.assertEqual(fixture.invoke("SoundPacks/a", kind)["api_tag"], tag)
        finally:
            fixture.close()

    def test_real_createfile_and_wfopen_cwd_drift_and_concurrency(self):
        with tempfile.TemporaryDirectory(prefix="sound-path-") as temporary:
            root = Path(temporary) / "client 资源𠀋"
            (root / "SoundPacks").mkdir(parents=True)
            wrong_cwd = root / "AntiCheatExpert/InGame/x64"
            wrong_cwd.mkdir(parents=True)
            for index in range(8):
                (root / "SoundPacks" / (str(index) + ".ogg")).write_bytes(("sfx-" + str(index)).encode("ascii"))
            (root / "SoundPacks" / "汉字𠀋.wav").write_bytes(b"unicode-sfx")
            (wrong_cwd / "other.wav").write_bytes(b"cwd-native")
            fixture = Fixture(str(root) + "\\")
            previous = os.getcwd()
            try:
                createfile = c.cast(fixture.k.CreateFileW, c.c_void_p).value
                wfopen = c.cast(fixture.crt._wfopen, c.c_void_p).value
                fixture.set_iat(createfile)
                fixture.bind("FileCode", wfopen)  # Direct exported CRT target, never an IAT slot.
                os.chdir(wrong_cwd)
                native = c.WINFUNCTYPE(c.c_uint64, *([c.c_uint64] * 7), use_last_error=True)(createfile)
                text = c.create_unicode_buffer("SoundPacks/0.ogg")
                self.assertEqual(native(c.addressof(text), 0x80000000, 1, 0, 3, 0x80, 0), 0xFFFFFFFFFFFFFFFF)
                self.assertEqual(c.get_last_error(), 3)
                self.assertFalse(fixture.crt._wfopen("SoundPacks/0.ogg", "rb"))
                self.assertEqual(fixture.crt._errno().contents.value, 2)
                for reader in (fixture.read_archive, fixture.read_file):
                    with self.subTest(reader=reader.__name__):
                        self.assertEqual(reader("SoundPacks/0.ogg")[0], b"sfx-0")
                        self.assertEqual(reader("sOuNdPaCkS\\汉字𠀋.wav")[0], b"unicode-sfx")
                        self.assertEqual(reader(str(root / "SoundPacks/1.ogg"))[0], b"sfx-1")
                        self.assertEqual(reader("SoundPacks/missing.ogg"), (None, 2))
                        self.assertEqual(reader("other.wav")[0], b"cwd-native")
                def task(index):
                    reader = fixture.read_archive if index % 2 else fixture.read_file
                    return reader("SoundPacks/" + str(index % 8) + ".ogg")[0]
                with concurrent.futures.ThreadPoolExecutor(max_workers=4) as pool:
                    values = list(pool.map(task, range(200)))
                self.assertEqual(values, [("sfx-" + str(index % 8)).encode("ascii") for index in range(200)])
                self.assertEqual(os.getcwd(), str(wrong_cwd))
            finally:
                os.chdir(previous)
                fixture.close()


def main():
    started = time.monotonic()
    try:
        parser = argparse.ArgumentParser(description=__doc__)
        parser.add_argument("--report", help="optional JSON output; never reads a game process")
        arguments = parser.parse_args()
        result = unittest.TextTestRunner(stream=sys.stdout, verbosity=2).run(
            unittest.defaultTestLoader.loadTestsFromTestCase(SoundAbsolutePathTests))
        passed = result.wasSuccessful() and not result.skipped
        if arguments.report:
            report = {"schema": 1, "captured_utc": datetime.datetime.now(datetime.timezone.utc).isoformat(),
                      "status": "PASS" if passed else "FAIL", "tests_run": result.testsRun,
                      "failures": len(result.failures), "errors": len(result.errors), "skipped": len(result.skipped),
                      "elapsed_seconds": time.monotonic() - started,
                      "process_scope": "disposable Python process only; no game reads/writes/hooks; temporary synthetic files",
                      "code": {name: {"size": len(code), "sha256": hashlib.sha256(code).hexdigest()}
                               for name, code in codes().items()},
                      "test_sources": {filename: hashlib.sha256((ROOT / filename).read_bytes()).hexdigest()
                                       for filename in ("Test-SoundAbsolutePath.py", "Test-MusicAbsolutePath.py")}}
            destination = Path(arguments.report)
            destination.parent.mkdir(parents=True, exist_ok=True)
            destination.write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
        return 0 if passed else 1
    except Exception as error:
        print("Sound absolute path tests failed: " + str(error))
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
