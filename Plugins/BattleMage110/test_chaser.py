"""在独立 Python 进程加载本地构建的规则库。无需游戏或账号。"""
import ctypes as c
from pathlib import Path
import sys
import unittest

U, T = c.c_uint32, c.c_uint64
HIT, GENERATE, CAST, LOST = range(1, 5)
OK, INVALID, OLD, UNAVAILABLE, COOLDOWN, NO_TARGET, EMPTY, FULL, UNSUPPORTED = range(9)
PVE, LEARNED, CAN_CAST, ARMONIA, TARGETABLE, ALREADY = 1, 2, 4, 8, 16, 32


class Orb(c.Structure):
    _fields_ = [('id', T), ('owner', T), ('expires', T)]


class View(c.Structure):
    _fields_ = [(key, T) for key in (
        'owner', 'epoch', 'revision', 'now', 'target', 'until', 'strongest',
        'launch', 'super', 'press')] + [
            ('flags', U), ('count', U), ('orbs', c.POINTER(Orb))]


class Input(c.Structure):
    _fields_ = [('owner', T), ('epoch', T), ('revision', T), ('target', T),
                ('kind', U), ('skill', U)]


class Plan(c.Structure):
    _fields_ = [(key, T) for key in ('owner', 'epoch', 'revision', 'target', 'until', 'ready')] + [
        ('ids', T * 9), ('effect', U), ('spent', U), ('created', U), ('added', U), ('bonus', U)]


