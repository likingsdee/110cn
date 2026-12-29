"""Compare 362 skill 397's per-event credit and ceiling with the actual Stage contact helper."""
import struct
from unicorn import Uc, UC_ARCH_X86, UC_MODE_64, UC_HOOK_CODE
import unicorn.x86_const as x
from battle_362_audio import native_dir
from battle_362_chaser import source, STATIC
from battle_ten import check

B=0x140000000
ACTOR, TABLE, SKILL, STACK, END=0x210000,0x220000,0x230000,0x24e008,0x24f000


def trace(image, native):
    u=Uc(UC_ARCH_X86,UC_MODE_64)
    read,write=u.reg_read,u.reg_write
    u.mem_map(0x200000,0x50000)
    def data(p,fmt,*v):
        u.mem_write(p,struct.pack('<'+fmt,*v))
    def word(p):
        return struct.unpack('<I',u.mem_read(p,4))[0]
    data(ACTOR,'Q',TABLE)
    if native:
        with (native_dir()/'DNF.exe').open('rb') as f:
            f.seek(0x471000)
            page=f.read(4096)
        start,slots,targets=0x471d20,(0x638,0x318),{0x1d0320,0x5350da0}
    else:
        start,slots,targets=0xde14119,(0x1e00,0x1ec0),{0x4a1c790,0x4a32190}
        page=image[0xde14000:0xde15000]
        u.mem_map(B+0xca55000,4096)
    p=B+(start&~4095)
    u.mem_map(p,4096)
    u.mem_write(p,bytes(page))
    for k in slots:
        data(TABLE+k,'Q',B+0x100000+k)
        targets.add(0x100000+k)
    for p in {a&~4095 for a in targets}:u.mem_map(B+p,4096)
    for a in targets:u.mem_write(B+a,b'\xc3')
    columns=source('skill/mage/precencia.skl')[STATIC]
    check(columns[6:8]==[1000,40000],'397 donor')
    changes=[]
    def hook(cpu,address,n,_):
        a=address-B
        if a not in targets:return
        c,d=read(x.UC_X86_REG_RCX),read(x.UC_X86_REG_EDX)
        result=0
        if a==0x100638:result=columns[d]
        elif a==0x100318:result=SKILL
        elif a in (0x101e00,0x101ec0):
            check(c==ACTOR and d==397,'397 skill identity')
            result=1 if a==0x101e00 else SKILL
        elif a==0x4a1c790:result=180000-word(SKILL+0x1a88)
        elif a in (0x4a32190,0x5350da0):
            check(c==SKILL and read(x.UC_X86_REG_R8D)==0,'397 adjustment')
            before=word(SKILL+0x1a88)
            delta=d if native else d-before
            changes.append(delta)
            data(SKILL+0x1a88,'I',before+delta)
        write(x.UC_X86_REG_RAX,result)
    u.hook_add(UC_HOOK_CODE,hook)
    for i in range(46):
        write(x.UC_X86_REG_RCX,ACTOR)
        write(x.UC_X86_REG_EDX,(320,123)[i%2])
        write(x.UC_X86_REG_RSP,STACK)
        data(STACK,'Q',END)
        u.emu_start(B+start,END,count=160)
        check(read(x.UC_X86_REG_RIP)==END and read(x.UC_X86_REG_RSP)==STACK+8,'397 return')
    return changes


def replay(image):
    check(trace(image,True)==trace(image,False)==[1000]*40,'397 credit or ceiling')
    print('PASS 397: native vs Stage, alternating 46 requests, 40 x 1000 ms credited and 6 capped')
