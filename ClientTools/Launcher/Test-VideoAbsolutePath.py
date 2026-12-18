"""Run the production video wrapper in a disposable process, never the game."""
import concurrent.futures
import ctypes as c
import importlib.util
import json
import os
from pathlib import Path
import re
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location(
    'path_fixture', ROOT.parent / 'ResourceCompatibility/Test-MusicAbsolutePath.py')
fixture = importlib.util.module_from_spec(spec)
spec.loader.exec_module(fixture)
code = bytes.fromhex(re.search(r'Code="([0-9A-F]+)"',
    (ROOT / 'VideoAbsolutePathStub.cs').read_text(encoding='utf-8')).group(1))
fixture.codes = lambda: {'WideCode': code}


class VideoTests(unittest.TestCase):
    def test_paths_and_native_abi(self):
        root = 'C:\\资源𠀋\\'
        with_fixture = fixture.Fixture(root)
        try:
            maximum = 1023 - len(root.encode('utf-16-le')) // 2
            for path, match in [('Video/movie/Return/TheOculus_02.avi', True),
                    ('vIdEo\\汉字𠀋.avi', True), ('Video/' + 'x'*(maximum-6), True),
                    ('Video/' + 'x'*(maximum-5), False), ('VideoExtra/a', False),
                    ('Video', False), ('D:\\Video\\a.avi', False), ('Music/a', False), ('', False), (None, False)]:
                with self.subTest(path=str(path)[:60]):
                    before = with_fixture.invoke(path, 'WideCode', False)
                    after = with_fixture.invoke(path, 'WideCode')
                    fixture.MusicAbsolutePathTests.assert_abi(
                        self, before, after, root+path if match else path, 2)
                    if not match:
                        self.assertEqual(after['entry_registers'][1], after['original_pointer'])
        finally:
            with_fixture.close()

    def test_invalid_roots_and_live_iat(self):
        for root, units in [('', None), ('x'*1023, None), ('C:\\', 0xFFFFFFFF)]:
            f = fixture.Fixture(root, units)
            try:
                self.assertEqual(f.invoke('Video/a.avi', 'WideCode')['filename'], 'Video/a.avi')
                f.set_iat(f.alternate_a, f.alternate_w)
                self.assertEqual(f.invoke('Video/a.avi', 'WideCode')['api_tag'], 22)
            finally:
                f.close()

    def test_real_file_after_working_directory_drift(self):
        with tempfile.TemporaryDirectory(prefix='video-path-') as temporary:
            client = Path(temporary)/'client 资源𠀋'
            movies = client/'Video/movie/Return'
            wrong = client/'AntiCheatExpert/InGame/x64'
            movies.mkdir(parents=True); wrong.mkdir(parents=True)
            (movies/'fixture.avi').write_bytes(b'unchanged-video-fixture')
            f = fixture.Fixture(str(client)+'\\'); previous = os.getcwd()
            try:
                wide = c.cast(f.k.CreateFileW, c.c_void_p).value
                f.set_iat(wide, wide); os.chdir(wrong)
                path = 'Video/movie/Return/fixture.avi'
                native = c.WINFUNCTYPE(c.c_uint64, *([c.c_uint64]*7), use_last_error=True)(wide)
                text = c.create_unicode_buffer(path)
                self.assertEqual(native(c.addressof(text), 0x80000000, 1, 0, 3, 0x80, 0), 0xFFFFFFFFFFFFFFFF)
                self.assertEqual(c.get_last_error(), 3)
                self.assertEqual(f.read_real(path, 'WideCode')[0], b'unchanged-video-fixture')
                self.assertEqual(f.read_real('Video/missing.avi', 'WideCode'), (None, 2))
                with concurrent.futures.ThreadPoolExecutor(max_workers=4) as pool:
                    results = list(pool.map(lambda _: f.read_real(path, 'WideCode')[0], range(64)))
                self.assertTrue(all(value == b'unchanged-video-fixture' for value in results))
                self.assertEqual(os.getcwd(), str(wrong))
            finally:
                os.chdir(previous); f.close()


if __name__ == '__main__':
    result = unittest.TextTestRunner(verbosity=2).run(unittest.defaultTestLoader.loadTestsFromTestCase(VideoTests))
    if len(sys.argv) == 2:
        Path(sys.argv[1]).write_text(json.dumps(dict(Passed=result.wasSuccessful(), Tests=result.testsRun,
            Errors=len(result.errors), Failures=len(result.failures), GameAccessed=False)), encoding='utf-8')
    raise SystemExit(0 if result.wasSuccessful() else 1)
