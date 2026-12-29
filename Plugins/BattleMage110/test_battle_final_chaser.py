"""Replay C14 and final clock guards using explicit delayed timer-copy fixtures.

No client process is launched. The possible delayed relation is injected into
the skill snapshots. Arrival time, propagation and scene data are not retail
observations. The checks continue to use the lab's native timer and input code.
"""
import argparse
from hashlib import sha256
from pathlib import Path

import pefile
import test_battle_fourteen_chaser as previous
from test_battle_fourteen_chaser import (ACTOR, BASE, Cooldown, PENDING, SLOTS,
                                        TARGET, TABLE, snapshot)
from test_battle_thirteen_target import TRACKED
from battle_final_chaser import REFERENCE, STATE_END, changes

WATCH = BASE+PENDING
FIELDS = (0x1a70,0x1a74,0x1a88,0x1b58,0x1be4,0x1be8)


def write_clock(t, skill, values):
    for offset,value in zip(FIELDS,values,strict=True):
        t.put(SLOTS[skill]+offset,value,4)


def copy_late(t, skew=0):
    # Recreate a late copy of the *existing* timer, not a new local cast.
    timer=list(snapshot(t,123))
    timer[1]+=skew
    write_clock(t,39,timer)


def delayed(image, fixed):
    t=Cooldown(image)
    for key in (39,320):
        t.reset()
        assert t.fire(123)
        t.refresh()
        assert not t.fire(key)
        for _ in range(4):
            t.now+=16
            t.refresh()
        t.now+=536
        t.hit()
        assert t.count and t.get(TARGET) and t.blocked(123)
        super_timer=snapshot(t,123)
        copy_late(t)
        assert t.blocked(39)
        assert t.fire(key)==fixed
        assert (t.count==0)==fixed and t.blocked(123)
        assert snapshot(t,123)==super_timer
    print('PASS delayed copy at +600 ms on both keys:',
          'final restored normal launch' if fixed else 'C14 reproduced lock')


def retained(t):
    for key in (39,320):
        for delay in (1,16,125,399):
            t.reset()
            assert t.fire(key)
            t.now+=100
            t.hit()
            first=snapshot(t,39)
            assert t.fire(123)
            second=snapshot(t,123)
            t.refresh()
            t.now+=delay
            copy_late(t)
            t.refresh()
            assert snapshot(t,39)==first and not t.get(WATCH)
            assert snapshot(t,123)==second
            t.now+=399-delay
            t.hit()
            assert t.blocked(39) and not t.fire(key)
            t.now+=1
            assert not t.blocked(39) and t.fire(key) and t.blocked(123)
            assert snapshot(t,123)==second and snapshot(t,39)[0]==500
    for variable in ('credit','pause','reduced','older-super','waiting','denied','wrap'):
        t.reset()
        if variable=='older-super':
            t.native(0x4a33980,t.skill(123),ACTOR,8000)
            t.now+=9000
            t.hit()
        t.native(0x4a33980,t.skill(39),ACTOR,375 if variable=='reduced' else 500)
        if variable=='credit':
            t.put(SLOTS[39]+0x1a88,80,4)
        if variable=='pause':
            t.put(SLOTS[39]+0x1b58,875,4)
        original,prior=snapshot(t,39),snapshot(t,123)
        assert t.fire(123)
        current=snapshot(t,123)
        if variable=='waiting':
            write_clock(t,123,prior)
            t.refresh()
            t.now+=32
            write_clock(t,123,current)
        t.refresh()
        t.now+=48
        if variable=='denied':
            # A second request reaches approval but is declined. It must not
            # throw away the previous successful dispatch's observation.
            t.hit()
            requests=len(t.auth)
            assert not t.fire(123) and len(t.auth)==requests+1
        if variable=='wrap':
            t.put(WATCH+56,0xfffffff0,4)
        copy_late(t)
        t.refresh()
        assert snapshot(t,39)==original and snapshot(t,123)==current,variable
        assert not t.get(WATCH)
        copy_late(t)
        t.refresh()
        assert snapshot(t,39)==current, 'stale second write'
    print('PASS late copy retains 499/500 ms, credit, pause, reduced duration, '
          'previous timer, delayed activation, denied repeat, wrap, one-shot')


