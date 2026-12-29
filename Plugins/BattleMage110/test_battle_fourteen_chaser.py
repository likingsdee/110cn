"""C13 / C14 fixed-image offline replay of timeouts, shot authorization and new hits.

Skill slots, links, scene, time and ordinary UI acceptance use fixtures. The
native code for selecting, committing and evaluating timers runs separately
from the input replay. No live process or gameplay file is modified.
"""
from hashlib import sha256
from pathlib import Path
import argparse

from unittest.mock import patch

import test_battle_thirteen_target as target
import test_battle_thirteen_timer as timer
from battle_fourteen_chaser import CODE, PENDING, WINDOWS, changes
from test_chaser_eight import (BASE, ACTOR, CLOCK, ENEMY, FINISH, LAUNCH,
                               MASK, SUPER, TABLE, TARGET, UNTIL, reg)
from test_chaser_eight_one import CACHE, RSP, RCX, RDX, RAX

IMAGE = 'ca7b5bf40621732c25942655229f94009da0f6164f8e42fb03a0ba3419992566'
SLOTS = {39: 0x220000, 123: 0x224000}
DURATION = {39: 500, 123: 8000}
RETURN = 0x4f50000


PAIR = '8996535c323e12d2efb6298b69a9d703efc2c2ee0b7f2ed0c51223b0b628cfea'


def verify_pair(pvf, root):
    from battle_ten import restore
    from battle_eleven import decoded, path, get

    data = pvf.read_bytes()
    assert sha256(data).hexdigest() == PAIR
    env = restore.pvf.Client100Envelope((root/'input/sk.dat').read_bytes(),
                                        root/'server/Server/Data/Client110Profile.json')
    a = restore.pvf.Archive(data, env)
    index = decoded(a, 3342851)
    names = dict(zip(index[::2], index[1::2]))
    for k,rid in ((39,3551041), (123,3551125), (320,3551032)):
        assert path(a,rid) == 'skill/'+names[k].lower()
        skill = decoded(a,rid)
        cooldown = get(skill, '[cool time]', 2)
        if k == 320:
            assert not cooldown
        else:
            assert cooldown[0] == [DURATION[k]]*2
        tags = [v for v in skill if type(v) is str and
                any(p in v.lower() for p in ('cool','group','link'))]
        assert all(v in ('[cool time]', '[tool Cool Time]') for v in tags)
    print('PASS C13 PvE 39=500ms 123=8000ms 320=no [cool time]')


class Selection(target.Selection):
    """Let the existing 395 regression runner see the additional code page."""

    def __init__(self, image):
        super().__init__(image)
        if len(image) >= CODE+4096:
            self.cpu.mem_map(BASE+CODE, 4096)
            self.cpu.mem_write(BASE+CODE, bytes(image[CODE:CODE+4096]))
            self.copy += ((CODE, CODE+4096),)


