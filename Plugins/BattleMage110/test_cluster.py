"""Offline 321/397 timing cases. No game, scene, object manager or network is run."""
import unicorn as uc

from precencia_lab import ACTOR, BASE, CLUSTER, EFFECT, PARAM, SLOT, require
from test_precencia_input import InputTrial

STATE = ACTOR + 0x41BC
PHASE = CLUSTER + 0x258
MARKERS = CLUSTER + 0x2B0
ANIM, OVERRIDE, OWNER = 0x12A000, 0x12B000, 0x12C000
MAIN, CHILD, BIG = 26788, 26789, 109069535


class ClusterTrial(InputTrial):
    ranges = InputTrial.ranges + (
        (0x23CCD10, 0x23CCDFD), (0x406AAD0, 0x406AB65), (0x406B1B0, 0x406B219),
        (0x471F830, 0x471F84C), (0x4C6760, 0x4C6768), (0x56C95D0, 0x56C95E4),
        (0x23CBFA0, 0x23CBFE5), (0x23CC147, 0x23CC148),
        (0x23CBEE0, 0x23CBF3D), (0x4013290, 0x40132A4), (0x4013650, 0x4013662),
        (0x23CBA94, 0x23CBB01), (0x23CBB57, 0x23CBD1B),
        (0x23CB2CC, 0x23CB3F0), (0x23CB455, 0x23CB5FE),
    )
    entries = InputTrial.entries + (0x23CCD10, 0x23CBFA0, 0x23CBEE0)

    def __init__(self, image, override=False):
        super().__init__(image)
        self.cpu.mem_map(BASE + 0x8619000, 4096, uc.UC_PROT_READ)
        self.cpu.mem_write(BASE + 0x8619580, image.get_data(0x8619580, 4))
        self.put(STATE, 140, 4)
        self.put(ACTOR + 0x248, OVERRIDE if override else 0)
        self.motion_ref = OVERRIDE + 0x80 if override else ACTOR + 0x188
        self.put(self.motion_ref, ANIM)
        self.put(self.motion_ref + 8, OWNER)
        self.put(OWNER + 8, 3, 4)
        self.submissions = []
        self.large = False
        self.children = 3  # Fixture count, not a hit count or a skill value.
        self.child_keys = []

    def step(self, cpu, address, size, context):
        pc = address - BASE
        if pc in self.stops:
            return super().step(cpu, address, size, context)
        if pc == 0x23CBB5F:
            require(self.read("EDX") == 14, "Wrong variant key")
            self.set(EAX=int(self.large))
        elif pc in (0x23CBB73, 0x23CBB87, 0x23CBBB2, 0x23CBBC6, 0x23CBBDB, 0x23CBC03,
                    0x23CBCD2, 0x23CB35A, 0x23CB4DE, 0x23CB4FE, 0x23CB51C, 0x23CB53F, 0x23CB578):
            require(self.read("RCX") == CLUSTER, "Wrong skill")
            key = self.read("EDX")
            if key > 100:
                self.child_keys.append(key)
            self.set(EAX=self.children if key == 100 else 100)
        elif pc in (0x23CBC0E, 0x23CB2D9, 0x23CB45B):
            self.set(EAX=int(self.local))
        elif pc in (0x23CBC1F, 0x23CB46D, 0x23CB2EB):
            self.cpu.mem_write(self.read("RCX"), bytes(176))
        elif pc in (0x23CBCF0, 0x23CB3EA, 0x23CB5EB):
            obj = self.read("RCX")
            require(self.get(obj, 8) == ACTOR and self.get(obj + 20) == 321, "Submission owner")
            self.submissions.append(self.get(obj + 16))
        elif pc in (0x23CBBE4, 0x23CBC79, 0x23CBCB0, 0x23CBCB9, 0x23CB346, 0x23CB3C6,
                    0x23CB3CF, 0x23CB4CA, 0x23CB5C7, 0x23CB5D0, 0x23CBFCC):
            self.set(EAX=0)  # Host lookups and common transition callback
        else:
            return super().step(cpu, address, size, context)
        self.set(RIP=address + size)

    def advance(self, done):
        self.put(ANIM + 0x450, 8 if done else 0, 4)
        stop = self.run(0x23CCD10, (0x23CCDE3, 0x23CCDE8), RCX=CLUSTER)
        require(self.get(OWNER + 8) == 3, "Motion reference leak")
        require((stop == 0x23CCDE3) == done, "Early exit or stalled cluster")
        if done:
            require(self.read("RCX") == CLUSTER and self.read("EDX") == 0, "End arguments")

    def submit(self):
        # Start at the matched object callback. Supply scene queries, capture 0x45b3870.
        stop = self.run(0x23CBB57, (0x23CBD0A, 0x23CBBA3, 0x23CBD1A), RDI=CLUSTER, R15D=0)
        if not self.local and not self.large:
            require(stop == 0x23CBD1A and not self.submissions, "Unexpected nonlocal submission")
            return
        require(stop == (0x23CBBA3 if self.large else 0x23CBD0A), "Variant selection")
        require(self.read("RCX") == CLUSTER, "Wrong object path")
        coords = bytes(self.cpu.mem_read(self.read("RDX"), 12))
        self.cpu.mem_write(PARAM + 128, coords)
        start, end = (0x23CB2CC, 0x23CB3EF) if self.large else (0x23CB455, 0x23CB5FD)
        self.run(start, (end,), RCX=CLUSTER, RDX=PARAM + 128)
        expected = [BIG] if self.large else [MAIN] + [CHILD] * self.children
        require(self.submissions == expected, "Missing or extra object submission")
        keys = [] if self.large else list(range(101, 101 + 3 * self.children))
        require(self.child_keys == keys, "Wrong child parameter series")

    def trigger(self):
        self.run(0x23CBA94, (0x23CBAFC,), RDI=CLUSTER, R15=0)
        require(self.read("EDX") == 321 and self.read("RCX") == ACTOR and self.read("R9D") == 1,
                "Wrong event arguments")
        data = self.get(self.read("R8"), 1)
        require(data == 1, "Wrong event value")
        self.put(SLOT, data, 1)
        self.run(0x23CBEE0, (0x23CBF3C,), RCX=CLUSTER, EDX=321, R8=SLOT)
        require(self.get(MARKERS, 2) == 0x100, "Wrong event flags")


