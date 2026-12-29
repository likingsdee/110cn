"""Trace 39/123 into the legacy 128 object. Run offline with a 110CN image.

Execute x64 slices with a synthetic owner and a surviving stationary target.
Skip animation and collision, record the +10 weapon coefficient at hit dispatch.
This does not measure HP loss, proc effects or battle-statistics attribution.
"""
from mmap import mmap, ACCESS_READ
from pathlib import Path
import struct
import sys

from test_battle_362_chaser import (ACTOR, VTABLE, SKILL, STACK, GET, STATIC, POWER, bits,
                                    Uc, UC_ARCH_X86, UC_MODE_64, UC_HOOK_CODE, x, replay, bm, check)

ORB, REF, TARGET = 0x600000, 0x603000, 0x603100
EVOLUTION, SINGLE = 0x88a1148, 0x889fe68
CLOCK, HIT = 0x5a14830, 0x48f0580
ACTIVE = GET + 0x70


def trace(image, ordinary, super_power=0, *, count=5, evolved=True, job=3, growth=3, pvp=0,
          missing=False):
    c = Uc(UC_ARCH_X86, UC_MODE_64)
    for addr, size in ((ACTOR,0x14000), (VTABLE,0x3000), (SKILL,0x1000),
                       (0x400000,0x3000), (GET & ~4095,0x1000), (ORB,0x4000)):
        c.mem_map(addr, size)
    pages = {a & ~4095 for a in (0x4f4ce79, 0x4f4d03d, bm.AREA, 0x4d69b2f, 0x4d62484,
                                0x590fe00, 0x158910, CLOCK, HIT, STATIC, 0x4f52c7d, 0x4f644b0, POWER)}
    for page in pages:
        c.mem_map(page,4096)
        c.mem_write(page,image[page:page+4096])

    def put(a, n, fmt='I'):
        c.mem_write(a,struct.pack('<'+fmt,n))

    def read(a):
        return int.from_bytes(c.mem_read(a,4),'little',signed=True)

    def run(pc, end):
        c.emu_start(pc, end, count=350)
        check(c.reg_read(x.UC_X86_REG_RIP)==end and c.reg_read(x.UC_X86_REG_RSP)==STACK,
              'Trace did not resume at '+hex(end))

    def stub(cpu, pc, size, _):
        if pc not in (GET, STATIC, CLOCK, HIT, ACTIVE):
            return
        sp = cpu.reg_read(x.UC_X86_REG_RSP)
        check(sp%16==8,'x64 stack alignment')
        rcx = cpu.reg_read(x.UC_X86_REG_RCX)
        edx = cpu.reg_read(x.UC_X86_REG_EDX)
        if pc==GET:
            check(rcx==ACTOR and edx==128, 'Evolution owner/skill')
            out = 0 if missing else SKILL
        elif pc==STATIC:
            check(rcx==SKILL and cpu.reg_read(x.UC_X86_REG_R8)==ACTOR,'Evolution static owner')
            out = {7:count,14:125}[edx]
        elif pc==ACTIVE:
            check(rcx==REF, 'Unexpected effect')
            out = 1
        elif pc==CLOCK:
            out = now
        else:
            check(rcx==ORB and edx==TARGET,'Attack endpoints')
            hits.append(read(ORB+0x9c8)+100)
            out = 1
        for reg in (x.UC_X86_REG_RCX,x.UC_X86_REG_RDX,x.UC_X86_REG_R8,x.UC_X86_REG_R9,
                    x.UC_X86_REG_R10,x.UC_X86_REG_R11):
            cpu.reg_write(reg,0xdeadbeef)
        cpu.reg_write(x.UC_X86_REG_EAX,out)
        cpu.reg_write(x.UC_X86_REG_RIP,int.from_bytes(cpu.mem_read(sp,8),'little'))
        cpu.reg_write(x.UC_X86_REG_RSP,sp+8)

    c.hook_add(UC_HOOK_CODE,stub)
    now, hits = 1000, []
    write = c.reg_write
    put(ACTOR,VTABLE,'Q')
    put(VTABLE+0x1ec0,GET,'Q')
    put(ACTOR+0x5720,job)
    put(ACTOR+0x572c,growth)
    put(ACTOR+0xff0d,pvp,'B')
    put(REF,VTABLE,'Q')
    put(VTABLE+0x178,ACTIVE,'Q')
    if evolved:
        put(ACTOR+0x12790,REF,'Q')
    put(ORB,EVOLUTION if evolved else SINGLE,'Q')
    put(ORB+0x2a70,REF,'Q')
    put(REF+8,1)
    put(ORB+0x2a78,ACTOR+0x30,'Q')
    put(ORB+0x2a38,TARGET,'Q')
    write(x.UC_X86_REG_RSP,STACK)
    if (job,growth,pvp)==(3,3,0):
        # The old selector divides the size factor before the 320 bridge.
        # The port instead supplies 1.0 and accounts for mastery in replay().
        put(STACK+0x38,SKILL,'Q')
        write(x.UC_X86_REG_RDI,ACTOR)
        write(x.UC_X86_REG_RSI,SKILL)
        write(x.UC_X86_REG_XMM6,bits(1.0))
        write(x.UC_X86_REG_XMM7,bits(1.0))
        run(0x4f52c7d,0x4f52cd8)
        factor = 1/count if evolved and count > 0 else 1
        check(c.reg_read(x.UC_X86_REG_XMM2)==bits(factor),'Old factor')
        c.emu_start(0x4f52cd8,POWER,count=80)
        check(c.reg_read(x.UC_X86_REG_RIP)==POWER and c.reg_read(x.UC_X86_REG_XMM2)==bits(1)
              and c.reg_read(x.UC_X86_REG_EDX)==1, '320 factor before mastery')
        write(x.UC_X86_REG_RSP,STACK)
    put(ORB+0x1f98,ordinary)
    put(ORB+0x9c8,ordinary)
    put(ORB+0x2a60,0x3f800000)
    put(STACK+0x180,ORB,'Q')
    put(STACK+0x108,super_power)
    write(x.UC_X86_REG_RBP,STACK+0x89)
    write(x.UC_X86_REG_R12,ACTOR)
    write(x.UC_X86_REG_RBX,STACK+0x180)
    write(x.UC_X86_REG_RSI,0)
    run(0x4f4ce6b,0x4f4ce81)
    check(c.reg_read(x.UC_X86_REG_RAX)==VTABLE and c.reg_read(x.UC_X86_REG_RCX)==ACTOR
          and c.reg_read(x.UC_X86_REG_EDX)==(123 if super_power else 39)
          and c.reg_read(x.UC_X86_REG_R8B)==1, 'Skill attribution')
    check(read(ORB+0x2a60)==(0x3fc00000 if super_power else 0x3f800000),'Visual scale')
    check(read(ORB+0x1f98)==read(ORB+0x9c8),'Diverging attack copies')
    if not evolved or missing or count <= 0:
        return [read(ORB+0x9c8)+100]

    # State 3 caches the live attack for airborne and grounded targets.
    write(x.UC_X86_REG_RSI,ORB)
    write(x.UC_X86_REG_R12,0)
    run(0x4d69b2f,0x4d69b42)
    run(0x4d69d6b,0x4d69d77)
    run(0x4d69231,0x4d6923d)
    run(0x4d69683,0x4d69753)
    check(read(ORB+0x2ad4)==count and read(ORB+0x2ad0)==125, 'Timer config')
    write(x.UC_X86_REG_R12,ORB)
    for i in range(count):
        now = 1000+125*i
        if i:
            now -= 1
            run(0x4d62484,0x4d62cb8)
            now += 1
        run(0x4d62484,0x4d624a8)
        run(0x4d625f7,0x4d625ff)
        if i%2:
            # Airborne attack reloads its cached value.
            run(0x4d6231f,0x4d6232f)
        run(0x4d62a29,0x4d62a40)
        run(0x4d62a4a,0x4d62cb8 if i+1<count else 0x4d62ca9)
    now += 125
    run(0x4d62484,0x4d62cb8)
    check(len(hits)==count,'Unexpected tick count')
    return hits

