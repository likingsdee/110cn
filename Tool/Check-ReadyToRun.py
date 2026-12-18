"""Verify native ReadyToRun headers and matching shared server assemblies."""
import argparse
import hashlib
import json
import struct
from pathlib import Path


def inspect(path):
    data = path.read_bytes()
    if data[:2] != b'MZ':
        raise ValueError(f'{path.name}: not a PE assembly')
    pe = struct.unpack_from('<I', data, 0x3c)[0]
    if data[pe:pe + 4] != b'PE\0\0':
        raise ValueError(f'{path.name}: invalid PE signature')
    header = pe + 24
    magic = struct.unpack_from('<H', data, header)[0]
    if magic not in (0x10b, 0x20b):
        raise ValueError(f'{path.name}: unsupported PE header')
    directories = header + (112 if magic == 0x20b else 96)
    cli = struct.unpack_from('<I', data, directories + 14 * 8)[0]
    sections = header + struct.unpack_from('<H', data, pe + 20)[0]

    def offset(rva):
        for index in range(struct.unpack_from('<H', data, pe + 6)[0]):
            start = sections + index * 40
            size, address, raw_size, pointer = struct.unpack_from('<IIII', data, start + 8)
            if address <= rva < address + max(size, raw_size):
                result = pointer + rva - address
                if result + 4 > len(data):
                    break
                return result
        raise ValueError(f'{path.name}: RVA outside the file')

    native, size = struct.unpack_from('<II', data, offset(cli) + 64)
    ready = bool(native and size and data[offset(native):offset(native) + 4] == b'RTR\0')
    return {'name': path.name, 'bytes': len(data), 'sha256': hashlib.sha256(data).hexdigest().upper(),
            'readyToRun': ready}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--game', type=Path, required=True)
    parser.add_argument('--gateway', type=Path)
    args = parser.parse_args()
    names = ('Serve100.Host.dll', 'Serve100.Game.dll', 'Serve100.Protocol.dll', 'Serve100.Infrastructure.dll')
    game = [inspect(args.game / name) for name in names]
    gateway = []
    if args.gateway:
        gateway = [inspect(args.gateway / name) for name in
                   ('HF100.CloudGateway.dll', 'Serve100.Game.dll', 'Serve100.Infrastructure.dll')]
        common = {row['name']: row['sha256'] for row in game}
        if any(row['name'] in common and row['sha256'] != common[row['name']] for row in gateway):
            raise ValueError('Game and gateway shared assemblies differ')
    passed = all(row['readyToRun'] for row in game + gateway)
    print(json.dumps({'passed': passed, 'game': game, 'gateway': gateway}, indent=2))
    return 0 if passed else 1


if __name__ == '__main__':
    raise SystemExit(main())
