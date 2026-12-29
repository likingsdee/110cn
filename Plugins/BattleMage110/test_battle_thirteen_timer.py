"""Replay the C13 game contact path and its original primary timer reader/writer."""
from pathlib import Path
import sys
from unicorn import Uc, UC_ARCH_X86, UC_MODE_64, UC_HOOK_CODE
from unicorn import x86_const as x

# Relocate code for the test. The native chaser dispatch uses simulated objects.
BASE,ACT,BALL,SK,VT,REF,SP = 0x180000000,0x200000,0x300000,0x240000,0x280000,0x290000,0x4f0000
NOW = 100000


def verify(image):
    c = Uc(UC_ARCH_X86,UC_MODE_64)
    c.mem_map(0x100000,0x400000)
    for p,n in [(0x4d5e000,0x3000),(0x4f4c000,0x2000),(0x4a1c000,4096),(0x4a32000,4096),
                (0x4fb0000,4096),(0xde14000,4096),(0xca55000,4096)]:
        c.mem_map(BASE+p,n)
        c.mem_write(BASE+p,image[p:p+n])
    # Later test copies register the display identity before calling C13.
    if len(image)>=0xde18000:
        c.mem_map(BASE+0xde17000,4096)
        c.mem_write(BASE+0xde17000,image[0xde17000:0xde18000])

    def wr(p,v,n=8):
        c.mem_write(p,v.to_bytes(n,'little',signed=v<0))

    def rd(p,n=4):
        return int.from_bytes(c.mem_read(p,n),'little',signed=True)

    def reg(k):
        return getattr(x,'UC_X86_REG_'+k)

    def setreg(**kw):
        for k,v in kw.items():
            c.reg_write(reg(k),v)

    def get(k):
        return c.reg_read(reg(k))

    local, learned, slot = 1,1,SK
    stops = {0x4d5ffbe,0x4d600ef,0x4d6012d,0x4f4ce9a,0x4a321fe,0x4d5e5bf}
    methods = {0x558,0x590,0x5c0,0x1e00,0x1ec0}
    for v in methods:
        wr(VT+v,0x110000+v)
    for p in [0x4a1c820,0x4fb0910]:
        c.mem_write(BASE+p,b'\xc3')
    sources = []

    def step(cpu,addr,size,unused):
        p = addr-BASE
        if p in stops:
            cpu.emu_stop()
            return
        m = addr-0x110000
        if m in methods or p in (0x4a1c820,0x4fb0910):
            assert get('RSP') % 16 == 8
            if m in (0x1e00,0x1ec0):
                assert get('RCX')==ACT and get('EDX')==397
                if m==0x1ec0:
                    assert get('R8D')==1
                val = learned if m==0x1e00 else slot
            elif m==0x5c0:
                assert get('RCX')==get('RBX')
                sources.append(get('EDX'))
                val = 0
            elif m==0x558:
                val = local
            else:
                val = NOW if p==0x4a1c820 else 0
            setreg(RAX=val,RDX=0,RCX=0,R8=0,R9=0,R10=0,R11=0)

    c.hook_add(UC_HOOK_CODE,step)
    for v in methods:
        c.mem_write(0x110000+v,b'\xc3')
    wr(ACT,VT)
    wr(ACT+0x5720,3,4)
    wr(ACT+0x572c,3,4)
    wr(REF+8,1,4)
    wr(SK+0x1a8c,724,4)

    def run(p,**kw):
        setreg(RSP=SP,RBP=SP+0x100,**kw)
        c.emu_start(BASE+p,BASE+len(image),count=1500)
        end=get('RIP')-BASE
        assert end in stops,hex(end)
        return end

    def start(ms=180000):
        assert run(0x4a321f7,RBX=SK,R14=ms)==0x4a321fe
        assert rd(SK+0x1a70)==ms
        wr(SK+0x1a74,NOW+ms,4)
        wr(SK+0x1a88,0,4)

    def make(b=BALL):
        assert run(0x4d5e5b5,RDI=b)==0x4d5e5bf
        wr(b,VT)
        wr(b+0x2478,3,4)
        wr(b+0x2a70,REF)
        wr(b+0x2a78,ACT+0x30)

    def launch(b=BALL,kind=39):
        wr(SP+0x100+0x7f,824 if kind==123 else 0,4)
        assert run(0x4f4ce91,RBX=b,RDI=VT,R12=ACT,RDX=kind)==0x4f4ce9a
        assert sources[-1]==kind and get('RSP')==SP

    def hit(delta,b=BALL,flag=0):
        before=rd(SK+0x1a88)
        # Enter before the native state and weak owner checks.
        end=contact(b,flag)
        if end==0x4d5ffbe:
            assert get('RBX')==b and get('RDI')==0x260000 and get('RSP')==SP-0xb0
        assert rd(SK+0x1a88)-before==delta, (delta,rd(SK+0x1a88)-before,hex(end))
        assert rd(SK+0x1a8c)==724

    def contact(b,flag):
        setreg(RSP=SP-8,RBP=SP+0x100,RCX=b,RDX=0x260000,R8=0,R9=flag)
        c.emu_start(BASE+0x4d5fe40,BASE+len(image),count=1500)
        end=get('RIP')-BASE
        assert end in stops,hex(end)
        return end

    start()
    make()
    hit(0)
    launch()
    assert rd(SK+0x1a88)==0
    hit(0,flag=1)
    local=0
    hit(0)
    local=1
    wr(REF+8,0,4)
    hit(0)
    wr(REF+8,1,4)
    wr(BALL+0x2478,4,4)
    hit(0)
    wr(BALL+0x2478,12,4)
    hit(1000)
    hit(0)
    launch(kind=123)
    hit(1000)
    hit(0)
    launch()
    make()
    hit(0)
    learned=0
    launch()
    hit(0)
    learned,slot=1,0
    launch()
    hit(0)
    slot=SK
    wr(ACT+0x572c,2,4)
    launch()
    hit(0)
    wr(ACT+0x572c,3,4)
    for j in range(38):
        launch(kind=(123 if j%2 else 39))
        hit(1000)
    assert rd(SK+0x1a88)==40000
    # Engine speed adjustment and another skill starting do not reset credit.
    wr(SK+0x1a74,NOW+120000,4)
    wr(SK+0x1a88,0,4)
    run(0x4a321f7,RBX=SK+0x4000,R14=3000)
    launch()
    hit(0)
    start(1234)
    launch()
    hit(1000)
    launch()
    hit(234)
    launch()
    hit(0)
    start()
    wr(SK+0x1a70,-1,4)
    launch()
    hit(0)
    start()
    wr(SK+0x1b58,NOW+179900,4)
    launch()
    hit(100)
    wr(SK+0x1b58,-1,4)
    start()
    balls=[BALL+0x4000*j for j in range(12)]
    for b in balls:
        make(b)
        launch(b)
    for b in reversed(balls):
        hit(1000,b)
        hit(0,b)
    print('PASS 397: native contact states, local owner, duplicate, reuse, skill level, '
          '12 concurrent balls, original CD reader/setter, pause, expire, cycle and cap.')


if __name__=='__main__':
    verify(Path(sys.argv[1]).read_bytes())
