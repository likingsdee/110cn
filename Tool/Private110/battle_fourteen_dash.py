"""C13 reference only, skill 112 input up to the native end of the startup motion."""
from hashlib import sha256
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory

SOURCE = Path(__file__).resolve().parents[2]/'Plugins/BattleMage110/battle_fourteen_dash.asm'
CODE, PENDING = 0xde16000, 0xca55680
SAMPLE, TICK, RESET = 0xde11056, 0x4f8bbd5, 0xde11134
WINDOWS = {
    SAMPLE: '39f8751841b8f4010000',
    TICK: '0f8477040000',
    RESET: '83b92c57000003',
}
CONTEXT = (
    (0xde11000,0xde111c7,'626ee27a22eba0c6e6d6352f58922a7073eb0013c8dae36e213c66d6eb8bd8d3'),
    (0x4f8bb70,0x4f8bbdb,'9a93b53db46b0e41160f5e7677bde3567db39d4068f584a097cc7b2fb1e5b112'),
    (0x4fa6c68,0x4fa6d17,'453032a49f95e6ee7aa046f3c76d8331309e605b1d5b8a2e645fdafbbfa6c601'),
    (0x4f50808,0x4f5082d,'9f17caae362852b806c946e460cc735373c270fe36290f37981f5d1c37088211'),
    (0x56c95d0,0x56c95eb,'f75254a3c1c83bf5dfef6be297f3890402efe8b9a6a051c2b20172ed88ec376c'),
)


def changes(image: bytes) -> dict[int, bytes]:
    if len(image)!=0xde15000 or image[PENDING:PENDING+16]!=bytes(16):
        raise ValueError('C13 skill 112 state layout changed')
    for start,h in WINDOWS.items():
        if not image.startswith(bytes.fromhex(h),start):
            raise ValueError('C13 skill 112 input mismatch '+hex(start))
    for start,end,digest in CONTEXT:
        if sha256(image[start:end]).hexdigest()!=digest:
            raise ValueError('C13 skill 112 context mismatch '+hex(start))
    with TemporaryDirectory() as folder:
        result = Path(folder)/'dash.bin'
        subprocess.run(['nasm','-Werror','-f','bin','-o',result,SOURCE],check=True,timeout=30)
        buf = result.read_bytes()
    parts = {}
    for start,h in WINDOWS.items():
        span = len(h)//2
        data,buf = buf[:span],buf[span:]
        target = start+5+int.from_bytes(data[1:5],'little',signed=True)
        if data[:1]!=b'\xe9' or not CODE<=target<CODE+4096:
            raise ValueError('Unexpected startup branch at '+hex(start))
        parts[start] = data
    if not 0<len(buf)<=4096:
        raise ValueError('Invalid C14 skill 112 page size')
    parts[CODE] = buf
    return parts
