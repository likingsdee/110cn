"""Offline motion-selection experiment for verified local 110CN builds.

Only read fixed slices from a known file. No OS or network is emulated.
The trial links independent fragments with explicit fixtures, not a running game.
"""
import argparse
import hashlib
import json
from pathlib import Path

import pefile
import unicorn as uc
from unicorn import x86_const as reg


BUILD = {
    "8369DD5B5A0FB25D6F740A69540BF7E5D0168B097DCE4FBF8670537756249BD6",
    "B243A6FD8B49D3A05CD61E49C9274E00A015B3AF330E8304FB22D15565BCBB5F",
    "1DCCD5B9C866BCEFD8A1DB855D02D57EB8EBE34D06BDB4353421806D0534DFEB",
    "1027C97E80AA5E7BD46554E9D097BE67A35D8975BEE3DB7B48E7D61E18A6813A",
}
BASE = 0x140000000
# Synthetic memory for one actor, two skills, an inactive effect and a stack.
ACTOR, FORM, CLUSTER, EFFECT = 0x100000, 0x120000, 0x121000, 0x122000
REF, PARAM, PAYLOAD, SLOT, FRAME, STACK = 0x123000, 0x124000, 0x125000, 0x126000, 0x128000, 0x130000
BUFFER = BASE + 0xB499688
TABLES = {ACTOR: 0x8A14110, FORM: 0x78FB558, CLUSTER: 0x7C5B448, EFFECT: 0x84A0BB8}
# Each half-open range excludes the rest of the game. Unmodelled calls fail closed.
CODE = (
    (0x147650, 0x147663), (0x1A4750, 0x1A4754), (0x1A47B0, 0x1A47B5),
    (0x84AB70, 0x84AB78), (0x1682900, 0x1682C63), (0x1682C70, 0x1682CDD),
    (0x16844D0, 0x16846CD), (0x1685620, 0x168565D), (0x1685B30, 0x1685BD1),
    (0x1686260, 0x168634B), (0x1686466, 0x1686477), (0x1686897, 0x16869AD),
    (0x1B2C550, 0x1B2C558), (0x23CD1C0, 0x23CD372), (0x3F0C8B0, 0x3F0C92B),
    (0x40132F0, 0x4013304),
    (0x40134E0, 0x40134EC), (0x4013540, 0x4013550), (0x4013590, 0x40135A1),
    (0x4073C10, 0x4073C91), (0x47AABB0, 0x47AABB8), (0x47DC1C0, 0x47DC225), (0x4858C20, 0x4858C27),
    (0x48A88C0, 0x48A88C7), (0x4A77D95, 0x4A77E08), (0x4A77F5C, 0x4A77F76), (0x4A814A0, 0x4A814A7),
    (0x4F69B00, 0x4F69B3F), (0x4F7D698, 0x4F7D721), (0x4F7D9A9, 0x4F7DA4A),
    (0x4FA6E43, 0x4FA6E8F), (0x4FA6F34, 0x4FA6FA8),
    (0x4FA70CE, 0x4FA70EC), (0x4FA754F, 0x4FA757F), (0x4FA7632, 0x4FA767F),
    (0x4FA76CD, 0x4FA76DF),
)


def require(ok, message):
    if not ok:
        raise ValueError(message)


