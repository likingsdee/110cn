import unittest
import prepare_patch as p


def item():
    return [(3,'[name]'),(6,'Synthetic fatigue'),(3,'[attach type]'),(6,'[account]'),
            (3,'[stackable type]'),(6,'[expert town potion]'),(0,0),
            (3,'[action type]'),(6,'[add fatigue]'),(0,156),(3,'[/action type]'),
            (3,'[total usable count]'),(0,1),(3,'[cool time]'),(0,86400000),
            (3,'[expiration date]'),(6,'2030-01-01 06:00:00')]


class PolicyTests(unittest.TestCase):
    def test_retains_effect_binding_expiry_and_retires_limits(self):
        result=p.rewrite_item(123,item())
        self.assertNotIn((3,'[total usable count]'),result)
        at=result.index((3,'[cool time]'))
        self.assertEqual((0,0),result[at+1])
        for pair in [(6,'[account]'),(6,'2030-01-01 06:00:00'),(6,'[add fatigue]'),(0,156)]:
            self.assertIn(pair,result)

    def test_unreviewed_effect_and_conflicting_binding_refused(self):
        for extra in [[(3,'[hp recovery]'),(0,30)],[(3,'[attach type]'),(6,'[free]')]]:
            with self.assertRaises(ValueError): p.rewrite_item(123,item()+extra)

    def test_native_reusable_flag_retained(self):
        source=item()+[(3,'[impossible contents]'),(6,'delete booster'),(3,'[/impossible contents]')]
        source[source.index((6,'[expert town potion]'))]=(6,'[unlimited waste]')
        self.assertIn((6,'delete booster'),p.rewrite_item(123,source))

    def test_duplicate_content_flags_are_combined_without_loss(self):
        source=item()+[(3,'[impossible contents]'),(6,'gift'),(3,'[/impossible contents]'),
                       (3,'[impossible contents]'),(6,'ban redeemitem'),(3,'[/impossible contents]')]
        result=p.rewrite_item(123,source)
        self.assertEqual(1,result.count((3,'[impossible contents]')))
        self.assertIn((6,'gift'),result);self.assertIn((6,'ban redeemitem'),result)

    def test_shop_adds_product_to_second_tab_only(self):
        source=[(3,'[item list]'),(0,9),(3,'[/item list]'),(3,'[item list]'),(0,10),(3,'[/item list]')]
        self.assertEqual(source[:-1]+[(0,490000031),source[-1]],p.rewrite_shop(source))
        with self.assertRaises(ValueError): p.rewrite_shop(p.rewrite_shop(source))

    def test_seria_product_has_no_new_expiry_and_costs_one_gold(self):
        source=item()[:-2]
        result=p.rewrite_item(490000031,source)
        at=result.index((3,'[price]'));self.assertEqual((0,1),result[at+1])
        with self.assertRaises(ValueError): p.rewrite_item(490000031,item())


if __name__=='__main__': unittest.main()