def verify_case(image, plain, special, before, count=5):
    expected = (special or plain)+100
    single = trace(image, plain, special, evolved=False)
    check(single==[expected], 'Single-hit chaser changed')
    multi = trace(image, plain, special, count=count)
    if before:
        check(multi==single*count, 'Unexpected original evolution behaviour')
    else:
        check(len(multi)==count and max(multi)-min(multi)<=1 and
              abs(sum(multi)-expected)<=count//2, f'{count} hits {multi} vs {expected}')
    return multi


def check_image(path, before=False):
    with Path(path).open('rb') as f, mmap(f.fileno(),0,access=ACCESS_READ) as image:
        # 25223 -> factory jump table -> constructor -> evolution vtable.
        k = image[0x4c3ea14+25223-0x61aa]
        check(struct.unpack_from('<I',image,0x4c3e96c+4*k)[0]==0x4c3567e and
              0x4c3569f+struct.unpack_from('<i',image,0x4c3569b)[0]==0x4d5e7a0 and
              0x4d5e7ce+struct.unpack_from('<i',image,0x4d5e7ca)[0]==EVOLUTION,
              'Unexpected 25223 class')
        for slot, target in ((0x698,0x4d61910),(0xb48,0x4d690d0),(0x988,0x48dcda0)):
            check(struct.unpack_from('<Q',image,EVOLUTION+slot)[0]==0x140000000+target,
                  'Unexpected evolution method')
        edits = [(bm.AREA,None,image[bm.AREA:bm.AREA+4096])]
        # Synthetic mastery input. The helper stores its result minus 100.
        plain = replay(image,edits,raw=271,rate=15379)
        for special in (0,36107-100):
            print('123' if special else '39',verify_case(image,plain,special,before))
            for n in (1,2,3,4,7):
                verify_case(image,plain,special,before,n)
            for opts in (dict(count=0),dict(count=-1),dict(missing=True)):
                check(trace(image,plain,special,**opts)==[(special or plain)+100],
                      'Invalid evolution data must retain legacy behaviour')
            for opts in (dict(job=4),dict(growth=2),dict(pvp=1)):
                check(trace(image,plain,special,**opts)==[(special or plain)+100]*5,
                      'Unexpected change outside Battle Mage PvE')
        for count in range(2,10):
            factor = struct.unpack('<f',struct.pack('<I',replay(image,edits,count=count)))[0]
            verify_case(image,plain,int(36107*factor)-100,before)
        for raw in (247,300):
            for rate in (1000,10253,15379):
                verify_case(image,replay(image,edits,raw=raw,rate=rate),0,before)
    print('PASS', 'legacy reproduction' if before else 'evolution split', path)


if __name__=='__main__':
    from argparse import ArgumentParser
    parser = ArgumentParser(description=__doc__)
    parser.add_argument('image',type=Path)
    parser.add_argument('--baseline',action='store_true',help='Expect the original repeated coefficient')
    options = parser.parse_args()
    check_image(options.image,options.baseline)