class Trial:
    """Run original branch instructions with bounded dependencies and explicit stop points."""

    ranges = CODE
    entries = (0x16844D0, 0x1686260, 0x1685B30, 0x1682C70, 0x23CD1C0)

    def __init__(self, image):
        self.cpu = cpu = uc.Uc(uc.UC_ARCH_X86, uc.UC_MODE_64)
        rw = uc.UC_PROT_READ | uc.UC_PROT_WRITE
        cpu.mem_map(ACTOR, 0x32000, rw)
        cpu.mem_map(BUFFER & ~4095, 4096, rw)
        pages = set()
        for lo, hi in self.ranges:
            for page in range(lo & ~4095, hi, 4096):
                if page not in pages:
                    cpu.mem_map(BASE + page, 4096, uc.UC_PROT_READ | uc.UC_PROT_EXEC)
                    pages.add(page)
            cpu.mem_write(BASE + lo, image.get_data(lo, hi - lo))
        for obj, table in TABLES.items():
            ptr = BASE + table
            start = ptr & ~4095
            cpu.mem_map(start, 0x4000, uc.UC_PROT_READ)
            cpu.mem_write(ptr, image.get_data(table, 0x2700))
            self.put(obj, ptr)
        cpu.mem_map(BASE + 0x748C000, 4096, uc.UC_PROT_READ)
        cpu.mem_write(BASE + 0x748C734, image.get_data(0x748C734, 4))
        for obj, number in ((FORM, 397), (CLUSTER, 321)):
            self.put(obj + 0x58, number, 4)
            self.put(obj + 0x68, REF)
            self.put(obj + 0x70, ACTOR + 0x30)
        self.put(REF + 8, 1, 4)
        self.put(FORM + 0x260, REF)
        self.put(FORM + 0x268, EFFECT)
        self.put(BUFFER + 8, PAYLOAD)
        self.put(PARAM + 8, PARAM + 64)
        self.put(PARAM + 16, PARAM + 68)
        self.trace = []
        self.events = []
        self.eligible = self.pressed = self.allowed = self.local = True
        self.reject_effect = False
        self.key11 = 23  # sentinel for a parameter read, not a proposed game value
        cpu.hook_add(uc.UC_HOOK_CODE, self.step)

    def put(self, addr, value, width=8):
        self.cpu.mem_write(addr, value.to_bytes(width, "little"))

    def get(self, addr, width=4):
        return int.from_bytes(self.cpu.mem_read(addr, width), "little")

    def read(self, name):
        return self.cpu.reg_read(getattr(reg, "UC_X86_REG_" + name))

    def set(self, **kwargs):
        for name, value in kwargs.items():
            self.cpu.reg_write(getattr(reg, "UC_X86_REG_" + name), value)

    def run(self, start, stops, **registers):
        self.stops = set(stops)
        self.stop = None
        entry = start in self.entries
        self.set(RSP=STACK + (8 if entry else 0), RBP=FRAME, RFLAGS=2)
        self.set(**registers)
        try:
            end = BASE + stops[0] if len(stops) == 1 else 0
            self.cpu.emu_start(BASE + start, end, timeout=500_000, count=1000)
            if end and self.read("RIP") == end:
                self.stop = stops[0]
        except uc.UcError as exc:
            raise ValueError(f"Emulation failed at {self.read('RIP') - BASE:#x}") from exc
        require(self.stop in self.stops, f"Unexpected exit from {start:#x}")
        return self.stop

    def step(self, cpu, address, size, _):
        pc = address - BASE
        if pc in self.stops:
            self.stop = pc
            cpu.emu_stop()
            return
        require(any(lo <= pc and pc + size <= hi for lo, hi in self.ranges), f"Outside slice at {pc:#x}")
        self.trace.append(pc)
        # Host responses at call boundaries. Never write a simulated skill result here.
        if pc in (0x4F69B11, 0x4F69B21):
            if pc == 0x4F69B11:
                require((self.read("EDX"), self.read("R8D")) == (182, 397), "Wrong skill pair")
            self.set(RAX=FORM if pc == 0x4F69B11 else 1)
        elif pc in (0x23CD262, 0x23CD310):  # successful mage type check
            self.set(RAX=ACTOR)
        elif pc in (0x16862E2, 0x23CD206):  # +0x368 covered separately in test_transition_paths
            pass
        elif pc in (0x168451C, 0x1684571, 0x16845D3):
            value = {0x168451C: int(self.eligible), 0x1684571: 0 if self.pressed else 0xFFFFFFFF,
                     0x16845D3: int(self.allowed)}[pc]
            self.set(EAX=value)
        elif pc == 0x168455A:
            self.set(RAX=REF)
        elif pc == 0x168454C:
            self.set(RAX=ACTOR + 0xF8D0)
        elif pc == 0x16845F5:
            self.set(RAX=SLOT)
        elif pc == 0x1684627:  # integer vector growth
            vector = self.read("RCX")
            require(self.read("RDX") == self.get(vector + 16, 8) == 0, "Bad empty vector insertion")
            self.put(PARAM + 64, self.get(self.read("R8")), 4)
            for offset, end in ((8, 64), (16, 68), (24, 68)):
                self.put(vector + offset, PARAM + end)
        elif pc == 0x168689A:
            self.set(EAX=int(self.local))
        elif pc == 0x1686925:
            self.set(RAX=FORM)
        elif pc == 0x1686935:
            require(self.read("EDX") == 11, "Wrong companion key")
            self.set(EAX=self.key11)
        elif pc in (0x168690E, 0x16869A3):
            require(self.read("RCX") == ACTOR and self.read("R8") == PAYLOAD, "Wrong event owner")
            length = self.read("R9D")
            require(length <= 8, "Unexpected event size")
            self.events.append((self.read("EDX"), bytes(cpu.mem_read(PAYLOAD, length))))
        elif pc == 0x1682948:  # synthetic factory result for an absent effect
            require(self.read("ECX") == 385, "Unexpected effect")
            self.set(RAX=EFFECT)
        elif pc == 0x1682958:
            dest = self.read("RCX")
            require(self.read("RDX") == EFFECT, "Wrong factory result")
            self.put(dest, EFFECT)
            self.put(dest + 8, REF + 32)
            self.put(dest + 16, EFFECT)
            self.put(REF + 40, 1, 4)
            self.put(REF + 44, 1, 4)
        elif pc == 0x1682A48:
            self.set(EAX=397)  # fixture only, not the identity of the helper
        elif pc in (0x3F0C913, 0x1682A8F):  # relationship callbacks outside this fixture
            pass
        elif pc == 0x4A77DA4:
            self.set(EAX=int(self.reject_effect))
        elif pc == 0x4A77DE1:
            self.set(EAX=0)
        else:
            return
        self.set(RIP=address + size)

    def request(self):
        stop = self.run(0x16844D0, (0x168464D, 0x16846AF), RCX=FORM)
        if stop == 0x16846AF:
            return None
        vector = self.read("R8")
        require(self.read("RCX") == FORM and self.read("R9D") == 1, "Wrong request context")
        require(self.get(vector + 16, 8) - self.get(vector + 8, 8) == 4, "Wrong parameter count")
        return self.read("EDX"), self.get(self.get(vector + 8, 8))

    def parameters(self):
        return [self.get(ACTOR + off) for off in (0x4248, 0x424C)]

    def motion(self, phase):
        # Start at a motion selection, ending before the reference is consumed.
        starts = {"loop": 0x4FA6F34, "end": 0x4FA7632}
        stop = self.run(starts[phase], (0x4FA6FA8, 0x4FA70EC, 0x4FA765C, 0x4FA767A), R12=ACTOR, R15=0)
        if stop == 0x4FA767A:
            # Human end has extra work before selecting the motion.
            self.run(0x4FA76CD, (0x4FA76DF,), R12=ACTOR)
        return self.read("R8D")

    def finish_arg(self, second):
        start, offset = (0x4F7D9A9, 0x358) if second else (0x4F7D698, 0x40)
        self.put(FRAME + offset, SLOT)
        self.put(FRAME + offset + 8, SLOT + 4)
        self.put(SLOT, 0xFFFFFFFF, 4)
        self.run(start, (0x4F7DA4A if second else 0x4F7D721,), R15=ACTOR, RDI=0, RSI=1)
        require(self.read("EDX") == 57 and self.get(FRAME + offset, 8) == SLOT + 4, "Wrong 112 request")
        return self.get(SLOT)

    def cluster(self, phase, check_params=False):
        self.put(PARAM + 64, phase, 4)
        self.run(0x23CD1C0, (0x23CD288, 0x23CD336), RCX=CLUSTER, R8=PARAM)
        index = self.read("EDX")
        if check_params:
            # Continue after motion selection with the same skill, stopping after the shared writes.
            self.run(0x23CD33C if phase == 0 else 0x23CD28E, (0x47DC225,), RDI=CLUSTER)
        return index

    def setup_source(self, source):
        if source == 112:
            self.run(0x4FA6E43, (0x47DC225,), R12=ACTOR, R15=0)
            return self.motion("loop")
        return self.cluster(0, True)

    def original_update(self):
        self.put(PARAM + 64, 0, 4)
        self.run(0x1686260, (0x47DC225,), RCX=FORM, R8=PARAM)
        self.run(0x168631B, (0x1686471,), RSI=FORM, R14=0)
        return self.read("EDX")

    def event_trial(self, late_clear=False):
        # C hypothesis: only inspect the event tail. No action dispatch, actual game event
        # delivery, cooldown, damage, factory or object registration is performed.
        self.run(0x1686897, (0x16869A8, 0x168643B), RSI=FORM, R14=0)
        if not self.local:
            require(not self.events, "Unexpected event")
            return False
        require(self.events == [(397, bytes(4)), (84, bytes((self.key11, 0)))], "Wrong event sequence")
        return self.consume_form_event(late_clear)

    def consume_form_event(self, late_clear=False, expected_phase=0):
        # Give the first payload to the matching consumer fixture, without networking.
        self.cpu.mem_write(SLOT, self.events[0][1])
        self.run(0x1685B30, (0x1682A9F,), RCX=FORM, EDX=397, R8=SLOT)
        require(self.read("RSI") == FORM and self.get(ACTOR + 0xFE1C) == expected_phase, "Wrong receiver or phase")
        if 0x1682948 in self.trace:
            require((self.get(EFFECT + 0x454), self.get(EFFECT + 0x458)) == (182, 397), "Bad pair")
            require(self.get(EFFECT + 0x440, 8) == ACTOR, "Bad actor")
        self.run(0x1682BA2, (0x1682C45,), RSI=FORM, R14=0)
        require(self.read("RCX") == EFFECT and self.read("R9") & 255, "Wrong effect")
        require(self.get(self.get(EFFECT, 8) + 0x138, 8) == BASE + 0x4A774D0, "Wrong effect slot")
        self.put(SLOT, 0)
        self.run(0x4A77D95, (0x4A77E08, 0x4A77DBB), RDI=EFFECT, R15=ACTOR, RBX=SLOT)
        if not self.reject_effect:
            require(self.get(EFFECT + 0xDC, 1) == 1, "Activation missing")
            self.put(ACTOR + 0x4DC8, int(late_clear), 1)
            self.run(0x4A77F5C, (0x4A77F76,), RDI=EFFECT, R15=ACTOR)
        self.run(0x1682C70, (0x1682CD7,), RCX=FORM)
        return self.read("AL") != 0


