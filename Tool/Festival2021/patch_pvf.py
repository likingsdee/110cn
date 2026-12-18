#!/usr/bin/env python3
"""Build a new client100_sk_nkpi candidate from exact, reviewed replacements.

Format reference: Server/src/Serve100.Infrastructure/Resources/NativePvf100/
PvfArchive.cs, PvfDecryptor.cs and Client100Envelope.cs. No private keys are
embedded here. This is an offline maintenance tool, never a runtime dependency.
"""
from __future__ import annotations

import argparse
import base64
from dataclasses import dataclass
import hashlib
import json
import os
from pathlib import Path
import re
import struct
import sys
import tempfile
import zlib

from cryptography.hazmat.primitives import serialization
from cryptography.hazmat.primitives.asymmetric import padding, rsa
from cryptography.hazmat.primitives.ciphers import Cipher, algorithms, modes

FORMAT = 'festival2021-pvf-patch/v1'
MASK32 = 0xFFFFFFFF
INT32_MAX = 0x7FFFFFFF


def sha256(value):
    return hashlib.sha256(value).hexdigest()


def file_sha256(path):
    with Path(path).open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def _digest(value, label):
    if not isinstance(value, str) or not re.fullmatch(r'[0-9a-fA-F]{64}', value):
        raise ValueError(label + ' must be a SHA256 hex digest')
    return value.lower()


def _integer(value, label, low=0, high=INT32_MAX):
    if type(value) is not int or not low <= value <= high:
        raise ValueError(label + ' is outside its integer bounds')
    return value


def _fields(value, allowed, required, label):
    if not isinstance(value, dict) or not required <= value.keys() or value.keys() - allowed:
        raise ValueError(label + ' has missing or unknown fields')


def _crypt(label, source, magic=0x269EC3):
    # UTF-16 code units and unsigned wrap, matching DecryptProtectedCore.
    words = struct.unpack('<4H', label[:4].encode('utf-16le'))
    state = (0x339E9711 * words[0] + 0x393 * (words[3] + 0x393 * (words[2] + 0x393 * words[1]))) & MASK32
    output = bytearray(source)
    full = len(output) // 4 * 4
    for offset in range(0, full, 4):
        first = (0x343FD * state + magic) & MASK32
        state = (0x343FD * first + magic) & MASK32
        mask = (first & 0xFFFF0000) | (state >> 16)
        value = struct.unpack_from('<I', output, offset)[0] ^ mask
        struct.pack_into('<I', output, offset, value)
    if full != len(output):
        first = (0x343FD * state + magic) & MASK32
        second = (0x343FD * first + magic) & MASK32
        key = struct.pack('<I', (first & 0xFFFF0000) | (second >> 16))
        for offset in range(len(output) - full):
            output[full + offset] ^= key[offset]
    return bytes(output)


def _aes(key, source, encrypt):
    cipher = Cipher(algorithms.AES(key), modes.CBC(bytes(16)))
    transform = cipher.encryptor() if encrypt else cipher.decryptor()
    return transform.update(source) + transform.finalize()


