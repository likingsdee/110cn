"""Offline C13 chaser controller delta for the independent C14 experiment."""
from hashlib import sha256
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory

MODULE = Path(__file__).resolve().parents[2]/'Plugins/BattleMage110/battle_fourteen_chaser.asm'
CODE, PENDING = 0xde17000, 0xca55690
WINDOWS = {
    0x4f805bf: '4885c07473',
    0x4f8189c: 'ba7b000000',
    0x4f81947: '41838fe0300100ff',
}
CONTEXT = (
    (0x4f80596,0x4f80637,'e410b0553cce8144a8e24a335fc2e9d1c91a4d4fa6f8c04d605e00d3aaaeb6e1'),
    (0x4f80745,0x4f80881,'3190b742d71d37955b57b95abc6b65b908f63be479b0e15f2307a5f212ac55e3'),
    (0x4f81813,0x4f81961,'443dba578376a9a5533030bcf9bd6130221b07bc25e057310d04fa81c9e23a8f'),
    (0xde13000,0xde14000,'3946149c943fa1252d2d3732cf0e88d4e12c3800fc995d0a08f44ed1d8ba7d3a'),
    (0x4a321c0,0x4a3234f,'f9fa60106c4a9895799d03219ea64d52b298234cc3fa6ccea93217590858d13c'),
    (0x4a33980,0x4a33cf8,'a41083072cee861d09db20854c166bfad9e406d15f632ad64d39ce2f252b935b'),
    (0x4a1c790,0x4a1c817,'7a487299d106499a4686be0af16210d42ca078bd390a5f342dd5964d5f9001b1'),
    (0x4a2c290,0x4a2c2cb,'0121224807dc238f6615cd18e0a7eb0cce461d67737b0f8578f5c335a5fe2daa'),
)


def changes(image: bytes) -> dict[int, bytes]:
    if len(image) != 0xde15000 or image[PENDING:PENDING+32] != bytes(32):
        raise ValueError('C13 chaser clock layout changed')
    for start,old in WINDOWS.items():
        if not image.startswith(bytes.fromhex(old), start):
            raise ValueError('C13 chaser input mismatch '+hex(start))
    for start,end,digest in CONTEXT:
        if sha256(image[start:end]).hexdigest() != digest:
            raise ValueError('C13 chaser context mismatch '+hex(start))
    with TemporaryDirectory() as folder:
        result = Path(folder)/'chaser.bin'
        subprocess.run(['nasm','-Werror','-f','bin','-o',result,MODULE], check=True, timeout=30)
        buf = result.read_bytes()
    parts = {}
    for start,old in WINDOWS.items():
        span = len(old)//2
        data,buf = buf[:span],buf[span:]
        target = start+5+int.from_bytes(data[1:5],'little',signed=True)
        if len(data) != span or data[:1] != b'\xe9' or not CODE <= target < CODE+4096:
            raise ValueError('Unexpected C14 chaser branch at '+hex(start))
        parts[start] = data
    if not 0 < len(buf) <= 4096:
        raise ValueError('Invalid C14 chaser page size')
    parts[CODE] = buf
    return parts
