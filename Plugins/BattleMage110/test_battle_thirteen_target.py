"""Native C13 395 path, in an emulator. Scene, actor data and callbacks use fixtures."""
from pathlib import Path
import argparse

from test_chaser_eight import (ACTOR, ARRAY, BASE, ENEMY, ITEM, LENGTH, LAUNCH, TARGET, UNTIL,
                               FINISH, STACK, SUPER, TABLE, MASK, reg)
from test_chaser_eight_three import PressReplay
from battle_thirteen_target import CODE, changes

TRACKED = BASE + 0xca55440
NPC = 0x260000
NPC_VT = 0x270000
X, Y = 0x4721600, 0x47216c0
METHODS = (0x80,0x9e8,0x9f0,0xa18,0xb60,0xb68,0xd90)


class Selection(PressReplay):
    def __init__(self, image):
        super().__init__(image)
        self.cpu.mem_map(BASE+CODE,4096)
        self.cpu.mem_write(BASE+CODE,bytes(image[CODE:CODE+4096]))
        self.copy += ((CODE, CODE+4096),)
        self.put(ACTOR, TABLE)
        self.put(TABLE+0x9e8, BASE+0x9e8)
        for slot in METHODS:
            self.put(NPC_VT+slot, BASE+slot)

    def reset(self, count=2, hit=False):
        super().reset(count)
        self.cpu.mem_write(TRACKED, bytes(32))
        self.put(TABLE+0x3008,1,4)
        self.scene = []
        self.targets = {}
        self.pos = (0,0)
        self.team = 0
        self.trigger = None
        self.scans = 0
        self.fired = []
        self.expiry = 1001 if hit else MASK
        if not hit:
            self.put(TARGET,0)
            self.put(UNTIL,MASK,4)

    def add(self, hpmax=1000, x=0, y=0, **settings):
        addr = NPC + len(self.targets)*0x80
        profile = dict(kind=1,team=100,dead=0,hp=hpmax,enemy=1,allowed=1)
        profile.update(settings)
        profile.update(hpmax=hpmax,x=x,y=y)
        self.targets[addr] = profile
        self.scene.append(addr)
        self.put(addr, NPC_VT)
        return addr

    def step(self, cpu, address, size, unused):
        p = address-BASE
        read = cpu.reg_read
        sp, c, d = (read(r) for r in (reg.UC_X86_REG_RSP, reg.UC_X86_REG_RCX, reg.UC_X86_REG_RDX))
        # The selection code and the independent C8.3 chaser-count paths both
        # read the scene. The latter must continue to execute the old tests.
        selecting = BASE+CODE <= self.get(sp) < BASE+CODE+4096
        if p == LAUNCH:
            assert c==ACTOR and read(reg.UC_X86_REG_R8)==0
            assert sp%16==8
            self.fired.append((d,read(reg.UC_X86_REG_R9),self.get(sp+40,4)))
            self.reply(0)
            return
        if p == 0x2010 and self.trigger:
            self.trigger()
        if selecting and p in (*METHODS,LENGTH,ITEM,X,Y) and not (p==0xd90 and c==ENEMY):
            assert sp%16==8
            if p==LENGTH:
                assert c==ARRAY
                self.scans+=1
                answer=len(self.scene)
            elif p==ITEM:
                assert c==ARRAY and d<len(self.scene)
                answer=self.scene[d]
            elif p in (X,Y):
                answer=self.pos[int(p==Y)] if c==ACTOR else self.targets[c]['x' if p==X else 'y']
            elif p==0x9e8 and c==ACTOR:
                answer=self.team
            elif p==0xa18:
                assert c==ACTOR
                answer=self.targets[d]['enemy']
            else:
                record=self.targets[c]
                if p==0x80:
                    assert d==0x211
                if p==0xd90:
                    assert d==0 and read(reg.UC_X86_REG_R8)==1
                answer=record[{0x80:'kind',0x9e8:'team',0x9f0:'dead',0xb60:'hp',
                               0xb68:'hpmax',0xd90:'allowed'}[p]]
            self.reply(answer & ((1<<64)-1))
            for r in (reg.UC_X86_REG_RCX, reg.UC_X86_REG_RDX, reg.UC_X86_REG_R8, reg.UC_X86_REG_R9,
                      reg.UC_X86_REG_R10, reg.UC_X86_REG_R11):
                cpu.reg_write(r,0xcafef00d)
        else:
            super().step(cpu,address,size,unused)

    def cast(self, wanted=None):
        self.run(SUPER, FINISH, 0x4f81961)
        assert self.cpu.reg_read(reg.UC_X86_REG_RSP)==STACK
        assert [k for k,_,_ in self.fired] == ([] if wanted is None else [wanted])
        if wanted:
            assert self.auth==[123] and len(self.commits)==1
            assert self.get(TARGET)==0 and self.get(UNTIL,4)==MASK
        return self


