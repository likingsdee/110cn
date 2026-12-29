"""Replay the C6/C7 dance phase dispatch on the reviewed offline client pair."""
import argparse
import hashlib
import json
from pathlib import Path

import pefile

from precencia_lab import ACTOR, FORM, PARAM, SLOT, require
from test_pierce_loop import check_followup
from test_precencia_input import effect_path, input_paths
from test_precencia_six import EXPECTED, PHASE, STATE, StageTrial, compare
from test_transition_paths import Transition, rates


SEVEN = '9AC4A648645ED6DAE91C68AC21B1FE48D12F14AB9A45EF32B2FC03128AAD9262'
TICKS = (0x2A08544, 0x2A087F3, 0x2A08944, 0x2A08A95, 0x2A08C6F, 0x2A08DC0, 0x2A08F11,
         0x2A09062, 0x2A091C3, 0x2A09313, 0x2A09463, 0x2A0958D, 0x2A096B3)
MOTIONS = (0x2A09BD2, 0x2A09C70, 0x2A09D9B, 0x2A09E51, 0x2A09F22, 0x2A09FAF, 0x2A0A03D,
           0x2A0A047, 0x2A0A0D5, 0x2A0A222, 0x2A0A25E, 0x2A0A2E2, 0x2A0A323)


class Dance(StageTrial):
    ranges = StageTrial.ranges + (
        (0x2A08521, 0x2A08544), (0x2A09744, 0x2A09778), (0x2A09B2B, 0x2A09B71),
        (0x2A09BB6, 0x2A09BD2), (0x2A0A424, 0x2A0A458),
    )

    def start_phase(self, phase):
        # Only the two owner fields are read from this stand-in. Stop before virtual calls.
        self.put(STATE, 103, 4)
        self.put(PARAM + 64, phase, 4)
        self.put(PHASE, 0xFFFFFFFF, 4)
        self.run(0x2A09B2B, (0x2A09B71,), RBX=PARAM, R14=FORM)
        require(self.get(PHASE) == phase and self.read("RSI") == phase, "Dance stage write")
        require(self.run(0x2A09BB6, MOTIONS) == MOTIONS[phase], "Dance motion selection")

    def tick(self):
        return self.run(0x2A08521, TICKS, RCX=ACTOR)


def dance(image, preserve):
    observed = []
    for phase, target in enumerate(TICKS):
        t = Dance(image)
        t.start_phase(phase)
        require(t.tick() == target, "Initial stage mismatch")
        t.press("events")
        after = phase if preserve else 0
        for _ in range(2):
            require(t.consume_form_event(expected_phase=after), "Form activation")
            require(t.get(STATE) == 103 and t.tick() == TICKS[after], "Unexpected next dance branch")
        t.press("blocked")
        observed.append(t.get(PHASE))
    t = Transition(image)
    t.record_effect_calls = True
    t.put(STATE, 103, 4)
    t.put(PHASE, 6, 4)
    t.put(SLOT, 0, 4)
    t.run(0x1685B30, (0x1685E34,), RCX=FORM, EDX=304, R8=SLOT)
    require(t.get(PHASE) == 6 and not t.calls, "Foreign event mutated phase")
    return observed


def check(directory):
    old = (directory / 'DNF.exe.bm-before-C7').read_bytes()
    data = (directory / 'DNF.exe').read_bytes()
    before, after = (hashlib.sha256(b).hexdigest().upper() for b in (old, data))
    require((before, after) == (EXPECTED, SEVEN), "Unreviewed C6 / C7 pair")
    start, end = 0x1685B7B, 0x1685BAC
    require(len(data) == len(old) and old[:start] == data[:start] and old[start:end] != data[start:end]
            and memoryview(old)[end:] == memoryview(data)[end:], "Unexpected edit")
    six, seven = (pefile.PE(data=b, fast_load=True) for b in (old, data))
    require(all(im.get_offset_from_rva(start) == start for im in (six, seven)), "Unexpected mapping")
    result = dict(c6=before, candidate=after, c6_after=dance(six, False), c7_after=dance(seven, True),
                  protected=[61, 103, 174, 181], deliveries_per_phase=2)
    compare(six, True)
    compare(seven, True, dance=True)
    input_paths(seven, True)
    for source in (112, 321):
        rates(seven, source)
    result['simulations'] = [effect_path(seven, outcome) for outcome in ("active", "decline", "clear")]
    return check_followup(result, seven)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('directory', type=Path)
    print(json.dumps(check(parser.parse_args().directory), indent=2))
