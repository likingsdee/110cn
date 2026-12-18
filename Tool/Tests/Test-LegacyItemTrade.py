"""Full-schema isolated MySQL regression, invoked by Serve100.Tests only."""
import copy
import importlib.util
import json
import sys
import uuid
from pathlib import Path
from unittest.mock import patch

spec = importlib.util.spec_from_file_location('repair', Path(__file__).parents[1] / 'Repair-LegacyItemTrade.py')
repair = importlib.util.module_from_spec(spec)
spec.loader.exec_module(repair)
profile = json.loads(Path(sys.argv[1]).read_text(encoding='utf-8-sig'))
seed = json.loads(Path(sys.argv[2]).read_text(encoding='utf-8-sig'))
output = Path(sys.argv[3])
dump = Path(sys.argv[4])
if not profile['database'].startswith('s9a1_test_'):
    raise ValueError('Only an independently created test schema is permitted')
with repair.connect(profile) as db:
    identity = repair.identity(db)
    items = []
    for uid in seed['uids']:
        before = repair.asset(db, uid)
        template = json.loads(bytes.fromhex(before['templateBytes']))
        items.append(dict(uid=uid, character=before['character'], beforeSha256=repair.digest(before), verified={
            'TemplateId': template['TemplateId'], 'ResourceHash': template['ResourceHash'],
            'TradePolicy': dict(Limit=1, AccountAfterTrade=True, ResourceHash=template['ResourceHash'])}))
request = dict(operationId=str(uuid.uuid4()), reason='Synthetic isolated legacy trade repair regression',
               identity=identity, items=items, pvfSha256='A' * 64)
frozen = repair.plan(profile, request)
sha = repair.digest(frozen)
checks = 0


def check(value):
    global checks
    if not value:
        raise AssertionError('Legacy trade repair assertion failed')
    checks += 1


def reject(action, fragment):
    try:
        action()
    except Exception as error:
        check(fragment in str(error))
    else:
        raise AssertionError('Expected a repair rejection')


if len(sys.argv) > 5 and sys.argv[5] == 'busy':
    reject(lambda: repair.apply(profile, frozen, sha, output / 'busy', dump), 'still owns')
    print(json.dumps(dict(passed=True, checks=checks, mode='busy')))
    raise SystemExit(0)

output.mkdir(exist_ok=True)
bad = copy.deepcopy(request)
bad['identity']['serverUuid'] = str(uuid.uuid4())
reject(lambda: repair.plan(profile, bad), 'identity differs')
bad = copy.deepcopy(request)
bad['items'].append(bad['items'][0])
reject(lambda: repair.plan(profile, bad), 'Duplicate')
reject(lambda: repair.apply(profile, frozen, '0' * 64, output / 'bad-sha', dump), 'digest differs')
forged = copy.deepcopy(frozen)
forged['items'][0]['after']['count'] += 1
reject(lambda: repair.apply(profile, forged, repair.digest(forged), output / 'forged', dump), 'replacement is invalid')

