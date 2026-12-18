"""Replay the checked-in receive machine code against independent native ABI doubles.
No client process is started. Native resource/AI behavior remains game acceptance.
"""
from pathlib import Path
import re
import struct
import unittest
from unicorn import Uc, UC_ARCH_X86, UC_MODE_64, UC_HOOK_CODE
from unicorn.x86_const import *

BASE, CODE, STACK, FRAME, HEAP, RET = 0x140000000, 0x200000000, 0x300000000, 0x400000000, 0x500000000, 0x600000000
APIS = {0x33795F0: 'scene', 0x3A4BED0: 'scene_kind', 0x3A4BE40: 'context',
        0x3B7BBB0: 'room_x', 0x3B7BBC0: 'room_y', 0x3F7C580: 'player',
        0x3A329D0: 'manager', 0x3E6D9F0: 'lookup', 0x3B7C4F0: 'mode',
        0x3BD4200: 'x', 0x3BD42C0: 'y', 0x3BD42F0: 'z', 0x4FAF960: 'crc',
        0x5070C50: 'seed', 0x49395B0: 'compact', 0x3CE4EA0: 'initialize',
        0x4979FD0: 'popup', 0x3A41C50: 'original',
        0x6000000: 'flags', 0x6000010: 'key', 0x3A4C750: 'control_slot', 0x2569AE0: 'special_actor',
        0x3BD4C20: 'special_owner', 0x6000020: 'has_aic'}
# Original native bytes from matched AF044678... / image base 0x140000000.
# APC +8B8 propagates team to equipped child actors; +7C0 only writes a flag.
NATIVE_TEAM = {
    0x3CE4D00: ('set_team', bytes.fromhex('40534883ec20488bd9e8a2bf0c0080bbd0bb0000007420488b0333d2488bcbff90880f00004885c0740d488bcb4883c4205be9f9c4ffff4883c4205bc3')),
    0x3DB0CB0: ('propagate_team', bytes.fromhex('48895c240848896c24104889742418574883ec20488bf1e874840400488b9e209200004885db741e488b06488bce488b1bff90c0080000488b8e209200008bd0ff93b8080000488b9e289200004885db741e488b06488bce488b1bff90c0080000488b8e289200008bd0ff93b8080000488d9e48a30000bd020000000f1f4000488b3b4885ff741a488b06488bce488b3fff90c0080000488b0b8bd0ff97b80800004883c3084883ed0175d4488b5c2430488b6c2438488b7424404883c4205fc3')),
    0x3DF9140: ('write_team', bytes.fromhex('8991f80c0000c3')),
    0x3DE6370: ('team', bytes.fromhex('8b81f80c0000c3')),
    0x3BDCB90: ('wrong_flag', bytes.fromhex('8891b1050000c3')),
}

NATIVE_AI = {
    0x3CDE130: ('ai_gate', bytes.fromhex('40534883ec2080b9d49c000000488bd9754de839e42900483bc37443b201488bcbe88ab988fe84c07535488b03488bcbff909000000084c0741d488b03488bcbff90d806000084c0750d488bcb4883c4205be9f975efff32c04883c4205bc3b0014883c4205bc3')),
    0x3BD5780: ('ai_owner', bytes.fromhex('40574883ec20488bf9e892f4ffff84c07408b0014883c4205fc348895c2430e84c3e7aff488bc8e8a46fe7ff488bcf8bd8e84ac5ffff3bc3488b5c24300f94c04883c4205fc3')),
    0x3BD1D00: ('owner_slot', bytes.fromhex('488bc456574154415641574883ec5048c740a8feffffff48895808488968184c8bf9e8c9787aff488bc8e8a1a1e7ff83f801751eb8ffffffff4c8d5c2450498b5b30498b6b40498be3415f415e415c5f5ec3418b878005000083f8ff75dbe88d')),
    0x3CDDA30: ('remote_ai', bytes.fromhex('0fb681a0c00000c3')),
}
NATIVE_TEAM.update(NATIVE_AI)

NONVOL = [UC_X86_REG_RBX, UC_X86_REG_RSI, UC_X86_REG_RDI, UC_X86_REG_RBP,
          UC_X86_REG_R12, UC_X86_REG_R13, UC_X86_REG_R14, UC_X86_REG_R15]


