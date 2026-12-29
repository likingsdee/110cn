"""Replay 112 and 321 around a 397 change. Fixtures supply animations, clock and event delivery."""
import argparse
import json
import struct
from pathlib import Path

import unicorn as uc

from precencia_lab import ACTOR, BASE, EFFECT, PARAM, STACK, require
from test_cluster import check_cluster
from test_precencia_input import InputTrial, check_inputs

ANIM, VISUAL = 0x12A000, 0x12C001
STATE, PHASE, COUNT = ACTOR + 0x41BC, ACTOR + 0x129F8, ACTOR + 0x129FC
TIMER, BOUND, SELECTOR = ACTOR + 0x12A94, ACTOR + 0x12AB8, ACTOR + 0x12ABC
LENGTH = 80  # Synthetic cached motion length at speed 100, unrelated to skill cooldown.


class PierceTrial(InputTrial):
    ranges = InputTrial.ranges + (
        (0x4F7D513, 0x4F7D536), (0x4F7D78C, 0x4F7D7D7), (0x4F7D945, 0x4F7D9A4),
        (0x4FA6B60, 0x4FA6BEC), (0x4FA6D17, 0x4FA6DCF), (0x4FA6F34, 0x4FA70CE),
        (0x4FA7FAE, 0x4FA7FDE), (0x56C95D0, 0x56C95E4), (0x590FDB0, 0x590FDC9),
        (0x590FE00, 0x590FE57), (0x590FF90, 0x590FF9C), (0x590FFC0, 0x590FFD3),
        (0x5A14830, 0x5A1486C), (0x4F7372A, 0x4F73761), (0x4F737F8, 0x4F7381A),
        (0x56E6290, 0x56E62BA), (0x56E6363, 0x56E639F), (0x56E63A0, 0x56E63EA),
        (0x56E65B3, 0x56E65DF),
        (0x4F7540F, 0x4F75410),  # stop only, return to the event dispatcher
    )
    entries = InputTrial.entries + (0x4FA6B60,)

    def __init__(self, image, speed=100):
        super().__init__(image)
        self.cpu.mem_map(BASE + 0x7498000, 4096, uc.UC_PROT_READ)
        self.cpu.mem_write(BASE + 0x7498140, image.get_data(0x7498140, 4))
        require(self.get(BASE + 0x7498140) == 0x42C80000, "Unexpected animation scale")
        self.put(ANIM + 0x158, LENGTH, 4)
        self.cpu.mem_write(ANIM + 0x35C, struct.pack("<f", speed))
        self.period = LENGTH * 100 // speed
        self.put(ACTOR + 0xFC, 7, 4)  # Clock fixture reads +0x104
        self.put(ACTOR + 0x188, ANIM)
        self.put(ANIM + 0x450, 8, 4)
        self.bindings = []
        self.visuals = 0
        self.run(0x590FDB0, (0x590FDC8,), RCX=TIMER)

    def step(self, cpu, address, size, context):
        pc = address - BASE
        if pc in self.stops:
            return super().step(cpu, address, size, context)
        if pc in (0x4FA6D41, 0x4FA6D75, 0x4FA6FA8, 0x4FA6FD1):
            require(self.read("RCX") == ACTOR, "Wrong motion owner")
            ref = self.read("RDX")
            self.put(ref, ANIM)
            self.put(ref + 8, 0)  # No reference-count owner in this fixture
            self.set(RAX=ref)
            if pc == 0x4FA6FD1:
                require(self.read("R8D") == self.bindings[-1], "Duration from wrong animation")
            else:
                self.bindings.append(self.read("R8D"))
        elif pc in (0x4FA6D53, 0x4FA6D87, 0x4FA6FB9):
            require(self.read("RCX") == ACTOR and self.get(self.read("RDX"), 8) == ANIM,
                    "Invalid motion binding")
        elif pc in (0x4FA6FDD, 0x4F73752):
            require(self.read("RCX") == ANIM and self.read("EDX") == 0, "Duration arguments")
            return  # Execute the cached-length path and original speed conversion.
        elif pc == 0x4FA70BC:
            require(self.read("RCX") == ACTOR and self.get(self.read("RSP") + 0x38, 8) == 0,
                    "Effect arguments")
            self.visuals += 1
            self.set(RAX=VISUAL)  # Low byte 1 must never make the binding tick advance.
        elif pc in (0x4FA6D99, 0x4FA6DC4, 0x4FA7061, 0x4FA706D, 0x4FA7077, 0x4FA7081, 0x4FA708F):
            self.set(RAX=0)
        else:
            return super().step(cpu, address, size, context)
        self.set(RIP=address + size)

    def start(self, count, active=False):
        self.put(BOUND, 1, 1)
        self.put(SELECTOR, 2, 4)
        self.put(EFFECT + 0xDC, int(active), 1)
        self.run(0x4FA6D17, (0x4FA7FAE,), R12=ACTOR, R15=0)
        require(self.bindings == [373 if active else 12] and not self.get(BOUND, 1)
                and not self.get(SELECTOR), "Stale form state on new cast")
        self.put(STATE, 57, 4)
        self.put(PHASE, 1, 4)
        self.put(COUNT, count, 4)
        if active:
            self.run(0x4FA6F34, (0x4FA7FAE,), R12=ACTOR, R14D=0xFFFFFFFF, R15=0)
        else:
            require(self.setup_source(112) == 56, "Expected human loop")

    def poll(self, now):
        self.put(ACTOR + 0x104, now, 4)
        saved = dict(R15=ACTOR, RBX=0x2121, R14=0x1414, R12=0x1212, R13=STATE, RSI=1, RDI=0)
        before = (self.get(STATE), self.get(PHASE), self.get(COUNT), self.parameters())
        done = self.run(0x4F7D78C, (0x4F7DBF1, 0x4F7D7C8), **saved)
        require(self.read("RSP") == STACK and all(self.read(k) == v for k, v in saved.items()),
                "Update corrupted caller")
        require(before == (self.get(STATE), self.get(PHASE), self.get(COUNT), self.parameters()),
                "Update restarted the attack or changed its count")
        return done == 0x4F7D7C8

    def accept_next(self):
        before = self.get(COUNT)
        self.run(0x4F7372A, (0x4F73819, 0x4F7540F), R15=ACTOR, R12=0)
        require(self.get(COUNT) == before + 1 and self.get(ACTOR + 0x12A00, 1) == 1, "Event count")

    def in_loop(self):
        return self.run(0x4F7D513, (0x4F7D536, 0x4F7DBF1, 0x4F7DA6F),
                        R13=STATE, R15=ACTOR) == 0x4F7D536


