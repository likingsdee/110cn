"""Offline Phase Shift base duration checks against the isolated C13 image.

Runs the native rank clamp, growth / reference vector selection, interpolation,
416 level dispatch, and caller scale. Actor slots, resources and equipment are
simulated. This cannot establish the in-game UI, network, or final cast timing.
"""
from argparse import ArgumentParser
from hashlib import sha256
from pathlib import Path
from struct import pack
from unicorn import x86_const as x

from battle_fourteen_shift import changes, CONTEXT, EXTRA
from test_battle_thirteen_shift import BASE, HERO, TABLE, SKILL, STACK, LEVEL, Replay, check

SHIFT, ORDINARY, REDUCED, SECONDARY, MODE = 0x110000,0x114000,0x115000,0x116000,0x117000
STOP = 0x4a258cd
SOURCE = 'ca7b5bf40621732c25942655229f94009da0f6164f8e42fb03a0ba3419992566'


class Cooldowns(Replay):
    def __init__(self, image, edits):
        super().__init__(image, {})
        for page in (0x4a25000,0x4a1c000,0x4a33000,0x484d000,0x4866000,
                     0x1694000,0x5a23000,0x48bf000,0x4566000,EXTRA):
            self.u.mem_map(BASE+page,4096)
            if page < len(image):
                self.u.mem_write(BASE+page,image[page:page+4096])
        for p, data in edits.items():
            self.u.mem_write(BASE+p,data)
        self.put(TABLE+0x1c60,int.from_bytes(image[0x8a15d70:0x8a15d78],'little'))
        assert self.get(TABLE+0x1c60)==BASE+0x484d3b0
        self.put(TABLE+0x1ec0,int.from_bytes(image[0x8a15fd0:0x8a15fd8],'little'))
        assert self.get(TABLE+0x1ec0)==BASE+0x4858130
        self.put(TABLE+0x90,BASE+0x1694480)
        self.put(BASE+0xb47b0f8,MODE)
        self.normal = self.column(ORDINARY,30000,11000)
        self.reduced = self.column(REDUCED,25000,6000)
        self.other = self.column(SECONDARY,50000,37500)
        self.defaults()

    def step(self, u, address, size, cookie):
        p=address-BASE
        if p==LEVEL and self.reg('RCX')==SHIFT:
            assert self.reg('EDX')==1
            self.u.reg_write(x.UC_X86_REG_RAX,self.level)
            self.u.reg_write(x.UC_X86_REG_RIP,self.get(self.reg('RSP')))
            self.u.reg_write(x.UC_X86_REG_RSP,self.reg('RSP')+8)
        elif p==0x4a1c11b:
            # Use neutral equipment in the harness only. Preserve the native
            # epilogue and caller's final timer scaling / reporting.
            u.reg_write(x.UC_X86_REG_RIP,BASE+0x4a1c3b8)
        else:
            super().step(u,address,size,cookie)

    def defaults(self):
        self.level,self.rank,self.have=1,1,True
        self.put(HERO+0x5720,3,4)
        self.put(HERO+0x572c,3,4)
        self.put(HERO+0xff0d,0,1)
        self.put(HERO+0x78,1,1)
        self.put(MODE+0x78,0,1)
        self.put(HERO+0xee48,0,4)
        self.put(SHIFT+0xa8,3,4)
        self.put(SHIFT+0x1b00,3,4)
        self.put(SHIFT+0xedc,416,4)
        self.put(HERO+0x5e50+24*416,SKILL+0x100)
        self.put(HERO+0x5e58+24*416,SKILL+16)
        for page in (0,1):
            self.put(HERO+0x8e48+0x3000*page+24*416+8,SKILL+0x100)
            self.put(HERO+0x8e48+0x3000*page+24*416+16,SKILL+16)
        self.put(SKILL+0x108,1,4)
        for growth in range(6):
            for off,ptr,n in [(0xa50,ORDINARY,20),(0xca0,REDUCED,0),(0xb10,SECONDARY,20),
                              (0x990,SECONDARY,20),(0x690,SECONDARY,20)]:
                self.vector(off,ptr,n,growth)

    def vector(self,off,ptr,n,growth=3):
        self.put(SHIFT+off+32*growth,ptr)
        self.put(SHIFT+off+32*growth+8,ptr+4*n)

    def call(self,off,**kwargs):
        self.put(STACK-8,BASE+STOP)
        self.run(off,STOP,RSP=STACK-8,**kwargs)
        return self.reg('EAX')

    def column(self,addr,lo,hi):
        values=[self.call(0x5a23470,ECX=lo,EDX=hi,R8D=n,R9D=19) for n in range(20)]
        self.u.mem_write(addr,pack('<20i',*values))
        return values

    def base(self,secondary=0,actor=HERO):
        result=self.call(0x4a25600,RCX=SHIFT,RDX=actor,R8D=secondary)
        assert [self.reg(k) for k in ('RBX','RBP','RDI','RSI','R12','R14','R15')]==[
            HERO,STACK+0x100,12,11,0,HERO,0xffffffff]
        return result

    def scaled(self,scale):
        self.run(0x4a33a87,0x4a33ab8,RBP=0,RSI=0,RBX=1,R12=HERO,RDI=SHIFT,
                 XMM6=int.from_bytes(pack('<f',scale),'little'))
        return self.reg('EDX')

    def reported(self):
        self.run(0x48bf619,0x48bf630,RAX=HERO,R15=SHIFT)
        return self.reg('EAX')