def verify(image):
    t=Selection(image)
    for n in range(11):
        t.reset(n)
        t.scene.extend([ACTOR,0])
        t.add(hpmax=3000)
        e=t.add(hpmax=1<<35,x=-480,y=640)
        t.add(hpmax=1<<36,x=-481,y=640)
        t.cast(e)
        assert t.fired[0][1]==min(9,max(2,n))
        assert t.refills==max(0,2-n) and t.scans==2
    t.reset(hit=True)
    t.add(hpmax=1<<40)
    t.cast(ENEMY)
    assert t.scans==0
    t.reset(hit=True)
    t.put(UNTIL,t.now,4)
    t.cast(t.add())
    t.reset(hit=True)
    t.valid=False
    t.cast(t.add())
    t.reset()
    t.add(x=100)
    e=t.add(x=80)
    t.add(y=-80)
    t.cast(e)
    for invalid in [dict(kind=0),dict(dead=1),dict(hp=0),dict(hp=-1),dict(allowed=0),
                    dict(enemy=0),dict(team=0),dict(team=99),dict(team=200),
                    dict(x=-801),dict(y=801),dict(x=-650,y=580),dict(hpmax=0,hp=10)]:
        t.reset()
        t.add(**invalid)
        t.cast()
        assert not t.auth
    t.reset()
    t.pos=(0x7fffffff,0)
    t.add(x=-0x80000000)
    t.cast()
    assert not t.auth
    for case in ('unlearned','other','remote','room','expired','missing','team','key','invalid'):
        t.reset()
        t.add()
        if case=='unlearned': t.level[395]=0
        if case=='other': t.job=4
        if case=='remote': t.local=False
        if case=='room': t.put(ACTOR+0x170,0)
        if case=='expired': t.put(TABLE+0x3008,0,4)
        if case=='missing': t.put(ACTOR+0x168,0)
        if case=='team': t.team=1
        if case=='key': t.key=39
        if case=='invalid': t.eligible=False
        t.cast()
        assert not t.auth and not t.scans
    t.reset()
    t.cast()
    assert not t.auth
    for n in (0,1,2,9):
        t.reset(n)
        t.add()
        t.approve=False
        t.cast()
        assert t.auth==[123] and not t.fired and not t.commits and not t.refills
        assert t.get(TARGET)==0 and t.get(UNTIL,4)==MASK
    # Do not authorize from a stale room and do not send to a vanished monster.
    t.reset()
    t.add()
    t.trigger=lambda:t.scene.clear()
    t.cast()
    assert t.auth==[123] and not t.fired and t.get(TARGET)==0
    # Both real ordinary-launch tails. Preserve valid hit priority after
    # a fresh hit. The spent window expires even across a 32-bit timer wrap.
    for start in (0x4f807db,0x4f80861):
        for change in ('spent','expired','fresh','owner','room','wrap'):
            t.reset()
            e=t.add()
            if change=='wrap':t.now=MASK-7
            t.put(UNTIL,t.now+1500,4)
            t.run(start,start+11)
            assert t.get(UNTIL,4)==MASK and t.get(TRACKED)==ACTOR
            if change=='owner':t.put(TRACKED,0x1234)
            if change=='room':t.put(TRACKED+16,0x1234)
            if change=='expired':t.now+=1500
            if change=='fresh':
                t.put(TARGET,ENEMY)
                t.put(UNTIL,2501,4)
            if change=='wrap':t.now=1
            if change in ('spent','wrap'):
                t.cast()
                assert not t.auth
            else:t.cast(ENEMY if change=='fresh' else e)
    print('PASS 395: actor, scene, identity, 800px radius, 64-bit max HP, nearest tie, '
          'target loss, authorization, 0..10 orbs, both ordinary windows and timer wrap.')


if __name__=='__main__':
    p=argparse.ArgumentParser()
    p.add_argument('source',type=Path)
    p.add_argument('--candidate', type=Path)
    args=p.parse_args()
    original=args.source.read_bytes()
    parts=changes(original)
    damaged=bytearray(original)
    for pos in (0x4f807db,0x4f80861,0x4f8185f,0x4f818ba,0x4f8192e,0x4956610):
        damaged[pos]^=1
        try:
            changes(damaged)
        except ValueError as exc:
            assert hex(pos) in str(exc)
        else:
            raise AssertionError('Unexpected C12 input accepted at '+hex(pos))
        damaged[pos]^=1
    del damaged
    if args.candidate:
        result=args.candidate.read_bytes()
    else:
        result=bytearray(original)
        result.extend(bytes(CODE+4096-len(result)))
        for start,block in parts.items():
            result[start:start+len(block)]=block
    for start,block in parts.items():
        assert result[start:start+len(block)]==block
    verify(result)