def timing(image, when, large=False):
    t = ClusterTrial(image, override=large)
    t.large = large
    require(t.setup_source(321) == 190 and t.get(MARKERS, 2) == 1, "Human start")
    if when != "before":
        t.submit()
    if when == "second":
        require(t.cluster(1, True) == 191, "Human second stage")
    t.advance(False)
    before = (t.get(PHASE), t.get(MARKERS, 2), t.parameters(), t.get(t.motion_ref, 8))
    t.press("events")
    require(t.consume_form_event(), "Transformation unavailable")
    t.press("blocked")
    require(t.get(STATE) == 140 and before == (t.get(PHASE), t.get(MARKERS, 2),
            t.parameters(), t.get(t.motion_ref, 8)), "Cluster state overwritten")
    t.advance(False)
    if when == "before":
        t.submit()
    t.advance(True)
    if when != "second":
        # Independently supplied next stage; no assumption about when the game selects it.
        require(t.cluster(1, True) == 382, "Form second stage")
        t.advance(False)
        t.advance(True)
    t.trigger()
    return dict(when=when, large=large, submitted=t.submissions)


def check_cluster(image):
    for state in (140, 182):
        t = ClusterTrial(image)
        stop = t.run(0x23CBFA0, (0x23CBFE5, 0x23CC147), RCX=CLUSTER, EDX=140, R8D=state)
        require((stop == 0x23CBFE5) == (state != 140), "Transition filter")
    for field in ("eligible", "pressed", "allowed", "local"):
        t = ClusterTrial(image)
        setattr(t, field, False)
        t.press({"allowed": "denied", "local": "nonlocal"}.get(field, "blocked"))
        require(t.get(STATE) == 140, "Denied cast changed state")
    t = ClusterTrial(image)
    t.local = False
    t.submit()
    t = ClusterTrial(image)
    t.children = 0
    t.submit()
    t = ClusterTrial(image)
    t.put(EFFECT + 0xDC, 1, 1)
    require(t.setup_source(321) == 381, "Prior form")
    t.advance(False)
    t.advance(True)
    return [timing(image, when, large) for large in (False, True)
            for when in ("before", "after", "second")]
