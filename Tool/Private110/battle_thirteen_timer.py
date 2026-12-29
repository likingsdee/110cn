"""Offline Chaser contact / Precencia cooldown component for the C12 test build."""
from hashlib import sha256
from pathlib import Path
from tempfile import TemporaryDirectory
import subprocess

SOURCE = Path(__file__).resolve().parents[2]/'Plugins/BattleMage110/battle_thirteen_timer.asm'
CODE = 0xde14000
POINTS = {
    0x4f4ce91: ('488bcbff97c0050000','69cb9aa26d578c7b9f0c649fb456f47c8ff0f9dda19846687eccbfc394a3710a'),
    0x4d5ffb6: ('0f57c0f30f7f45d8','cecf647ca7ffd121954137823715fee299488aa229785b822322c90f65f1a761'),
    0x4a321f7: ('4489b3701a0000','3426b7e12c672798cf44dd690bf4f2f7996f5569ef8796ee01a4b5ff72b3791e'),
    0x4d5e5b8: ('4c89bfe0290000','6b911b4ed358c44c34b7c09c155755834a32c5c35a3337676bed8e34b40e40e6'),
}


def changes(image):
    for p,(code,context) in POINTS.items():
        if not image.startswith(bytes.fromhex(code),p) or sha256(image[p-48:p+48]).hexdigest()!=context:
            raise ValueError('Unexpected C12 chaser context '+hex(p))
    with TemporaryDirectory() as tmp:
        target = Path(tmp)/'contact.bin'
        subprocess.run(['nasm','-Werror','-f','bin','-o',target,SOURCE],check=True,timeout=30)
        data = target.read_bytes()
    result = {}
    for pos,(code,_) in POINTS.items():
        n = len(code)//2
        result[pos],data = data[:n],data[n:]
    if not 0 < len(data) <= 4096:
        raise ValueError('Unexpected cooldown section size')
    result[CODE] = data
    return result
