import unittest
import prepare_patch as p


def sacred_tokens():
    return [
        (3, '[name]'), (8, '<13::chn_name_10007370>'),
        (3, '[explain]'), (8, '<13::chn_explain_10007370>'),
        (3, '[grade]'), (0, 1),
        (3, '[rarity]'), (0, 1),
        (3, '[usable job]'), (6, '[all]'), (3, '[/usable job]'),
        (3, '[attach type]'), (6, '[free]'),
        (3, '[minimum level]'), (0, 1),
        (3, '[weight]'), (0, 1),
        (3, '[icon]'), (6, 'Item/stackable/material.img'), (0, 452),
        (3, '[stackable type]'), (6, '[material]'), (0, 0),
        (3, '[move wav]'), (6, 'PAPER_TOUCH'),
        (3, '[action type]'), (6, '[amplify protect equipment]'), (3, '[/action type]'),
    ]


class SacredAmplifyProtectPatchTests(unittest.TestCase):
    def test_replaces_only_explain_token_and_keeps_other_tokens(self):
        splices = p.build_explain_splice(sacred_tokens())
        self.assertEqual(1, len(splices))
        self.assertEqual(3, splices[0]['at'])
        self.assertEqual(1, splices[0]['deleteCount'])
        self.assertEqual([{'type': 6, 'string': p.EXPLAIN}], splices[0]['insert'])

    def test_rejects_non_free_attach_type(self):
        tokens = sacred_tokens()
        tokens[tokens.index((6, '[free]'))] = (6, '[account]')
        with self.assertRaises(ValueError):
            p.build_explain_splice(tokens)

    def test_rejects_wrong_action_or_stackable_type(self):
        tokens = sacred_tokens()
        tokens[tokens.index((6, '[amplify protect equipment]'))] = (6, '[protect equipment]')
        with self.assertRaises(ValueError):
            p.build_explain_splice(tokens)

        tokens = sacred_tokens()
        tokens[tokens.index((6, '[material]'))] = (6, '[waste]')
        with self.assertRaises(ValueError):
            p.build_explain_splice(tokens)

    def test_rejects_unknown_or_expiry_fields(self):
        for extra in [
            [(3, '[expiration date]'), (6, '2030-01-01 06:00:00')],
            [(3, '[trade limit]'), (0, 1), (6, '[account]')],
            [(3, '[usable period]'), (0, 30)],
        ]:
            with self.assertRaises(ValueError):
                p.build_explain_splice(sacred_tokens() + extra)

    def test_rejects_missing_or_duplicate_explain(self):
        tokens = sacred_tokens()
        del tokens[2:4]
        with self.assertRaises(ValueError):
            p.build_explain_splice(tokens)

        with self.assertRaises(ValueError):
            p.build_explain_splice(sacred_tokens() + [(3, '[explain]'), (6, 'dup')])


if __name__ == '__main__':
    unittest.main()
