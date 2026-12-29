"""C14 skill 112 regression. Exercise native state 57 and original C13 movement code."""
from argparse import ArgumentParser
from pathlib import Path

from battle_fourteen_dash import CODE, PENDING, WINDOWS, changes
from test_battle_thirteen_dash import Dash, ACTOR, CTRL, BASE, MOTION, SP, START, IMPACT, LEAVE, x

UPDATE, COMPLETE, RETURN, OTHER = 0x4f8bb70, 0x4f8bbdb, 0x4f8c06d, 0x4f8bcbe
CLIP = 0x12d000
SLOT = BASE+PENDING


class Startup(Dash):
    def __init__(self, image, patches):
        # Include native state prologue, motion frame/completion, movement,
        # hit and cleanup. The existing C13 replay handles engine fixtures.
        pages = {p:b'' for p in (START,IMPACT,LEAVE,UPDATE,RETURN,0x56c91c0,PENDING)}
        super().__init__(image,pages|patches)

    def cast(self, *args, **kwargs):
        self.put(ACTOR+0x41bc,57,4)
        self.put(ACTOR+0x129f8,0,4)
        self.put(ACTOR+0x188,CLIP)
        self.put(ACTOR+0x148,CTRL)
        super().cast(*args,**kwargs)

    def frame(self, key, complete=False, phase=0):
        self.key=key
        self.put(ACTOR+0x129f8,phase,4)
        self.put(CLIP+0x350,2,4)
        self.put(CLIP+0x450,8 if complete else 0,4)
        self.stops=(COMPLETE,RETURN,OTHER)
        u=self.u
        saved=dict(RSI=0xc001,RDI=0xc002,RBX=0xc003,RBP=0xc004,R12=0xc005,R15=0xc006)
        for name,value in dict(RSP=SP-8,RCX=ACTOR,**saved).items():
            u.reg_write(getattr(x,'UC_X86_REG_'+name),value)
        u.emu_start(BASE+UPDATE,0,count=8000)
        stop=u.reg_read(x.UC_X86_REG_RIP)-BASE
        if stop==RETURN:
            assert u.reg_read(x.UC_X86_REG_RSP)==SP-8
            for name,value in saved.items():
                assert u.reg_read(getattr(x,'UC_X86_REG_'+name))==value
        return stop

    def idle(self):
        assert self.speed==[0,0] and self.get(MOTION+0x2c,4)==0

    def moving(self):
        sign=1 if self.face else -1
        assert self.speed==[sign*500,0] and self.get(MOTION+0x2c,4)==(-sign*800)&0xffffffff
        assert self.get(MOTION+0x38,4)==625 and self.get(SLOT)==self.get(SLOT+8)==0

    def close(self,event):
        self.put(ACTOR+0x129f8,3 if event==IMPACT else 0,4)
        self.stop(event)
        assert self.impacts==int(event==IMPACT)
        assert self.get(SLOT)==self.get(SLOT+8)==0
        self.idle()


