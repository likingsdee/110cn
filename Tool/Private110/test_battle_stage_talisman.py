"""Offline 112 tests. No client process, network or player data is used.

Reuse native state-57 movement and the 110 timer readers/writer. Substitute
the equipment-adjusted level result, scene clock and skill object as fixtures.
"""
from argparse import ArgumentParser
import json
from pathlib import Path
import re
from struct import pack, unpack

from battle_stage_talisman import (DRAGON, UNIQUE, SKILL, EQU, STK, STATE, END, FIELD, DATA, changes, PREFIX,
                                   build, decode, options, projected)
from battle_eleven import path
from battle_ten import restore, TOKEN, tokens
from test_battle_fourteen_dash import Startup
from test_battle_thirteen_dash import BASE, ACTOR, CTRL, TABLE, STUB, SP, IMPACT, LEAVE, x

OBJ = 0x130000
READ, WRITE, CURRENT, CLOCK = 0x4a1c790, 0x4a32190, 0x4a1c820, 0x5a14830
VALUE = 0x4a221c0


def bits(value):
    return unpack('<I', pack('<f', value))[0]


class Charges(Startup):
    def __init__(self, image, edits):
        super().__init__(image, {i: b'' for i in (0xde11000, 0xde16000, READ, WRITE,
                                                  VALUE, CLOCK, 0x4a2c290)} | edits)
        self.put(TABLE+0x1ec0, STUB+0x1ec0)
        self.reset()

    def reset(self):
        self.u.mem_write(BASE+STATE, bytes(64))
        self.u.mem_write(OBJ, bytes(0x2000))
        self.put(OBJ+0xa8, 112, 4)
        self.put(OBJ+0x1b00, 3, 4)
        self.put(OBJ+0x1a8c, 517, 4)
        self.put(ACTOR+0x5720, 3, 4)
        self.put(ACTOR+0xff0d, 0, 1)
        self.obj, self.count, self.now = OBJ, 2, 100000
        self.credits = []

    def step(self, u, address, size, unused):
        p = address-BASE
        lookup = address == STUB+0x1ec0
        if p == WRITE:
            assert u.reg_read(x.UC_X86_REG_RCX) == OBJ
            assert not u.reg_read(x.UC_X86_REG_R8D)
            self.credits.append(u.reg_read(x.UC_X86_REG_EDX))
        if not lookup and p not in (CLOCK, VALUE):
            return super().step(u, address, size, unused)
        sp = u.reg_read(x.UC_X86_REG_RSP)
        rcx, edx, r8 = [u.reg_read(k) for k in (x.UC_X86_REG_RCX, x.UC_X86_REG_EDX,
                                              x.UC_X86_REG_R8)]
        assert sp % 16 == 8
        if lookup:
            assert (rcx, edx, r8) == (ACTOR, 112, 1)
            result = self.obj
        elif p == CLOCK:
            result = self.now & 0xffffffff
        else:
            assert (rcx, edx, r8) == (OBJ, 2, ACTOR)
            u.reg_write(x.UC_X86_REG_XMM0, bits(self.count))
            result = 0
        u.mem_write(sp+8, b'X'*32)
        for k in ('RCX', 'RDX', 'R8', 'R9', 'R10', 'R11'):
            u.reg_write(getattr(x, 'UC_X86_REG_'+k), 0)
        u.reg_write(x.UC_X86_REG_RAX, result)
        u.reg_write(x.UC_X86_REG_RIP, self.get(sp))
        u.reg_write(x.UC_X86_REG_RSP, sp+8)

    def timer(self, start, ms=50000, rate=1):
        for off, value in ((0x1a70, ms), (0x1a74, start+ms), (0x1a88, 0),
                           (0x1be4, start), (0x1be8, start), (0x1bec, bits(rate))):
            self.put(OBJ+off, value, 4)

    def remaining(self, now):
        self.now = now
        u = self.u
        for reg, value in ((x.UC_X86_REG_RCX, OBJ), (x.UC_X86_REG_EDX, 0),
                           (x.UC_X86_REG_RSP, SP-8)):
            u.reg_write(reg, value)
        self.put(SP-8, STUB+0x308)
        u.emu_start(BASE+READ, STUB+0x308, count=400)
        assert u.reg_read(x.UC_X86_REG_RIP) == STUB+0x308
        return unpack('<i', pack('<I', u.reg_read(x.UC_X86_REG_EAX)))[0]

    def release(self, start, ms, rate=1, form=0, event=IMPACT, lag=240):
        self.cast(form=form, key=1 if form else 4)
        self.timer(start, ms, rate)
        self.now = start+lag
        self.close(event)
        self.stop(LEAVE)
        assert self.get(OBJ+0x1a8c, 4) == 517 and self.get(OBJ+0x1a70, 4) == ms
        assert not self.get(BASE+STATE)


