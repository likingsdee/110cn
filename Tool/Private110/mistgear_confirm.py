"""构建或还原本服星辰百变分解确认候选。只写新文件，不替换正在使用的客户端。"""
import argparse
from hashlib import sha256
from pathlib import Path
from struct import pack, unpack_from


BASE = '8369dd5b5a0fb25d6f740a69540bf7e5d0168b097dce4fbf8670537756249bd6'
# This exact 47.0.16.0 image has matching file offsets and RVAs in this section.
START = 0x1B319DA
ORIGINAL = bytes.fromhex('b920010000e8dc20ed03488bf848894424284885c07415488bc8e8b7f28403')
PLAIN = 0x1B32A5B
DIALOG = 0x523F6C0
RETURN = 0x1B31A9B


def require(condition, message):
    if not condition:
        raise ValueError(message)


def dialog(data):
    # Keep the existing null guard, frame and epilogue. Use the same 0x649 / 0x648
    # high-value question as the native disassembly list. No request is sent here.
    require(data[START-14:START] == bytes.fromhex('48833de4749609000f84c1000000'), '窗口检查不匹配')
    native = data[PLAIN:PLAIN+18]
    require(native.hex() == '4533c041b948060000418d5101e853cc7003'
            and PLAIN+18+unpack_from('<i', native, 14)[0] == DIALOG, '原生确认框不匹配')
    manager = START-6+unpack_from('<i', data, START-11)[0]
    require(manager == 0xB498EB8, '窗口管理器不匹配')
    result = bytearray.fromhex('488b0d')
    result += pack('<i', manager-(START+7))
    result += native[:14]
    result += pack('<i', DIALOG-(START+len(result)+4))
    result += b'\xe9' + pack('<i', RETURN-(START+len(result)+5)) + b'\x90'
    require(len(result) == len(ORIGINAL), '窗口调用范围不匹配')
    return result


def render(data, rollback=False):
    result = bytearray(data)
    old, new = ORIGINAL, dialog(data)
    if rollback:
        old, new = new, old
    else:
        require(sha256(data).hexdigest() == BASE, '输入版本不匹配')
    require(result[START:START+len(old)] == old, '输入不是预期版本')
    result[START:START+len(new)] = new
    if rollback:
        require(sha256(result).hexdigest() == BASE, '无法无损回滚到本服原版本')
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('source', type=Path)
    parser.add_argument('out', type=Path)
    parser.add_argument('--rollback', action='store_true')
    args = parser.parse_args()
    data = args.source.read_bytes()
    result = render(data, args.rollback)
    require(render(result, not args.rollback) == data, '正反转换不一致')
    args.out.parent.mkdir(parents=True, exist_ok=True)
    with args.out.open('xb') as stream:
        stream.write(result)
    require(sha256(args.out.read_bytes()).digest() == sha256(result).digest(), '输出校验失败')
    print(sha256(result).hexdigest())


if __name__ == '__main__':
    main()
