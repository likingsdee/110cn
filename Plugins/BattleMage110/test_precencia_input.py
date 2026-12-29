"""Check an offline C5 trial and its matching original. Never launch the game."""
import hashlib
from pathlib import Path

import pefile

from precencia_lab import (ACTOR, BASE, EFFECT, FORM, PARAM, SLOT, STACK, Trial,
                           read_image, require)
from test_transition_paths import Transition, rates


class InputTrial(Trial):
    ranges = Trial.ranges + (
        (0x149550, 0x149656), (0x1544A0, 0x154529), (0x154FC0, 0x155020),
        (0x168643B, 0x1686453), (0x48589D0, 0x48589D8), (0x406B1EB, 0x406B219),
    )

    def __init__(self, image):
        super().__init__(image)
        self.actions = []
        self.freed = []
        self.checks = []
        self.scratch = 0x1350
        self.insertions = []
        self.command_output = []

    def step(self, cpu, address, size, context):
        pc = address - BASE
        if pc in self.stops:
            return super().step(cpu, address, size, context)
        if pc == 0x168454C:
            require(self.read("RCX") == ACTOR, "Unexpected input owner")
            return  # Execute the original subobject lookup.
        if pc == 0x1684571:
            require(self.read("EDX") == 397 and self.read("R9D") == 0 and
                    self.get(self.read("RSP") + 32, 1) == 1, "Wrong input options")
            self.command_output.append(self.read("R8"))
        if pc == 0x16845D3:
            arg = self.read("RDX")
            self.checks.append((self.get(arg), self.get(arg + 12, 1)))
        if pc == 0x16845F5:
            require(self.read("RCX") == 16, "Wrong proxy size")
            # RDX is caller-saved. Returning zero here used to hide a missing argument.
            self.put(SLOT + 8, 0xFFFFFFFFFFFFFFFF)  # Fresh storage is not zeroed.
            self.set(RAX=SLOT, RCX=9, RDX=self.scratch, R8=11, R9=13)
        elif pc == 0x1684627:
            v = self.read("RCX")
            require(self.get(self.get(v, 8), 8) == v, "Wrong vector proxy")
            require(all(self.get(v + off, 8) == 0 for off in (8, 16, 24)), "Nonempty vector")
            require(self.get(self.read("R8")) == 0, "Wrong initial argument")
            self.initial_argument = self.read("R8")
            require(self.initial_argument in (SLOT + 8, self.read("RBP") + 16), "Unexpected zero source")
            self.insertions.append(self.read("RDX"))
            return  # Run the real vector growth and storage update.
        elif pc == 0x1495D8:
            require(self.read("RDX") == 1, "Expected one element")
            self.put(PARAM + 64, 0xFFFFFFFF, 4)
            self.set(RAX=PARAM + 64, RCX=7, RDX=9, R8=11, R9=13)
        elif pc == 0x1495F0:
            require(self.read("R15") == PARAM + 64, "Vector store outside the allocated element")
            require(self.read("R14") == 0, "Wrong insertion position")
            require(self.get(self.initial_argument) == 0, "Argument changed during growth")
            return
        elif pc == 0x149606:
            require(self.read("R8") == 0, "Expected zero-length copy")
        elif pc == 0x168464D:
            v, sp = self.read("R8"), self.read("RSP")
            require(self.read("RCX") == FORM and self.get(v + 16, 8) - self.get(v + 8, 8) == 4,
                    "Bad normal request")
            self.actions.append((self.read("EDX"), self.get(self.get(v + 8, 8)), self.read("R9D"),
                                 self.get(sp + 32, 1), self.get(sp + 40, 8), self.get(sp + 48, 1)))
        elif pc in (0x1684688, 0x16846A6, 0x155007):
            self.freed.append((self.read("RCX"), self.read("RDX")))
        else:
            return super().step(cpu, address, size, context)
        self.set(RIP=address + size)

    def press(self, expected):
        self.actions.clear()
        self.events.clear()
        self.freed.clear()
        self.checks.clear()
        self.insertions.clear()
        self.command_output.clear()
        self.cpu.mem_write(STACK - 1024, bytes([0xA5]) * 1152)
        saved = dict(RBX=21, RSI=22, RDI=23, R14=24, RBP=25, R12=26, R13=27, R15=28)
        self.run(0x16844D0, (0x16846CC,), RCX=FORM, **saved)
        require(self.read("RSP") == STACK + 8 and all(self.read(k) == v for k, v in saved.items()),
                "Unbalanced input return")
        accepted = expected in ("action", "events", "nonlocal")
        require(self.read("AL") == int(accepted), "Wrong input result")
        require(self.checks == ([(397, 0)] if accepted or expected == "denied" else []), "Cast checks")
        normal = expected == "action"
        require(self.insertions == ([0] if normal else []), "Unexpected insertions")
        require(self.actions == ([(182, 0, 1, 0, 0, 1)] if normal else []), "Unexpected action")
        releases = ([(PARAM + 64, 4)] if normal else []) + ([(SLOT, 16)] if accepted else [])
        require(self.freed == releases, "Unexpected vector cleanup")
        events = [(397, bytes(4)), (84, bytes((self.key11, 0)))] if expected == "events" else []
        require(self.events == events, "Unexpected event count, order or payload")


