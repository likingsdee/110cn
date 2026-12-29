"""Offline selection, collision ownership and delayed cooldown regression."""
import struct
import sys
from pathlib import Path
import pefile
import unicorn.x86_const as reg
from unicorn import Uc, UC_ARCH_X86, UC_MODE_64

from battle_stage import PREVIOUS, program
from battle_stage_chaser import LIMIT, END
import test_battle_final_chaser as prior
from test_battle_stage_talisman import verify as charges

BASE=0x140000000
STACK=0x102000
FRAME=0x104000
BALL=0x110000
ARRAY=0x120000


def replays(image):
    cpu=Uc(UC_ARCH_X86,UC_MODE_64)
    cpu.mem_map(0x100000,0x50000)
    for page in (0x4d61000,0x4d67000,0x4d5e000,0x4f4c000,0xde14000,0xde17000,0xca55000):
        cpu.mem_map(BASE+page,4096)
        cpu.mem_write(BASE+page,image[page:page+4096])
    def put(p,v,n=8):
        cpu.mem_write(p,v.to_bytes(n,'little'))
    def run(start,end,**regs):
        cpu.reg_write(reg.UC_X86_REG_RSP,STACK)
        cpu.reg_write(reg.UC_X86_REG_RBP,FRAME)
        for name,val in regs.items():
            cpu.reg_write(getattr(reg,'UC_X86_REG_'+name),val)
        cpu.emu_start(BASE+start,BASE+end,count=600)
        assert cpu.reg_read(reg.UC_X86_REG_RIP)==BASE+end
        assert cpu.reg_read(reg.UC_X86_REG_RSP)==STACK
    def launch(obj,supercast):
        put(FRAME+0x7f,824 if supercast else 0,4)
        run(0x4f4ce91,0xde1402e,RBX=obj,R12=0x129000,RDX=123 if supercast else 39)
        assert cpu.reg_read(reg.UC_X86_REG_RDX)==(123 if supercast else 39)
    def choose(n,alt,burst=False,obj=BALL,blank=False):
        put(obj+0x1f0,ARRAY)
        put(obj+0x1f8,ARRAY+n*16)
        if n>=2:
            put(ARRAY+n*16-32,0x130000)
            put(ARRAY+n*16-16,0 if blank else 0x130100)
        row=bytes(cpu.mem_read(ARRAY,0x400))
        begin,stop=(0x4d61347,0x4d6134e) if burst else (0x4d672ae,0x4d672b5)
        run(begin,stop,R14=obj,R10=101,R11=202)
        assert cpu.reg_read(reg.UC_X86_REG_RCX)==ARRAY+((n-4)*16 if alt else 0)
        assert cpu.reg_read(reg.UC_X86_REG_R10)==101 and cpu.reg_read(reg.UC_X86_REG_R11)==202
        assert row==bytes(cpu.mem_read(ARRAY,0x400))
    for n in (6,8,10,11,12,14,15,16,17,32):
        ok=n in (8,12,16)
        launch(BALL,False)
        choose(n,False)
        launch(BALL,True)
        choose(n,False,blank=True)
        choose(n,ok)
        choose(n,False,obj=BALL+0x4000)
        choose(n,ok,True)
        choose(n,False,True)
        launch(BALL,True)
        launch(BALL,False)
        choose(n,False)
        launch(BALL,True)
        run(0x4d5e5b8,0xde14000,RDI=BALL)
        choose(n,False)
    for j in range(33):
        launch(BALL+j*16,True)
    choose(12,False)
    choose(12,True,obj=BALL+32*16)
    for n in (8,12,16):
        put(BALL+0x1f8,ARRAY+16*n)
        run(0x4d67302,0x4d6736d if n==8 else 0x4d6730a,R14=BALL)
    # Exercise the native bounds checks and retain operations all the way
    # up to the animation setter, without substituting a game renderer.
    for n in (8,12,16):
        for k in range(n):
            put(ARRAY+16*k,0x130000+32*k)
            put(ARRAY+16*k+8,0x134000+32*k)
        put(BALL+0x1f0,ARRAY)
        put(BALL+0x1f8,ARRAY+n*16)
        for special in (False,True):
            launch(BALL,special)
            for j,(start,stop) in enumerate(((0x4d672ae,0x4d672fc),(0x4d61347,0x4d61395))):
                expected=(n-2 if special else 2)+j
                owner=0x134000+32*expected
                put(owner+8,7,4)
                run(start,stop,R14=BALL)
                assert cpu.reg_read(reg.UC_X86_REG_RCX)==BALL
                pair=cpu.reg_read(reg.UC_X86_REG_RDX)
                assert struct.unpack('<QQ',cpu.mem_read(pair,16))==(0x130000+32*expected,owner)
                assert int.from_bytes(cpu.mem_read(owner+8,4),'little')==8
    print('PASS native flight and burst setter arguments and 12 reference counts')
    print('PASS local 123/39 selector 10 vector sizes, missing art, reuse, impact, ring capacity, secondary')


def verify(game):
    original=(PREVIOUS/'DNF.exe').read_bytes()
    expected,parts=program(original)
    assert game==expected and not any(game[END:LIMIT])
    pe=pefile.PE(data=game,fast_load=True)
    data=pe.sections[2]
    assert data.VirtualAddress+data.Misc_VirtualSize==LIMIT
    assert data.VirtualAddress+data.SizeOfRawData>=LIMIT and pe.OPTIONAL_HEADER.SizeOfImage==len(game)
    print('PASS',len(parts),'bounded edits and exact file/section sizes')
    replays(game)
    charges(original,game)
    prior.delayed(game,True)
    t=prior.Cooldown(game)
    prior.retained(t)
    prior.guarded(t)
    prior.previous.verify(game)


if __name__=='__main__':
    assert __debug__
    verify(Path(sys.argv[1]).read_bytes())