def verify(image,candidate=None):
    assert sha256(image).hexdigest()==SOURCE
    edits=changes(image)
    assert set(edits)=={0x4a2580b,EXTRA}
    invalid=bytearray(image)
    for start,_,_ in CONTEXT:
        invalid[start]^=1
        try:changes(invalid)
        except ValueError:pass
        else:raise AssertionError('drift accepted')
        invalid[start]^=1
    del invalid
    old=Cooldowns(image,{})
    old.level=10
    assert old.base()==21000
    old.vector(0xca0,REDUCED,1)
    assert old.base()==21000
    old.vector(0xca0,REDUCED,20)
    assert old.base()==16000
    print('C13 reproduced unchanged CD with missing/short reference column, effective with full column')
    if candidate is not None:
        for p,v in edits.items():
            assert candidate[p:p+len(v)]==v
        t=Cooldowns(candidate,{})
    else:
        t=Cooldowns(image,edits)
    assert t.normal==list(range(30000,10000,-1000))
    assert t.reduced==[ms-5000 for ms in t.normal]
    for i,(base,reduced) in enumerate(zip(t.normal,t.reduced),1):
        t.defaults()
        t.level=i
        for selector,rows in ((0xffffffff,0),(416,0),(416,1),(416,20)):
            t.put(SHIFT+0xedc,selector,4)
            t.vector(0xca0,REDUCED,rows)
            for rank,present in ((0,True),(1,True),(2,True),(1,False),(-1,True)):
                t.rank,t.have=rank,present
                t.put(HERO+0xee48,0 if present else 2,4)
                expected=reduced if rank>0 and present else base
                assert t.base()==expected==t.base()
                assert t.reported()==expected
                assert t.scaled(1.0)==expected
                assert t.scaled(0.75)==int(expected*0.75)
                assert t.get(ORDINARY+4*(i-1),4)==base
        t.defaults()
        t.level=i
        for pos in (HERO+0x5e50+24*416,HERO+0x5e58+24*416,SKILL+0x108):
            saved=t.get(pos)
            t.put(pos,0)
            assert t.base()==base
            t.put(pos,saved)
        for field in (HERO+0x5720,HERO+0x572c,SHIFT+0x1b00,SHIFT+0xa8):
            t.put(field,4,4)
            assert t.base()==base
            t.put(field,3,4)
        assert t.base(secondary=1)==t.other[i-1]
        t.put(MODE+0x78,1,1)
        assert t.base()==t.other[i-1]
        t.put(MODE+0x78,0,1)
        t.put(HERO+0xff0d,1,1)
        assert t.base()==t.other[i-1]
        t.put(HERO+0xff0d,0,1)
        t.put(HERO+0xee48,1,4)
        assert t.base()==reduced
        t.put(SHIFT+0x1578,1,1)
        t.put(SHIFT+0x1a70,7001,4)
        assert t.reported()==7001==t.scaled(1.0)
        assert t.get(SHIFT+0x1a70,4)==7001
        t.put(SHIFT+0x1578,0,1)
        t.put(SHIFT+0x98,SKILL+0x100)
        t.put(SHIFT+0xa0,HERO+0x30)
        assert t.call(0x4a1c080,RCX=SHIFT,RDX=0,R8D=1,R9D=0)==reduced
        t.vector(0xa50,REDUCED,20)
        assert t.base()==reduced
        # A different skill using its own reference keeps the native result.
        t.put(SHIFT+0xa8,28,4)
        t.vector(0xca0,SECONDARY,20)
        assert t.base()==t.other[i-1]
    t.defaults()
    assert t.base(actor=0)==0
    t.level=25
    assert t.base()==6000
    print('PASS 3/416: 20 ranks, 4 reference layouts, 5 learning states, repeated reads, '
          'report, timer scale, job, skill, slot, alternate modes and rank clamp')
    check(Replay(candidate or image,{}))


if __name__=='__main__':
    parser=ArgumentParser()
    parser.add_argument('c13',type=Path)
    parser.add_argument('--candidate',type=Path)
    args=parser.parse_args()
    verify(args.c13.read_bytes(),args.candidate.read_bytes() if args.candidate else None)
