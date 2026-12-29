"""Compile C++17 static assertions derived from isolated 110CN x64 decisions."""
import argparse
from collections import Counter
from itertools import product
import json
from pathlib import Path
import subprocess
import tempfile

import unicorn as uc

from precencia_lab import ACTOR, BASE, CLUSTER, EFFECT, FORM, PARAM, REF, Trial, read_image, require

SMASH = 0x127000
OTHER = 0x127800


class Decisions(Trial):
    entries = Trial.entries + (0x2A3CAD0, 0x4F69B00, 0x1685620)
    ranges = Trial.ranges + (
        (0x168634B, 0x168638E), (0x1686453, 0x168645E),
        (0x2A3CAD0, 0x2A3CBBE), (0x2A3D54E, 0x2A3D57B),
        (0x2A3D5BA, 0x2A3D5CB), (0x4F69A70, 0x4F69A9B),
        (0x4FA6C22, 0x4FA6C32), (0x4FA6D17, 0x4FA6D75),
        (0x4FA6DCF, 0x4FA6DD8), (0x4FA757F, 0x4FA7585),
        # Keep the epilogue through its return so the emulator can decode the
        # last block without fetching the next page. Stop at its first instruction.
        (0x4FA7FAE, 0x4FA7FDE),
    )

    def __init__(self, image):
        super().__init__(image)
        # 117 has its own table and a cached mage pointer. OTHER is a stand-in
        # implementing the flag reader, not an identification of the actual type.
        table = 0x7E83E90
        self.cpu.mem_map(BASE + (table & ~4095), 8192, uc.UC_PROT_READ)
        self.cpu.mem_write(BASE + table, image.get_data(table, 0x800))
        self.put(SMASH, BASE + table)
        self.put(SMASH + 0x68, REF)
        self.put(SMASH + 0x70, ACTOR + 0x30)
        self.put(OTHER, self.get(EFFECT, 8))
        self.put(ACTOR + 0x12C90, OTHER)
        self.found, self.level = True, 1
        self.state, self.input_value, self.cast = 1, 0, 1

    def step(self, cpu, address, size, _):
        pc = address - BASE
        # Preserve raw host return values. 397 requires exactly 1 at the
        # final check, whereas 117 tests the low byte for nonzero.
        if pc in self.stops:
            return super().step(cpu, address, size, _)
        if pc in (0x168451C, 0x2A3CB2B):
            self.set(EAX=self.state)
        elif pc in (0x1684571, 0x2A3CB57):
            self.set(EAX=self.input_value & 0xffffffff)
        elif pc in (0x16845D3, 0x2A3CB8F):
            self.set(EAX=self.cast)
        elif pc == 0x2A3CB3F:
            self.set(RAX=REF)
        elif pc == 0x4F69B11:
            require((self.read("EDX"), self.read("R8D")) == (182, 397), "Wrong pair")
            self.set(RAX=FORM if self.found else 0)
        elif pc == 0x4F69B21:
            self.set(EAX=self.level & 0xffffffff)
        elif pc == 0x1686315:
            pass  # motion selection only, not the shared actor parameter writes
        else:
            return super().step(cpu, address, size, _)
        self.set(RIP=address + size)

    def arguments(self, values):
        self.put(PARAM + 16, PARAM + 64 + 4 * len(values))
        for i, value in enumerate(values):
            self.put(PARAM + 64 + 4*i, value & 0xffffffff, 4)

    def pierce(self, phase, previous):
        self.put(ACTOR + 0x129F8, phase & 0xffffffff, 4)
        self.put(ACTOR + 0x12ABC, previous, 4)
        # Follow the phase dispatch and then the motion decision independently.
        # Calls that prepare damage/visuals between those slices are out of scope.
        branch = self.run(0x4FA6C22, (0x4FA6C32, 0x4FA6DD8, 0x4FA7570, 0x4FA7585, 0x4FA7FAE),
                          R12=ACTOR)
        if branch == 0x4FA6C32:
            pos = self.run(0x4FA6D17, (0x4FA6D41, 0x4FA6D75), R12=ACTOR)
            index = self.read("R8D")
            if pos == 0x4FA6D41:
                self.run(0x4FA6D5A, (0x4FA6D6A,), R12=ACTOR, R15=0)
        elif branch == 0x4FA6DD8:
            index = self.motion("loop")
        elif branch == 0x4FA7570:
            index = self.read("R8D")
        elif branch == 0x4FA7585:
            index = self.motion("end")
        else:
            index = -1
        return index, self.get(ACTOR + 0x12ABC)


