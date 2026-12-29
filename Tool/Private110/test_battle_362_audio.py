"""Bounded native/candidate Exticion cue comparison. No client process.

Use real instruction bytes for each cue handler, facing helper and sound
wrapper. Model the text table with animation/XML names and the engine with
three callback probes. No resource unpacking or live audio is involved.
"""
from pathlib import Path
from struct import pack
import sys
from unicorn import Uc, UC_ARCH_X86, UC_MODE_64, UC_HOOK_CODE
import unicorn.x86_const as x
import battle_362_audio as audio

BASE=0x140000000
STATE,OWNER,S_VT,O_VT,EVENT,NAME,STACK=range(0x101000,0x108000,0x1000)
GET_OWNER,FACING,PLAY=0x108000,0x108010,0x108020
RESOLVE=BASE+0x630c120
OLD_TEXT=BASE+0x5a04740
ATTACK=dict(zip((0x787daf0,0x787db30,0x787db70,0x78f31e0,0x78f3220),
                ('createAttackDummy%dObject'%i for i in range(1,6))))
TEXT={0x85f6048:'direction sound 1',0x85f60f8:'direction sound 2',
      0x85f6078:audio.SFX[645],0x85f60b8:audio.SFX[644],
      0x85f6128:audio.SFX[648],0x85f6168:audio.SFX[647]}
MASK=(1<<64)-1


def wide(name):
    return (name+'\0').encode('utf-16-le')


def trial(image,native,tag,direction,route=False):
    u=Uc(UC_ARCH_X86,UC_MODE_64)
    u.mem_map(0x100000,0x10000)
    start,end=(0x1e8642f,0x1e86537) if native else (audio.SITE,0x1661405)
    pages=[0x1e86000,0x4938000,0x493d000] if native else [0x1661000,0x406a000,0x406f000,audio.PAGE]
    if route:
        start=0x1661096
        u.mem_map(OLD_TEXT&~4095,4096)
        if image[start]==0xe8:
            pages.extend([0xde22000,0xde23000,0xde24000])
    for page in pages:
        u.mem_map(BASE+page,4096)
        chunk=image[page] if native else image[page:page+4096]
        u.mem_write(BASE+page,bytes(chunk))
    owner,face,play=(0x558,0x300,0x470) if native else (0x540,0x2d0,0x440)
    for pos,value in ((STATE,S_VT),(OWNER,O_VT),(S_VT+owner,GET_OWNER),
                      (O_VT+face,FACING),(O_VT+play,PLAY)):
        u.mem_write(pos,pack('<Q',value))
    if len(tag)<8:
        u.mem_write(EVENT+8,wide(tag))
    else:
        u.mem_write(EVENT+8,pack('<Q',NAME))
        u.mem_write(NAME,wide(tag))
    u.mem_write(EVENT+24,pack('<QQ',len(tag),7 if len(tag)<8 else 31))
    u.mem_write(STACK-512,b'\xcc'*1024)
    regs={'RSP':STACK,'RSI':MASK,'R13':STATE,'RDI':EVENT,'RBX':EVENT+8,'R15':0,
          'RBP':0x555555,'R12':0x444444,'R14':0x333333}
    if native:
        regs.update(R12=EVENT,R13=EVENT+8,R14=STATE,R15=MASK,RDI=0)
        u.mem_map(RESOLVE&~4095,4096)
    for key,value in regs.items():
        u.reg_write(getattr(x,'UC_X86_REG_'+key),value)
    result=[]

    def probe(uc,ip,size,user):
        sp=uc.reg_read(x.UC_X86_REG_RSP)
        rcx=uc.reg_read(x.UC_X86_REG_RCX)
        if ip==BASE+0x1661290:
            audio.check(rcx==BASE+0x78f3260 and sp==STACK,'legacy case continuation')
            uc.emu_stop()
            return
        audio.check(sp%16==8,'Windows x64 call alignment')
        if ip in (RESOLVE,OLD_TEXT):
            destination=0x109000
            uc.mem_write(destination,wide((TEXT if native else ATTACK)[rcx-BASE]))
            uc.reg_write(x.UC_X86_REG_RAX,destination)
        elif ip==GET_OWNER:
            audio.check(rcx==STATE,'state owner call')
            uc.reg_write(x.UC_X86_REG_RAX,0 if direction is None else OWNER)
        elif ip==FACING:
            audio.check(rcx==OWNER,'direction actor')
            result.append(('face',direction))
            uc.reg_write(x.UC_X86_REG_RAX,direction)
        elif ip==PLAY:
            audio.check(rcx==OWNER,'audio actor')
            address=uc.reg_read(x.UC_X86_REG_RDX)
            name=bytes(uc.mem_read(address,64)).decode('utf-16-le').split('\0')[0]
            extra=tuple(int.from_bytes(uc.mem_read(sp+0x28+8*i,n),'little')
                        for i,n in enumerate((4,4,1,1,1)))
            result.append((name,uc.reg_read(x.UC_X86_REG_R8D),uc.reg_read(x.UC_X86_REG_R9D),*extra))
    hooks=[GET_OWNER,FACING,PLAY]+([RESOLVE] if native else [BASE+0x1661290])
    if route:
        hooks.append(OLD_TEXT)
    for ip in hooks:
        if ip!=BASE+0x1661290:
            u.mem_write(ip,b'\xc3')
        u.hook_add(UC_HOOK_CODE,probe,begin=ip,end=ip)
    u.emu_start(BASE+start,BASE+end,count=3000)
    expect_exit=end if native or tag in ('direction sound 1','direction sound 2') else 0x1661290
    audio.check(u.reg_read(x.UC_X86_REG_RIP)==BASE+expect_exit,'cue exit '+tag)
    for key,value in regs.items():
        audio.check(u.reg_read(getattr(x,'UC_X86_REG_'+key))==value,'nonvolatile register '+key)
    return result