def verify(t):
    total=0
    for form in (0,1):
        for face in (0,1):
            for prior in (face,1-face,4):
                for first in (face,1-face,2,3,4):
                    for wait in (0,1,4,9):
                        for event in (IMPACT,LEAVE):
                            t.cast(face,first,form=form,prior=prior)
                            if first!=face:
                                assert t.get(SLOT)==ACTOR and t.get(SLOT+8)==CTRL
                                t.idle()
                            else:
                                t.moving()
                            for tick in range(wait):
                                assert t.frame(4 if tick%2 else 1-face)==RETURN
                                if first!=face:
                                    t.idle()
                                else:
                                    t.moving()
                            t.form=1-form if prior==4 else form
                            assert t.frame(face)==RETURN
                            t.moving()
                            assert t.polls==(1 if first==face else wait+2)
                            before=len(t.writes),t.polls
                            for key in (face,4,face,1-face,face):
                                assert t.frame(key)==RETURN
                            assert before==(len(t.writes),t.polls)
                            if event==IMPACT:
                                assert t.frame(face,True)==COMPLETE
                            t.close(event)
                            assert not t.get(ACTOR+0x4218,1)
                            assert t.polls==before[1]
                            after=len(t.writes)
                            t.stop(LEAVE)
                            assert len(t.writes)==after
                            total+=1
    print('PASS',total,'pre-held and delayed forward, left/right, forms and form changes, stop and hit')
    for face in (0,1):
        for end in (IMPACT,LEAVE):
            t.cast(face,4)
            for key in (4,1-face,2,3,4):
                assert t.frame(key)==RETURN
                t.idle()
            n=t.polls
            if end==IMPACT:
                assert t.frame(face,True)==COMPLETE and not t.get(SLOT)
                assert t.polls==n
            t.close(end)
            # The state exit closes the window, even if the old callback runs.
            assert t.frame(face)==RETURN and t.polls==n
            t.idle()
        for phase in (1,2,3):
            t.cast(face,4)
            assert t.frame(face,phase=phase)==OTHER and t.polls==1
            t.idle()
            t.close(LEAVE)
        for first in (4,face):
            t.cast(face,first)
            assert t.frame(face)==RETURN
            t.moving()
            # Simulate a wall unconditionally wiping X movement.
            t.speed=[0,0]
            t.put(MOTION+0x2c,0,4)
            t.u.mem_write(ACTOR+0x4200,bytes(0x20))
            before=len(t.writes),t.polls
            assert t.frame(face)==RETURN
            t.idle()
            assert before==(len(t.writes),t.polls)
            t.close(IMPACT)
    print('PASS end-frame, later phases, release, wrong direction, wall and interruption')
    for args in ({'z':1},{'z':-1},{'job':2},{'local':0}):
        t.cast(key=4,**args)
        assert not t.get(SLOT) and not t.polls
        assert t.frame(1)==RETURN and not t.polls
        t.idle()
        t.close(LEAVE)
    for kind in ('state','job','actor','local','ctrl','null','motion','height','conflict'):
        t.cast(key=4)
        if kind=='state': t.put(ACTOR+0x41bc,0,4)
        if kind=='job': t.put(ACTOR+0x572c,1,4)
        if kind=='actor': t.put(SLOT,ACTOR+0x100)
        if kind=='local': t.local=False
        if kind=='ctrl': t.put(ACTOR+0x148,CTRL+0x100)
        if kind=='null': t.put(ACTOR+0x148,0)
        if kind=='motion': t.put(ACTOR+0x188,0)
        if kind=='height': t.z=1
        if kind=='conflict': t.put(ACTOR+0x4210,-1500,4)
        assert t.frame(1)==RETURN and t.polls==1
        t.idle()
        if kind=='actor':
            assert t.get(SLOT)==ACTOR+0x100
            t.put(SLOT,ACTOR)
        elif kind!='local':
            assert not t.get(SLOT)
        t.close(LEAVE)
    print('PASS local ownership, job, state, motion, controller identity, invalid actor and height')


def main(source, installed=None):
    original=source.read_bytes()
    parts=changes(original)
    assert set(parts)==set(WINDOWS)|{CODE}
    stale=bytearray(original)
    for pos in [PENDING, *WINDOWS, 0x4f8bbce, 0x4f50819]:
        stale[pos]^=1
        try:
            changes(stale)
        except ValueError:
            pass
        else:
            raise AssertionError('Stale baseline accepted '+hex(pos))
        stale[pos]^=1
    del stale
    # Reproduce C13. The otherwise valid update observes no second sample.
    old=Startup(original, {0xde11000:b''})
    old.cast(key=4)
    assert old.frame(1)==RETURN and old.polls==1
    old.idle()
    print('C13 reproduced: forward pressed on the next update leaves the actor still')
    if installed:
        raw=installed.read_bytes()
        for p,code in parts.items():
            assert raw[p:p+len(code)]==code,hex(p)
        verify(Startup(raw,{p:b'' for p in parts}))
    else:
        verify(Startup(original,parts))


if __name__=='__main__':
    parser=ArgumentParser()
    parser.add_argument('source',type=Path)
    parser.add_argument('installed',type=Path,nargs='?')
    main(**vars(parser.parse_args()))
