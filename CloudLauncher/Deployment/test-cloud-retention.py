import importlib.util
from pathlib import Path
import unittest
import tempfile
import json

spec = importlib.util.spec_from_file_location('retention', Path(__file__).with_name('cloud-retention.py'))
m = importlib.util.module_from_spec(spec)
spec.loader.exec_module(m)
GIB = 1024 ** 3

class RetentionTests(unittest.TestCase):
    def test_explicit_per_second_flush_preserves_disabled_binlog_policy(self):
        cloud = FakeCloud(config={'binlog_enabled': False, 'innodb_flush_log_at_trx_commit': 2},
                          log_bin='0', durability='1\t2')
        result = m.maintain(cloud, {}, 1000)
        self.assertFalse(result['stopped_game'])
        self.assertEqual(cloud.actions, ['identity'])
        self.assertEqual(cloud.queries, ['SELECT @@log_bin;', m.DURABILITY_SQL])

    def test_flush_policy_rejects_implicit_drift_and_invalid_configuration(self):
        for expected in (None, 0, 3, True, '2', 2.0):
            config = {'binlog_enabled': False}
            if expected is not None:
                config['innodb_flush_log_at_trx_commit'] = expected
            cloud = FakeCloud(config=config, log_bin='0', durability='1\t2')
            with self.subTest(expected=expected), self.assertRaises(RuntimeError):
                m.maintain(cloud, {}, 1000)
        cloud = FakeCloud(config={'binlog_enabled': True, 'innodb_flush_log_at_trx_commit': 2})
        with self.assertRaises(RuntimeError):
            m.maintain(cloud, {}, 1000)
        self.assertNotIn(m.PURGE_SQL, cloud.queries)

    def test_explicit_flush_policy_still_rejects_drift(self):
        for actual in ('1\t1', '0\t2'):
            cloud = FakeCloud(config={'binlog_enabled': False, 'innodb_flush_log_at_trx_commit': 2},
                              log_bin='0', durability=actual)
            with self.subTest(actual=actual), self.assertRaises(RuntimeError):
                m.maintain(cloud, {}, 1000)

    def test_disabled_binlog_only_checks_mode_and_durability(self):
        cloud = FakeCloud(config={'binlog_enabled': False}, log_bin='0')
        result = m.maintain(cloud, {}, 1000)
        self.assertEqual(cloud.actions, ['identity'])
        self.assertEqual(cloud.queries, ['SELECT @@log_bin;',
            'SELECT @@sync_binlog,@@innodb_flush_log_at_trx_commit;'])
        self.assertFalse(result['binlog_enabled'])
        self.assertIsNone(result['retention_seconds'])
        self.assertIsNone(result['logs'])

    def test_binlog_mode_drift_prevents_log_operations(self):
        for config, actual in (({'binlog_enabled': False}, '1'), ({}, '0')):
            with self.subTest(config=config):
                cloud = FakeCloud(config=config, log_bin=actual)
                with self.assertRaisesRegex(RuntimeError, 'binlog mode'):
                    m.maintain(cloud, {}, 1000)
                self.assertEqual(cloud.queries, ['SELECT @@log_bin;'])

    def test_disabled_binlog_still_requires_synchronous_durability(self):
        for durability in ('0\t1', '1\t0'):
            with self.subTest(durability=durability):
                cloud = FakeCloud(config={'binlog_enabled': False}, log_bin='0',
                                  durability=durability)
                with self.assertRaisesRegex(RuntimeError, 'durability'):
                    m.maintain(cloud, {}, 1000)
                self.assertEqual(cloud.queries, ['SELECT @@log_bin;',
                    'SELECT @@sync_binlog,@@innodb_flush_log_at_trx_commit;'])

    def test_disabled_binlog_preserves_low_space_and_failure_samples(self):
        cloud = FakeCloud(free=100*1024**2, config={'binlog_enabled': False}, log_bin='0')
        self.assertTrue(m.maintain(cloud, {}, 1000)['stopped_game'])
        self.assertEqual(cloud.actions[:2], ['stop', 'identity'])
        self.assertNotIn(m.PURGE_SQL, cloud.queries)
        with tempfile.TemporaryDirectory() as directory:
            state = Path(directory)/'state.json'
            cloud = FakeCloud(config={'binlog_enabled': False}, log_bin='1')
            with self.assertRaisesRegex(RuntimeError, 'binlog mode'):
                m.cycle(cloud, state, 1000)
            sample = json.loads(state.read_text())
            self.assertEqual((sample['time'], sample['free']), (1000, 5*GIB))
            self.assertTrue(sample['maintenance_failed'])

    def test_binlog_config_requires_boolean(self):
        cloud = FakeCloud(config={'binlog_enabled': 'false'})
        with self.assertRaisesRegex(RuntimeError, 'boolean'):
            m.maintain(cloud, {}, 1000)
        self.assertEqual(cloud.queries, [])

    def test_bad_state_cannot_disable_low_space_guard(self):
        with tempfile.TemporaryDirectory() as directory:
            state = Path(directory)/'state.json'
            for bad in ('{', '[]', '{"time":"bad","free":1}', '{"time":1,"free":-2}'):
                state.write_text(bad)
                cloud = FakeCloud(free=100*1024**2)
                m.cycle(cloud, state, 1000)
                self.assertIn('stop', cloud.actions)

    def test_failed_sql_still_records_consumption_for_next_guard(self):
        with tempfile.TemporaryDirectory() as directory:
            state = Path(directory)/'state.json'
            cloud = FakeCloud(identity_bad=True)
            with self.assertRaises(RuntimeError): m.cycle(cloud, state, 1000)
            sample = json.loads(state.read_text())
            self.assertEqual(sample['free'], 5*GIB)
            self.assertEqual(sample['time'], 1000)
            cloud.free=int(3.9*GIB)
            with self.assertRaises(RuntimeError): m.cycle(cloud, state, 1060)
            self.assertIn('stop',cloud.actions)

    def test_healthy_run_and_repeat_preserve_window(self):
        cloud = FakeCloud()
        first = m.maintain(cloud, {}, 1000)
        self.assertFalse(first['stopped_game'])
        self.assertEqual(cloud.queries.count('FLUSH BINARY LOGS;'), 1)
        second = m.maintain(cloud, first, 1060)
        self.assertEqual(cloud.queries.count('FLUSH BINARY LOGS;'), 1)
        self.assertEqual(second['last_rotation'], 1000)

    def test_critical_space_stops_writer_without_shortening_retention(self):
        cloud = FakeCloud(free=100*1024**2)
        result = m.maintain(cloud, {}, 1000)
        self.assertTrue(result['stopped_game'])
        self.assertEqual(cloud.actions[:2], ['stop', 'identity'])
        self.assertNotIn('FLUSH BINARY LOGS;', cloud.queries)
        self.assertIn(m.PURGE_SQL, cloud.queries)

    def test_wrong_identity_prevents_all_sql_mutations(self):
        cloud = FakeCloud(identity_bad=True)
        with self.assertRaises(RuntimeError): m.maintain(cloud, {}, 1000)
        self.assertEqual(cloud.queries, [])
        self.assertNotIn('stop', cloud.actions)

    def test_low_space_still_stops_if_database_unavailable(self):
        cloud = FakeCloud(free=100*1024**2, identity_bad=True)
        with self.assertRaises(RuntimeError): m.maintain(cloud, {}, 1000)
        self.assertEqual(cloud.actions, ['stop', 'identity'])

    def test_failed_purge_prevents_rotation(self):
        cloud = FakeCloud(purge_bad=True)
        with self.assertRaises(RuntimeError): m.maintain(cloud, {}, 1000)
        self.assertNotIn('FLUSH BINARY LOGS;', cloud.queries)

    def test_wrong_instance_and_database_are_rejected(self):
        expected = dict(server_uuid='uuid', database_hex='1234')
        good = '8.4.13\t13306\tuuid\t1234\tfoundation,local-entry,cloud-auth\tActive\t1'
        m.validate_identity(good, expected)
        for changed in (good.replace('13306', '3306'), good.replace('uuid', 'other'),
                        good.replace('1234', '4321'), good.replace('Active', 'Preparing')):
            with self.assertRaises(RuntimeError): m.validate_identity(changed, expected)

    def test_pressure_reserves_shutdown_time_at_observed_growth(self):
        self.assertFalse(m.pressure(2*GIB, 9000, None, 120)[0])
        self.assertTrue(m.pressure(500*1024**2, 9000, None, 120)[0])
        self.assertTrue(m.pressure(2*GIB, 1000, None, 120)[0])
        previous = dict(time=60, free=3*GIB)
        low, reserve = m.pressure(2*GIB, 9000, previous, 120)
        self.assertTrue(low)
        self.assertGreater(reserve, 3*GIB)
        self.assertFalse(m.pressure(2*GIB, 9000, dict(time=200,free=4*GIB),120)[0])

    def test_rotate_only_when_due_or_state_missing(self):
        self.assertTrue(m.rotation_due({}, 1000))
        self.assertFalse(m.rotation_due(dict(last_rotation=900), 1000))
        self.assertTrue(m.rotation_due(dict(last_rotation=700), 1000))
        self.assertTrue(m.rotation_due(dict(last_rotation=1200), 1000))

    def test_recent_log_window_is_not_reduced_for_pressure(self):
        self.assertIn('INTERVAL 21600 SECOND', m.PURGE_SQL)
        self.assertNotIn('RESET', m.PURGE_SQL)
        self.assertNotIn('TO ', m.PURGE_SQL)

    def test_settings_reject_drift_without_mutation(self):
        m.validate_settings('21600\t1\t1\t3\tROW\tFULL\t1\t1\tABORT_SERVER')
        for wrong in ('2592000\t1\t1\t3\tROW\tFULL\t1\t1\tABORT_SERVER',
                      '21600\t0\t1\t3\tROW\tFULL\t1\t1\tABORT_SERVER'):
            with self.assertRaises(RuntimeError): m.validate_settings(wrong)

class FakeCloud:
    def __init__(self, free=5*GIB, identity_bad=False, purge_bad=False, config=None,
                 log_bin='1', durability='1\t1'):
        self.free, self.identity_bad, self.purge_bad = free, identity_bad, purge_bad
        self.config = {} if config is None else config
        self.log_bin, self.durability = log_bin, durability
        self.queries, self.actions = [], []
    def usage(self): return self.free, 10000
    def stop_game(self): self.actions.append('stop')
    def identity(self):
        self.actions.append('identity')
        if self.identity_bad: raise RuntimeError('instance unavailable/mismatch')
    def sql(self, query):
        self.queries.append(query)
        if query == 'SELECT @@log_bin;': return self.log_bin
        if query == 'SELECT @@sync_binlog,@@innodb_flush_log_at_trx_commit;': return self.durability
        if query == m.SETTINGS_SQL: return '21600\t1\t1\t3\tROW\tFULL\t1\t1\tABORT_SERVER'
        if query == m.PURGE_SQL and self.purge_bad: raise RuntimeError('purge failed')
        return ''

if __name__ == '__main__': unittest.main()
