"""Compare installed C6 against its C5 and B backups. Read-only x64 fragment replay."""
import argparse
import hashlib
import json
from pathlib import Path

import pefile

from precencia_lab import ACTOR, FORM, PARAM, SLOT, require
from test_pierce_loop import check_followup
from test_precencia_input import InputTrial, check_inputs, effect_path, input_paths
from test_transition_paths import REQUEST, Transition, event, rates

STATE, SOURCE, PHASE = ACTOR + 0x41BC, ACTOR + 0x1337C, ACTOR + 0xFE1C
EDITS = ((0x1684501, 21), (0x168456B, 6), (0x168457F, 46), (0x16845E0, 21),
         (0x1684653, 70), (0x1685B87, 53))
EXPECTED = 'E8D8EE1211CD400C2451034EB46F118C82583F31CA1D48A6199BE5CD9937AA0F'


class StageTrial(InputTrial):
    ranges = InputTrial.ranges + (
        (0x168122D, 0x168125A), (0x1B0F35A, 0x1B0F370), (0x4F81A39, 0x4F81A53),
        (0x4F9E185, 0x4F9E220), (0x4F9E2C1, 0x4F9E2C8),
        (0x4F9FEC1, 0x4F9FF13),
        (0x4A3AD01, 0x4A3AD16), (0x4A3AEA9, 0x4A3AECC),
        (0x4A3AFAD, 0x4A3AFD0), (0x4A3B0C6, 0x4A3B0EF),
    )

    def rush(self, state, source):
        self.put(STATE, state, 4)
        self.put(PARAM + 16, PARAM + 72)
        self.put(PARAM + 64, 0, 4)
        self.put(PARAM + 68, source, 4)
        # Execute the phase-0 reads, including the source assignment, on both action paths.
        start, stop = ((0x4F9E185, 0x4F9E2C8) if state == 35 else (0x4F9FEC1, 0x4F9FF13))
        self.run(start, (stop,), R8=PARAM, R14=ACTOR)
        require(self.get(SOURCE) == source, "Missing source assignment")

    def next_branch(self, state):
        if state == 61:
            return self.run(0x4F81A39, (0x4F81A53, 0x4F81ACF), R13=STATE, R15=ACTOR)
        if state == 174:
            return self.run(0x1B0F35A, (0x1B0F403, 0x1B0F370), RCX=ACTOR)
        return self.run(0x168122D, (0x16815A0, 0x16814C4, 0x16813E8, 0x16812C2, 0x168125A), RCX=ACTOR)


