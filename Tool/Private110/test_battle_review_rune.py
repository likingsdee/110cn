"""Lab-only, offline tests. Equipment application and actor clock are fixtures.

Read the actual 112 skill and option rows, not a hard-coded count of two.
Exercise the installed Stage controller with the existing isolated Charges
harness. This does not start the game or test network/UI activation.
"""
from pathlib import Path
import sys

from battle_stage import ROOT, LAB
from battle_ten import restore, digest, tokens, check
from battle_stage_talisman import DRAGON, UNIQUE, SKILL, decode, options
from battle_review_rune import ATTACK, CAPACITY
from test_battle_stage_talisman import Charges

STAGE_EXE = '2f66ef2f9acbae5dbf77948c141267354aab26585835b32e90bfbd70e2f70176'


def configuration(b, item, activated):
    if item is None:
        return 0, 0, []
    seq = decode(b, tokens(b, DRAGON[item][0]))
    split = seq.index('[add talisman option]')
    buffs = options(seq[:split])+(options(seq[split:]) if activated else [])
    cap = cd = 0
    power = []
    for group in buffs:
        for job, skill, mode, table, column, op, strength in group:
            assert (job, skill, mode) == ('[mage]', 112, '[all]')
            if (table, column, op) == ('[level]', CAPACITY, '+'):
                cap += strength
            elif (table, column, op) == ('[cooltime]', 0, '%'):
                cd += strength
            else:
                assert (table, column, op) == (ATTACK, 0, '%')
                power.append(strength)
    return cap, cd, power


def replay(b):
    check(__debug__, 'Do not strip fixture assertions')
    image = (LAB/'BattleMage-Stage/pvf/DNF.exe').read_bytes()
    check(digest(image) == STAGE_EXE, 'Expected Stage Lab fixture')
    t = Charges(image, {})
    rows = decode(b, tokens(b, SKILL))
    levels = rows[rows.index('[level info]')+2:rows.index('[/level info]')]
    base_cd = rows[rows.index('[cool time]')+1]
    assert base_cd == 50000 and len(levels) == 420
    cases = [(None, False)] + [(item, on) for item in DRAGON for on in (False, True)]
    for item, on in cases:
        increase, cd, power = configuration(b, item, on)
        if item in UNIQUE:
            assert (increase, cd, power) == (1, -10 if on else 0,
                                             [-42.5]+([UNIQUE[item]] if on else []))
        elif item and on:
            assert (increase, cd, power) == (0, -11, [14 if item == 100400845 else 10])
        else:
            assert (increase, cd, power) == (0, 0, [])
        ms = base_cd*(100+cd)//100
        for rank in range(70):
            assert levels[rank*6+CAPACITY] == 1
        for form in (0, 1):
            for rank in (0, 20, 69):
                t.reset()
                t.count = levels[rank*6+CAPACITY] + increase
                t.release(100000, ms, form=form)
                assert t.impacts == 1
                if item not in UNIQUE:
                    assert t.credits == [] and t.remaining(105000) == ms-5000
                    continue
                assert t.remaining(105000) <= 0
                t.release(105000, ms, form=1-form)
                assert t.impacts == 1 and t.credits == [ms, ms//2+5000]
                ready = 100000+ms//2
                assert t.remaining(ready-1) == 1 and t.remaining(ready) == 0
                # Remove just the equipment. No credit may survive on a
                # subsequent cast even if the owner/skill identity matches.
                t.count = levels[rank*6+CAPACITY]
                t.release(ready, base_cd, form=form)
                assert t.impacts == 1 and len(t.credits) == 2
                assert t.remaining(ready+5000) == base_cd-5000
    print('PASS 112, 70 base ranks, 9 equipment states, two forms, 54 sequences. '
          'One impact per release. No credits without unique or after removal. '
          '25s / 22.5s sequential recovery. Equipment modifiers simulated.')


if __name__ == '__main__':
    candidate = Path(sys.argv[1]).resolve(strict=True)
    check(candidate.is_relative_to(LAB.resolve()), 'Use a Lab candidate')
    env = restore.pvf.Client100Envelope((ROOT/'input/sk.dat').read_bytes(),
                                        ROOT/'server/Server/Data/Client110Profile.json')
    replay(restore.pvf.Archive(candidate.read_bytes(), env))