def compare_original(image):
    # C2 only changes the 397 input. Replay the unchanged 112 slices with an active effect.
    case = PierceTrial(image)
    case.put(STATE, 57, 4)
    case.put(PHASE, 1, 4)
    require(case.in_loop() and case.poll(1000), "Human loop did not see the finished motion")
    case.put(EFFECT + 0xDC, 1, 1)
    require(not any(case.poll(t) for t in (1000, 1080, 1160, 5000)), "Fresh timer advanced")
    case.accept_next()  # Simulate a pending event arriving after the effect
    require(not case.poll(5001) and case.poll(5001 + case.period), "Pending event did not arm timer")


def compare_transition(image, count, pending=False, already_active=False, speed=100):
    case = PierceTrial(image, speed)
    if count == 7:
        # Previous use left an initialized timer with a different interval.
        case.put(TIMER, 42, 4)
        case.put(TIMER + 4, 0xFFFFFFFF, 4)
        case.put(TIMER + 10, 1, 1)
    case.start(count, already_active)
    if not already_active:
        case.press("events")
        require(case.poll(990), "Human motion blocked while waiting for the event")
        require(case.consume_form_event(), "No effect")
        if pending:
            case.accept_next()
        require(not case.poll(1000), "Extra attack on the binding tick")
    require(case.get(BOUND, 1) == 1 and case.get(TIMER) == case.period and case.get(TIMER + 4) == 0xFFFFFFFF,
            "Motion timer not armed")
    total = 15  # A fixture for the original counter comparison, not a game rule.
    now = 1001
    for expected in range(count + int(pending), total + 1):
        require(case.get(COUNT) == expected, "Lost or duplicate count")
        require(not case.poll(now) and not case.poll(now + case.period - 1), "Premature advance")
        require(case.poll(now + case.period), "Stalled loop")
        stop = case.run(0x4F7D945, (0x4F7D94E, 0x4F7D997), RBX=ACTOR, R15D=total)
        require(stop == (0x4F7D94E if expected < total else 0x4F7D997), "Wrong next stage")
        if expected < total:
            case.accept_next()
            now += case.period + 1
    require(case.visuals == 1 and case.bindings == [373 if already_active else 12, 374],
            "Duplicate motion or visual")
    require(case.finish_arg(True) == 3 and case.motion("end") == 375, "Finisher lost")
    return dict(at=count, speed=speed, pending=pending, active_at_start=already_active, final_counter=case.get(COUNT))