def replay(image):
    audio.verify_exe(image)
    audio.native_code()
    native={}
    with (audio.native_dir()/'DNF.exe').open('rb') as f:
        for page in [0x1e86000,0x4938000,0x493d000]:
            f.seek(page)
            native[page]=f.read(4096)
    cases=[]
    for i in (1,2):
        for d in [0,1,2,5,None]:
            cue='PRECENCIA_EXTICION_'+str(i)+('_RIGHT' if d==1 else '_LEFT')
            expected=[] if d is None else [('face',d),(cue,0xffffffff,0,0,0,0,1,0)]
            cases.append(('direction sound '+str(i),d,expected))
    other=['','playGroupSound1','direction sound','direction sound 3',
           'direction sound 10','Direction sound 1','direction sounD 2',
           'set copy object','rotate start','move down','rotate recovery',
           'zoom in','remove copy object']
    other.extend('createAttackDummy%dObject'%i for i in range(1,6))
    cases.extend((name,1,[]) for name in other)
    for tag,d,expected in cases:
        origin=trial(native,True,tag,d)
        candidate=trial(image,False,tag,d)
        audio.check(origin==expected==candidate,'cue comparison '+repr((tag,d,origin,candidate)))
        if tag in ('direction sound 1','direction sound 2'):
            audio.check(trial(image,False,tag,d,True)==candidate,'398 route from common event')
    print('PASS 398 audio: %d paired event/facing cases, 10 routes through dummy checks'%len(cases))
    return len(cases)


if __name__=='__main__':
    if len(sys.argv)>1:
        replay(Path(sys.argv[1]).read_bytes())
    else:
        base=bytearray((audio.WORK/'pvf/DNF.exe').read_bytes())
        base.extend(bytes(audio.PAGE+4096-len(base)))
        for offset,old,new in audio.exe_changes(base):
            base[offset:offset+len(new)]=new
        replay(base)
