"""Execute the 398 callbacks from release bytes with bounded, inert test doubles."""
import struct
from pathlib import Path

from unicorn import Uc, UC_ARCH_X86, UC_MODE_64, UC_HOOK_CODE
from unicorn import x86_const as x
from battle_362 import program, OUT, digest, check, json
from battle_362_exticion import STATIC

BASE=0x140000000
PLAYER,OBJ,TABLE,ATK,STACK=0x201000,0x202000,0x203000,0x204000,0x20e000
VAL=0x6803250


def play(image,first,last,*,slot=0,local=1,mode=0,ended=1):
    from capstone import Cs,CS_ARCH_X86,CS_MODE_64
    u=Uc(UC_ARCH_X86,UC_MODE_64)
    rd,wr=u.reg_read,u.reg_write
    u.mem_map(BASE+0x1660000,0x3000)
    u.mem_write(BASE+0x1660000,image[0x1660000:0x1663000])
    u.mem_map(0x200000,0x10000)
    for p in (PLAYER,OBJ):
        u.mem_write(p,struct.pack('<Q',TABLE))
    u.mem_map(BASE+0x748c000,0x1000)
    u.mem_write(BASE+0x748c000,image[0x748c000:0x748d000])
    u.mem_write(PLAYER+0x68,struct.pack('<QQ',TABLE,OBJ+0x30))
    u.mem_write(TABLE+8,struct.pack('<I',1))
    for r,n in [(x.UC_X86_REG_RSP,STACK),(x.UC_X86_REG_RCX,PLAYER),(x.UC_X86_REG_RDI,PLAYER),
                (x.UC_X86_REG_RSI,0),(x.UC_X86_REG_RBP,2),(x.UC_X86_REG_RDX,OBJ),
                (x.UC_X86_REG_R14D,0xffffffff),(x.UC_X86_REG_R15B,ended),(x.UC_X86_REG_AL,local)]:
        wr(r,n)
    if first==0x1661470:
        wr(x.UC_X86_REG_EDX,0xb7)
        wr(x.UC_X86_REG_R8D,mode)
    result={'level':[],'timer':[],'draw':[],'exit':[],'static':[],'action':[],'guard':[]}
    md=Cs(CS_ARCH_X86,CS_MODE_64)
    def one(m,addr,n,_):
        a=addr-BASE
        if a==last:
            m.emu_stop()
            return
        if not 0x1660000<=a<0x1663000:
            raise ValueError('outside 398')
        _,_,op,args=next(md.disasm_lite(bytes(m.mem_read(addr,n)),a))
        if op!='call':
            return
        col=rd(x.UC_X86_REG_EDX)
        answer=0
        if '+ 0xe8]' in args: answer=VAL+slot
        elif '+ 0x300]' in args: answer=PLAYER
        elif '+ 0x988]' in args or args=='rdx': answer=ATK
        elif '+ 0x618]' in args:
            result['static'].append(col)
            answer=STATIC[col]
        elif '+ 0x3c8]' in args:
            result['action'].append(col)
        elif args=='0x4a1ac80':
            result['level'].append(col)
            answer=1234+col
        elif args=='0x406cb60': answer=mode
        elif args=='0x48f6860':
            timer=struct.unpack('<II12xI',bytes(u.mem_read(rd(x.UC_X86_REG_RDX),24)))
            result['timer'].append(timer)
        elif args=='0x406e4d0': answer=local
        elif args=='0x5a04740': answer=rd(x.UC_X86_REG_RCX)
        elif args=='0x1660af0':
            check(rd(x.UC_X86_REG_RCX)==PLAYER and u.mem_read(STACK+32,1)==b'\x01','owner')
            result['draw'].append((rd(x.UC_X86_REG_RDX)-BASE,rd(x.UC_X86_REG_R8D),rd(x.UC_X86_REG_R9D)))
        elif args=='0x4070840': result['exit'].append(col)
        elif args=='0x481e400':
            check(rd(x.UC_X86_REG_RCX)==OBJ and rd(x.UC_X86_REG_RDX)==PLAYER,'protection owner')
            result['guard'].append(rd(x.UC_X86_REG_R8D))
        elif args=='0x4858c20': answer=0
        elif args=='0x406aad0':
            answer=rd(x.UC_X86_REG_RDX)
            u.mem_write(answer,struct.pack('<QQ',OBJ,0))
        elif args in ('0x56c95d0','0xde2200a'): answer=ended
        elif args not in ['0x147650','0x41c7bc0','0x21ab1d0','0xa92190']:
            raise ValueError((hex(a),args))
        wr(x.UC_X86_REG_RAX,answer)
        wr(x.UC_X86_REG_RIP,addr+n)
    u.hook_add(UC_HOOK_CODE,one)
    u.emu_start(BASE+first,BASE+last,count=500)
    check(rd(x.UC_X86_REG_RIP)==BASE+last,'did not terminate')
    result['power']=struct.unpack('<I',bytes(u.mem_read(ATK+16,4)))[0]
    return result


def replay(raw,image):
    for version,multi in [(raw,[1,3]),(image,[0,4])]:
        for mode in (0,1):
            for k in range(6):
                v=play(version,0x16618c0,0x1661c60,slot=k,mode=mode)
                check(v['level']==([k] if k<5 else []) and v['power']==(1234+k if k<5 else 0),v)
                check(v['timer']==([(80,5,k)] if k==multi[0] else [(100,15,k)] if k==multi[1] else []),v)
                check(v['static']==([1,2] if k==multi[0] else [3,4] if k==multi[1] else []),v)
    for local in (0,1):
        m=play(image,0x16627ab,0x166294f,local=local)
        expect=[(0x78f2d30,2,0xffffffff),(0x78f2e18,0,0),(0x78f2cc8,1,1),(0x78f2d00,1,0xffffffff)]
        if not local: expect=[(0x78f2f50,1,1),(0x78f2fb0,1,0xffffffff)]
        check(m['draw']==expect,m)
        v=play(image,0x166251c,0x1662563,local=local)
        check(v['action']==[418 if local else 419],v)
    for end in (0,1):
        v=play(image,0x1661c80,0x1662293,ended=end)
        check(v['exit']==([0] if end else []),v)
    check(play(image,0x166270f,0x166274c)['guard']==[0],'invincibility start')
    check(play(image,0x1661470,0x16614e7)['guard']==[500],'invincibility exit')
    check(play(image,0x1661470,0x166161a,mode=0xb7)['guard']==[],'same state')
    print('PASS 398: 24 damage paths, local/party, end/continue, invincibility arguments 0 / 500 / same state')


if __name__=='__main__':
    folder=OUT/'pvf'
    raw,image,edits=program()
    meta=json.loads((folder/'records.json').read_text())
    check(meta['exe']==digest(image),'stale release')
    replay(raw,image)
    import test_battle_362_slash as slash
    print('PASS 406:',slash.run(raw,image))
    slash.negative_tests(bytearray(raw))
    from tempfile import TemporaryDirectory
    import test_battle_362_chaser as chaser
    with TemporaryDirectory(dir=OUT) as d:
        p=Path(d)/'candidate.bin'
        p.write_bytes(image)
        chaser.test_chaser(p)