def guarded(t):
    for key in (39,320):
        t.reset()
        assert t.fire(123)
        t.refresh()
        t.now+=100
        t.hit()
        assert t.fire(key)
        # Even a copy delivered between a legitimate shot and its next UI
        # update cannot resurrect the earlier saved zero cooldown.
        assert t.get(TRACKED+24,4)!=t.get(WATCH+60,4)
        copy_late(t)
        changed=snapshot(t,39)
        t.refresh()
        assert snapshot(t,39)==changed and not t.get(WATCH)
    for case in ('actor','room','control','super-object','normal-object','normal-id',
                 'super-id','missing','super-change','normal-change','credit',
                 'pause','base','independent','reversed','expired','absent'):
        t.reset()
        assert t.fire(123)
        t.refresh()
        assert t.get(WATCH)&1
        t.now+=40
        if case=='actor':
            t.put(WATCH+32,ACTOR+8)
        if case=='room':
            t.put(ACTOR+0x170,0)
        if case=='control':
            t.put(ACTOR+0x168,TABLE+0x5000)
        if case in ('normal-object','super-object'):
            key=39 if case=='normal-object' else 123
            t.lookup[key]=0x232000
            t.cpu.mem_write(t.lookup[key],bytes(t.cpu.mem_read(SLOTS[key],0x2000)))
        if case in ('normal-id','super-id'):
            t.put(SLOTS[39 if case=='normal-id' else 123]+0xa8,45,4)
        if case=='missing':
            t.lookup[123]=0
        if case=='absent':
            t.lookup[39]=0
        if case=='super-change':
            t.native(0x4a33980,t.skill(123),ACTOR,8000)
        if case in ('normal-change','credit','pause','base'):
            offset={'normal-change':0x1a70,'credit':0x1a88,'pause':0x1b58,'base':0x1be4}[case]
            t.put(SLOTS[39]+offset,1,4)
            t.refresh()
            assert not t.get(WATCH),case
        if case=='reversed':
            t.now-=41
        if case=='expired':
            t.now+=1460
        if case=='independent':
            # The same duration but a fresh deadline must not be cleared.
            t.native(0x4a33980,t.skill(39),ACTOR,8000)
        else:
            copy_late(t)
        first,second=snapshot(t,39),snapshot(t,123)
        t.refresh()
        assert snapshot(t,39)==first and snapshot(t,123)==second and not t.get(WATCH),case
    for delay in (0,16,100,1499,1500):
        for skew in (-17,-16,0,16,17):
            t.reset()
            assert t.fire(123)
            t.refresh()
            t.now+=delay
            copy_late(t,skew)
            changed=snapshot(t,39)
            t.refresh()
            allowed=abs(skew)<=16 and delay<1500
            assert snapshot(t,39)==((0,)*6 if allowed else changed),(delay,skew)
            assert not t.get(WATCH)
    print('PASS later normal casts, foreign actors/skills, room changes, '
          'independent adjustments, ±16 ms tolerance and 1500 ms deadline')


def verify(image):
    assert __debug__
    pe=pefile.PE(data=bytes(image),fast_load=True)
    data=pe.sections[2]
    assert data.VirtualAddress+data.Misc_VirtualSize==STATE_END
    assert data.SizeOfRawData+data.VirtualAddress>=STATE_END
    assert not any(image[PENDING:STATE_END])
    delayed(image,True)
    t=Cooldown(image)
    retained(t)
    guarded(t)
    previous.verify(image)


if __name__=='__main__':
    p=argparse.ArgumentParser()
    p.add_argument('c14',type=Path)
    p.add_argument('--candidate',type=Path)
    args=p.parse_args()
    original=args.c14.read_bytes()
    assert __debug__ and sha256(original).hexdigest()==REFERENCE
    delayed(original,False)
    built=bytearray(original)
    for offset,data in changes(original).items():
        built[offset:offset+len(data)]=data
    if args.candidate:
        assert args.candidate.read_bytes()==built
    verify(built)
    print('Candidate SHA256',sha256(built).hexdigest())
