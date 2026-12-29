"""Run C10 motion choices and C8.3/C9 skill regressions on the installed lab image."""
import argparse
from hashlib import sha256
from pathlib import Path

from build_battle_nine import SOURCE, blocks
from test_battle_nine import (Replay, TARGET, spear, mastery, warp, x, PressReplay,
                              delayed, input_checks, coefficient, last_orb, refresh,
                              approval, hit_supply, hits, ordinary, projectile, isolated, casts)

RESULT = '6522dc8f03f7d04d41ac9edb5f19de82506244213f49b9a405c306a22a09c012'


def motions(t, human_start):
    for form, start, end in ((0, human_start, 58), (1, 373, 375)):
        t.run(0x4fa6d1f, 0x4fa6d41, 0x4fa6d75, RAX=form)
        assert t.u.reg_read(x.UC_X86_REG_R8D) == start
        stop = t.run(0x4fa763a, 0x4fa765c, 0x4fa767a, RAX=form)
        if stop == 0x4fa767a:
            t.run(0x4fa76d1, 0x4fa76df)
        assert t.u.reg_read(x.UC_X86_REG_R8D) == end


def main(source, installed):
    image = bytearray(source.read_bytes())
    assert sha256(image).hexdigest() == SOURCE
    for pos, block in list(blocks(image)):
        image[pos:pos+len(block)] = block
    assert sha256(image).hexdigest() == TARGET
    motions(Replay(image), 12)
    assert image[0x4fa6d71] == 12
    image[0x4fa6d71] = 57
    assert sha256(image).hexdigest() == RESULT and image == installed.read_bytes()
    replay = Replay(image)
    motions(replay, 57)
    print('PASS C9 -> C10 human start 12 -> 57, human finish 58, transformed 373 -> 375')
    spear(replay)
    mastery(replay)
    warp(replay)
    chaser = PressReplay(image)
    delayed(chaser)
    input_checks(chaser, True)
    coefficient(chaser, True)
    last_orb(chaser, True)
    for test in (refresh, approval, hit_supply, hits, ordinary, projectile, isolated):
        test(chaser)
    casts(chaser, failed_requests=1)
    print('PASS C10', RESULT)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('source', type=Path)
    parser.add_argument('installed', type=Path)
    main(**vars(parser.parse_args()))