# Fail the real write/COMMIT boundary while also failing cleanup. The underlying
# connection still closes normally, so this isolated database cannot retain a lock.
def fail_boundary(mode, candidate, directory):
    original_connect, original_query = repair.connect, repair.query
    primary = RuntimeError('synthetic unknown COMMIT ' + mode)
    captured, connections = [], []

    class FaultConnection:
        def __init__(self, connection):
            self.inner, self.rollbacks = connection, 0
            connections.append(self)

        def __getattr__(self, name):
            return getattr(self.inner, name)

        def __enter__(self):
            self.inner.__enter__()
            return self

        def __exit__(self, *args):
            return self.inner.__exit__(*args)

        def rollback(self):
            self.rollbacks += 1
            self.inner.rollback()
            raise RuntimeError('synthetic rollback cleanup failure')

        def commit(self):
            if mode == 'after':
                self.inner.commit()
            raise primary

    def faulty_query(db, sql, args=()):
        if 'RELEASE_LOCK' in sql:
            raise RuntimeError('synthetic release cleanup failure')
        try:
            return original_query(db, sql, args)
        except BaseException as error:
            captured.append(error)
            raise

    with patch.object(repair, 'connect', lambda config: FaultConnection(original_connect(config))), patch.object(repair, 'query', faulty_query):
        try:
            repair.apply(profile, candidate, repair.digest(candidate), directory, dump)
        except BaseException as error:
            check(error is (captured[0] if mode == 'rollback' else primary))
            check(len(error.__notes__) == (2 if mode == 'rollback' else 1))
            check('maintenance lock release cleanup failed' in error.__notes__[-1])
            check(connections[0].rollbacks == (1 if mode == 'rollback' else 0))
        else:
            raise AssertionError('Expected original boundary failure')
    check((directory / 'intent.json').exists() and not (directory / 'result.json').exists())


def unchanged_before():
    with repair.connect(profile) as db:
        for item in frozen['items']:
            check(repair.asset(db, item['before']['uid']) == item['before'])
        for cid, revision in frozen['revisions'].items():
            check(repair.query(db, 'SELECT revision FROM local_entry_characters WHERE id=%s', (int(cid),))[0][0] == revision)
            check(not repair.receipts(db, int(cid), 'maintenance-trade-state:' + frozen['operationId']))


with repair.connect(profile) as db:
    repair.query(db, "CREATE TRIGGER test_repair_reject BEFORE INSERT ON local_character_receipt_appends "
                     "FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='repair_test_rollback'")
try:
    fail_boundary('rollback', frozen, output / 'rollback')
    unchanged_before()
finally:
    with repair.connect(profile) as db:
        repair.query(db, 'DROP TRIGGER test_repair_reject')

fail_boundary('before', frozen, output / 'unknown-before')
unchanged_before()

# Commit the first two reviewed instances, lose the response, then recover the
# same operation without a second mutation or overwriting its original intent.
first_request = copy.deepcopy(request)
first_request['operationId'] = str(uuid.uuid4())
first_request['items'] = first_request['items'][:2]
first = repair.plan(profile, first_request)
first_sha = repair.digest(first)
first_audit = output / 'unknown-after'
fail_boundary('after', first, first_audit)
intent_before = (first_audit / 'intent.json').read_bytes()
backup_before = (first_audit / 'backup.sql').read_bytes()
result = repair.apply(profile, first, first_sha, first_audit, dump)
check(result['status'] == 'AlreadyCommitted')
recovery = json.loads(Path(result['recoveryAudit']).read_bytes())
check(recovery['planSha256'] == first_sha and recovery['readbackSha256'])
check((first_audit / 'intent.json').read_bytes() == intent_before)
check((first_audit / 'backup.sql').read_bytes() == backup_before)
check(not (first_audit / 'result.json').exists())
with repair.connect(profile) as db:
    for item in first['items']:
        check(repair.asset(db, item['after']['uid']) == item['after'])
    for cid, revision in first['revisions'].items():
        check(repair.query(db, 'SELECT revision FROM local_entry_characters WHERE id=%s', (int(cid),))[0][0] == revision + 1)
        check(repair.receipts(db, int(cid), 'maintenance-trade-state:' + first['operationId']) == [repair.expected_receipt(first, first_sha, cid)])

# The remaining two instances use a fresh explicit plan after the first repair.
second_request = copy.deepcopy(request)
second_request['operationId'] = str(uuid.uuid4())
second_request['items'] = second_request['items'][2:]
second = repair.plan(profile, second_request)
second_sha = repair.digest(second)
success = output / 'success'
result = repair.apply(profile, second, second_sha, success, dump)
check(result['status'] == 'Committed')
check((success / 'backup.sql').stat().st_size > 0)
result_bytes, intent_bytes = (success / 'result.json').read_bytes(), (success / 'intent.json').read_bytes()
check(repair.apply(profile, second, second_sha, success, dump)['status'] == 'AlreadyCommitted')
check((success / 'result.json').read_bytes() == result_bytes and (success / 'intent.json').read_bytes() == intent_bytes)
check(not list(success.glob('recovery-*.json')))

