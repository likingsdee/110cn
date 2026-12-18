"""Synthetic Linux-only publisher regression. Never reads or writes a live release."""
import copy
import hashlib
import json
import os
from pathlib import Path
import struct
import subprocess
import sys
import tempfile

script = Path(sys.argv[1]).resolve() if len(sys.argv) > 1 else Path(__file__).with_name('publish-client-update.sh').resolve()
checks = 0

def digest(data):
    return hashlib.sha256(data).hexdigest().upper()

with tempfile.TemporaryDirectory(prefix='dnf100-publish-delta-tests-') as temporary:
    root = Path(temporary)
    incoming, live = root / 'incoming', root / 'live'
    (incoming / 'files').mkdir(parents=True)
    original = b'\0' * 65536
    target = original[:-1] + b'X'
    patch = (b'DNFDLT01' + struct.pack('<qq', len(original), len(target)) + hashlib.sha256(original).digest() +
             hashlib.sha256(target).digest() + b'\0' + struct.pack('<qi', 0, 65535) + b'\1' + struct.pack('<i', 1) + b'X\xff')
    full_sha, patch_sha = digest(target), digest(patch)
    (incoming / 'files' / full_sha).write_bytes(target)
    (incoming / 'files' / patch_sha).write_bytes(patch)
    delta = dict(algorithm='dnf-copy-v1', baseSize=len(original), baseSha256=digest(original), size=len(patch), sha256=patch_sha)
    manifest = dict(schema=1, profile='s9a1-100cn-v1', version='delta-fixture',
                    files=[dict(path='Script.pvf', size=len(target), sha256=full_sha, deltas=[delta])])

    def run(candidate, succeeds, name):
        global checks
        (incoming / 'manifest.json').write_text(json.dumps(candidate), encoding='utf-8')
        before = (live / 'manifest.json').read_bytes() if (live / 'manifest.json').exists() else None
        result = subprocess.run(['bash', str(script), str(incoming), str(live)], capture_output=True, text=True,
                                timeout=20, preexec_fn=lambda: os.umask(0o077))
        assert (result.returncode == 0) == succeeds, name + '\n' + result.stdout + result.stderr
        if not succeeds:
            assert (live / 'manifest.json').read_bytes() == before, name + ': previous manifest changed'
        checks += 1
        print('PASS ' + name)

    run(manifest, True, 'valid full plus delta package publishes')
    for sha in (full_sha, patch_sha):
        assert (live / 'files' / sha).read_bytes() == (incoming / 'files' / sha).read_bytes()
        assert (live / 'files' / sha).stat().st_mode & 0o777 == 0o644
    print('PASS full and delta blobs are verified and readable under umask 077')
    checks += 1

    for key, value in [('algorithm', 'unknown'), ('baseSize', 0), ('baseSize', 4 * 1024**3 + 1),
                       ('baseSha256', '../escape'), ('baseSha256', full_sha), ('sha256', '../escape'),
                       ('size', 88), ('size', len(target))]:
        bad = copy.deepcopy(manifest)
        bad['files'][0]['deltas'][0][key] = value
        run(bad, False, 'reject invalid delta ' + key + '=' + str(value))
    bad = copy.deepcopy(manifest)
    bad['files'][0]['deltas'] *= 9
    run(bad, False, 'reject excessive delta bases')
    bad['files'][0]['deltas'] = [delta, delta]
    run(bad, False, 'reject duplicate delta bases')
    bad = copy.deepcopy(manifest)
    bad['files'][0]['path'] = 'patch.dll'
    run(bad, False, 'reject delta on non-PVF resource')
    (incoming / 'files' / patch_sha).write_bytes(b'X' * len(patch))
    run(manifest, False, 'reject corrupt delta without changing published manifest')
    (incoming / 'files' / patch_sha).unlink()
    run(manifest, False, 'reject missing delta without changing published manifest')
    (incoming / 'files' / patch_sha).write_bytes(patch)
    (incoming / 'files' / full_sha).unlink()
    run(manifest, False, 'require full fallback blob')
    (incoming / 'files' / full_sha).write_bytes(target)
    legacy = copy.deepcopy(manifest)
    del legacy['files'][0]['deltas']
    legacy['version'] = 'legacy-fixture'
    run(legacy, True, 'legacy full-only manifest still publishes')
    assert (live / 'files' / patch_sha).read_bytes() == patch
    print('PASS previous delta retained for in-flight clients')
    checks += 1
print(f'Publisher delta regression passed ({checks} checks); temporary fixture removed.')