def compare(image, six, dance=False):
    context = ACTOR + 0xF8D0
    for state in (0, 60, 61, 103, 174, 181, 182, 0x13C, 0x1AE):
        t = StageTrial(image)
        t.put(STATE, state, 4)
        t.press("events" if state in (60, 61, 103, 174, 181) else "action")
        require(t.command_output == ([0] if six and state in (60, 174) else [context]), "Command output")
    t = StageTrial(image)
    # Two shortcut rows and command input. Stop before host callbacks; use a non-empty
    # command vector to demonstrate what would happen to a held source key.
    for output in (0, context):
        for row, start, end in ((0x6F, 0x4A3AEA9, 0x4A3AECC), (0x7D, 0x4A3AFAD, 0x4A3AFD0)):
            t.put(PARAM + row, 1, 1)
            t.put(context + 8, SLOT)
            t.put(context + 16, SLOT + 16)
            stop = t.run(start, (end, 0x4A3B0B9), RDI=output, RSI=PARAM, R12=0)
            require(t.read("R15D") == 4 and stop == (end if output else 0x4A3B0B9), "Shortcut branch")
            require(t.get(context + 16, 8) == SLOT + (0 if output else 16), "Command vector overwritten")
        stop = t.run(0x4A3AD01, (0x4A3AD16, 0x4A3AE33), RDI=output, EAX=1)
        require(stop == (0x4A3AD16 if output else 0x4A3AE33), "Command branch")
        t.put(context + 16, SLOT + 16)
        t.put(SLOT, 68, 4)
        t.run(0x4A3B0C6, (0x4A3B0EF,), RDI=output)
        require(t.get(SLOT) == (31 if output else 68), "Unexpected held command write")
    for state in (35, 99):
        for source in (14, 68, 0, 0x144, 0xFFFFFFFF):
            t = StageTrial(image)
            t.rush(state, source)
            accepted = six and source == 68
            t.press("events" if accepted else "action")
            require(t.command_output == ([0] if accepted else [context]), "Shared action input changed")
            require(t.get(STATE) == state and t.get(SOURCE) == source, "Rush replaced")
            if accepted:
                require(t.consume_form_event(), "Missing form")
                t.press("blocked")
        for gate in ("eligible", "pressed", "allowed"):
            t = StageTrial(image)
            t.rush(state, 68)
            setattr(t, gate, False)
            t.press("denied" if gate == "allowed" else "blocked")
    for state in (0x123, 0x163, 0x80000023, 0x80000063):
        t = StageTrial(image)
        t.put(STATE, state, 4)
        t.put(SOURCE, 68, 4)
        t.press("action")

    cases = {61: [0x4F81A53, 0x4F81ACF], 174: [0x1B0F403, 0x1B0F370],
             181: [0x16815A0, 0x16814C4, 0x16813E8, 0x16812C2, 0x168125A]}
    for state, targets in cases.items():
        for phase, target in enumerate(targets):
            t = StageTrial(image)
            t.put(STATE, state, 4)
            t.put(PHASE, phase, 4)
            require(t.next_branch(state) == target, "Bad initial stage")
            t.press("events")
            for delivery in range(2):
                require(t.consume_form_event(expected_phase=phase if six else 0), "Effect inactive")
                require(t.get(STATE) == state and t.next_branch(state) == (target if six else targets[0]),
                        "Unexpected phase after original or duplicate delivery")
            t.press("blocked")
    # Exercise every byte-sized action and high-bit aliases. Nonzero events still reach the
    # original consumer, including value 2 which can request an exit from form.
    t = Transition(image)
    t.record_effect_calls = True
    for state in (*range(256), 0x13D, 0x167, 0x1AE, 0x1B5, 0x80000067, 0xFFFFFFFF):
        for payload in (0, 1, 3, 0xFFFFFFFF):
            t.calls.clear()
            t.put(STATE, state, 4)
            t.put(PHASE, 9, 4)
            t.put(SLOT, payload, 4)
            t.run(0x1685B30, (0x1685E34,), RCX=FORM, EDX=397, R8=SLOT)
            keep = six and payload == 0 and (state in cases or (dance and state == 103))
            require(t.get(PHASE) == (9 if keep else payload), "Phase write escaped scope")
            require(t.calls == ([0x1685BBF, 0x1685BC7] if payload == 0 else []), "Effect call order")
    event(image, 2, (True, True), REQUEST, [0x1685C26])
    event(image, 2, (False,), 0x1685D48, [0x1685C26])


def check(directory):
    result, original, five = check_inputs(directory, "DNF.exe.bm-before-C6")
    data = (directory / "DNF.exe").read_bytes()
    old = memoryview(five.__data__)
    require(len(old) == len(data), "Size changed")
    cursor = 0
    for pos, length in EDITS:
        require(five.get_offset_from_rva(pos) == pos and old[cursor:pos] == memoryview(data)[cursor:pos]
                and old[pos:pos+length] != data[pos:pos+length], "Missing or unrelated edit")
        cursor = pos + length
    require(old[cursor:] == memoryview(data)[cursor:], "Unexpected trailing edit")
    digest = hashlib.sha256(data).hexdigest().upper()
    if result['candidate'].startswith('E5759FD8'):
        require(digest == EXPECTED, "Unverified C6 snapshot")
    else:
        raise ValueError("C6 replay requires a reviewed digest for this additional build")
    six = pefile.PE(data=data, fast_load=True)
    compare(five, False)
    compare(six, True)
    input_paths(six, True)
    for source in (112, 321):
        rates(six, source)
    result.update(c5=result['candidate'], candidate=digest, rush=[35, 99], protected=[61, 174, 181],
                  simulations=[effect_path(six, outcome) for outcome in ("active", "decline", "clear")])
    return check_followup(result, six)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path)
    print(json.dumps(check(parser.parse_args().directory), indent=2))