def cases(image):
    t = Decisions(image)
    for link, alive, obj, flag in product((0, 1), (0, 1), (0, 1), (0, 1, 255)):
        t.put(FORM + 0x260, REF + 32 if link else 0)
        t.put(REF + 40, alive, 4)
        t.put(FORM + 0x268, EFFECT if obj else 0)
        t.put(EFFECT + 0xDC, flag, 1)
        effect = f"FormEffect{{{link},{alive},{obj},{flag}}}"
        t.run(0x1685620, (0x1685655, 0x168565C), RCX=FORM)
        yield "effect", f"{effect}.active() == {t.read('AL')}"
        for found, level in ((False, 1), (True, -1), (True, 0), (True, 1)):
            t.found, t.level = found, level
            t.run(0x4F69B00, (0x1685655, 0x168565C, 0x4F69B3E), RCX=ACTOR)
            yield "lookup", f"useFormMotion({int(found)},{level},{effect}) == {t.read('AL')}"
        req = t.request()
        yield "397_effect", f"precenciaRequest({{1,0,1}},{effect}) == {req[0] if req else 0}"

    t = Decisions(image)
    for t.state, t.input_value, t.cast in product((0, 1, 2), (-2, -1, 0, 1), (0, 1, 2)):
        checks = f"CastChecks{{{t.state},{t.input_value},{t.cast}}}"
        req = t.request()
        yield "397_input", f"precenciaRequest({checks},{{}}) == {req[0] if req else 0}"
        for mage, other, marker in product((0, 1), (0, 1), (0, 1)):
            t.put(SMASH + 0x260, ACTOR if mage else 0)
            t.put(OTHER + 0xDC, other, 1)
            t.put(SMASH + 0x258, marker, 1)
            pos = t.run(0x2A3CAD0, (0x2A3CBBE, 0x2A3CBD0), RCX=SMASH)
            action = 0 if pos == 0x2A3CBD0 else t.read("EDX")
            call = f"twinkleSmashRequest({checks},{mage},{other},{marker})"
            yield "117_input", f"{call}.action == {action} && {call}.nextMarker == {t.get(SMASH+0x258,1)}"

    t = Decisions(image)
    for form in (0, 1):
        t.put(EFFECT + 0xDC, form, 1)
        for mage in (0, 1):
            t.put(SMASH + 0x260, ACTOR if mage else 0)
            t.run(0x2A3D54E, (0x2A3D57B, 0x2A3D5CB), R12=SMASH)
            yield "117_motion", f"twinkleSmashMotion({mage},{form}) == {t.read('R8D')}"
        for phase, loop in product((-1, 0, 1, 2, 3, 4), (0, 1, 2, 3, 0xffffffff)):
            motion, after = t.pierce(phase, loop)
            call = f"pierceMotion({phase},{form},{loop}u)"
            yield "112_motion", f"{call}.index == {motion} && {call}.nextLoop == {after}u"
        for second in (False, True):
            yield "112_finish", f"pierceFinishArgument({form}) == {t.finish_arg(second)}"
        for n, values in enumerate(((), (-1,), (0,), (1,), (2,), (2, -1), (2, 0), (2, 1), (3,))):
            t.arguments(values)
            args = f"arg{form}_{n}"
            yield "array", f"constexpr int32_t {args}[] = {{{','.join(map(str, values)) or '0'}}};"
            t.put(FORM + 0x2F2, 9, 1)
            pos = t.run(0x1686260, (0x16869AD, 0x168643B, 0x168638E, 0x168645E, 0x1686471),
                        RCX=FORM, R8=PARAM)
            motion = {0x16869AD: -2, 0x168643B: -1}.get(pos, t.read("EDX"))
            call = f"precenciaMotion({args},{len(values)},9)"
            yield "397_motion", f"{call}.index == {motion} && {call}.flagBeforeMotion == {t.get(FORM+0x2F2,1)}"
            t.put(CLUSTER + 0x2B0, 0x3ca5, 2)
            pos = t.run(0x23CD1C0, (0x23CD39F, 0x23CD394, 0x23CD288, 0x23CD336), RCX=CLUSTER, R8=PARAM)
            motion = {0x23CD39F: -2, 0x23CD394: -1}.get(pos, t.read("EDX"))
            call = f"clusterMotion({args},{len(values)},{form},0x3ca5)"
            yield "321_motion", f"{call}.index == {motion} && {call}.markers == {t.get(CLUSTER+0x2B0,2)}"


def verify(client, zig):
    digest, image = read_image(client)
    counts = Counter()
    lines = ['#include "motion_model.hpp"', 'using namespace bm110;']
    for group, result in cases(image):
        if group == "array":
            lines.append(result)
        else:
            counts[group] += 1
            lines.append(f'static_assert({result}, "{group} #{counts[group]}");')
    with tempfile.TemporaryDirectory(prefix="bm110-motion-") as tmp:
        source = Path(tmp) / "decisions.cpp"
        source.write_text("\n".join(lines) + "\n", encoding="ascii")
        subprocess.run([zig, "c++", "-std=c++17", "-Wall", "-Wextra", "-Werror", "-c",
                        "-I", str(Path(__file__).resolve().parent), str(source),
                        "-o", str(source.with_suffix(".obj"))], check=True, timeout=120)
    return dict(sha256=digest, comparisons=sum(counts.values()), groups=counts)


if __name__ == "__main__":
    args = argparse.ArgumentParser(description=__doc__)
    args.add_argument("client", type=Path, nargs="+")
    args.add_argument("--zig", default="zig")
    opts = args.parse_args()
    print(json.dumps([verify(client, opts.zig) for client in opts.client], indent=2))
