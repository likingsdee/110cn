"""不依赖游戏资源的战法补丁边界测试。"""
import struct
import tempfile
import unittest
from pathlib import Path

from battlemage import build_candidate, digest, patch_skill, raise_generation_floor
from precencia_bundle import expand_casts, motions, retime
from precencia_probe import build_probe, insert_attack, insert_skills


TAGS = {1: '[level info]', 2: '[/level info]', 3: '[pvp]', 4: '[tool AttackRate Level Data]'}


class FormProbeTests(unittest.TestCase):
    names = {1: '[executable states]', 2: '[/executable states]', 3: '[stand]',
             4: '[dash]', 5: '[attack]', 6: '[jump]',
             7: '[executable skills]', 8: '[/executable skills]'}

    @staticmethod
    def block(*items):
        return b''.join(struct.pack('<Bi', *pair)
                        for pair in [(3, 1), *items, (3, 2)])

    def test_bundle_requires_b_and_only_expands_skills(self):
        prefix = bytes(65) + self.block((6, 3), (6, 4))
        ids = (112, 321, 117, 123, 125, 127, 304, 68, 396)

        def cast_list(values):
            return (struct.pack('<Bi', 3, 7) + b''.join(struct.pack('<Bi', 0, n) for n in values)
                    + struct.pack('<Bi', 3, 8))

        tail = struct.pack('<Bi', 0, 99)
        base = prefix + cast_list(ids[:2]) + tail
        result = expand_casts(base, self.names.get)
        self.assertEqual(result, prefix + cast_list(ids) + tail)
        for raw in (result, prefix, base + cast_list(ids), prefix + cast_list((112, 117))):
            with self.assertRaises(ValueError):
                expand_casts(raw, self.names.get)

    def test_bundle_motion_preserves_timing_and_rejects_wrong_sheet(self):
        tokens = [(3, 0, '[IMAGE EX]'), (0, 0, None), (0, 14, None)]
        for length in [50] * 25 + [18]:
            tokens.extend([(3, 0, '[DELAY]'), (0, length, None)])
        output, times = retime(tokens, 15)
        self.assertEqual(times, [round(540 * 50 * i / 1268) for i in range(1, 26)] + [540])
        self.assertEqual(sum(t[1] for t in output[4::2]), 540)
        with self.assertRaisesRegex(ValueError, 'outside IMG'):
            retime(tokens, 14)
        with self.assertRaisesRegex(ValueError, 'motion time'):
            retime(tokens[:-2], 15)
        with self.assertRaisesRegex(ValueError, 'not been reviewed'):
            motions(None, b'{}')

    def test_insert_single_token_and_preserve_remainder(self):
        base = self.block((6, 3), (6, 4))
        ref = self.block((6, 3), (6, 4), (6, 5))
        raw = struct.pack('<Bi', 0, 8) + base + struct.pack('<Bi', 0, 112)
        actual, offset = insert_attack(raw, ref, self.names.get)
        self.assertEqual(offset, 20)
        self.assertEqual(actual, raw[:20] + struct.pack('<Bi', 6, 5) + raw[20:])
        with self.assertRaisesRegex(ValueError, 'already applied'):
            insert_attack(actual, ref, self.names.get)

    def test_refuse_unexpected_state_lists(self):
        base = self.block((6, 3), (6, 4))
        ref = self.block((6, 3), (6, 4), (6, 5))
        for original, template in [(base + base, ref), (base[:-5], ref), (base[:-1], ref),
                                   (base, self.block((6, 3), (6, 4), (6, 6))),
                                   (base, self.block((6, 3), (6, 4), (0, 5)))]:
            with self.subTest(original=original, template=template), self.assertRaises(ValueError):
                insert_attack(original, template, self.names.get)

    def test_insert_skills_without_granting_attack(self):
        base = self.block((6, 3), (6, 4))
        ref = base + struct.pack('<BiBiBi', 3, 7, 0, 105, 3, 8)
        suffix = struct.pack('<Bi', 0, 42)
        new, offset = insert_skills(base + suffix, ref, self.names.get)
        self.assertEqual(offset, len(base))
        self.assertEqual(new, base + struct.pack('<BiBiBiBi', 3, 7, 0, 112, 0, 321, 3, 8) + suffix)
        for apply in (insert_skills, insert_attack):
            with self.assertRaisesRegex(ValueError, 'skill list'):
                apply(new, ref, self.names.get)

    def test_reject_ambiguous_or_changed_skill_template(self):
        base = self.block((6, 3), (6, 4))
        section = struct.pack('<BiBiBi', 3, 7, 0, 105, 3, 8)
        for extra in (b'', section[:-5], section * 2, struct.pack('<Bi', 0, 1) + section,
                      struct.pack('<BiBiBi', 3, 7, 0, 112, 3, 8),
                      struct.pack('<BiBiBi', 3, 7, 6, 105, 3, 8)):
            with self.subTest(extra=extra), self.assertRaises(ValueError):
                insert_skills(base, base + extra, self.names.get)
        with self.assertRaises(ValueError):
            insert_skills(self.block((6, 3), (6, 4), (6, 5)), base + section, self.names.get)

    def test_probe_refuses_in_place_or_modified_source(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            src = root / 'client' / 'Script.pvf'
            src.parent.mkdir()
            src.write_bytes(b'changed')
            for dest, reason in [(src.parent / 'probe', 'separate'), (root, 'new output'),
                                 (root / 'probe', 'unmodified')]:
                with self.assertRaisesRegex(ValueError, reason):
                    build_probe(src, None, dest)
            self.assertEqual(src.read_bytes(), b'changed')
            self.assertFalse((root / 'probe').exists())


class GenerationTests(unittest.TestCase):
    @staticmethod
    def data(rows, chance=(0, 600)):
        values = [(0, 0), (0, 270), chance, (0, 1035), (0, 450), (0, 5500)]
        block = [(3, 1), (0, 6), *values * rows, (3, 2)]
        return b''.join(struct.pack('<Bi', *pair) for pair in [*block, (3, 3), *block])

    def test_generation_only_raises_below_minimum_in_pve(self):
        raw = self.data(21)
        updated, changed = raise_generation_floor(raw, TAGS.get)
        self.assertEqual(changed, 21)
        before = list(struct.iter_unpack('<Bi', raw))
        for rank in range(21):
            before[4 + 6*rank] = (0, 1000)
        self.assertEqual(list(struct.iter_unpack('<Bi', updated)), before)
        with self.assertRaisesRegex(ValueError, 'already applied'):
            raise_generation_floor(updated, TAGS.get)

    def test_bad_probability_layout_and_missing_pvp(self):
        for raw, reason in [(self.data(20), 'layout'), (self.data(21, (2, 200)), 'probability'),
                            (self.data(21, (0, -1)), 'probability'), (self.data(21)[:645], 'PvP')]:
            with self.subTest(reason=reason), self.assertRaisesRegex(ValueError, reason):
                raise_generation_floor(raw, TAGS.get)


def fixture(width, values, refs):
    ranks = [(0, v) for v in values] * 70
    block = [(3, 1), (0, width), *ranks, (3, 2)]
    stream = [*block, (3, 3), *block]
    for col in refs:
        stream.extend([(3, 4), (0, col), (2, 0), (0, 1), (0, 0)])
    return b''.join(struct.pack('<Bi', *pair) for pair in stream)


def plan(raw, width, cols, refs):
    return dict(old_sha256=digest(raw), width=width, rates=[[x, 1] for x in refs],
                columns={str(c): [200 + c] * 70 for c in cols})


class BattleMagePatchTests(unittest.TestCase):
    def test_only_whitelisted_pve_attack_fields_change(self):
        raw = fixture(3, [100, 300, 200], [0])
        out, count = patch_skill(raw, TAGS.get, 13, plan(raw, 3, [0], [0]))
        self.assertEqual(count, 70)
        expected = bytearray(raw)
        for rank in range(70):
            struct.pack_into('<i', expected, 11 + 15 * rank, 200)
        self.assertEqual(out, expected)

    def test_duplicate_305_requires_equal_original_columns(self):
        raw = fixture(2, [100, 100], [0, 1, 0])
        out, count = patch_skill(raw, TAGS.get, 305, plan(raw, 1, [0], [0, 0]))
        self.assertEqual(count, 140)
        self.assertEqual(out[10:710], struct.pack('<Bi', 0, 200) * 140)
        self.assertEqual(out[710:], raw[710:])
        raw = fixture(2, [100, 99], [0, 1, 0])
        with self.assertRaisesRegex(ValueError, 'columns differ'):
            patch_skill(raw, TAGS.get, 305, plan(raw, 1, [0], [0, 0]))

    def test_reject_unknown_shape_or_different_semantics(self):
        for width, values, refs, why in [
            (2, [20, 30], [0], 'layout'),
            (3, [100, 300, 200], [1], 'attack indices'),
            (3, [250, 300, 200], [0], 'invalid attack'),
        ]:
            with self.subTest(why=why), self.assertRaisesRegex(ValueError, why):
                raw = fixture(width, values, refs)
                patch_skill(raw, TAGS.get, 13, plan(raw, 3, [0], [0]))

    def test_reject_wrong_entry_or_repeat(self):
        raw = fixture(3, [100, 300, 200], [0])
        reviewed = plan(raw, 3, [0], [0])
        patched, _ = patch_skill(raw, TAGS.get, 13, reviewed)
        with self.assertRaisesRegex(ValueError, 'source entry changed'):
            patch_skill(patched, TAGS.get, 13, reviewed)
        reviewed['columns']['0'].pop()
        with self.assertRaisesRegex(ValueError, 'incomplete'):
            patch_skill(raw, TAGS.get, 13, reviewed)

    def test_refuse_write_inside_client_and_reject_unreviewed_plan(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            src = root / 'client' / 'Script.pvf'
            donor = root / 'donor' / 'Script.pvf'
            bad = root / 'attacks.json'
            bad.write_bytes(b'{}')
            for folder, why in [(src.parent / 'test', 'separate'), (donor.parent / 'test', 'separate'),
                                (root, 'new directory'), (root / 'different', 'Unrecognized')]:
                with self.subTest(why=why), self.assertRaisesRegex(ValueError, why):
                    build_candidate(src, None, donor, bad, folder)
            self.assertEqual(list(root.iterdir()), [bad])


if __name__ == '__main__':
    unittest.main()