def input_paths(image, candidate):
    enabled = {57, 60, 61, 62, 103, 105, 140, 174, 181} if candidate else set()
    for scratch in (0, 1, 0x1350, 0xFFFFFFFFFFFFFFFF):
        t = InputTrial(image)
        t.scratch = scratch
        for state in (0, 57, 140, 105, 0):
            t.put(ACTOR + 0x41BC, state, 4)
            t.press("events" if state in enabled else "action")
    t = InputTrial(image)
    for state in (*range(256), 0x139, 0x18C, 0x80000039, 0xFFFFFFFF):
        t.put(ACTOR + 0x41BC, state, 4)
        t.press("events" if state in enabled else "action")
    for field in ("eligible", "allowed", "pressed"):
        t = InputTrial(image)
        t.put(ACTOR + 0x41BC, 57, 4)
        setattr(t, field, False)
        t.press("denied" if field == "allowed" else "blocked")
    t = InputTrial(image)
    t.put(ACTOR + 0x41BC, 57, 4)
    t.local = False
    t.press("nonlocal" if candidate else "action")
    t.put(EFFECT + 0xDC, 1, 1)
    t.press("blocked")
    require(Transition(image).original_update() == 331, "Ordinary update no longer selects 331")


def effect_path(image, outcome):
    t = InputTrial(image)
    require(t.setup_source(112) == 56, "Wrong initial motion")
    t.put(ACTOR + 0x41BC, 57, 4)
    t.put(ACTOR + 0x129F8, 1, 4)
    t.put(ACTOR + 0x12ABC, 0, 4)
    t.reject_effect = outcome == "decline"
    t.press("events")
    active = t.consume_form_event(outcome == "clear")
    require(active == (outcome == "active"), "Unexpected effect outcome")
    require(t.parameters() == [2, 2] and t.get(ACTOR + 0x41BC) == 57 and t.get(ACTOR + 0x129F8) == 1,
            "Original state changed in selected slices")
    if active:
        t.press("blocked")
    loops = [t.motion("loop") for _ in range(3)]
    finish = [t.finish_arg(second) for second in (False, True)]
    end = t.motion("end")
    require((loops, finish, end) == (([374, 433, 434], [3, 3], 375) if active else
                                    ([56, 56, 56], [2, 2], 58)), "Unexpected motion choices")
    return dict(outcome=outcome, loops=loops, finish=finish, end=end)


class ClockTrial(Trial):
    """Independent timer experiment. No assumption about which event starts it."""
    ranges = Trial.ranges + (
        (0x4A1C790, 0x4A1C8AE), (0x4A2C290, 0x4A2C2CB), (0x4A321C0, 0x4A3234F),
        (0x4A35300, 0x4A3531F),
    )
    entries = (0x4A321C0, 0x4A1C790, 0x4A2C290)

    def step(self, cpu, address, size, context):
        pc = address - BASE
        if pc in (0x4A321FE, 0x4A32213, 0x4A322E2, 0x4A322F7, 0x4A1C84A, 0x4A1C86D):
            self.set(EAX=self.now)
        elif pc == 0x4A322A9:
            self.set(RAX=0)  # no grouped skill
        elif pc != 0x4A32281:  # skip rate recalculation, fixed 1.0 in the fixture
            return super().step(cpu, address, size, context)
        self.set(RIP=address + size)


def timer_checks(image):
    skill = 0x110000
    for channel in (0, 1):
        t = ClockTrial(image)
        t.put(skill + 0x1BEC, 0x3F800000, 4)
        t.now = 1000
        t.run(0x4A321C0, (0x4A3234E,), RCX=skill, EDX=500, R8D=channel)
        for now in (1000, 1499, 1500, 1501):
            t.now = now
            t.run(0x4A1C790, (0x4A1C816,), RCX=skill, EDX=channel)
            require(t.read("EAX") == ((1500 - now) & 0xFFFFFFFF), "Remaining time")
            t.run(0x4A2C290, (0x4A2C2AD, 0x4A2C2CA), RCX=skill, EDX=channel)
            require(t.read("AL") == int(now < 1500), "Expiry boundary")
        t.put(skill + (0x1A7C if channel else 0x1A70), 0xFFFFFFFF, 4)
        t.run(0x4A2C290, (0x4A2C2AD, 0x4A2C2CA), RCX=skill, EDX=channel)
        require(t.read("AL") == 1, "Special timer value")


def check_inputs(directory, filename="DNF.exe"):
    digest, image = read_image(directory / "DNF.exe.bm112-before-C1")
    input_paths(image, False)
    timer_checks(image)
    path = directory / filename
    windows = ((0x16844F2, 36), (0x168452A, 34),
               (0x16845E0, 21), (0x1684609, 30), (0x1686284, 17),
               (0x4F7D7A4, 16), (0x4FA6BAA, 60), (0x4FA6DCA, 5), (0x4FA6F44, 73), (0x4FA70C9, 5))
    original = image.__data__
    data = path.read_bytes()
    require(len(data) == len(original), "Length mismatch")
    cursor = 0
    for pos, size in windows:
        require(image.get_offset_from_rva(pos) == pos and
                memoryview(data)[cursor:pos] == memoryview(original)[cursor:pos], "Unexpected edit")
        cursor = pos + size
    require(memoryview(data)[cursor:] == memoryview(original)[cursor:], "Unexpected trailing edit")
    candidate = hashlib.sha256(data).hexdigest().upper()
    tool = Path(__file__).resolve().parents[2] / "Tool/Private110/PrecenciaTrial.cs"
    pairs = "".join(tool.read_text(encoding="utf-8").split()).split("C4Builds=", 1)[0]
    require(('{"' + digest + '","' + candidate + '"}') in pairs, "Unverified build pair")
    original_image = image
    image = pefile.PE(data=data, fast_load=True)
    input_paths(image, True)
    for source in (112, 321):
        rates(image, source)
    result = dict(original=digest, candidate=candidate,
                  simulations=[effect_path(image, outcome) for outcome in ("active", "decline", "clear")],
                  scope="Offline fragments only. No live cooldown, costs, hit or network verification.")
    return result, original_image, image