def check_stages(image):
    case = PierceTrial(image)
    for phase in (0, 1, 2, 3):
        case.put(PARAM + 64, phase, 4)
        case.run(0x4FA6B60, (0x4FA6BE6,), R8=PARAM, RCX=ACTOR)
        require((case.read("RCX"), case.read("EDX"), case.read("R8D"), case.read("R9D"))
                == (ACTOR, 1, 1, 0xFFFFFFFF) and case.get(PHASE) == phase, "Original stage arguments")
        for state in (56, 57, 58):
            case.put(STATE, state, 4)
            require(case.in_loop() == (state == 57 and phase == 1), "Wrong loop guard")
    case.put(PARAM + 16, PARAM + 64)
    for arg in (0, PARAM):
        case.run(0x4FA6B60, (0x4FA7FDD,), R8=arg, RCX=ACTOR)
        require(case.read("RSP") == STACK + 8 and case.get(PHASE) == 3, "Empty stage arguments")
    case.put(EFFECT + 0xDC, 1, 1)
    case.put(SELECTOR, 0xFFFFFFFF, 4)
    require(case.motion("loop") == 374 and case.get(SELECTOR) == 0xFFFFFFFF, "Selector fallback")
    late = PierceTrial(image)
    late.start(14)
    late.press("events")
    late.put(ANIM + 0x450, 0, 4)
    require(not late.poll(900), "Unfinished human motion advanced")
    late.put(ANIM + 0x450, 8, 4)
    require(late.poll(1000), "Delayed effect blocked human motion")
    late.accept_next()
    require(late.get(COUNT) == 15 and not late.get(BOUND, 1), "Human event did not advance")
    late.put(PHASE, 2, 4)
    require(late.consume_form_event() and not late.in_loop() and not late.visuals,
            "Late effect sent the finisher back into the loop")


def check(directory):
    result, original, candidate = check_inputs(directory)
    compare_original(original)
    return check_followup(result, candidate)


def check_followup(result, candidate):
    check_stages(candidate)
    cases = [compare_transition(candidate, count) for count in (1, 7, 14, 15)]
    cases.append(compare_transition(candidate, 7, pending=True))
    cases.append(compare_transition(candidate, 1, already_active=True))
    cases.extend(compare_transition(candidate, 7, speed=speed) for speed in (50, 125, 175, 200))
    result["pierce"] = cases
    result["cluster"] = check_cluster(candidate)
    return result


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path, help="Closed C5 test copy with its B backup")
    print(json.dumps(check(parser.parse_args().directory), indent=2))