class Cooldown(Selection):
    def __init__(self, image):
        super().__init__(image)
        extra = ((0x4858130, 0x48582f7), (0x45663a0, 0x45663cf),
                 (0x4a321c0, 0x4a32350), (0x4a25910, 0x4a25998),
                 (0x4a2c290, 0x4a2c2cb), (0x4a1c790, 0x4a1c817),
                 (0x4a33980, 0x4a33d10), (0xde14000, 0xde15000))
        self.cpu.mem_map(BASE+0xde14000, 4096)
        self.cpu.mem_map(BASE+0xb498000, 4096)
        for a,b in extra:
            self.cpu.mem_write(BASE+a, bytes(image[a:b]))
        self.copy += extra

    def reset(self, linked=False):
        super().reset(2, hit=True)
        self.frame = self.cpu.context_save()
        self.cpu.mem_write(BASE+PENDING,bytes(32))
        self.lookup = SLOTS.copy()
        for k,obj in SLOTS.items():
            self.cpu.mem_write(obj, bytes(0x2000))
            slot = ACTOR+0x8e48+k*24
            self.put(slot+8, TABLE+0x3000)
            self.put(slot+16, obj+16)
            self.put(obj+0xa8, k, 4)
            self.put(obj+0x2ac, 1, 4)
            assert self.skill(k) == obj
        if linked:
            # Deliberately give 123 an outgoing link to 39 to prove the
            # fixture can discriminate a real propagation from an empty hit.
            self.put(SLOTS[123]+0xf30, 0x22a000)
            self.put(SLOTS[123]+0xf38, 0x22a004)
            self.put(0x22a000, 39, 4)

    def step(self, cpu, address, size, unused):
        p = address-BASE
        if p == 0x1ec0 and (BASE+CODE <= self.get(cpu.reg_read(RSP)) < BASE+CODE+4096
                           or self.get(cpu.reg_read(RSP)) == BASE+0x4f805bf):
            assert cpu.reg_read(RSP) % 16 == 8
            assert cpu.reg_read(RCX) == ACTOR and cpu.reg_read(reg.UC_X86_REG_R8) & 255 == 1
            self.reply(self.lookup[cpu.reg_read(RDX)])
        elif p in (CLOCK, 0x4a1c820):
            self.reply(self.now)
        elif p in (0x4a34ec0, 0x4a52cf0, 0xc88e10, 0x4eedfa0, 0x5a14ae0):
            self.reply(0)
        else:
            super().step(cpu, address, size, unused)
            if p == LAUNCH:
                self.count -= self.fired[-1][1]
                assert self.count >= 0
                self.put(CACHE, self.count, 4)

    def native(self, pc, c, d, ms=0):
        before = self.cpu.context_save()
        sp = 0x2f0000-8
        self.put(TABLE+0x1ec0, BASE+0x4858130)
        self.put(sp, BASE+RETURN)
        for i,v in enumerate((ms, 0, 0)):
            self.put(sp+40+i*8, v)
        for r,v in ((RCX,c), (RDX,d), (RSP,sp), (reg.UC_X86_REG_R8,1),
                    (reg.UC_X86_REG_XMM3, 0x3f800000)):
            self.cpu.reg_write(r,v)
        self.run(pc, RETURN)
        value = self.cpu.reg_read(RAX)
        self.cpu.context_restore(before)
        self.put(TABLE+0x1ec0, BASE+0x1ec0)
        return value

    def skill(self, k):
        return self.native(0x4858130, ACTOR, k)

    def blocked(self, k):
        return self.native(0x4a2c290, self.skill(k), 0) & 255

    def refresh(self):
        self.cpu.context_restore(self.frame)
        self.ui.clear()
        self.run(0x4f80596, 0x4f80637)
        assert self.cpu.reg_read(RSP) == self.frame.reg_read(RSP)

    def fire(self, key):
        self.cpu.context_restore(self.frame)
        self.key = key
        self.commits.clear()
        before = len(self.fired)
        k = 39 if key == 320 else key
        self.approve = not self.blocked(k)
        if k == 123:
            self.run(SUPER, FINISH, 0x4f81961)
        else:
            self.refresh()
            assert self.ui[-1][0] == 39
            self.approve = bool(self.ui[-1][1]) and not self.blocked(k)
            self.cpu.context_restore(self.frame)
            self.run(0x4f80745, 0x4f80881)
        if self.commits:
            assert len(self.fired) == before+1 and self.auth[-1] == k
            assert self.get(TARGET) == 0 and self.get(UNTIL,4) == MASK
            self.native(0x4a33980, self.skill(k), ACTOR, DURATION[k])
            assert self.blocked(k)
            return True
        assert len(self.fired) == before
        return False

    def hit(self):
        self.cpu.context_restore(self.frame)
        self.commits.clear()
        self.approve = True
        self.run(0x4f71688, 0x4f71b0d)
        assert self.get(TARGET) == ENEMY and self.get(UNTIL,4) == self.now + 1500


def run(image, fixed=False):
    t = Cooldown(image)
    for key in (39, 320):
        for linked in (False, True):
            t.reset(linked)
            assert t.fire(123) and t.count == 0
            assert t.blocked(39) == linked
            assert not t.fire(key)
            t.now += 600
            t.hit()
            assert t.count == 1 and t.blocked(123)
            locked = linked and not fixed
            assert t.blocked(39) == locked
            assert t.fire(key) == (not locked)
            if not locked:
                t.now += 499
                t.hit()
                assert t.blocked(39) and not t.fire(key)
                t.now += 1
                assert t.fire(key) and t.blocked(123)
            t.now = 9000
            assert not t.blocked(123) and not t.blocked(39)
        t.reset()
        t.hit()
        t.add()
        assert t.fire(key)
        assert not t.fire(123) and not t.blocked(123)
        t.now += 600
        t.hit()
        assert t.fire(123)
        # A newly posted orb without a fresh hit cannot use a spent window.
        t.now += 600
        t.count = 1
        t.put(CACHE, 1, 4)
        assert not t.fire(key) and not t.blocked(39)
        t.hit()
        t.now += 1500
        assert not t.fire(key) and not t.blocked(39)
        t.hit()
        t.valid = False
        assert not t.fire(key)
        t.valid = True
        count = t.count
        t.count = 0
        t.put(CACHE, 0, 4)
        assert not t.fire(key) and not t.blocked(39)
        t.count = count
        t.put(CACHE, count, 4)
        assert t.fire(key) and t.blocked(123)
    print('PASS', 'C14' if fixed else 'C13', 'timer isolation and injected relation control')


