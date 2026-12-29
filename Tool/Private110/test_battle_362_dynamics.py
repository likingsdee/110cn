"""Exercise the installed 398 handlers with real Stage clock interpolation and weak lookup.
Renderer, world and vector allocation are fixture calls, never a running client.
"""
import math
import struct
from unicorn import Uc, UC_ARCH_X86, UC_MODE_64, UC_HOOK_CODE
from unicorn import x86_const as x
from battle_362_dynamics import verify_exe, STATIC, TAGS, CALLS, ENTRY
from battle_ten import check

S, O, CTRL, V, EVENT, PTR, VEC, TOP = (0x201000,0x202000,0x203000,0x204000,
                                      0x205000,0x206000,0x207000,0x20f000)
B = 0x140000000
AT = {s:t for s,j,t in TAGS}


def run(image, face=0, other=0, party=False, miss=False, expired=False, busy=False, stop=None, spare=False,
        compare=False):
    cpu = Uc(UC_ARCH_X86, UC_MODE_64)
    put, read = cpu.mem_write, cpu.mem_read
    def reg(r):
        return getattr(x, 'UC_X86_REG_'+r)
    def get(r):
        return cpu.reg_read(reg(r))
    def setreg(r, val):
        cpu.reg_write(reg(r), val)
    def data(p, fmt, *args):
        put(p,struct.pack('<'+fmt,*args))
    def val(p, fmt='I'):
        return struct.unpack('<'+fmt,read(p,struct.calcsize('<'+fmt)))[0]
    def f(r):
        return struct.unpack('<f',struct.pack('<I', get(r)&0xffffffff))[0]
    cpu.mem_map(0x200000,0x10000)
    for a,n in [(0x1660000,0x2000),(ENTRY,0x3000),(0x1e5000,4096),(0x5a23000,4096)]:
        cpu.mem_map(B+a,n)
        put(B+a,bytes(image[a:a+n]))
    for p in (0xb2d8e58,0xb00b51c):
        cpu.mem_map(B+(p&~4095),4096)
    data(B+0xb2d8e58,'Q',0x200000)
    data(B+0xb00b51c,'II',1600,900)
    for a in (S,O,CTRL):
        data(a,'Q',V)
    data(PTR,'Q',PTR+256)
    put(S+0x258,b'\xfa'*0x80)
    sent = []
    spans = {(12,22):660, (33,36):240, (70,73):240}
    callbacks = {0xde20000,0x406e4d0,0x406dcd0,0x406dd10,0x406aec0,0x56c94f0,0x56e6150,
                 0x56c95d0,0x16622b0,0x4062f70,0x5a3ec40,0x5a3f190,0x5551a0,0x5554f0,
                 0x5a77d40,0x149550,0x1497b0,0x5a3db20,0x2ed710,0x5a3e0e0}
    slots = (8,0x140,0x1a8,0x1b0,0x2d0,0x460,0x4d0,0x618,0x6e0,0x790)
    for slot in slots:
        callbacks.add(0x100000+slot)
        data(V+slot,'Q',B+0x100000+slot)
    for p in {a&~4095 for a in callbacks} - {0x1660000,0x1661000}:
        cpu.mem_map(B+p,4096)
    for a in callbacks:
        put(B+a,b'\xc3')
    def hook(u,address,n,_):
        a = address-B
        if a not in callbacks:
            return
        c,d,e,g = (get(k) for k in ('RCX','EDX','R8D','R9D'))
        rsp = get('RSP')
        check(rsp%16==8, ('unaligned',hex(a)))
        result = 0
        if a==0xde20000:
            check(c==S and not any(read(S+0x278,24)), 'no overwrite')
            sent.append('spawn')
            if not miss:
                data(S+0x278,'QQQ',O,CTRL,O+0x30)
                data(CTRL+8,'II',1,2)
                result = 1
        elif a==0x406e4d0: result = int(not party)
        elif a==0x406dcd0: result = 850
        elif a==0x406dd10: result = 230
        elif a==0x406aec0: result = face
        elif a==0x56c94f0:
            check(c==PTR+256,'animation time')
            result = now
        elif a==0x56e6150:
            check(c==PTR+256,'animation span')
            result = spans[d,e]
        elif a==0x56c95d0:
            check(c==PTR+256,'tail animation')
            result = 41
        elif a==0x16622b0: check(c==S and d==1 and e==0,'exit args')
        elif a==0x4062f70: check(c==S,'destructor owner')
        elif a==0x5a3ec40: result = 0x209000
        elif a in (0x5a3f190,0x5a3e0e0):
            check(c==0x209000 and d==5,'camera number')
            if a==0x5a3f190: result = int(busy)
            else: sent.append('cancel zoom')
        elif a==0x5551a0:
            check((c,d,e,g,val(rsp+40,'Q'))==(0x200000,850,1,1,0),'project x')
            result = 400
        elif a==0x5554f0:
            check((c,d,e,g,val(rsp+40,'f'),val(rsp+48),val(rsp+56,'Q'))==(0x200000,230,0,1,1,1,0),'project y')
            result = 675
        elif a==0x5a77d40:
            put(c,bytes(0x58))
            if spare: data(c+24,'QQQ',VEC,VEC,VEC+12)
        elif a in (0x149550,0x1497b0):
            end = val(c+16,'Q') or VEC
            check(end==VEC or end==d,'push end')
            put(end,bytes(read(e,4)))
            data(c+8,'QQQ',VEC,end+4,end+4)
        elif a==0x5a3db20:
            check(c==0x209000 and val(d)==300 and val(d+8)==5 and val(d+12)==240 and
                  val(d+32,'Q')==VEC+12 and struct.unpack('<iff',read(VEC,12))==(0,0.25,0.75),
                  ('zoom params', val(d), val(d+12), val(d+32,'Q'), struct.unpack('<iff',read(VEC,12))))
            sent.append('zoom')
        elif a==0x2ed710: sent.append('temporary released')
        elif a==0x100618:
            check(c==S,'state static')
            result = STATIC[d]
        elif a==0x100008:
            check(c==CTRL and not val(c+12),'final weak release')
            sent.append('expired')
        else:
            check(c==O and val(CTRL+8)>0, ('stale object',hex(a)))
            if a==0x1002d0: result = other
            elif a==0x1001b0: sent.append(('place',d,e,g))
            elif a==0x100460: sent.append(('mode',d,e,g))
            elif a==0x100790: sent.append(('recover',d,e))
            elif a==0x1004d0: sent.append(('rotate',d,f('XMM2'),g))
            elif a==0x1001a8: sent.append(('xyz',d,e))
            elif a==0x1006e0: sent.append(('scale',f('XMM1')))
            elif a==0x100140: sent.append(('hide',d))
            else: raise AssertionError(hex(a))
        setreg('RAX',result)
        for r in ('RCX','RDX','R8','R9','R10','R11'):
            setreg(r,0x777777)
    cpu.hook_add(UC_HOOK_CODE,hook)
    now = 0
    def call(i):
        at,raw = CALLS[i]
        end = B+at+len(raw)//2
        regs = dict(RSI=S,RBX=EVENT+8 if i==1 else S,RDI=EVENT,R12D=0xfffffffd,R13=S,R14=PTR,RSP=TOP)
        for r,v in dict(regs,RCX=PTR+256 if i==2 else S,RAX=0,EDX=1,R8D=0).items():
            setreg(r,v)
        cpu.emu_start(B+at,end,count=4000)
        check(get('RIP')==end and all(get(r)==v for r,v in regs.items()),('callback ABI',i))
        if i==1: check(get('RCX')==B+0x787daf0,'original name')
        if i==2: check(get('RAX')==41,'finished result')
    def event(tag):
        nonlocal now
        now=AT.get(tag,0)
        data(EVENT+0x18,'QQ',len(tag),max(7,len(tag)))
        p=EVENT+8
        if len(tag)>=8:
            data(p,'Q',EVENT+80)
            p=EVENT+80
        put(p,tag.encode('utf-16le')+bytes(2))
        call(1)
    def tick(t):
        nonlocal now
        now=t
        call(2)
    call(0)
    check(not any(read(S+0x268,0x68)) and val(S+0x2d0)==0xfafafafa and not val(S+0x258,'Q'),'extent')
    for s in ('rotate start','zoom in','set copy objecT','createAttackDummy1Object','unknown'):
        event(s)
    check(not sent,'unclaimed event')
    event('set copy object')
    event('set copy object')
    event('rotate start')
    if miss or party:
        for tag in AT: event(tag)
        tick(1000)
        call(3)
        call(4)
        check(sent==([] if party else ['spawn']),sent)
        return
    sign = -1 if face else 1
    check(sent==['spawn',('place',850+sign*160,231,0),('mode',1,0xfffffffd,0)],sent)
    if compare:
        trace=[]
        for times in SAMPLES:
            if times[0]==2040:
                event('move down')
            for stamp in times:
                j=len(sent)
                tick(stamp)
                trace.append((stamp,sent[j:]))
        call(3)
        return trace
    if expired:
        data(CTRL+8,'II',0,1)
        tick(900)
        call(3)
        call(4)
        check(len(sent)==4 and sent[-1]=='expired' and not any(read(S+0x278,24)),sent)
        return
    if stop!='spin':
        tick(1110)
        check(sent[-1]==('scale',1.25) and sent[-3:-1]==[('xyz',0,850+sign*240),('xyz',2,0xfffffff1)]
              and math.isclose(sent[-4][2],math.radians(-15 if face==other else 15),abs_tol=1e-6),sent)
        count=len(sent)
        tick(1160)
        check(len(sent)==count,'50ms')
        tick(1161)
        tick(1440)
        check(len(sent)==count+4,'51ms and end')
        event('move down')
        tick(2160)
        check(sent[-2:]==[('xyz',0,850+sign*385),('xyz',2,(-85)&0xffffffff)],sent)
        event('rotate recovery')
        check(sent[-1]==('recover',0,1),sent)
        event('zoom in')
        event('zoom in')
        check(sent.count('zoom')==sent.count('temporary released')==int(not busy),sent)
        if not stop:
            tick(4620)
            check(('hide',0) not in sent,'inclusive zoom')
            tick(4621)
            check(('hide',0) in sent,'zoom end')
            event('remove copy object')
    call(4 if stop=='dispose' else 3)
    call(4)
    check(sent.count(('hide',0))==1 and sent.count('cancel zoom')==int(not busy and stop!='spin')
          and val(CTRL+12)==1 and not any(read(S+0x278,32)),sent)
    if stop!='dispose':
        check(not val(S+0x2c8),'rearm next cast')


