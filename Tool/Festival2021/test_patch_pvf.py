"""Asset-free NKPI/envelope fixtures; never reads player or client files."""
import base64
import hashlib
import json
from pathlib import Path
import struct
import subprocess
import sys
import tempfile
import unittest
import zlib

from cryptography.hazmat.primitives import serialization
from cryptography.hazmat.primitives.asymmetric import padding, rsa
from cryptography.hazmat.primitives.ciphers import Cipher, algorithms, modes

try:
    import patch_pvf
except ModuleNotFoundError:
    patch_pvf = None


def digest(value):
    return hashlib.sha256(value).hexdigest()


def reference_crypt(label, data, magic=0x269EC3):
    words = [ord(c) for c in label]
    state = (0x339E9711 * words[0] + 0x393 * (words[3] + 0x393 * (words[2] + 0x393 * words[1]))) & 0xFFFFFFFF
    output = bytearray(data)
    for offset in range(0, len(output), 4):
        first = (214013 * state + magic) & 0xFFFFFFFF
        state = (214013 * first + magic) & 0xFFFFFFFF
        stream = struct.pack('<I', (first & 0xFFFF0000) | (state >> 16))
        for at, byte in enumerate(stream[:len(output) - offset]):
            output[offset + at] ^= byte
    return bytes(output)


def aes_cbc(key, value, encrypt):
    cipher = Cipher(algorithms.AES(key), modes.CBC(bytes(16)))
    worker = cipher.encryptor() if encrypt else cipher.decryptor()
    return worker.update(value) + worker.finalize()


def reference_envelope(value, keys, encrypt):
    output = bytearray(value)
    for index, key in enumerate(keys):
        start = index * 0xA00000
        output[start:start + 0x2800] = aes_cbc(key, output[start:start + 0x2800], encrypt)
    return bytes(output)


def token(kind, value):
    return struct.pack('<Bi', kind, value)


class ReferenceArchive:
    def __init__(self, value, keys):
        self.decoded = reference_envelope(value, keys, False)
        self.header = reference_crypt('iNfO', self.decoded[:48])
        assert self.header[:4] == b'nkpi'
        self.count, self.body_size, self.groups, self.hash_size, self.name_size = (
            struct.unpack_from('<i', self.header, at)[0] for at in (24, 32, 36, 40, 44))
        table_end = 48 + self.count * 24
        self.entries = list(struct.iter_unpack('<6i', self.decoded[48:table_end]))
        self.hash_block = self.decoded[table_end:table_end + self.hash_size]
        self.names = self.decoded[table_end + self.hash_size:table_end + self.hash_size + self.name_size]
        group_start = table_end + self.hash_size + self.name_size
        self.group_bytes = reference_crypt('Gidx', self.decoded[group_start:group_start + self.groups * 8])
        self.group_rows = list(struct.iter_unpack('<2i', self.group_bytes))
        self.body = self.decoded[group_start + self.groups * 8:]
        pools = []
        pos = 8
        for label, mask in (('stAs', 0xE7ADF7EA), ('stWs', 0xB8DEA7AC)):
            size = struct.unpack_from('<I', self.names, pos)[0] ^ mask
            pos += 8
            pools.append(zlib.decompress(reference_crypt(label, self.names[pos:pos + size], 0x269EC9)))
            pos += size
        self.ascii, self.wide = pools
        self.paths = {self.string(row[1]) + '/' + self.string(row[0]): index for index, row in enumerate(self.entries)}

    def string(self, offset):
        if offset < 0:
            return ''
        if offset & 1:
            start = (offset >> 1) * 2
            end = start
            while self.wide[end:end + 2] != b'\0\0':
                end += 2
            return self.wide[start:end].decode('utf-16le')
        start = offset >> 1
        return self.ascii[start:self.ascii.index(0, start)].decode('utf-8')

    def raw(self, path):
        row = self.entries[self.paths[path]]
        group = row[2]
        begin = self.group_rows[group - 1][0] if group else 0
        end = self.group_rows[group][0]
        expanded = zlib.decompress(reference_crypt('mAIn', self.body[begin:end]))
        return expanded[row[3]:row[3] + row[4]]


class PvfPatchTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.private = rsa.generate_private_key(public_exponent=65537, key_size=2048)
        cls.master = bytes(range(16))
        cls.keys = [bytes(range(32))]

    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.folder = Path(self.temp.name)
        self.source = self.folder / 'original.pvf'
        self.output = self.folder / 'candidate.pvf'
        self.sidecar = self.folder / 'sk.dat'
        self.profile = self.folder / 'profile.json'
        self.profile.write_text(json.dumps({
            'rsaPem': self.private.private_bytes(serialization.Encoding.PEM, serialization.PrivateFormat.PKCS8,
                                                 serialization.NoEncryption()).decode(),
            'masterKey': self.master.hex()}), encoding='utf-8')
        self.sidecar.write_bytes(self.private.public_key().encrypt(self.keys[0], padding.PKCS1v15()))
        pool = bytearray()

        def string(value):
            offset = len(pool) * 2
            pool.extend(value.encode() + b'\0')
            return offset

        directory, keep_name, change_name, tag, old_text = map(string, ('etc', 'keep.etc', 'change.etc', '[old]', 'old value'))
        self.keep = token(0, 7) + bytes.fromhex('05aabbccdd') + bytes.fromhex('0711223344')
        self.change = token(3, tag) + token(0, 2021) + bytes.fromhex('05a1b2c3d4') + token(6, old_text) + bytes.fromhex('07e5f60718')
        body = reference_crypt('mAIn', zlib.compress(self.keep + self.change))
        names = bytearray(b'NAMEKEEP')
        for label, mask, text in (('stAs', 0xE7ADF7EA, bytes(pool)), ('stWs', 0xB8DEA7AC, '\0原有\0'.encode('utf-16le'))):
            encrypted = reference_crypt(label, zlib.compress(text), 0x269EC9)
            names.extend(struct.pack('<II', len(encrypted) ^ mask, 0x1234ABCD) + encrypted)
        table = (struct.pack('<6i', keep_name, directory, 0, 0, len(self.keep), 1)
                 + struct.pack('<6i', change_name, directory, 0, len(self.keep), len(self.change), 1))
        hashes = bytes(range(128))
        header = bytearray(b'nkpi' + b'PRESERVED-HEADER-XYZ!')
        header = header[:24] + struct.pack('<6i', 2, 0x12345678, len(body), 1, len(hashes), len(names))
        decoded = (reference_crypt('iNfO', header) + table + hashes + names
                   + reference_crypt('Gidx', struct.pack('<2i', len(body), len(self.keep + self.change))) + body)
        decoded += bytes(0x2800 + 37 - len(decoded))
        self.source.write_bytes(reference_envelope(decoded, self.keys, True))
        self.original = self.source.read_bytes()

    def api(self):
        self.assertIsNotNone(patch_pvf, 'PVF candidate patch implementation is missing')
        return patch_pvf

    def manifest(self, **replacement):
        return {'format': 'festival2021-pvf-patch/v1', 'sourceSha256': digest(self.original),
                'replacements': [{'path': 'etc/change.etc', 'expectedRawSha256': digest(self.change), **replacement}]}

    def apply(self, manifest, **kwargs):
        return self.api().patch_archive(self.source, self.sidecar, self.profile, manifest,
                                        kwargs.get('output', self.output))

    def test_raw_replace_preserves_unchanged_raw_hash_directory_and_original_chunks(self):
        replacement = token(0, 2030)  # Five bytes also exercises the protected XOR tail.
        report = self.apply(self.manifest(rawBase64=base64.b64encode(replacement).decode()))
        before = ReferenceArchive(self.original, self.keys)
        after = ReferenceArchive(self.output.read_bytes(), self.keys)
        self.assertEqual(self.original, self.source.read_bytes())
        self.assertEqual(self.keep, after.raw('etc/keep.etc'))
        self.assertEqual(replacement, after.raw('etc/change.etc'))
        self.assertEqual(before.hash_block, after.hash_block)
        self.assertEqual(before.names, after.names)
        self.assertEqual(before.entries[0], after.entries[0])
        self.assertEqual(before.entries[1][:2], after.entries[1][:2])
        self.assertEqual(before.entries[1][5], after.entries[1][5])
        self.assertEqual(before.body[:before.body_size], after.body[:before.body_size])
        self.assertEqual(before.group_bytes, after.group_bytes[:len(before.group_bytes)])
        self.assertEqual(len(replacement), after.group_rows[-1][1])
        self.assertEqual(1, len(report['replacements']))

    def test_splices_preserve_unknown_tokens_and_append_unicode_strings(self):
        self.apply(self.manifest(tokenSplices=[
            {'at': 0, 'deleteCount': 2, 'insert': [{'type': 3, 'string': '[new]'}, {'type': 0, 'int': 2030}]},
            {'at': 3, 'deleteCount': 1, 'insert': [{'type': 6, 'string': '全年同时开放'}]}]))
        before = ReferenceArchive(self.original, self.keys)
        after = ReferenceArchive(self.output.read_bytes(), self.keys)
        raw = after.raw('etc/change.etc')
        self.assertEqual(self.change[10:15], raw[10:15])
        self.assertEqual(self.change[20:25], raw[20:25])
        self.assertEqual(2030, struct.unpack_from('<i', raw, 6)[0])
        self.assertEqual('[new]', after.string(struct.unpack_from('<i', raw, 1)[0]))
        self.assertEqual('全年同时开放', after.string(struct.unpack_from('<i', raw, 16)[0]))
        self.assertTrue(after.ascii.startswith(before.ascii))
        self.assertTrue(after.wide.startswith(before.wide))

    def test_duplicate_and_missing_targets_are_rejected_without_output(self):
        manifest = self.manifest(rawBase64='AA==')
        manifest['replacements'].append({**manifest['replacements'][0], 'path': 'ETC\\CHANGE.ETC'})
        with self.assertRaisesRegex(ValueError, 'duplicate'):
            self.apply(manifest)
        self.assertFalse(self.output.exists())
        manifest['replacements'] = [{**manifest['replacements'][0], 'path': 'etc/missing.etc'}]
        with self.assertRaisesRegex(ValueError, 'missing'):
            self.apply(manifest)
        self.assertFalse(self.output.exists())
        self.assertEqual(self.original, self.source.read_bytes())

    def test_source_and_output_same_path_is_rejected(self):
        with self.assertRaisesRegex(ValueError, 'source|input'):
            self.apply(self.manifest(rawBase64='AA=='), output=self.source)
        self.assertEqual(self.original, self.source.read_bytes())

    def test_existing_output_and_wrong_raw_digest_are_rejected(self):
        self.output.write_bytes(b'previous candidate')
        with self.assertRaises(FileExistsError):
            self.apply(self.manifest(rawBase64='AA=='))
        self.assertEqual(b'previous candidate', self.output.read_bytes())
        self.output.unlink()
        manifest = self.manifest(rawBase64='AA==')
        manifest['replacements'][0]['expectedRawSha256'] = '0' * 64
        with self.assertRaisesRegex(ValueError, 'digest|SHA256'):
            self.apply(manifest)
        self.assertFalse(self.output.exists())
        self.assertEqual(self.original, self.source.read_bytes())

    def test_reproduction_is_deterministic_and_reapplication_rejects_source_digest(self):
        manifest = self.manifest(rawBase64=base64.b64encode(token(0, 17)).decode())
        self.apply(manifest)
        second = self.folder / 'same-candidate.pvf'
        self.apply(manifest, output=second)
        self.assertEqual(self.output.read_bytes(), second.read_bytes())
        with self.assertRaisesRegex(ValueError, 'source.*digest|source.*SHA256'):
            self.api().patch_archive(self.output, self.sidecar, self.profile, manifest, self.folder / 'again.pvf')

    def test_noop_is_byte_identical_and_does_not_add_chunk(self):
        report = self.apply(self.manifest(rawBase64=base64.b64encode(self.change).decode()))
        self.assertEqual(self.original, self.output.read_bytes())
        self.assertEqual('NO_CHANGE', report['status'])

    def test_malformed_splice_and_misaligned_raw_leave_source_untouched(self):
        with self.assertRaisesRegex(ValueError, 'five-byte'):
            self.apply(self.manifest(rawBase64='AA=='))
        with self.assertRaisesRegex(ValueError, 'ordered|overlap'):
            self.apply(self.manifest(tokenSplices=[
                {'at': 1, 'deleteCount': 2, 'insert': []},
                {'at': 2, 'deleteCount': 0, 'insert': []}]))
        self.assertFalse(self.output.exists())
        self.assertEqual(self.original, self.source.read_bytes())

    def test_candidate_growth_beyond_existing_sk_region_is_rejected(self):
        decoded = reference_envelope(self.original, self.keys, False)
        decoded += bytes(0xA00000 - len(decoded))
        self.source.write_bytes(reference_envelope(decoded, self.keys, True))
        self.original = self.source.read_bytes()
        with self.assertRaisesRegex(ValueError, 'sk.dat|region'):
            self.apply(self.manifest(rawBase64=base64.b64encode(token(0, 17)).decode()))
        self.assertFalse(self.output.exists())
        self.assertEqual(self.original, self.source.read_bytes())

    def test_unrelated_malformed_name_is_preserved_like_native_reader(self):
        decoded = bytearray(reference_envelope(self.original, self.keys, False))
        struct.pack_into('<i', decoded, 48, -1)
        self.source.write_bytes(reference_envelope(decoded, self.keys, True))
        self.original = self.source.read_bytes()
        try:
            self.apply(self.manifest(rawBase64=base64.b64encode(token(0, 17)).decode()))
        except ValueError:
            self.fail('unrelated malformed names must retain native-reader compatibility')
        after = ReferenceArchive(self.output.read_bytes(), self.keys)
        self.assertEqual(-1, after.entries[0][0])
        self.assertEqual(self.keep, after.raw('etc/'))

    def test_invalid_master_key_is_rejected_without_echoing_private_input(self):
        api = self.api()
        profile = json.loads(self.profile.read_text())
        profile['masterKey'] = 'SYNTHETIC_PRIVATE_SENTINEL'
        self.profile.write_text(json.dumps(profile), encoding='utf-8')
        with self.assertRaisesRegex(ValueError, '^Client100 profile or sk.dat could not be decoded$'):
            api.Client100Envelope(self.sidecar.read_bytes(), self.profile)

    def test_cli_writes_candidate_and_receipt_with_manifest_file_digest(self):
        self.api()
        manifest = self.manifest(tokenSplices=[{'at': 1, 'deleteCount': 1, 'insert': [{'type': 0, 'int': 2030}]}])
        manifest_file, receipt_file = self.folder / 'manifest.json', self.folder / 'receipt.json'
        manifest_file.write_text(json.dumps(manifest), encoding='utf-8')
        command = [sys.executable, str(Path(patch_pvf.__file__)), '--source', str(self.source),
                   '--sidecar', str(self.sidecar), '--profile', str(self.profile), '--manifest', str(manifest_file),
                   '--output', str(self.output), '--receipt', str(receipt_file)]
        result = subprocess.run(command, capture_output=True, text=True)
        self.assertEqual(0, result.returncode, result.stderr)
        summary = json.loads(result.stdout)
        receipt = json.loads(receipt_file.read_text(encoding='utf-8'))
        self.assertEqual('PATCHED', summary['status'])
        self.assertEqual(digest(self.output.read_bytes()), receipt['candidateSha256'])
        self.assertEqual(digest(manifest_file.read_bytes()), receipt['manifestFileSha256'])
        self.assertEqual(self.original, self.source.read_bytes())
        result = subprocess.run(command, capture_output=True, text=True)
        self.assertEqual(2, result.returncode)
        self.assertNotIn('Traceback', result.stderr)

    def test_envelope_rsa_master_decryption_and_length_boundary(self):
        api = self.api()
        keys = [bytes([index]) * 32 for index in range(8)]
        encrypted_keys = aes_cbc(self.master, b''.join(keys), True)
        sidecar = b''.join(self.private.public_key().encrypt(encrypted_keys[start:start + 128], padding.PKCS1v15())
                           for start in range(0, len(encrypted_keys), 128))
        envelope = api.Client100Envelope(sidecar, self.profile)
        size = 7 * 0xA00000 + 0x2800
        plain = bytearray(size)
        for index in range(8):
            plain[index * 0xA00000:index * 0xA00000 + 0x2800] = bytes([index + 1]) * 0x2800
        wrapped = reference_envelope(plain, keys, True)
        self.assertEqual(bytes(plain), envelope.transform(wrapped, encrypt=False))
        self.assertEqual(wrapped, envelope.transform(plain, encrypt=True))
        with self.assertRaisesRegex(ValueError, 'sk.dat|region'):
            envelope.check_length(size - 1)
        with self.assertRaisesRegex(ValueError, 'sk.dat|region'):
            envelope.check_length(8 * 0xA00000 + 1)

    def test_string_pool_prefix_updates_uncompressed_length_xor_compressed_length(self):
        self.apply(self.manifest(tokenSplices=[
            {'at': 0, 'deleteCount': 0, 'insert': [
                {'type': 6, 'string': 'ascii_new_token'},
                {'type': 6, 'string': '抗疲劳秘药（156点，无次数限制）'},
            ]}
        ]))
        env = self.api().Client100Envelope(self.sidecar.read_bytes(), self.profile)
        ar = self.api().Archive(self.output.read_bytes(), env)
        for pool in ar.pools:
            v0, v1 = struct.unpack_from('<2I', pool.prefix, 0)
            comp_len = v0 ^ pool.mask
            raw_len = v1 ^ comp_len
            self.assertEqual(len(pool.raw), raw_len, f'{pool.label} raw length mismatch')


if __name__ == '__main__':
    unittest.main()