def experiment(image, source, route):
    case = Trial(image)
    if route == "factory":
        case.put(FORM + 0x260, 0)
        case.put(FORM + 0x268, 0)
    first = case.setup_source(source)
    require(first == (56 if source == 112 else 190), "Wrong initial motion")
    before = case.parameters()
    require(before == [2, 2], "Original source parameters changed")
    request = case.request()
    require(request == (182, 0), "Unexpected transformation request")
    result = dict(source=source, route=route, initial_motion=first, request=request, before=before)
    if route == "normal":
        result["new_motion"] = case.original_update()
        require(case.parameters() == [0, 0] and result["new_motion"] == 331, "No shared overwrite")
    else:
        # A nonzero incoming value catches unintended writes to shared event state.
        case.put(ACTOR + 0xFE1C, 9, 4)
        case.reject_effect = route == "decline"
        active = case.event_trial(late_clear=route == "late_clear")
        require((0x1682948 in case.trace) == (route == "factory"), "Wrong object path")
        require(active == (route in ("event", "factory")), "Wrong effect branch")
        require(case.parameters() == before, "Source parameters changed")
        require(case.get(ACTOR + 0xFE1C) == 0, "Unexpected shared value")
        result.update(effect_flag=active, event_value=[9, case.get(ACTOR + 0xFE1C)],
                      event_ids=[n for n, _ in case.events])
        if source == 112:
            loops = [case.motion("loop") for _ in range(3)]
            finish = [case.finish_arg(second) for second in (False, True)]
            if not active:
                case.run(0x4FA754F, (0x4FA7570,), ECX=2, R12=ACTOR)
                result["phase2"] = case.read("R8D")
                require(result["phase2"] == 57, "Wrong phase 2 motion")
            end = case.motion("end")
            require(loops == ([374, 433, 434] if active else [56] * 3), "Wrong loop sequence")
            require(finish == ([3, 3] if active else [2, 2]), "Wrong finish parameter")
            require(end == (375 if active else 58), "Wrong phase 3 motion")
            result.update(next_loops=loops, finish_args=finish, phase3=end)
            if active:
                # A human start cannot be assumed to have reset the form's loop selector.
                for previous, expected in ((1, 433), (2, 434), (3, 374)):
                    case.put(ACTOR + 0x12ABC, previous, 4)
                    require(case.motion("loop") == expected, "Wrong inherited loop selection")
                require(case.get(ACTOR + 0x12ABC) == 3, "Unexpected out-of-range rotation")
        else:
            # Two independent queries, not an automatic restart of the interrupted motion.
            result["next_selection"] = [case.cluster(phase) for phase in (0, 1)]
            require(result["next_selection"] == ([381, 382] if active else [190, 191]), "Wrong motion pair")
        require(case.request() == (None if active else (182, 0)), "Repeated active input")
    result["after"] = case.parameters()
    result["instructions"] = len(case.trace)
    return result


def read_image(path):
    data = path.read_bytes()
    digest = hashlib.sha256(data).hexdigest().upper()
    require(digest in BUILD, "Unknown client SHA-256")
    image = pefile.PE(data=data, fast_load=True)
    require(image.OPTIONAL_HEADER.ImageBase == BASE, "Unexpected image base")
    return digest, image


def run(path):
    digest, image = read_image(path)
    cases = [experiment(image, source, route) for source in (112, 321)
             for route in ("normal", "event", "factory", "decline", "late_clear")]
    for field in ("pressed", "eligible", "allowed"):
        t = Trial(image)
        setattr(t, field, False)
        require(t.request() is None, f"Unexpected acceptance of {field}=False")
    t = Trial(image)
    t.local = False
    require(not t.event_trial(), "Unexpected nonlocal event")
    return dict(sha256=digest, emulator=uc.__version__, selected_cases=cases, negative_controls=4,
                scope="Synthetic actor and effect, disjoint x64 fragments. No game execution.",
                not_verified=["input permissions", "event delivery", "complete effect lifetime", "cooldown",
                              "hit count", "damage", "network", "visuals"])


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("client", type=Path, help="Read-only path to a supported local DNF.exe")
    print(json.dumps(run(parser.parse_args().client), indent=2))
