"""本服 47.0.16.0 军团选择页文本渲染。只生成独立副本，与 legion_selector_layout.py 配套。"""
import argparse
from hashlib import sha256
import json
from pathlib import Path
import struct
import subprocess
import tempfile

from wardrobe import require

EXE_SHA = '1027c97e80aa5e7bd46554e9d097be67a35d8975bee3db7b48e7d61e18a6813a'
TEXT_HEADER, TEXT_START, TEXT_END = 0x2a0, 0x1000, 0x7468000
MODULE = 0x7467c20
CARD, DETAIL = 0x11ae617, 0x11af074
SET_TEXT = bytes.fromhex('ff9010020000')
SOURCE = Path(__file__).with_suffix('.asm')


def assemble():
    with tempfile.TemporaryDirectory() as folder:
        dst = Path(folder) / 'selector.bin'
        subprocess.run(['nasm', '-Werror', '-f', 'bin', f'-DMODULE_RVA={MODULE:#x}',
                        str(SOURCE), '-o', str(dst)], check=True)
        blob = dst.read_bytes()
    require(0x20 < len(blob) <= TEXT_END - MODULE, '文字渲染代码长度超出预留空间')
    return blob


def call(site, target):
    return b'\xe8' + struct.pack('<i', target - (site + 5)) + b'\x90'


def build(source, out):
    require(not out.exists() and source.resolve().parent not in out.resolve().parents,
            '需在输入目录外指定全新输出目录')
    raw = source.read_bytes()
    require(sha256(raw).hexdigest() == EXE_SHA, '客户端版本不匹配，请使用未修改的本服 47.0.16.0')
    # 此版本 .text 文件偏移与 RVA 一致，只使用末页内原有、未占用的空间。
    require(struct.unpack_from('<8sIIII', raw, TEXT_HEADER) ==
            (b'.text\0\0\0', 0x7466c0e, TEXT_START, TEXT_END - TEXT_START, TEXT_START),
            '.text 布局不匹配')
    blob = assemble()
    edits = {
        TEXT_HEADER + 8: (struct.pack('<I', 0x7466c0e), struct.pack('<I', MODULE + len(blob) - TEXT_START)),
        CARD: (SET_TEXT, call(CARD, MODULE)),
        DETAIL: (SET_TEXT, call(DETAIL, MODULE + 0x20)),
        MODULE: (bytes(len(blob)), blob),
    }
    image = bytearray(raw)
    for pos, (old, new) in edits.items():
        require(len(old) == len(new) and image[pos:pos+len(old)] == old, hex(pos))
        image[pos:pos+len(old)] = new
    out.mkdir(parents=True, exist_ok=False)
    dst = out / 'DNF.exe'
    dst.write_bytes(image)
    check = bytearray(dst.read_bytes())
    require(check == image, '客户端回读不一致')
    for pos, (old, new) in edits.items():
        check[pos:pos+len(new)] = old
    require(check == raw, '除界面变更外存在其他差异')
    report = dict(sourceSHA256=EXE_SHA, sha256=sha256(image).hexdigest(),
                  assemblySHA256=sha256(SOURCE.read_bytes()).hexdigest(),
                  nasm=subprocess.check_output(['nasm', '-v'], text=True).strip(),
                  ranges={hex(pos): len(new) for pos, (_, new) in edits.items()})
    (out / 'report.json').write_text(json.dumps(report, indent=2) + '\n', encoding='utf-8')
    print('verified client', report['sha256'])


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--source', type=Path, required=True)
    parser.add_argument('--out', type=Path, required=True)
    args = parser.parse_args()
    build(args.source, args.out)