def snapshot(t,k):
    p = SLOTS[k]
    return tuple(t.get(p+off,4) for off in (0x1a70,0x1a74,0x1a88,0x1b58,0x1be4,0x1be8))


def verify(image):
    assert __debug__ and len(image) >= CODE+4096
    run(image, True)
    t = Cooldown(image)
    for key in (39,320):
        t.reset(True)
        assert t.fire(key)
        t.now += 100
        t.hit()
        first = snapshot(t,39)
        assert t.fire(123)
        second = snapshot(t,123)
        assert t.blocked(39) and t.blocked(123)
        t.now += 399
        t.hit()
        assert not t.fire(key) and t.blocked(39)
        assert snapshot(t,39) == first and snapshot(t,123) == second
        t.now += 1
        assert t.fire(key) and snapshot(t,123) == second
        assert t.blocked(39) and t.blocked(123)
        t.now += 500
        assert not t.blocked(39) and t.blocked(123)
        assert not t.fire(123)
        assert not t.get(BASE+PENDING) & 1
    for case in ('credit', 'pause', 'missing', 'other', 'duration', 'deadline',
                 'short', 'sentinel', 'boundary', 'skew', 'expired'):
        t.reset(True)
        t.native(0x4a33980, t.skill(39), ACTOR, 500)
        if case == 'credit':
            t.put(SLOTS[39]+0x1a88,80,4)
        if case == 'pause':
            t.put(SLOTS[39]+0x1b58,875,4)
        if case == 'sentinel':
            t.put(SLOTS[39]+0x1a70,-1,4)
        if case == 'expired':
            t.now += 750
            t.hit()
        original = snapshot(t,39)
        assert t.fire(123)
        if case == 'missing':
            t.lookup[123] = 0
        if case == 'other':
            t.lookup[39] = 0x232000
        if case == 'duration':
            t.put(SLOTS[39]+0x1a70,7000,4)
        if case in ('deadline','boundary','skew'):
            delay = {'deadline':17,'boundary':16,'skew':-16}[case]
            t.put(SLOTS[39]+0x1a74,snapshot(t,123)[1]+delay,4)
        if case == 'short':
            t.put(SLOTS[39]+0x1a70,500,4)
        changed, super_before = snapshot(t,39),snapshot(t,123)
        t.refresh()
        restored = case in ('credit','pause','boundary','skew','expired')
        assert snapshot(t,39) == (original if restored else changed), case
        assert snapshot(t,123) == super_before and not t.get(BASE+PENDING)
        # A later change to a timer must not be undone by an old snapshot.
        t.put(SLOTS[39]+0x1a70,8000,4)
        t.put(SLOTS[39]+0x1a74,super_before[1],4)
        t.refresh()
        assert snapshot(t,39)[:2] == super_before[:2]
    print('PASS C14 normal 499/500 ms, credit, pause, stale identity, independent timers')
    with patch.object(target,'Selection',Selection):
        target.verify(image)
    timer.verify(bytes(image))


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('image', type=Path)
    image = parser.parse_args().image
    original = image.read_bytes()
    assert __debug__ and sha256(original).hexdigest() == IMAGE
    run(original)
    parts = changes(original)
    candidate = bytearray(original)
    for offset in (*WINDOWS, PENDING, 0x4f818ba, 0x4a321c0):
        candidate[offset] ^= 1
        try:
            changes(candidate)
        except ValueError:
            pass
        else:
            raise AssertionError('unexpected source accepted at '+hex(offset))
        candidate[offset] ^= 1
    candidate.extend(bytes(CODE+4096-len(candidate)))
    for offset,data in parts.items():
        candidate[offset:offset+len(data)] = data
    verify(candidate)
    verify_pair(image.with_name('Script.pvf'), Path(__file__).resolve().parents[3])