# A complete receipt is required: matching Input/Result alone cannot authorize
# recovery if another persisted field has changed. Restore only the test fixture.
with repair.connect(profile) as db:
    cid = int(next(iter(second['revisions'])))
    number, receipt_bytes = repair.query(db, 'SELECT append_no,receipts_json FROM local_character_receipt_appends WHERE character_id=%s ORDER BY append_no DESC LIMIT 1', (cid,))[0]
    corrupted = json.loads(receipt_bytes)
    next(iter(corrupted.values()))['Revision'] += 1
    repair.query(db, 'UPDATE local_character_receipt_appends SET receipts_json=%s WHERE character_id=%s AND append_no=%s', (repair.encoded(corrupted), cid, number))
try:
    reject(lambda: repair.apply(profile, second, second_sha, success, dump), 'conflicting')
finally:
    with repair.connect(profile) as db:
        repair.query(db, 'UPDATE local_character_receipt_appends SET receipts_json=%s WHERE character_id=%s AND append_no=%s', (receipt_bytes, cid, number))

# A subsequent valid transfer state/revision must never be overwritten by repair.
changed_item = second['items'][0]['after']
with repair.connect(profile) as db:
    changed = json.loads(bytes.fromhex(changed_item['attributesBytes']))
    changed['TradeState']['Completed'] = 1
    repair.query(db, 'START TRANSACTION')
    repair.query(db, 'UPDATE local_item_assets SET attributes_json=%s WHERE instance_id=%s', (repair.encoded(changed), changed_item['uid']))
    repair.query(db, 'UPDATE local_entry_characters SET revision=revision+1 WHERE id=%s', (changed_item['character'],))
    db.commit()
    later = repair.asset(db, changed_item['uid'])
    later_revision = repair.query(db, 'SELECT revision FROM local_entry_characters WHERE id=%s', (changed_item['character'],))[0][0]
try:
    reject(lambda: repair.apply(profile, second, second_sha, success, dump), 'manual review')
    with repair.connect(profile) as db:
        check(repair.asset(db, changed_item['uid']) == later)
        check(repair.query(db, 'SELECT revision FROM local_entry_characters WHERE id=%s', (changed_item['character'],))[0][0] == later_revision)
    check((success / 'result.json').read_bytes() == result_bytes)
finally:
    with repair.connect(profile) as db:
        repair.query(db, 'START TRANSACTION')
        repair.query(db, 'UPDATE local_item_assets SET attributes_json=%s WHERE instance_id=%s', (bytes.fromhex(changed_item['attributesBytes']), changed_item['uid']))
        repair.query(db, 'UPDATE local_entry_characters SET revision=revision-1 WHERE id=%s', (changed_item['character'],))
        db.commit()

with repair.connect(profile) as db:
    for item in frozen['items']:
        actual = repair.asset(db, item['before']['uid'])
        check(actual == item['after'])
        for name in ('uid', 'account', 'character', 'location', 'slot', 'count', 'raw119', 'detail'):
            check(actual[name] == item['before'][name])
        old = json.loads(bytes.fromhex(item['before']['attributesBytes']))
        new = json.loads(bytes.fromhex(actual['attributesBytes']))
        check(new.pop('TradeState')['Completed'] == 0)
        check(old == new)
    for cid, revision in frozen['revisions'].items():
        check(repair.query(db, 'SELECT revision FROM local_entry_characters WHERE id=%s', (int(cid),))[0][0] == revision + 2)
print(json.dumps(dict(passed=True, checks=checks, mode='rollback-unknown-commit-recovery-success-replay')))
