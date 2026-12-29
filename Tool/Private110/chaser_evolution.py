"""Build the evolved chaser correction on an offline copy of 110CN live.2."""
from argparse import ArgumentParser
from hashlib import sha256
from pathlib import Path
from subprocess import run
from tempfile import TemporaryDirectory

SOURCE = '07e234ffe74edf68bafcaf58931406bf84f3024ef5ef1d635438dc8989d61993'
ASM = Path(__file__).resolve().parents[2] / 'Plugins/BattleMage110/chaser_evolution.asm'
SITE, CODE = 0x4f4ce79, 0xde18100


def changes(data):
    if sha256(data).hexdigest() != SOURCE:
        raise ValueError('Expected the unmodified 110CN live.2 executable')
    with TemporaryDirectory() as temp:
        out = Path(temp) / 'chaser.bin'
        run(['nasm','-Werror','-f','bin','-o',out,ASM],check=True,timeout=30)
        blob = out.read_bytes()
    if (data[SITE:SITE+5] != bytes.fromhex('e9bf010000') or
            blob[:5] != b'\xe9'+(CODE-SITE-5).to_bytes(4,'little') or
            not 5 < len(blob) <= 5+0x200 or any(data[CODE:CODE+len(blob)-5])):
        raise ValueError('Unexpected launch branch or extension layout')
    return [(SITE,blob[:5]), (CODE,blob[5:])]


def build(data):
    edits = changes(data)
    patched = bytearray(data)
    for at, code in edits:
        patched[at:at+len(code)] = code
    return patched


if __name__ == '__main__':
    parser = ArgumentParser(description=__doc__)
    parser.add_argument('source',type=Path)
    parser.add_argument('output',type=Path)
    args = parser.parse_args()
    result = build(args.source.read_bytes())
    with args.output.open('xb') as stream:
        stream.write(result)
    print(len(result),sha256(result).hexdigest().upper())
