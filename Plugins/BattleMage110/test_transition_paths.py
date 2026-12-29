"""Compare isolated rate updates and 397 event branches on known 110CN files."""
import argparse
import json
from pathlib import Path
from struct import pack

from precencia_lab import ACTOR, BASE, EFFECT, FORM, SLOT, Trial, read_image, require


STATS = 0x129000
REQUEST = 0x40708C2
CHANNELS = tuple(range(0x4200, 0x4218, 4))


class Transition(Trial):
    ranges = Trial.ranges + (
        (0x1685BD1, 0x1685E49), (0x406B1B0, 0x406B219), (0x406E4D0, 0x406E50B),
        (0x4070840, 0x40708D4), (0x4073EB0, 0x4073EE7), (0x47DB210, 0x47DB28E),
        (0x47DC0C0, 0x47DC1B9), (0x47DC22A, 0x47DC2CC), (0x47DC320, 0x47DC366),
        (0x47E0974, 0x47E0A2E), (0x47F5B10, 0x47F5B12),
        (0x48B4A50, 0x48B4B00), (0x48F6380, 0x48F63B4), (0x4970CF0, 0x4970CF1),
        (0x5D4A7D0, 0x5D4A7FE),
    )

    def __init__(self, image):
        super().__init__(image)
        self.put(STATS + 0x170, 1000, 4)
        self.cpu.mem_write(STATS + 0x174, pack("<f", 1))
        self.calls = []
        self.gates = []
        self.resets = []
        self.record_effect_calls = False

    def run(self, start, stops, **registers):
        stop = super().run(start, stops, **registers)
        if stop == 0x47DC225:
            # Resume with the setup frame intact, omitting the external call at 0x47dc225.
            super().run(0x47DC22A, (0x47DC2C6,), RSP=self.read("RSP"), RBP=self.read("RBP"))
            self.initial = (self.read("EDI"), self.read("ESI"))
        return stop

    def step(self, cpu, address, size, context):
        pc = address - BASE
        if pc in self.stops:
            return super().step(cpu, address, size, context)
        if pc in (0x16862E2, 0x23CD206):
            # Execute the shared +0x368 call omitted in the motion-only trial.
            self.resets.append(self.read("DL"))
            return
        if pc in (0x47DC123, 0x47DC1A2, 0x48F6395, 0x48B4AF0):
            pass  # External bookkeeping, +0x15f8, and two component calls.
        elif pc == 0x48B4AC6:
            require((self.read("EDX"), self.read("R8D")) == (4, 4), "Wrong +0x1600 arguments")
        elif pc == 0x47DB240:
            require((self.read("RCX"), self.read("EDX")) == (ACTOR, 3), "Unexpected stat source")
            self.set(RAX=STATS)
        elif pc in (0x47E09C5, 0x47E0A1C):
            require(self.read("RCX") == ACTOR, "Unexpected rate owner")
            self.calls.append((pc, self.read("EDX")))
        elif pc in (0x47F5B10, 0x4970CF0):
            if pc == 0x47F5B10:
                # Both the tail call and the normal call use the same actor predicate.
                require(self.read("RCX") == ACTOR and self.gates, "Unexpected actor predicate")
                self.set(EAX=int(self.gates.pop(0)))
            else:
                require((self.read("EDX"), self.read("R8D")) == (2, 0xFFFFFFFF), "Wrong component call")
            sp = self.read("RSP")
            self.set(RIP=self.get(sp, 8), RSP=sp + 8)
            return
        elif self.record_effect_calls and pc in (0x1685BBF, 0x1685BC7, 0x1685C26):
            # Record calls in the consumer. Do not execute nested effect callbacks.
            require(self.read("RCX") == (EFFECT if pc == 0x1685C26 else FORM), "Wrong receiver")
            if pc == 0x1685C26:
                require(self.read("EDX") == 0, "Unexpected effect argument")
            self.calls.append(pc)
        else:
            return super().step(cpu, address, size, context)
        self.set(RIP=address + size)

    def recalculate(self, bonus):
        self.cpu.mem_write(STATS + 0x18C, pack("<f", bonus))
        self.calls.clear()
        self.run(0x47E0974, (0x47E0A22,), R15=ACTOR)
        return self.calls.copy()

    def seed_fields(self):
        for offset in CHANNELS + (0x4270,):
            self.put(ACTOR + offset, 1, 4)

    def check_fields(self, channels, extra):
        require(all(self.get(ACTOR + offset) == channels for offset in CHANNELS), "Channel change")
        require(self.get(ACTOR + 0x4270) == extra, "Unexpected +0x4270 change")


