"""Offline controller regression using the published PVF's skill 123 values.

The original C8 harness mocks the game's skill reader with a constant and a
sentinel. Here it returns the actual table value times the controller's scale.
Does not measure in-game damage or launch the game.
"""
import argparse
from pathlib import Path
import pefile
from battle_ten import restore, digest, check
from battle_eleven import decoded
from test_battle_ten_one import OUTPUT, PressReplay
from test_chaser_eight import BASE, POWER, SUPER, FINISH, TARGET, UNTIL, MASK, reg
from test_precencia_seven import dance, compare, input_paths


class RankInput(PressReplay):
    def step(self, cpu, address, size, unused):
        super().step(cpu, address, size, unused)
        if address-BASE == POWER:
            cpu.reg_write(reg.UC_X86_REG_RAX, int(self.row*self.scale))


def run(fixture, candidate):
    root = Path(__file__).resolve().parents[3]
    raw = fixture.read_bytes()
    check(digest(raw)==OUTPUT, 'Expected C10.1 reference controller')
    env = restore.pvf.Client100Envelope((root/'input/sk.dat').read_bytes(),
                                        root/'server/Server/Data/Client110Profile.json')
    a = restore.pvf.Archive(candidate.read_bytes(),env)
    t = decoded(a,3551125)
    i = t.index('[level info]')+2
    rows = t[i:t.index('[/level info]'):7]
    check(len(rows)==70 and rows[0]==6865 and rows[-1]==54909,'Expected C12 power')
    trial = RankInput(raw)
    for level,power in enumerate(rows,1):
        for count in range(11):
            trial.reset(count)
            trial.row = power
            trial.run(SUPER, FINISH)
            used = min(9,max(2,count))
            check(abs(trial.scale-(18+used)/20)<1e-6,'Super scale')
            check(trial.launches==[(used,int(power*trial.scale))] and trial.auth==[123] and
                  trial.refills==max(0,2-count), 'Wrong cast '+str((level,count)))
            check(not trial.get(TARGET) and trial.get(UNTIL,4)==MASK,'Stale hit')
            trial.run(SUPER, FINISH)
            check(len(trial.launches)==len(trial.auth)==1,'Second use of one hit')
    print('PASS C12 70 ranks x 11 orb counts: refill, limit, scale, power, single use.',flush=True)
    trial.reset(9)
    trial.level[395] = 1
    trial.put(TARGET,0)
    trial.run(SUPER,FINISH,0x4f81961)
    check(not trial.launches and not trial.auth,'Unexpected target selection, recheck 395')
    print('OPEN 395: known no-target branch does not acquire an enemy in this controller.',flush=True)
    im = pefile.PE(data=raw,fast_load=True)
    phases = dance(im,True)
    check(phases==list(range(13)), 'Dance phases')
    compare(im, True, dance=True)
    input_paths(im, True)
    print('PASS C7 inputs, transform phase protection and 13 dance phases on C10.1 controller.')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--fixture',type=Path,required=True)
    parser.add_argument('--candidate',type=Path,required=True)
    run(**vars(parser.parse_args()))