def check_charges(t):
    for duration, rate in [(50000, 1), (45000, 1), (40000, 1.25), (28000, 2)]:
        step = int(duration/2/rate)
        for form in (0, 1):
            for end in (IMPACT, LEAVE):
                for delay in (800, 3200, step-400):
                    start = 100000
                    t.reset()
                    t.release(start, duration, rate, form, end)
                    assert t.credits == [duration]
                    assert t.remaining(start+delay) <= 0
                    t.release(start+delay, duration, rate, 1-form, end)
                    assert t.credits == [duration, duration//2+int(delay*rate)], t.credits
                    assert t.remaining(start+step-1) > 0
                    assert t.remaining(start+step) == 0
                    t.release(start+step, duration, rate, form, end)
                    assert t.credits[-1] == duration//2 and len(t.credits) == 3
                    assert t.remaining(start+2*step-1) > 0
                    assert t.remaining(start+2*step) == 0
                    t.release(start+3*step+1000, duration, rate, form, end)
                    assert t.credits[-1] == duration and len(t.credits) == 4
    print('PASS 48 sequences, 192 simulated casts. Two charges, 25s/22.5s, '
          'one sequential refill per interval, idle refill, cancel, normal/form and clock rates')
    guards = ('missing', 'id', 'catalogue', 'none', 'wrong', 'job', 'class', 'mode',
              'remote', 'air', 'old', 'paused', 'paused-rate', 'credit', 'other', 'special')
    for case in guards:
        t.reset()
        if case == 'class':
            t.put(ACTOR+0x5720, 2, 4)
        if case == 'mode':
            t.put(ACTOR+0xff0d, 1, 1)
        t.cast(job=2 if case == 'job' else 3, local=int(case != 'remote'),
               z=int(case == 'air'))
        t.timer(t.now, -1 if case == 'special' else 50000)
        t.now += 6500 if case == 'old' else 200
        if case == 'missing':
            t.obj = 0
        if case == 'id':
            t.put(OBJ+0xa8, 66, 4)
        if case == 'catalogue':
            t.put(OBJ+0x1b00, 4, 4)
        if case == 'none':
            t.count = 0
        if case == 'wrong':
            t.count = 1
        if case == 'paused':
            t.put(OBJ+0x1b58, t.now, 4)
        if case == 'paused-rate':
            t.put(OBJ+0x1bec, 0, 4)
        if case == 'other':
            t.put(BASE+STATE+8, CTRL+0x100)
        if case == 'credit':
            t.put(OBJ+0x1a88, 250, 4)
        original = bytes(t.u.mem_read(OBJ, 0x2000))
        t.close(IMPACT)
        t.stop(LEAVE)
        assert not t.credits and bytes(t.u.mem_read(OBJ, 0x2000)) == original, case
    t.reset()
    t.release(100000, 50000)
    t.release(100000, 50000)  # duplicate timer callback
    assert t.credits == [50000]
    t.count = 0
    t.release(101000, 50000)
    assert t.remaining(101800) == 49200
    t.count = 2
    t.release(151000, 50000)
    assert t.credits == [50000, 50000]
    print('PASS 16 refusal paths, no stone, duplicate, removal, re-equip, secondary timer unchanged')


def handoff(image, edits):
    """Carry credit back into the native skill initialization for a second use."""
    import test_battle_fourteen_chaser as clocks
    base, actor = clocks.TABLE, clocks.ACTOR
    native, controller = clocks.Cooldown(image), Charges(image, edits)
    native.reset()
    skill = 0x24c000
    native.cpu.mem_write(skill, bytes(0x2000))
    slot = actor+0x8e48+112*24
    native.put(slot+8, base+0x3000)
    native.put(slot+16, skill+16)
    for off, value in ((0xa8, 112), (0x1b00, 3), (0x2ac, 1), (0x1bec, bits(1))):
        native.put(skill+off, value, 4)
    native.put(actor+0x5720, 3, 4)
    native.put(actor+0x572c, 3, 4)
    assert native.skill(112) == skill
    for start, deadline in ((100000, 100000), (105000, 125000), (125000, 150000)):
        native.now = start
        assert not native.blocked(112)
        native.native(0x4a33980, skill, actor, 50000)
        assert native.blocked(112) and native.get(skill+0x1a88, 4) == 0
        controller.cast()
        for off in (0x1a70, 0x1a74, 0x1a88, 0x1b58, 0x1be4, 0x1be8, 0x1bec):
            controller.put(OBJ+off, native.get(skill+off, 4), 4)
        controller.now = start+240
        controller.close(IMPACT)
        native.put(skill+0x1a88, controller.get(OBJ+0x1a88, 4), 4)
        if deadline > start:
            native.now = deadline-1
            assert native.blocked(112)
        native.now = deadline
        assert not native.blocked(112)
    print('PASS native timer boundaries at 0, 5, 25, 50 s. Previous credit cleared on each new timer')


def verify(image, installed=None):
    edits = changes(image)
    if installed is not None:
        for i, b in edits.items():
            if i == FIELD:
                # The combined installer may reserve the adjacent Chaser
                # identities after our 64 bytes within the same data page.
                assert DATA + unpack('<I', installed[i:i+4])[0] in (END, 0xca55870)
                assert not any(installed[STATE:END])
                continue
            assert installed[i:i+len(b)] == b, hex(i)
        image = installed
        edits = {}
    check_charges(Charges(image, edits))
    handoff(image, edits)


def check_pvf(a, lab, installed=None):
    updates = build(a, lab, None)
    directory = lab/'BattleMage-Stage/talisman'
    entries = {s['path'] for s in json.loads((directory/'late-files.json').read_bytes())}
    added = json.loads((directory/'late-new.json').read_bytes())
    old = {path(a, i): i for i in range(3048259, 3049820)}
    assert all(k.startswith(PREFIX) for k in old)
    assert len(entries) == 1609 and len(old) == 1561 and len(added) == 48
    assert entries - old.keys() == {r['path'] for r in added}
    assert all(not r['truncated'] and re.search(
        r'\[usable job\]\s*`\[archer\]`\s*\[/usable job\]', r['text']) for r in added)
    late = {r['path']: r['text'] for r in json.loads((directory/'late.json').read_bytes())}
    found, different = set(), set()
    for name, index in old.items():
        record = decode(a, tokens(a, index))
        if ('[mage]' in record and '[useable growtype]' in record
                and record[record.index('[useable growtype]')+1] == 3):
            found.add(name)
            if options(record) != projected(late[name]):
                different.add(int(Path(name).stem))
            if installed is not None and name not in updates:
                assert installed.raw(index) == a.raw(index)
    assert found == late.keys() and len(found) == 24 and different == UNIQUE.keys()
    print('PASS 1561 vs 1609 registered paths. All 48 additions are Archer. '
          'Battle Mage: 24 matched, 22 unchanged option groups, 2 stock variants')
    for item, (i, _) in DRAGON.items():
        raw = updates.get('equipment/character/common/talisman/'+str(item)+'.equ', a.raw(i))
        if installed is not None:
            assert installed.raw(i) == raw
        effects = options(decode(a, list(TOKEN.iter_unpack(raw))))
        if item not in UNIQUE:
            assert raw == a.raw(i)
            continue
        base, extra = effects
        assert [r[4:] for r in base] == [(2, '+', 2), (4, '%', -42.5), (5, '%', -42.5)]
        assert extra[0][3:] == ('[cooltime]', 0, '%', -10)
        assert [r[4:] for r in extra[1:]] == [(i, '%', UNIQUE[item]) for i in (4, 5)]
    if installed is not None:
        assert installed.raw(SKILL) == a.raw(SKILL)
        assert installed.raw(EQU) == updates['string/equipment.chn.str']
        assert installed.raw(STK) == updates['string/stackable.chn.str']
    print('PASS 4 talisman IDs, 2 unique options, 2 rare unaffected, 70 unmodified skill levels')


if __name__ == '__main__':
    args = ArgumentParser()
    args.add_argument('source', type=Path)
    args.add_argument('candidate', type=Path, nargs='?')
    args.add_argument('--pvf', action='store_true')
    opts = args.parse_args()
    source = opts.source
    lab = source.parents[1]
    candidate = opts.candidate
    verify((source/'DNF.exe').read_bytes(), (candidate/'DNF.exe').read_bytes() if candidate else None)
    if opts.pvf:
        env = restore.pvf.Client100Envelope((lab.parent/'input/sk.dat').read_bytes(),
                                            Path('Server/Data/Client110Profile.json'))
        check_pvf(restore.pvf.Archive((source/'Script.pvf').read_bytes(), env), lab,
                  restore.pvf.Archive((candidate/'Script.pvf').read_bytes(), env) if candidate else None)