class Client100Envelope:
    REGION = 0xA00000
    PREFIX = 0x2800

    def __init__(self, sidecar, profile_path):
        try:
            profile_bytes = Path(profile_path).read_bytes()
            if not 0 < len(profile_bytes) <= 65536:
                raise ValueError()
            profile = json.loads(profile_bytes)
            master = bytes.fromhex(profile['masterKey'])
            algorithms.AES(master)  # Native reader validates this even for a short key table.
            private = serialization.load_pem_private_key(profile['rsaPem'].encode('ascii'), password=None)
            if not isinstance(private, rsa.RSAPrivateKey):
                raise ValueError()
            block = private.key_size // 8
            if not sidecar or len(sidecar) % block:
                raise ValueError()
            keys = bytearray().join(private.decrypt(sidecar[start:start + block], padding.PKCS1v15())
                                    for start in range(0, len(sidecar), block))
            encrypted_length = len(keys) // 256 * 256
            if encrypted_length:
                keys[:encrypted_length] = _aes(master, keys[:encrypted_length], False)
            if not keys or len(keys) % 32:
                raise ValueError()
            self._keys = bytes(keys)
        except Exception:
            # Never expose supplied PEMs, master keys or crypto-library details.
            raise ValueError('Client100 profile or sk.dat could not be decoded') from None

    def check_length(self, length):
        last_start = (len(self._keys) // 32 - 1) * self.REGION
        if not last_start + self.PREFIX <= length <= last_start + self.REGION:
            raise ValueError('candidate exceeds the existing sk.dat region length bounds')

    def apply_in_place(self, data, *, encrypt):
        self.check_length(len(data))
        for index in range(len(self._keys) // 32):
            start = index * self.REGION
            data[start:start + self.PREFIX] = _aes(
                self._keys[index * 32:(index + 1) * 32], data[start:start + self.PREFIX], encrypt)

    def transform(self, source, *, encrypt):
        output = bytearray(source)
        self.apply_in_place(output, encrypt=encrypt)
        return bytes(output)


def canonical_path(value):
    if not isinstance(value, str) or not value.strip():
        raise ValueError('target path is empty')
    path = value.replace('\\', '/').strip()
    if path.startswith('/') or ':' in path or any(part in ('', '.', '..') for part in path.split('/')):
        raise ValueError('target path must be a canonical relative PVF path')
    return path


def _decode_text(value):
    for encoding in ('utf-8', 'gb18030', 'latin-1'):
        try:
            return value.decode(encoding)
        except UnicodeDecodeError:
            continue
    raise ValueError('invalid archive string')


@dataclass
class _Pool:
    label: str
    mask: int
    prefix: bytes
    raw: bytearray
    original: bytes
    initial_size: int

    def encoded(self):
        if len(self.raw) == self.initial_size:
            return self.original
        encrypted = _crypt(self.label, zlib.compress(self.raw, 9), 0x269EC9)
        return struct.pack('<2I', len(encrypted) ^ self.mask, len(self.raw) ^ len(encrypted)) + encrypted


class Archive:
    """Read-only logical view; preserves original table, hash and group bytes."""
    def __init__(self, wrapped, envelope):
        self.data = bytearray(wrapped)
        envelope.apply_in_place(self.data, encrypt=False)
        self.header = bytearray(_crypt('iNfO', self.data[:48]))
        if self.header[:4] != b'nkpi':
            raise ValueError('source is not client100_sk_nkpi')
        self.count, self.body_size, self.group_count, self.hash_size, self.name_size = (
            struct.unpack_from('<i', self.header, pos)[0] for pos in (24, 32, 36, 40, 44))
        if any(value < 0 for value in (self.count, self.body_size, self.group_count, self.hash_size, self.name_size)):
            raise ValueError('negative NKPI header field')
        self.table_end = 48 + self.count * 24
        self.name_start = self.table_end + self.hash_size
        self.group_start = self.name_start + self.name_size
        self.body_start = self.group_start + self.group_count * 8
        if self.name_size < 24 or self.body_start > len(self.data):
            raise ValueError('NKPI directory exceeds source bounds')
        self.table = bytearray(self.data[48:self.table_end])
        self.hash_block = bytes(self.data[self.table_end:self.name_start])
        self.names = bytes(self.data[self.name_start:self.group_start])
        self.group_bytes = _crypt('Gidx', self.data[self.group_start:self.body_start])
        self.groups = list(struct.iter_unpack('<2i', self.group_bytes))
        previous = 0
        for end, _ in self.groups:
            if end <= previous or self.body_start + end > len(self.data):
                raise ValueError('invalid NKPI group interval')
            previous = end
        self.body_end = previous
        if self.body_size < self.body_end or self.body_start + self.body_size > len(self.data):
            raise ValueError('NKPI body size does not contain all chunks')
        self.pools = []
        pos = 8
        for label, mask in (('stAs', 0xE7ADF7EA), ('stWs', 0xB8DEA7AC)):
            if pos + 8 > len(self.names):
                raise ValueError('truncated NKPI string-pool prefix')
            size = struct.unpack_from('<I', self.names, pos)[0] ^ mask
            end = pos + 8 + size
            if size <= 0 or end > len(self.names):
                raise ValueError('invalid NKPI string-pool interval')
            try:
                raw = bytearray(zlib.decompress(_crypt(label, self.names[pos + 8:end], 0x269EC9)))
            except zlib.error:
                raise ValueError('invalid NKPI compressed string pool') from None
            self.pools.append(_Pool(label, mask, self.names[pos:pos + 8], raw, self.names[pos:end], len(raw)))
            pos = end
        self.name_suffix = self.names[pos:]
        self._appended_strings = {}
        self._chunks = {}
        self._targets = None

    def string(self, offset):
        if offset < 0:
            raise ValueError('negative NKPI string offset')
        wide = bool(offset & 1)
        source = self.pools[int(wide)].raw
        at = (offset >> 1) * (2 if wide else 1)
        if at >= len(source):
            raise ValueError('NKPI string offset exceeds pool')
        if not wide:
            end = source.find(0, at)
            if end < 0:
                raise ValueError('unterminated NKPI byte string')
            return _decode_text(source[at:end])
        end = at
        while end + 1 < len(source):
            if source[end:end + 2] == b'\0\0':
                return source[at:end].decode('utf-16le')
            end += 2
        raise ValueError('unterminated NKPI Unicode string')

    def find_targets(self, requested):
        wanted = {path.casefold() for path in requested}
        matches = {}
        for index, row in enumerate(struct.iter_unpack('<6i', self.table)):
            try:
                name, directory = self.string(row[0]), self.string(row[1])
            except (ValueError, UnicodeError):
                # Native PvfArchive tolerates unrelated invalid name offsets.
                # They cannot identify a reviewed target and remain byte-exact.
                continue
            path = (directory + '/' if directory else '') + name
            key = path.replace('\\', '/').casefold()
            if key in wanted:
                if key in matches:
                    raise ValueError('duplicate archive target path: ' + requested[key])
                matches[key] = index
        for key in wanted - matches.keys():
            raise ValueError('missing existing target path: ' + requested[key])
        return matches

    def row(self, index):
        return struct.unpack_from('<6i', self.table, index * 24)

    def raw(self, index):
        _, _, group, offset, size, _ = self.row(index)
        if not 0 <= group < self.group_count or offset < 0 or size < 0:
            raise ValueError('invalid NKPI file interval')
        if group not in self._chunks:
            start = self.groups[group - 1][0] if group else 0
            end = self.groups[group][0]
            try:
                self._chunks[group] = zlib.decompress(_crypt('mAIn', self.data[self.body_start + start:self.body_start + end]))
            except zlib.error:
                raise ValueError('invalid NKPI compressed body chunk') from None
        expanded = self._chunks[group]
        if offset + size > len(expanded):
            raise ValueError('NKPI file exceeds expanded chunk')
        return expanded[offset:offset + size]

    def append_string(self, value):
        if not isinstance(value, str) or '\0' in value:
            raise ValueError('inserted token string must be a string without NUL')
        if value in self._appended_strings:
            return self._appended_strings[value]
        wide = not value.isascii()
        pool = self.pools[int(wide)].raw
        if wide and len(pool) % 2:
            raise ValueError('unaligned NKPI Unicode pool')
        offset = len(pool) | 1 if wide else len(pool) * 2
        _integer(offset, 'new string offset')
        pool.extend(value.encode('utf-16le' if wide else 'ascii') + (b'\0\0' if wide else b'\0'))
        self._appended_strings[value] = offset
        return offset

    def encode_token(self, value):
        if isinstance(value, dict) and set(value) == {'rawHex'}:
            try:
                raw = bytes.fromhex(value['rawHex'])
            except (TypeError, ValueError):
                raise ValueError('rawHex token is invalid') from None
            if len(raw) != 5:
                raise ValueError('rawHex must encode exactly one five-byte token')
            return raw
        if isinstance(value, dict) and value.get('type') in (3, 6, 8) and type(value['type']) is int:
            _fields(value, {'type', 'string'}, {'type', 'string'}, 'string token')
            return struct.pack('<Bi', value['type'], self.append_string(value['string']))
        _fields(value, {'type', 'int'}, {'type', 'int'}, 'integer token')
        if type(value['type']) is not int or value['type'] != 0:
            raise ValueError('only type 0 integer and types 3/6/8 string tokens can be compiled; preserve others with rawHex')
        return struct.pack('<Bi', 0, _integer(value['int'], 'integer token', -0x80000000))

    def replacement(self, specification, old, data_type):
        if 'rawBase64' in specification:
            try:
                raw = base64.b64decode(specification['rawBase64'], validate=True)
            except (TypeError, ValueError):
                raise ValueError('rawBase64 replacement is invalid') from None
        else:
            if data_type != 1 or len(old) % 5:
                raise ValueError('token splice requires an aligned type 1 script')
            edits = specification['tokenSplices']
            if not isinstance(edits, list):
                raise ValueError('tokenSplices must be an array')
            cursor = 0
            last_at = -1
            pieces = []
            for edit in edits:
                _fields(edit, {'at', 'deleteCount', 'insert'}, {'at', 'deleteCount', 'insert'}, 'token splice')
                at = _integer(edit['at'], 'splice at', high=len(old) // 5)
                count = _integer(edit['deleteCount'], 'splice deleteCount', high=len(old) // 5 - at)
                if at < cursor or at <= last_at:
                    raise ValueError('token splices must be ordered and non-overlapping')
                if not isinstance(edit['insert'], list):
                    raise ValueError('token splice insert must be an array')
                pieces.extend((old[cursor * 5:at * 5], b''.join(self.encode_token(item) for item in edit['insert'])))
                cursor, last_at = at + count, at
            pieces.append(old[cursor * 5:])
            raw = b''.join(pieces)
        if data_type == 1 and len(raw) % 5:
            raise ValueError('type 1 raw replacement must contain whole five-byte tokens')
        _integer(len(raw), 'replacement raw size')
        return raw


def _identity(path):
    info = path.stat()
    return info.st_dev, info.st_ino, info.st_size, info.st_mtime_ns


def _new_output(path, inputs):
    resolved = Path(path).resolve()
    if resolved in inputs:
        raise ValueError('output must differ from every source input path')
    if resolved.exists():
        raise FileExistsError('output already exists; use a new candidate path')
    return resolved


def _publish_new(path, value):
    """Same-directory temporary file, fsync and atomic no-overwrite publication."""
    path.parent.mkdir(parents=True, exist_ok=True)
    descriptor, temporary = tempfile.mkstemp(prefix='.' + path.name + '-', suffix='.tmp', dir=path.parent)
    try:
        with os.fdopen(descriptor, 'wb') as stream:
            stream.write(value)
            stream.flush()
            os.fsync(stream.fileno())
        # Unlike rename/replace on POSIX, link cannot overwrite a racing output.
        os.link(temporary, path)
    finally:
        Path(temporary).unlink(missing_ok=True)


def patch_archive(source_path, sidecar_path, profile_path, manifest, output_path, receipt_path=None,
                  *, manifest_file_sha256=None):
    source, sidecar, profile = (Path(value).resolve() for value in (source_path, sidecar_path, profile_path))
    inputs = {source, sidecar, profile}
    output = _new_output(output_path, inputs)
    receipt = _new_output(receipt_path, inputs | {output}) if receipt_path else None
    if len(inputs) != 3:
        raise ValueError('source, sk.dat and profile must be different input files')
    _fields(manifest, {'format', 'sourceSha256', 'replacements'}, {'format', 'sourceSha256', 'replacements'}, 'manifest')
    if manifest['format'] != FORMAT:
        raise ValueError('unsupported patch manifest format')
    expected_source = _digest(manifest['sourceSha256'], 'source SHA256 digest')
    replacements = manifest['replacements']
    if not isinstance(replacements, list) or not replacements:
        raise ValueError('replacements must be a nonempty array')
    targets = {}
    for specification in replacements:
        _fields(specification, {'path', 'expectedRawSha256', 'rawBase64', 'tokenSplices'},
                {'path', 'expectedRawSha256'}, 'replacement')
        if ('rawBase64' in specification) == ('tokenSplices' in specification):
            raise ValueError('replacement requires exactly one of rawBase64 or tokenSplices')
        path = canonical_path(specification['path'])
        key = path.casefold()
        if key in targets:
            raise ValueError('duplicate manifest target path: ' + path)
        targets[key] = path
        _digest(specification['expectedRawSha256'], 'expected raw SHA256 digest')
    identities = {path: _identity(path) for path in inputs}
    original = source.read_bytes()
    actual_source = sha256(original)
    if actual_source != expected_source:
        raise ValueError('source SHA256 digest does not match the reviewed manifest')
    envelope = Client100Envelope(sidecar.read_bytes(), profile)
    archive = Archive(original, envelope)
    indexes = archive.find_targets(targets)
    prepared, rows = [], []
    for specification in replacements:
        path = canonical_path(specification['path'])
        index = indexes[path.casefold()]
        old = archive.raw(index)
        old_digest = sha256(old)
        if old_digest != specification['expectedRawSha256'].lower():
            raise ValueError('raw SHA256 digest does not match target: ' + path)
        new = archive.replacement(specification, old, archive.row(index)[5])
        rows.append({'path': path, 'index': index, 'dataType': archive.row(index)[5],
                     'beforeRawSha256': old_digest, 'afterRawSha256': sha256(new),
                     'beforeBytes': len(old), 'afterBytes': len(new), 'changed': old != new})
        if old != new:
            prepared.append((index, new))
    if prepared:
        payload = bytearray()
        new_group = archive.group_count
        for index, raw in prepared:
            struct.pack_into('<3i', archive.table, index * 24 + 8, new_group, len(payload), len(raw))
            payload.extend(raw)
        compressed = _crypt('mAIn', zlib.compress(payload, 9))
        names = archive.names[:8] + b''.join(pool.encoded() for pool in archive.pools) + archive.name_suffix
        body_end = archive.body_end + len(compressed)
        body_size = archive.body_size + len(compressed)
        for value in (body_end, body_size, len(names), new_group + 1):
            _integer(value, 'candidate header field')
        _integer(len(payload), 'new chunk expanded size')
        group_bytes = archive.group_bytes + struct.pack('<2i', body_end, len(payload))
        struct.pack_into('<i', archive.header, 32, body_size)
        struct.pack_into('<i', archive.header, 36, new_group + 1)
        struct.pack_into('<i', archive.header, 44, len(names))
        candidate = bytearray(_crypt('iNfO', archive.header))
        candidate.extend(archive.table)
        candidate.extend(archive.hash_block)
        candidate.extend(names)
        candidate.extend(_crypt('Gidx', group_bytes))
        candidate.extend(memoryview(archive.data)[archive.body_start:archive.body_start + archive.body_end])
        candidate.extend(compressed)
        candidate.extend(memoryview(archive.data)[archive.body_start + archive.body_end:])
        envelope.apply_in_place(candidate, encrypt=True)
        # Reopen the completed wrapped bytes, not an unwrapped intermediate.
        verification = Archive(candidate, envelope)
        for index, raw in prepared:
            if verification.raw(index) != raw:
                raise ValueError('candidate raw readback failed')
        if verification.hash_block != archive.hash_block or verification.count != archive.count:
            raise ValueError('candidate directory/hash preservation failed')
        result = candidate
    else:
        result = original
    if any(_identity(path) != identities[path] for path in inputs) or file_sha256(source) != actual_source:
        raise ValueError('source inputs changed while building candidate; no output published')
    report = {'format': 'festival2021-pvf-receipt/v1', 'status': 'PATCHED' if prepared else 'NO_CHANGE',
              'sourceSha256': actual_source, 'candidateSha256': sha256(result),
              'sourceBytes': len(original), 'candidateBytes': len(result),
              'sidecarSha256': file_sha256(sidecar), 'profileSha256': file_sha256(profile),
              'manifestCanonicalSha256': sha256(json.dumps(manifest, sort_keys=True, ensure_ascii=False, separators=(',', ':')).encode()),
              'manifestFileSha256': manifest_file_sha256,
              'compressionZlibVersion': zlib.ZLIB_RUNTIME_VERSION,
              'preserved': ['entry count/order/name/directory/data type', 'hash region',
                            'existing string-pool bytes/offsets', 'all original encrypted body chunks',
                            'all untouched file raw bytes (unchanged pointers, pools and chunks)'],
              'replacements': rows}
    _publish_new(output, result)
    if receipt:
        _publish_new(receipt, (json.dumps(report, ensure_ascii=False, indent=2) + '\n').encode('utf-8'))
    return report


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ('source', 'sidecar', 'profile', 'manifest', 'output'):
        parser.add_argument('--' + name, required=True, type=Path)
    parser.add_argument('--receipt', type=Path)
    args = parser.parse_args(argv)
    try:
        manifest_path = args.manifest.resolve()
        if args.output.resolve() == manifest_path or (args.receipt and args.receipt.resolve() == manifest_path):
            raise ValueError('output must differ from manifest input')
        manifest_bytes = manifest_path.read_bytes()
        # Duplicate JSON keys must not silently turn an exact reviewed edit into
        # a different one. Replacements themselves are an ordered array.
        def pairs(items):
            result = {}
            for key, value in items:
                if key in result:
                    raise ValueError('duplicate JSON manifest field')
                result[key] = value
            return result
        manifest = json.loads(manifest_bytes, object_pairs_hook=pairs)
        report = patch_archive(args.source, args.sidecar, args.profile, manifest, args.output, args.receipt,
                               manifest_file_sha256=sha256(manifest_bytes))
        print(json.dumps({'status': report['status'], 'candidateSha256': report['candidateSha256'],
                          'candidateBytes': report['candidateBytes'], 'targets': len(report['replacements']),
                          'changed': sum(row['changed'] for row in report['replacements'])}, ensure_ascii=False))
        return 0
    except ValueError as error:
        # All crypto/profile validation is sanitized in Client100Envelope.
        print('PVF patch rejected: ' + str(error) + '; no source was written.', file=sys.stderr)
        return 2
    except (OSError, KeyError, TypeError, struct.error):
        # Profile errors and malformed JSON can otherwise echo secret-bearing
        # input lines. The API provides specific safe validation exceptions.
        print('PVF patch rejected: check input identity, manifest, candidate paths and paired envelope files; no source was written.', file=sys.stderr)
        return 2


if __name__ == '__main__':
    raise SystemExit(main())
