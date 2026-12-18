#!/usr/bin/env bash
set -euo pipefail
if [[ $# -ne 2 ]]; then
  echo "Usage: $0 INCOMING_DIRECTORY CLIENT_UPDATES_ROOT" >&2
  exit 2
fi
command -v python3 >/dev/null || { echo 'Python 3 is required.' >&2; exit 1; }
# The package contains data only. No file from INCOMING_DIRECTORY is executed.
python3 - "$1" "$2" <<'PY'
import fcntl
import hashlib
import json
import os
import re
import stat
import sys
import tempfile

LIMIT = 1024 * 1024
PROFILE = 's9a1-100cn-v1'
PINS = {
    'dnfbase.dll': '5A5CA2ED784EE7D6351DAECCFBC8DF91D0D8D58842AECF6B3CA6C7F335F5BBEA',
    'tenproxy.dll': '8E6C978EE255996FCBBE235EDFD502DEB5BAF3D5210A3130AEF98BA3D66E0FA3',
}

def reject_links(path):
    current = os.path.abspath(path)
    while True:
        if os.path.islink(current):
            raise ValueError('Update paths must not contain symbolic links.')
        if current == os.path.dirname(current):
            return
        current = os.path.dirname(current)

def unique_object(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValueError('Duplicate JSON member.')
        result[key] = value
    return result

def read_json(path):
    reject_links(path)
    with open(path, 'rb') as source:
        if not stat.S_ISREG(os.fstat(source.fileno()).st_mode):
            raise ValueError('Manifest must be a regular file.')
        data = source.read(LIMIT + 1)
    if not data or len(data) > LIMIT:
        raise ValueError('Manifest exceeds 1 MiB or is empty.')
    return data, json.loads(data, object_pairs_hook=unique_object)

def valid_path(path):
    if not isinstance(path, str) or not 1 <= len(path) <= 180:
        return False
    for part in path.split('/'):
        if (not re.fullmatch(r'[A-Za-z0-9_-][A-Za-z0-9_.-]*', part) or part.endswith('.') or
                re.match(r'^(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])($|\.)', part, re.I)):
            return False
    lower = path.lower()
    extension = os.path.splitext(lower)[1]
    return (lower in ('script.pvf', 'sk.dat', 'dstr.dat', 'clienttools/cloud-tools.json') or
            ('/' not in lower and extension == '.dll') or
            (lower.startswith('imagepacks2/') and extension == '.npk') or
            (lower.startswith(('clienttools/launcher/', 'clienttools/resourcecompatibility/')) and
             extension in ('.exe', '.dll', '.json', '.dat', '.bin')))

def ensure_resource_directory(path):
    reject_links(path)
    existed = os.path.isdir(path)
    os.makedirs(path, mode=0o755, exist_ok=True)
    reject_links(path)
    if not existed:
        # Only normalize the two resource directories this tool creates, never existing parents.
        descriptor = os.open(path, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW)
        try:
            os.fchmod(descriptor, 0o755)
        finally:
            os.close(descriptor)

def digest_file(path, size, expected, destination=None, public_readable=False):
    reject_links(path)
    digest = hashlib.sha256()
    count = 0
    with open(path, 'rb') as source:
        info = os.fstat(source.fileno())
        if not stat.S_ISREG(info.st_mode) or info.st_size != size:
            raise ValueError('Blob is not a regular file of the declared size.')
        while True:
            block = source.read(1024 * 1024)
            if not block:
                break
            count += len(block)
            if count > size:
                raise ValueError('Blob grew while being read.')
            digest.update(block)
            if destination is not None:
                destination.write(block)
        if count != size or digest.hexdigest().upper() != expected:
            raise ValueError('Blob SHA256 or size mismatch.')
        if public_readable and stat.S_IMODE(info.st_mode) != 0o644:
            # The verified regular-file handle is the only existing file whose mode is changed.
            os.fchmod(source.fileno(), 0o644)
            os.fsync(source.fileno())

def publish():
    incoming, root = (os.path.abspath(p) for p in sys.argv[1:])
    for path in (incoming, root):
        reject_links(path)
    common = os.path.commonpath((incoming, root))
    if common in (incoming, root):
        raise ValueError('Incoming and live directories must not overlap.')
    data, manifest = read_json(os.path.join(incoming, 'manifest.json'))
    if (not isinstance(manifest, dict) or set(manifest) != {'schema', 'profile', 'version', 'files'} or
            type(manifest['schema']) is not int or manifest['schema'] != 1 or manifest['profile'] != PROFILE or
            not isinstance(manifest['version'], str) or not re.fullmatch(r'[A-Za-z0-9][A-Za-z0-9._-]{0,79}', manifest['version']) or
            not isinstance(manifest['files'], list) or not 1 <= len(manifest['files']) <= 4096):
        raise ValueError('Invalid update manifest.')
    paths, blobs, total = {}, {}, 0
    for entry in manifest['files']:
        if (not isinstance(entry, dict) or not {'path', 'size', 'sha256'}.issubset(entry) or
                set(entry) - {'path', 'size', 'sha256', 'deltas'}):
            raise ValueError('Invalid update entry.')
        path, size, sha = entry['path'], entry['size'], entry['sha256']
        if (not valid_path(path) or path.lower() in paths or type(size) is not int or not 0 < size <= 4 * 1024**3 or
                not isinstance(sha, str) or not re.fullmatch('[A-Fa-f0-9]{64}', sha)):
            raise ValueError('Invalid update path, size or hash.')
        sha = sha.upper()
        if (sha in blobs and blobs[sha] != size) or (path.lower() in PINS and PINS[path.lower()] != sha):
            raise ValueError('Conflicting blob size or native client pin.')
        paths[path.lower()] = (sha, size)
        blobs[sha] = size
        total += size
        if 'deltas' in entry:
            deltas = entry['deltas']
            if path.lower() != 'script.pvf' or not isinstance(deltas, list) or not 1 <= len(deltas) <= 8:
                raise ValueError('PVF deltas must contain one to eight bases.')
            bases = set()
            for delta in deltas:
                if (not isinstance(delta, dict) or set(delta) != {'algorithm', 'baseSize', 'baseSha256', 'size', 'sha256'} or
                        delta['algorithm'] != 'dnf-copy-v1' or type(delta['baseSize']) is not int or not 0 < delta['baseSize'] <= 4 * 1024**3 or
                        not isinstance(delta['baseSha256'], str) or not re.fullmatch('[A-Fa-f0-9]{64}', delta['baseSha256']) or
                        delta['baseSha256'].upper() in bases or delta['baseSha256'].upper() == sha or
                        type(delta['size']) is not int or not 89 <= delta['size'] < size or
                        not isinstance(delta['sha256'], str) or not re.fullmatch('[A-Fa-f0-9]{64}', delta['sha256'])):
                    raise ValueError('Invalid PVF delta metadata.')
                bases.add(delta['baseSha256'].upper())
                patch_sha = delta['sha256'].upper()
                if patch_sha in blobs and blobs[patch_sha] != delta['size']:
                    raise ValueError('Conflicting delta blob size.')
                blobs[patch_sha] = delta['size']
    if total > 16 * 1024**3:
        raise ValueError('Update exceeds 16 GiB.')
    for path in paths:
        parts = path.split('/')
        if any('/'.join(parts[:i]) in paths for i in range(1, len(parts))):
            raise ValueError('Update file/directory conflict.')
    tool_paths = {path for path in paths if path.startswith('clienttools/')}
    if tool_paths:
        required = {'clienttools/cloud-tools.json', 'clienttools/launcher/dnf100launcher.exe',
                    'clienttools/resourcecompatibility/dnf100resourcelauncher.exe',
                    'clienttools/resourcecompatibility/dnf100resourcelauncher.dll',
                    'clienttools/resourcecompatibility/dnf100resourcelauncher.deps.json',
                    'clienttools/resourcecompatibility/dnf100resourcelauncher.runtimeconfig.json'}
        if not required.issubset(tool_paths):
            raise ValueError('Publish the complete paired ClientTools output.')
        tool_hash, _ = paths['clienttools/cloud-tools.json']
        _, tools = read_json(os.path.join(incoming, 'files', tool_hash))
        if not isinstance(tools, dict) or tools.get('schema') != 1 or not isinstance(tools.get('files'), list):
            raise ValueError('Invalid cloud-tools.json.')
        listed = set()
        for tool in tools['files']:
            if not isinstance(tool, dict) or not isinstance(tool.get('path'), str):
                raise ValueError('Invalid tool entry.')
            path = 'clienttools/' + tool['path'].lower()
            sha = tool.get('sha256')
            if (not valid_path('ClientTools/' + tool['path']) or path in listed or path not in paths or
                    path == 'clienttools/cloud-tools.json' or not isinstance(sha, str) or paths[path][0] != sha.upper()):
                raise ValueError('Tool hashes differ from the update manifest.')
            listed.add(path)
        if listed != tool_paths - {'clienttools/cloud-tools.json'}:
            raise ValueError('cloud-tools.json does not cover the complete tool pair.')
    # Validate the entire incoming package before changing live state.
    for sha, size in blobs.items():
        digest_file(os.path.join(incoming, 'files', sha), size, sha)
    ensure_resource_directory(root)
    lock_path = os.path.join(root, '.publish.lock')
    reject_links(lock_path)
    with open(lock_path, 'a+b') as lock:
        fcntl.flock(lock, fcntl.LOCK_EX)
        files = os.path.join(root, 'files')
        ensure_resource_directory(files)
        for sha, size in blobs.items():
            target = os.path.join(files, sha)
            reject_links(target)
            if os.path.exists(target):
                digest_file(target, size, sha, public_readable=True)
                continue
            descriptor, temporary = tempfile.mkstemp(prefix='.blob-', dir=files)
            try:
                with os.fdopen(descriptor, 'wb') as output:
                    digest_file(os.path.join(incoming, 'files', sha), size, sha, output)
                    output.flush()
                    os.fchmod(output.fileno(), 0o644)
                    os.fsync(output.fileno())
                os.replace(temporary, target)
            finally:
                if os.path.exists(temporary):
                    os.unlink(temporary)
        target = os.path.join(root, 'manifest.json')
        reject_links(target)
        descriptor, temporary = tempfile.mkstemp(prefix='.manifest-', dir=root)
        try:
            with os.fdopen(descriptor, 'wb') as output:
                output.write(data)
                output.flush()
                os.fchmod(output.fileno(), 0o644)
                os.fsync(output.fileno())
            # Blobs are durable before the manifest pointer switches. Keep old blobs for in-flight clients.
            directory_fd = os.open(files, os.O_RDONLY | os.O_DIRECTORY)
            try:
                os.fsync(directory_fd)
            finally:
                os.close(directory_fd)
            os.replace(temporary, target)
            directory_fd = os.open(root, os.O_RDONLY | os.O_DIRECTORY)
            try:
                os.fsync(directory_fd)
            finally:
                os.close(directory_fd)
        finally:
            if os.path.exists(temporary):
                os.unlink(temporary)
    print('Published client update ' + manifest['version'] + ' (' + str(len(paths)) + ' files). No services restarted.')

try:
    publish()
except Exception as error:
    print('Client update publish failed: ' + str(error), file=sys.stderr)
    sys.exit(1)
PY