class Replay(unittest.TestCase):
    def setUp(self):
        self.v = View(7, 1, 0, 1000, flags=PVE | LEARNED | CAN_CAST | TARGETABLE)
        self.items = []
        self.next_id = 100

    def event(self, kind, skill=0, target=0):
        return Input(self.v.owner, self.v.epoch, self.v.revision, target, kind, skill)

    def compute(self, event, expected=OK, version=1):
        v = self.v
        v.count = len(self.items)
        snapshot = (Orb * v.count)(*self.items)
        v.orbs = snapshot
        original = bytes(v), bytes(snapshot), bytes(event)
        p = Plan()
        c.memset(c.byref(p), 0xff, c.sizeof(p))
        self.assertEqual(plan(version, v, event, p), expected)
        self.assertEqual(original, (bytes(v), bytes(snapshot), bytes(event)))
        if expected != OK:
            self.assertEqual(bytes(p), bytes(c.sizeof(p)))
        return p

    def step(self, event, expected=OK):
        """最小回放宿主。只在获准时应用一次，变更场景或时钟前结束本次调用。"""
        p = self.compute(event, expected)
        if expected != OK:
            return p
        v = self.v
        self.assertEqual((p.owner, p.epoch, p.revision), (v.owner, v.epoch, v.revision))
        ids = set(p.ids[:p.spent])
        keep = [o for o in self.items
                if not (o.owner == v.owner and o.expires > v.now and o.id in ids)]
        self.assertEqual(len(self.items) - len(keep), p.spent)
        self.items = keep
        if p.created:
            self.assertEqual(p.created, 1)
            self.next_id += 1
            self.items.append(Orb(self.next_id, v.owner, v.now + 30000))
        if event.kind in (HIT, LOST):
            v.target, v.until = p.target, p.until
        if event.kind == CAST:
            setattr(v, {1: 'launch', 2: 'super', 3: 'press'}[p.effect], p.ready)
            v.target = v.until = 0
        v.revision += 1
        return p

    def test_hit_launch_reuse_and_cooldown(self):
        self.step(self.event(CAST, 39), NO_TARGET)
        self.step(self.event(HIT, 13, 77))
        self.assertEqual((self.v.target, self.v.until), (77, 2500))
        cast = self.event(CAST, 39)
        self.assertEqual(self.step(cast).target, 77)
        self.assertEqual((self.v.launch, self.items), (1500, []))
        self.step(cast, OLD)
        self.step(self.event(HIT, 0, 88))
        self.v.now = 1499
        self.step(self.event(CAST, 320), COOLDOWN)
        self.v.now = 1500
        self.assertEqual(self.step(self.event(CAST, 320)).target, 88)
        self.assertEqual(self.v.launch, 2000)

    def test_generation_and_expiration(self):
        self.step(self.event(GENERATE, 40))
        self.v.flags |= ALREADY
        self.step(self.event(HIT, 65, 81))
        self.step(self.event(GENERATE, 320), UNAVAILABLE)
        self.assertEqual(len(self.items), 1)
        self.v.now = 2500
        self.step(self.event(CAST, 39), NO_TARGET)
        self.v.now = 31000
        self.step(self.event(HIT, 13, 81))
        self.step(self.event(CAST, 39), EMPTY)
        self.v.flags &= ~ALREADY
        self.step(self.event(GENERATE, 320))
        self.assertEqual(self.step(self.event(CAST, 39)).ids[0], 102)

    def test_super_every_count_and_teammate_isolation(self):
        for count in range(10):
            with self.subTest(count=count):
                self.items = [Orb(5, 8, 40000), Orb(40, 7, 900)]
                self.items.extend(Orb(i, 7, 40000) for i in range(count, 0, -1))
                self.v.super = 0
                self.v.target, self.v.until = 81, 1500
                p = self.step(self.event(CAST, 123))
                self.assertEqual((p.effect, p.spent, p.added, p.bonus, p.ready),
                                 (2, count, max(2-count, 0), max(count-2, 0), 9000))
                self.assertEqual(list(p.ids[:count]), list(range(1, count+1)))
                self.assertEqual([(x.id, x.owner) for x in self.items], [(5, 8), (40, 7)])
                self.step(self.event(CAST, 123), COOLDOWN)

    def test_press_empty_and_nonempty(self):
        first = self.step(self.event(CAST, 10))
        self.assertEqual((first.added, first.spent, first.target, first.ready), (1, 0, 0, 18000))
        self.step(self.event(GENERATE, 40))
        self.step(self.event(CAST, 10), COOLDOWN)
        self.v.now = 18000
        self.step(self.event(GENERATE, 40))
        second = self.step(self.event(CAST, 10))
        self.assertEqual((second.spent, second.added, self.items), (2, 0, []))

    def test_nearest_expiry_full_capacity(self):
        self.items = [Orb(i, 7, 8000-i) for i in range(1, 10)]
        self.step(self.event(GENERATE, 40), FULL)
        self.assertEqual(self.step(self.event(HIT, 13, 70)).created, 0)
        self.assertEqual(self.step(self.event(CAST, 39)).ids[0], 9)

    def test_multiple_targets_and_mixed_events(self):
        self.step(self.event(HIT, 65, 81))
        self.step(self.event(HIT, 13, 82))
        self.step(self.event(GENERATE, 40))
        self.step(self.event(LOST, target=81), NO_TARGET)
        shot = self.step(self.event(CAST, 39))
        self.assertEqual((shot.target, shot.spent), (82, 1))
        self.step(self.event(CAST, 123), NO_TARGET)
        self.step(self.event(HIT, 13, 83))
        fusion = self.step(self.event(CAST, 123))
        self.assertEqual((fusion.spent, fusion.target, fusion.bonus), (3, 83, 1))
        self.assertEqual(self.items, [])

    def test_invalid_target_and_passive(self):
        self.step(self.event(HIT, 13, 70))
        self.step(self.event(LOST, target=71), NO_TARGET)
        self.step(self.event(LOST, target=70))
        self.v.strongest = 99
        self.step(self.event(CAST, 123), NO_TARGET)
        self.v.flags |= ARMONIA
        self.step(self.event(CAST, 39), NO_TARGET)
        self.assertEqual(self.step(self.event(CAST, 123)).target, 99)

    def test_consumers_and_awakenings_do_not_loop(self):
        for skill in (10, 39, 123, 320, 396, 305, 398, 406):
            self.v.target, self.v.until = 90, 1300
            self.step(self.event(HIT, skill, 90))
            self.assertEqual((self.v.target, self.items), (0, []))
            self.step(self.event(CAST, 39), NO_TARGET)

    def test_rejection_and_cancel(self):
        self.step(self.event(HIT, 13, 41))
        for flag in (PVE, LEARNED, CAN_CAST, TARGETABLE):
            self.v.flags &= ~flag
            self.step(self.event(CAST, 39), NO_TARGET if flag == TARGETABLE else UNAVAILABLE)
            self.v.flags |= flag
        self.step(self.event(CAST, 112), UNSUPPORTED)
        cast = self.event(CAST, 123)
        self.compute(cast)  # 宿主取消，不提交
        self.assertEqual((len(self.items), self.v.super), (1, 0))
        self.v.epoch += 1
        self.step(cast, OLD)
        cast = self.event(CAST, 123)
        cast.owner = 8
        self.step(cast, OLD)

    def test_invalid_snapshot(self):
        e = self.event(HIT, 13, 81)
        self.compute(e, INVALID, version=2)
        self.items = [Orb(9, 7, 10000), Orb(9, 7, 20000)]
        self.compute(e, INVALID)
        self.items = [Orb(i, 7, 10000) for i in range(1, 11)]
        self.compute(e, INVALID)
        self.items = []
        self.v.now = 2**64 - 2
        self.compute(e, INVALID)


if __name__ == '__main__':
    lib = c.CDLL(str(Path(sys.argv.pop(1)).resolve(strict=True)))
    plan = lib.bm110_plan
    plan.argtypes = (U, c.POINTER(View), c.POINTER(Input), c.POINTER(Plan))
    plan.restype = c.c_int
    unittest.main()