def rates(image, source):
    case = Transition(image)
    case.seed_fields()
    case.setup_source(source)
    case.check_fields(int(source == 112), 1)
    require(case.resets == ([] if source == 112 else [0]), "Unexpected source reset")
    require(case.parameters() == [2, 2] and case.initial == (1000, 1000), "Unexpected setup")
    # Model stored values explicitly. The update calls themselves are observation points.
    for offset, value in zip((0x4250, 0x4254), case.initial):
        case.put(ACTOR + offset, value, 4)
    require(case.recalculate(0) == [], "Redundant dispatch")
    require(case.recalculate(0.25) == [(0x47E09C5, 1250), (0x47E0A1C, 1250)], "Rate mismatch")
    case.seed_fields()
    require(case.original_update() == 331, "Unexpected form motion")
    case.check_fields(0, 0)
    require(case.resets[-1] == 1, "Missing form reset")
    require(case.parameters() == [0, 0] and case.initial == (1000, 1000), "Unexpected form setup")
    require(case.recalculate(0.5) == [], "Zero selectors still dispatched")

    case = Transition(image)
    case.setup_source(source)
    case.seed_fields()
    require(case.request() == (182, 0), "Unexpected first input")
    require(case.event_trial(), "Expected active effect in fixture")
    case.check_fields(1, 1)
    require(case.parameters() == [2, 2], "Event changed rate selectors")
    require(case.recalculate(0.5) == [(0x47E09C5, 1500), (0x47E0A1C, 1500)], "Lost rate update")
    require(case.request() is None, "Second input while effect active")
    case.put(EFFECT + 0xDC, 0, 1)
    require(case.request() == (182, 0), "Unexpected rejection with inactive effect")


def event(image, value, gates, expected, calls, active=True):
    case = Transition(image)
    case.record_effect_calls = True
    case.gates = list(gates)
    case.put(EFFECT + 0xDC, int(active), 1)
    case.put(SLOT, value, 4)
    case.put(ACTOR + 0xFE1C, 9, 4)
    stop = case.run(0x1685B30, (0x1685E34, 0x1685D48, 0x40708C9, REQUEST),
                    RCX=FORM, EDX=397, R8=SLOT)
    require(case.get(ACTOR + 0xFE1C) == value, "Wrong event argument")
    require(stop == expected and case.calls == calls and not case.gates, f"Wrong event path {value}")
    if stop == REQUEST:
        require(case.get(case.read("R10") + 0xCA0, 8) == BASE + 0x4819990, "Wrong dispatch")
        args = tuple(case.read(reg) for reg in ("RCX", "EDX", "R8", "R9D"))
        require(args == (ACTOR, 0, 0, 0), "Wrong action request")


def check(path):
    digest, image = read_image(path)
    for source in (112, 321):
        rates(image, source)
    event(image, 0, (), 0x1685E34, [0x1685BBF, 0x1685BC7], active=False)
    for value in (1, 3):
        event(image, value, (), 0x1685E34, [])
    event(image, 2, (False,), 0x1685D48, [0x1685C26])
    event(image, 2, (True, False), 0x40708C9, [0x1685C26])
    event(image, 2, (True, True), REQUEST, [0x1685C26])
    event(image, 2, (True, True), REQUEST, [], active=False)
    return dict(sha256=digest, rate_sources=[112, 321], event_cases=7)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("client", type=Path, nargs="+")
    print(json.dumps([check(path) for path in parser.parse_args().client], indent=2))