def frame(faction=0, level=60, actor=501, opcode=0x7F42):
    body = struct.pack('<IHI4B', 0x31435041, actor, 5409, level, faction, 1, 2)
    return struct.pack('<BHI', 0, opcode, 16 + len(body)) + bytes(9) + body


class Replay:
    def __init__(self, packet=None, prefix=False, fail=None, player_team=0, replicated_ai=False):
        self.uc = Uc(UC_ARCH_X86, UC_MODE_64)
        self.pages = set()
        self.packet = frame() if packet is None else packet
        self.prefix, self.fail = prefix, fail
        self.player_team = player_team
        self.replicated_ai = replicated_ai
        self.calls, self.messages, self.team_value = [], [], None
        self.created = False
        self.player, self.actor, self.compact, self.manager = HEAP, HEAP+0x10000, HEAP+0x20000, HEAP+0x250000
        self.vtable = HEAP+0x260000
        for addr, size in [(CODE,0x4000),(STACK,0x10000),(FRAME,0x1000),(HEAP,0x280000),(RET,0x1000)]:
            self.map(addr,size)
        for rva in APIS:
            self.map(BASE+rva,16);self.uc.mem_write(BASE+rva,b'\xc3')
        for rva, (_, raw) in NATIVE_TEAM.items():
            self.map(BASE+rva,len(raw));self.uc.mem_write(BASE+rva,raw)
        for rva in (0xA4F6048,0xA4F6078,0xA236FE8):self.map(BASE+rva,16)
        self.put(BASE+0xA4F6048,'Q',self.compact)
        self.put(BASE+0xA236FE8,'Q',HEAP+0x270000)
        self.put(self.compact+0x20A050,'Q',self.manager)
        self.reader = struct.pack('<QQi',0x12345000,0x12345009,21)
        self.uc.mem_write(self.compact+0x20A038,self.reader)
        self.put(self.player,'Q',self.vtable);self.put(self.actor,'Q',self.vtable)
        for slot, rva in ((0xF0,0x6000000),(0xF8,0x6000010),(0x8C0,0x3DE6370),(0x7C0,0x3BDCB90),(0x8B8,0x3CE4D00),(0x90,0x6000020),(0x6D8,0x3CDDA30)):
            self.put(self.vtable+slot,'Q',BASE+rva)
        self.put(self.player+0xCF8,'I',player_team)
        self.put(self.actor+0x5B1,'B',0x5A)
        self.children=[HEAP+0x271000+i*0x1000 for i in range(4)]
        self.put(HEAP+0x261000+0x8B8,'Q',BASE+0x3DF9140)
        for offset,child in zip((0x9220,0x9228,0xA348,0xA350),self.children):
            self.put(self.actor+offset,'Q',child);self.put(child,'Q',HEAP+0x261000)
        self.uc.mem_write(HEAP+0x270A08,bytes([int(prefix)]))
        source=Path(__file__).with_name('Stubs.cs').read_text(encoding='utf-8-sig')
        code=bytes.fromhex(re.search(r'const string NameResponse="([0-9A-F]+)"',source)[1])
        code=code.replace(struct.pack('<Q',0x1111111111111111),struct.pack('<Q',BASE+0x3A41C50))
        self.uc.mem_write(CODE,code);self.uc.mem_write(FRAME,self.packet)
        for n,reg in enumerate(NONVOL):self.uc.reg_write(reg,0x77770000+n)
        self.original_regs={reg:self.uc.reg_read(reg) for reg in NONVOL}
        self.rsp=STACK+0xFFF8;self.put(self.rsp,'Q',RET)
        self.uc.reg_write(UC_X86_REG_RSP,self.rsp)
        self.uc.reg_write(UC_X86_REG_R8,FRAME);self.uc.reg_write(UC_X86_REG_R9,len(self.packet))
        self.uc.hook_add(UC_HOOK_CODE,self.call)

    def map(self,addr,size):
        for page in range(addr&~4095,(addr+size+4095)&~4095,4096):
            if page not in self.pages:self.uc.mem_map(page,4096);self.pages.add(page)
    def put(self,addr,fmt,*values):self.uc.mem_write(addr,struct.pack('<'+fmt,*values))
    def reg(self,reg):return self.uc.reg_read(reg)
    def call(self,uc,address,size,data):
        if address==RET:uc.emu_stop();return
        if address-BASE in NATIVE_TEAM:
            self.calls.append(NATIVE_TEAM[address-BASE][0])
            return  # Execute the original getter/setter/child propagation bytes.
        name=APIS.get(address-BASE)
        if not name:return
        self.calls.append(name)
        if name=='original':uc.emu_stop();return
        assert self.reg(UC_X86_REG_RSP)%16==8,(name,'Win64 stack alignment')
        rcx,rdx,r8,r9=[self.reg(reg) for reg in (UC_X86_REG_RCX,UC_X86_REG_RDX,UC_X86_REG_R8,UC_X86_REG_R9)]
        result=1
        if name=='scene':result=HEAP+0x270000
        elif name=='scene_kind':result=0 if self.fail=='town' else 3
        elif name=='context':result=HEAP+0x270000
        elif name=='room_x':result=9 if self.fail=='room' else 1
        elif name=='room_y':result=2
        elif name=='player':result=self.player
        elif name=='manager':result=self.manager
        elif name=='mode':result=HEAP+0x270000
        elif name=='lookup':
            assert rcx==self.manager and r8==struct.unpack_from('<H',self.packet,20)[0] and r9==1
            result=self.actor if rdx==0x111 and (self.created or self.fail=='duplicate') else 0
            if rdx==0x110 and self.fail=='collision':result=self.player
        elif name in ('x','y','z'):assert rcx==self.player;result={'x':450,'y':300,'z':0}[name]
        elif name=='flags':assert rcx==self.player;result=0x110
        elif name=='key':assert rcx==self.player;result=7
        elif name=='control_slot':result=0xffffffff if self.fail=='control' else 2
        elif name in ('special_actor','special_owner'):result=0
        elif name=='has_aic':result=1
        elif name=='crc':
            self.plain=bytes(uc.mem_read(rcx,rdx));result=0x1234ABCD
        elif name=='seed':self.put(r8,'I',0x10203040)
        elif name=='compact':
            assert rcx==self.compact and rdx==0
            encoded=bytes(uc.mem_read(r8,r9))
            assert encoded[:7]==struct.pack('<BHI',0,41,0x1234ABCD)
            seed=0x10203040;parts=[]
            for mask in (0x7ff,0x3ff,0x3ff):seed=(seed*1103515245+12345)&0xffffffff;parts.append((seed>>16)&mask)
            key=(parts[0]<<20)^(parts[1]<<10)^parts[2];shift=(key>>8)&7
            decoded=bytes((((v<<shift)|(v>>(8-shift)))&255)^(key&255) for v in encoded[7:])
            assert decoded==self.plain
            assert len(decoded)==(42 if self.prefix else 40)
            if self.prefix:assert decoded[:2]==b'\x01\x02'
            body=decoded[2:] if self.prefix else decoded
            expected=bytearray(40)
            team=(self.player_team,200,100)[self.packet[27]]
            struct.pack_into('<IHB',expected,0,5409,team,self.packet[26])
            struct.pack_into('<HHHHHB',expected,7,0x111,501,450,300,0,4)
            if self.packet[27]==0:struct.pack_into('<HH',expected,19,0x110,7)
            struct.pack_into('<H',expected,23,65535)
            assert body==bytes(expected),(body.hex(),expected.hex())
            # Native 4942974 -> 4942E05 and 4942987 -> 4942DF3.
            self.put(self.actor+0xCF8,'I',struct.unpack_from('<H',body,4)[0])
            self.put(self.actor+0xBEF4,'I',body[6])
            self.created=self.fail!='factory'
            self.put(self.actor+0x580,'i',-1)
            if self.replicated_ai:
                self.put(self.actor+0xBB60,'Q',HEAP+0x270000)
                self.put(self.actor+0xC0A0,'B',1)
            uc.mem_write(self.compact+0x20A038,bytes(20))
        elif name=='initialize':
            assert rcx==self.actor and rdx==0 and r8==0 and r9==1
            self.put(self.actor+0xBB60,'Q',HEAP+0x270000)
            self.put(self.actor+0xC0A0,'B',0)
        elif name=='popup':
            assert rdx==0x503 and r9==0
            raw=bytearray()
            for at in range(r8,r8+514,2):
                pair=bytes(uc.mem_read(at,2))
                if pair==b'\0\0':break
                raw+=pair
            self.messages.append(raw.decode('utf-16le'))
        # Callees may overwrite all Win64 shadow slots and volatile registers.
        uc.mem_write(self.reg(UC_X86_REG_RSP)+8,b'\xa5'*32)
        for reg in (UC_X86_REG_RCX,UC_X86_REG_RDX,UC_X86_REG_R8,UC_X86_REG_R9,UC_X86_REG_R10,UC_X86_REG_R11):uc.reg_write(reg,0xBAD)
        uc.reg_write(UC_X86_REG_RAX,result)

    def ai_enabled(self):
        top=STACK+0xF008
        self.uc.reg_write(UC_X86_REG_RSP,top);self.put(top,'Q',RET)
        self.uc.reg_write(UC_X86_REG_RCX,self.actor)
        self.uc.emu_start(BASE+0x3CDE130,RET+1,count=1000)
        return bool(self.reg(UC_X86_REG_RAX)&255)

    def run(self):
        self.uc.emu_start(CODE,RET+1,count=10000)
        if 'set_team' in self.calls:self.team_value=struct.unpack('<I',self.uc.mem_read(self.actor+0xCF8,4))[0]
        if 'original' not in self.calls:
            assert self.reg(UC_X86_REG_RSP)==self.rsp+8
            assert all(self.reg(reg)==value for reg,value in self.original_regs.items())
            assert bytes(self.uc.mem_read(self.compact+0x20A038,20))==self.reader
        return self


