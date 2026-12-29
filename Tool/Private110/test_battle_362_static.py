"""Exercise both words handed to Stage's existing TimerBomb object writer."""
from unicorn import Uc, UC_ARCH_X86, UC_MODE_64, UC_HOOK_CODE
from unicorn import x86_const as x
from battle_362_static import patches, check, PAGE, SITE, struct


def replay(image):
    for i,_,target in patches():
        check(image[i:i+len(target)]==target,'127 changed code')
    u=Uc(UC_ARCH_X86,UC_MODE_64)
    base=0x140000000
    for p in (SITE&~4095,PAGE&~4095,0x4a20000,0x4013000):
        u.mem_map(base+p,4096)
        u.mem_write(base+p,image[p:p+4096])
    actor=0x201000
    u.mem_map(0x200000,0x20000)
    w,r=u.reg_write,u.reg_read
    def code(cpu,ip,n,_):
        if ip==base+0x4a20080:
            check(r(x.UC_X86_REG_RCX)==0x203000 and r(x.UC_X86_REG_R8)==actor,'127 parameters')
            col=r(x.UC_X86_REG_EDX)
            check(col in (0,1),'127 timing selector')
            w(x.UC_X86_REG_EAX,(period,quantity)[col])
        elif ip==base+0x4013650:
            entries.append(r(x.UC_X86_REG_EDX))
        else:
            return
        s=r(x.UC_X86_REG_RSP)
        check(s%16==8,'127 alignment')
        w(x.UC_X86_REG_RIP,struct.unpack('<Q',u.mem_read(s,8))[0])
        w(x.UC_X86_REG_RSP,s+8)
    u.hook_add(UC_HOOK_CODE,code)
    for job,mode,duration,period,quantity,result in [
            (3,0,4000,300,7,[300,13]),(3,0,4000,250,7,[250,16]),
            (3,1,4000,300,3,[1333,3]),(4,0,4000,300,7,[571,7]),
            (3,0,4000,0,0,[4000,1]),(3,0,120,300,3,[40,3])]:
        entries=[]
        u.mem_write(actor+0x5720,struct.pack('<I8xI',3,job))
        u.mem_write(actor+0xff0d,bytes([mode]))
        for k,v in [(x.UC_X86_REG_RSP,0x21f000),(x.UC_X86_REG_RDI,actor),
                    (x.UC_X86_REG_R14,0x203000),(x.UC_X86_REG_R15D,duration)]:
            w(k,v)
        u.emu_start(base+SITE,base+0x4f71e35,count=75)
        check(entries==result and r(x.UC_X86_REG_RSP)==0x21f000,('127 words',entries))
    print('PASS 127: 6 timer routes, including alternate, fallback, old word order')
