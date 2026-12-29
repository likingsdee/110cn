"""Build and replay the 362 final test set directly from 0D0DF6E9."""
import json
from pathlib import Path
import tempfile
from contextlib import ExitStack
import mmap
from battle_review import BASE
from battle_362_palette import OriginalFilm
import battle_362 as core
import battle_362_audio as audio
import battle_362_exact as exact
import battle_362_static as tables
import battle_362_clone as clone
import battle_362_dynamics as dynamics
from battle_ten import check, digest

OUT = core.LAB / 'BattleMage-Final362'
EXTRA = (exact, audio, clone, dynamics, tables)
GROWTH = dynamics.ENTRY + dynamics.SIZE - core.SIZE


class FileViews(ExitStack):
    """Bound the peak commit charge while the two archives are compared."""
    baseline = BASE / 'Script.pvf'

    def view(self, f):
        return self.enter_context(mmap.mmap(f.fileno(),0,access=mmap.ACCESS_READ))

    def open(self, p):
        return self.view(self.enter_context(p.open('rb')))

    def temporary(self, data):
        f = self.enter_context(tempfile.TemporaryFile(dir=OUT))
        f.write(data)
        f.flush()
        return self.view(f)


def program():
    return core.program(EXTRA, GROWTH)


def replay(raw, image, dest):
    import test_battle_362_slash as slash
    import test_battle_362_scene as scene
    import test_battle_362_clone as copies
    import test_battle_362_chaser as chaser
    import test_battle_362_exact as numbers
    import test_battle_362_static as static
    import test_battle_362_credit as cooldown
    import test_battle_362_audio as sounds
    import test_battle_362_dynamics as actors
    for mod in (clone, audio, dynamics):
        mod.verify_exe(image)
    scene.replay(raw,image)
    print('PASS 406', slash.run(raw,image))
    slash.negative_tests(bytearray(raw))
    print('PASS 398 clone', copies.replay(image))
    sounds.replay(image)
    print('PASS exact', numbers.replay(image))
    static.replay(image)
    cooldown.replay(image)
    actors.replay(image)
    with tempfile.TemporaryDirectory(dir=dest) as folder:
        p = Path(folder) / 'candidate.bin'
        p.write_bytes(image)
        chaser.test_chaser(p)


def verify(a, b, raw, image, motion, dest):
    dynamics.verify_motion(motion)
    audio.verify(a,b,dest)
    checks = exact.verify(a,b,dest,image)
    check(checks['exe_readback'], 'no final EXE')
    print('PASS', checks)
    replay(raw,image,dest)
    checks['executable'] = digest(image)
    checks['effects'] = audio.OUTPUT
    (dest/'integrated.json').write_text(json.dumps(checks, indent=2),encoding='utf8')


if __name__ == '__main__':
    OUT.mkdir(parents=True,exist_ok=True)
    with FileViews() as cache:
        core.build(OUT/'pvf', out=OUT, extra=EXTRA, growth=GROWTH, verify=verify,
                   movie=OriginalFilm, cache=cache, tables=(tables,))
