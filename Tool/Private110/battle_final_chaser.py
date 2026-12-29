"""Final lab-only extension of C14's independent chaser clock observation."""
from hashlib import sha256
from pathlib import Path
from struct import pack
from subprocess import run
from tempfile import TemporaryDirectory

from battle_fourteen_chaser import CODE, PENDING, WINDOWS

SOURCE = Path(__file__).resolve().parents[2]/'Plugins/BattleMage110/battle_final_chaser.asm'
REFERENCE = '565ec97d4242712c98eaec784224baf7f644c177f4664d90eb817be5a1f65545'
STATE_END = PENDING+144
SIZE_FIELD = 0x2f8
DATA = 0xaffd000


def changes(image: bytes) -> dict[int,bytes]:
    if (len(image)!=CODE+4096 or sha256(image).hexdigest()!=REFERENCE or
            image[SIZE_FIELD:SIZE_FIELD+4]!=pack('<I',PENDING+32-DATA) or
            any(image[PENDING:STATE_END]) or STATE_END>0xca56000):
        raise ValueError('Expected the original C14 lab controller and its empty state area')
    with TemporaryDirectory() as tmp:
        binary=Path(tmp)/'chaser.bin'
        run(['nasm','-Werror','-f','bin','-o',binary,SOURCE],check=True,timeout=30)
        payload=binary.read_bytes()

    parts={SIZE_FIELD:pack('<I',STATE_END-DATA)}
    for address,old in WINDOWS.items():
        size=len(old)//2
        data,payload=payload[:size],payload[size:]
        target=address+5+int.from_bytes(data[1:5],'little',signed=True)
        if (len(data)!=size or data[:1]!=b'\xe9' or
                data[5:]!=b'\x90'*(size-5) or not CODE<=target<CODE+4096):
            raise ValueError('Bad chaser branch '+hex(address))
        if data!=image[address:address+size]:
            parts[address]=data
    if not 0<len(payload)<=4096 or any(image[CODE+len(payload):CODE+4096]):
        raise ValueError('Chaser page overflow or residual code')
    parts[CODE]=payload
    return parts