SAMPLES = ((780,830,831,899,959,1019,1110,1246,1401,1439,1440),
           (2040,2090,2091,2160,2220,2279,2280))


def native_trace(face,other):
    """Run 362's own coordinate math, including its direction and interpolation helpers."""
    from battle_362_audio import native_dir
    u=Uc(UC_ARCH_X86,UC_MODE_64)
    r,w=u.reg_read,u.reg_write
    angles=0x1e876c1+0x852f86f
    unit=0x1e87788+0x61902d4
    with (native_dir()/'DNF.exe').open('rb') as source:
        for p in {a&~4095 for a in (0x1e87522,angles,unit,0x631f180,0x4f01260)}:
            source.seek(p)
            u.mem_map(B+p,4096)
            u.mem_write(B+p,source.read(4096))
    u.mem_map(0x200000,0x10000)
    def store(p,fmt,*vs): u.mem_write(p,struct.pack('<'+fmt,*vs))
    store(S,'Q',V)
    store(O,'Q',V)
    store(S+0x2a8,'5if2i',*STATIC[6:11],STATIC[11]/100,*STATIC[12:])
    store(S+0x2a0,'i',-1)
    slots=(0x300,0x500,0x1c0,0x718)
    targets={0x29d8e0,0x4938b50,0x493bd60}
    for k in slots:
        store(V+k,'Q',B+0x100000+k)
        targets.add(0x100000+k)
    for p in {a&~4095 for a in targets}:u.mem_map(B+p,4096)
    for a in targets:u.mem_write(B+a,b'\xc3')
    def fp(k): return struct.unpack('<f',struct.pack('<I',r(k)&0xffffffff))[0]
    def capture(cpu,ip,size,data):
        a=ip-B
        if a not in targets:return
        c=r(x.UC_X86_REG_RCX)
        d=r(x.UC_X86_REG_EDX)
        if a==0x29d8e0:
            check(c in (S+0x60,S+0x278),'362 reference')
            w(x.UC_X86_REG_RAX,S if c==S+0x60 else O)
        elif a==0x4938b50:w(x.UC_X86_REG_EAX,face)
        elif a==0x493bd60:w(x.UC_X86_REG_EAX,850)
        elif a==0x100300:w(x.UC_X86_REG_EAX,face if c==S else other)
        elif a==0x100500:sent.append(('rotate',d,fp(x.UC_X86_REG_XMM2),r(x.UC_X86_REG_R9B)))
        elif a==0x1001c0:sent.append(('xyz',d,r(x.UC_X86_REG_R8D)))
        elif a==0x100718:sent.append(('scale',fp(x.UC_X86_REG_XMM1)))
    u.hook_add(UC_HOOK_CODE,capture)
    trace=[]
    for times,duration in zip(SAMPLES,(660,240)):
        start=times[0]
        store(S+0x298,'II',start,start+duration)
        for t in times:
            sent=[]
            if t<start+duration:
                w(x.UC_X86_REG_RSP,TOP)
                w(x.UC_X86_REG_RSI,S)
                if start==780:
                    w(x.UC_X86_REG_R15D,t)
                    w(x.UC_X86_REG_R14D,start+duration)
                    at=0x1e87634
                else:
                    w(x.UC_X86_REG_EAX,struct.unpack('<I',u.mem_read(S+0x2a0,4))[0])
                    w(x.UC_X86_REG_EBP,t)
                    w(x.UC_X86_REG_EDI,start+duration)
                    at=0x1e87517
                u.emu_start(B+at,B+0x1e877b2,count=500)
                check(r(x.UC_X86_REG_RIP)==B+0x1e877b2,'native 398 completion')
            trace.append((t,sent))
    return trace


def replay(image):
    verify_exe(image)
    for face in (0,1):
        for other in (0,1):
            run(image,face,other,spare=bool(face))
            actual=run(image,face,other,compare=True)
            expected=native_trace(face,other)
            for got,want in zip(actual,expected,strict=True):
                check(got==want,('398 trace',face,other,got,want))
    print('PASS 398 native 362 comparison: 72 time and direction samples, controls and floats')
    for opts in (dict(miss=True),dict(party=True),dict(expired=True),dict(busy=True),
                 dict(stop='spin'),dict(stop='zoom'),dict(stop='dispose')):
        run(image,**opts)
    print('PASS 398 dynamics: 4 directions, 7 alternate paths, spans, phases, weak ownership, zoom and cleanup')


if __name__=='__main__':
    from battle_362_final import program
    replay(program()[1])