class Tests(unittest.TestCase):
    def test_replicated_ai_must_become_local_before_it_can_think(self):
        r=Replay(replicated_ai=True).run()
        self.assertEqual(1,r.calls.count('initialize'))
        self.assertEqual(2,struct.unpack('<i',r.uc.mem_read(r.actor+0x580,4))[0])
        self.assertEqual(b'\0',bytes(r.uc.mem_read(r.actor+0xC0A0,1)))
        self.assertEqual([],r.messages)
        self.assertTrue(r.ai_enabled())
        r.put(r.actor+0xC0A0,'B',1);self.assertFalse(r.ai_enabled())
        r.put(r.actor+0xC0A0,'B',0);r.put(r.actor+0x580,'i',3)
        self.assertFalse(r.ai_enabled())
    def test_native_creation_cipher_level_camps_and_reader_restore(self):
        for prefix in (False,True):
            for faction,team in ((0,0),(1,200),(2,100)):
                r=Replay(frame(faction,100),prefix=prefix).run()
                self.assertEqual(team,r.team_value);self.assertEqual([],r.messages)
                self.assertEqual(100,struct.unpack('<I',r.uc.mem_read(r.actor+0xBEF4,4))[0])
                self.assertEqual(b'\x5a',bytes(r.uc.mem_read(r.actor+0x5B1,1)))
                for child in r.children:self.assertEqual(team,struct.unpack('<I',r.uc.mem_read(child+0xCF8,4))[0])
                self.assertEqual(1,r.calls.count('compact'));self.assertEqual(1,r.calls.count('initialize'))
        r=Replay(frame(level=43),player_team=7).run()
        self.assertEqual(7,r.team_value)
        self.assertEqual(43,struct.unpack('<I',r.uc.mem_read(r.actor+0xBEF4,4))[0])
    def test_failures_and_duplicate_never_spawn_twice(self):
        for fail in ('town','room','control','collision','factory','duplicate'):
            r=Replay(fail=fail).run()
            self.assertIsNone(r.team_value)
            self.assertEqual(fail!='duplicate',bool(r.messages))
            self.assertEqual(1 if fail=='factory' else 0,r.calls.count('compact'))
    def test_malformed_and_foreign_frames(self):
        for packet in (frame(faction=3),frame(level=0),frame(level=101),frame(actor=401),frame(actor=65535),frame()+b'X'):
            self.assertEqual([],Replay(packet).run().calls)
        self.assertEqual(['original'],Replay(frame(opcode=0x7F44)).run().calls)
    def test_feedback_uses_exact_bounded_unicode(self):
        body='当前账号没有GM命令权限\0'.encode('utf-16le')
        packet=struct.pack('<BHI',0,0x7F43,16+len(body))+bytes(9)+body
        self.assertEqual(['当前账号没有GM命令权限'],Replay(packet).run().messages)
        self.assertEqual([],Replay(packet[:-2]).run().calls)


if __name__=='__main__':unittest.main(verbosity=2)
