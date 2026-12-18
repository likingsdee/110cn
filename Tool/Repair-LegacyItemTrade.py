"""Offline, explicitly reviewed repair of missing finite-trade metadata.

Requires PyMySQL and a matching mysqldump. Stop the verified target services
before apply. The normal server maintenance lock is held through the backup,
intent, transaction, independent readback and result. No runtime auto-repair.
"""
import argparse
import copy
import hashlib
import json
import os
import subprocess
import sys
import time
import uuid
from pathlib import Path

import pymysql


def encoded(value):
    return json.dumps(value, ensure_ascii=False, sort_keys=True, separators=(',', ':')).encode('utf-8')


def digest(value):
    return hashlib.sha256(encoded(value)).hexdigest().upper()


def seal(path, value):
    with path.open('xb') as stream:
        stream.write(encoded(value))
        stream.flush()
        os.fsync(stream.fileno())


def connect(profile):
    # Credentials stay in a private profile, never arguments or diagnostics.
    if (profile['host'] not in ('127.0.0.1', 'localhost', '::1') or not 0 < profile['port'] < 65536
            or not profile['database'].isascii() or not profile['database'].replace('_', '').isalnum()):
        raise ValueError('Select an explicit loopback database endpoint')
    return pymysql.connect(host=profile['host'], port=profile['port'], user=profile['user'],
                           password=profile['password'], database=profile['database'],
                           charset='utf8mb4', ssl={'check_hostname': False},
                           autocommit=True, connect_timeout=5, read_timeout=30, write_timeout=30)


def query(db, sql, args=()):
    with db.cursor() as cursor:
        cursor.execute(sql, args)
        return cursor.fetchall()


def identity(db):
    row = query(db, 'SELECT @@server_uuid,DATABASE(),HEX(database_id),format_version,writer_generation,phase '
                    'FROM s9a1_storage_state WHERE singleton=1')[0]
    return dict(serverUuid=row[0], database=row[1], databaseId=row[2], formatVersion=row[3],
                writerGeneration=row[4], phase=row[5])


def asset(db, uid, locked=False):
    rows = query(db, 'SELECT instance_id,character_id,location,slot,count,template_json,attributes_json,raw119,detail,HEX(account) '
                     'FROM local_item_assets WHERE instance_id=%s' + (' FOR UPDATE' if locked else ''), (uid,))
    if len(rows) != 1:
        raise ValueError('The reviewed item instance is missing')
    row = rows[0]
    return dict(uid=row[0].decode('ascii') if isinstance(row[0], bytes) else row[0], character=row[1], location=row[2], slot=row[3], count=row[4],
                templateBytes=bytes(row[5]).hex(), attributesBytes=bytes(row[6]).hex(),
                raw119=bytes(row[7]).hex(), detail=bytes(row[8]).hex(), account=row[9])


def replacement(before, verified, now):
    template = json.loads(bytes.fromhex(before['templateBytes']))
    attributes = json.loads(bytes.fromhex(before['attributesBytes']))
    core = bytes.fromhex(before['raw119'])
    if (before['location'] != 0 or before['count'] < 1 or before['detail'] or len(core) != 119
            or template['TemplateId'] != verified['TemplateId'] or template['ResourceHash'] != verified['ResourceHash']
            or template.get('Kind') != 2 or template.get('PvfGiftItem') is not True
            or template.get('AccountAfterFirstTrade') is not True or template.get('TradePolicy') is not None
            or attributes.get('TradeState') is not None or attributes.get('Locked') is not False
            or attributes.get('Binding') != 0 or core[13] != 0 or core[89] != 0
            or not now < attributes.get('ExpiresAt', 0) <= 2147483647
            or int.from_bytes(core[56:60], 'little', signed=True) != attributes['ExpiresAt']):
        raise ValueError('The item does not match an unbound live legacy instance with missing trade metadata')
    policy = verified['TradePolicy']
    if policy != dict(Limit=1, AccountAfterTrade=True, ResourceHash=template['ResourceHash']):
        raise ValueError('Only one reviewed trade opportunity is supported')
    if template.get('ResourceExpiration') is not None and template['ResourceExpiration'] != attributes['ExpiresAt']:
        raise ValueError('The saved fixed deadline differs')
    if template.get('ResourceExpiration') is None and template.get('RelativeLifetimeSeconds') != 2592000:
        raise ValueError('The reviewed legacy lifetime is unsupported')
    after = copy.deepcopy(before)
    template['TradePolicy'] = policy
    attributes['TradeState'] = dict(Completed=0, **policy)
    after['templateBytes'] = encoded(template).hex()
    after['attributesBytes'] = encoded(attributes).hex()
    return after


def plan(profile, request):
    uuid.UUID(request['operationId'])
    if not request['reason'].strip() or not 1 <= len(request['items']) <= 16:
        raise ValueError('A bounded explicit repair request and reason are required')
    if len({item['uid'] for item in request['items']}) != len(request['items']):
        raise ValueError('Duplicate reviewed item')
    with connect(profile) as db:
        query(db, 'START TRANSACTION READ ONLY')
        target = identity(db)
        if any(target[key] != request['identity'][key] for key in ('serverUuid', 'database', 'databaseId')):
            raise ValueError('The database identity differs from the reviewed request')
        items = []
        for item in request['items']:
            before = asset(db, item['uid'])
            if before['character'] != item['character'] or digest(before) != item['beforeSha256']:
                raise ValueError('The reviewed source instance changed')
            items.append(dict(before=before, after=replacement(before, item['verified'], int(time.time())),
                              verified=item['verified']))
        revisions = {str(cid): query(db, 'SELECT revision FROM local_entry_characters WHERE id=%s', (cid,))[0][0]
                     for cid in sorted({item['before']['character'] for item in items})}
        db.rollback()
    return dict(format='S9A1-LegacyTradeRepair/v1', operationId=request['operationId'], reason=request['reason'],
                identity=target, revisions=revisions, items=items, pvfSha256=request['pvfSha256'])


def receipts(db, character, key):
    rows = query(db, 'SELECT receipts_json FROM local_character_receipts WHERE character_id=%s UNION ALL '
                     'SELECT receipts_json FROM local_character_receipt_appends WHERE character_id=%s', (character, character))
    return [values[key] for row in rows if key in (values := json.loads(row[0]))]


def cleanup(action, primary, phase):
    try:
        action()
    except BaseException as error:
        if primary is None:
            raise
        # Preserve the actual COMMIT/write exception; cleanup is not proof of rollback.
        primary.add_note(f'{phase} cleanup failed: {type(error).__name__}')


def expected_receipt(frozen, expected_sha, character):
    return dict(Key='maintenance-trade-state:' + frozen['operationId'], Input=expected_sha,
                Result=encoded(frozen).decode(), Revision=frozen['revisions'][str(character)] + 1, Grants=[])


def verify_committed(profile, frozen, expected_sha, current):
    key = 'maintenance-trade-state:' + frozen['operationId']
    with connect(profile) as readback:
        query(readback, 'START TRANSACTION READ ONLY')
        try:
            if identity(readback) != current:
                raise ValueError('Database identity changed during readback; manual review is required')
            actual = []
            for item in frozen['items']:
                saved = asset(readback, item['after']['uid'])
                if saved != item['after']:
                    raise ValueError('Committed asset readback differs; manual review is required')
                actual.append(saved)
            revisions, history = {}, {}
            for cid, revision in frozen['revisions'].items():
                revisions[cid] = query(readback, 'SELECT revision FROM local_entry_characters WHERE id=%s', (int(cid),))[0][0]
                history[cid] = receipts(readback, int(cid), key)
                if revisions[cid] != revision + 1 or history[cid] != [expected_receipt(frozen, expected_sha, cid)]:
                    raise ValueError('Committed revision or receipt readback differs; manual review is required')
            return digest(dict(items=actual, revisions=revisions, receipts=history))
        finally:
            cleanup(readback.rollback, sys.exception(), 'readback rollback')


def recover_audit(audit, frozen, expected_sha, current, readback_sha):
    result = dict(status='AlreadyCommitted', operationId=frozen['operationId'], planSha256=expected_sha,
                  count=len(frozen['items']), databaseIdentity=current)
    intent = audit / 'intent.json'
    if intent.exists():
        saved = json.loads(intent.read_bytes())
        if saved.get('planSha256') != expected_sha or saved.get('plan') != frozen:
            raise ValueError('The existing intent belongs to another reviewed operation')
    completed = audit / 'result.json'
    if completed.exists():
        expected = dict(result, status='Committed')
        if json.loads(completed.read_bytes()) != expected:
            raise ValueError('The existing result requires manual review')
        return result
    audit.mkdir(parents=False, exist_ok=True)
    recovery = audit / ('recovery-' + uuid.uuid4().hex + '.json')
    seal(recovery, dict(result, readbackSha256=readback_sha, recoveredAtUnix=int(time.time()),
         toolSha256=hashlib.sha256(Path(__file__).read_bytes()).hexdigest().upper(),
         intentSha256=hashlib.sha256(intent.read_bytes()).hexdigest().upper() if intent.exists() else None))
    return dict(result, recoveryAudit=str(recovery))


def apply(profile, frozen, expected_sha, audit, dump_executable):
    if digest(frozen) != expected_sha or frozen.get('format') != 'S9A1-LegacyTradeRepair/v1':
        raise ValueError('The reviewed plan digest differs')
    uuid.UUID(frozen['operationId'])
    key = 'maintenance-trade-state:' + frozen['operationId']
    audit = Path(audit)
    lock = 's9a1:' + hashlib.sha256(profile['database'].encode()).hexdigest().upper()[:59]
    with connect(profile) as db:
        if query(db, 'SELECT GET_LOCK(%s,0)', (lock,))[0][0] != 1:
            raise ValueError('The service or another maintenance operation still owns the database')
        try:
            current = identity(db)
            if any(current[field] != frozen['identity'][field] for field in ('serverUuid', 'database', 'databaseId')):
                raise ValueError('The actual database identity differs')
            existing = [receipts(db, int(cid), key) for cid in frozen['revisions']]
            if any(existing):
                if any(group != [expected_receipt(frozen, expected_sha, cid)]
                       for cid, group in zip(frozen['revisions'], existing)):
                    raise ValueError('The operation has a conflicting or incomplete receipt')
                if current != frozen['identity'] or current['phase'] != 'Active':
                    raise ValueError('The database changed after the operation; manual review is required')
                proof = verify_committed(profile, frozen, expected_sha, current)
                return recover_audit(audit, frozen, expected_sha, current, proof)
            if current != frozen['identity'] or current['phase'] != 'Active':
                raise ValueError('The database generation or format changed after planning')
            # Reject stale plans before spending time on a full backup.
            for item in frozen['items']:
                if asset(db, item['before']['uid']) != item['before']:
                    raise ValueError('The reviewed asset changed after planning')
                if replacement(item['before'], item['verified'], int(time.time())) != item['after']:
                    raise ValueError('The frozen replacement is invalid')
            for cid, revision in frozen['revisions'].items():
                if query(db, 'SELECT revision FROM local_entry_characters WHERE id=%s', (int(cid),))[0][0] != revision:
                    raise ValueError('The reviewed character revision changed')
            audit.mkdir(parents=False, exist_ok=False)
            backup = audit / 'backup.sql'
            arguments = [str(dump_executable), '--no-defaults', '--no-login-paths', '--protocol=tcp', '--host=' + profile['host'],
                         '--port=' + str(profile['port']), '--user=' + profile['user'], '--ssl-mode=REQUIRED',
                         '--single-transaction', '--quick', '--set-gtid-purged=OFF', '--no-tablespaces',
                         '--column-statistics=0', '--hex-blob', '--triggers', '--skip-lock-tables', profile['database']]
            with backup.open('xb') as stream:
                result = subprocess.run(arguments, env={**os.environ, 'MYSQL_PWD': profile['password']},
                                        stdout=stream, stderr=subprocess.PIPE, timeout=180)
                stream.flush()
                os.fsync(stream.fileno())
            if result.returncode or backup.stat().st_size == 0:
                raise ValueError('The full consistent backup failed')
            seal(audit / 'intent.json', dict(plan=frozen, planSha256=expected_sha,
                 toolSha256=hashlib.sha256(Path(__file__).read_bytes()).hexdigest().upper(),
                 backupSha256=hashlib.sha256(backup.read_bytes()).hexdigest().upper(), identity=current))
            query(db, 'SET SESSION innodb_lock_wait_timeout=4')
            query(db, 'START TRANSACTION')
            try:
                for cid, revision in frozen['revisions'].items():
                    if query(db, 'SELECT revision FROM local_entry_characters WHERE id=%s FOR UPDATE', (int(cid),))[0][0] != revision:
                        raise ValueError('The character changed before the transaction')
                for item in frozen['items']:
                    before, after = item['before'], item['after']
                    if asset(db, before['uid'], True) != before:
                        raise ValueError('The asset changed before the transaction')
                    query(db, 'UPDATE local_item_assets SET template_json=%s,attributes_json=%s WHERE instance_id=%s',
                          (bytes.fromhex(after['templateBytes']), bytes.fromhex(after['attributesBytes']), before['uid']))
                    if query(db, 'SELECT ROW_COUNT()')[0][0] != 1 or asset(db, before['uid'], True) != after:
                        raise ValueError('The stored replacement differs from the frozen plan')
                for cid, revision in frozen['revisions'].items():
                    query(db, 'UPDATE local_entry_characters SET revision=revision+1 WHERE id=%s AND revision=%s', (int(cid), revision))
                    if query(db, 'SELECT ROW_COUNT()')[0][0] != 1:
                        raise ValueError('Character revision compare-and-swap failed')
                    number = query(db, 'SELECT COALESCE(MAX(append_no),0)+1 FROM local_character_receipt_appends WHERE character_id=%s', (int(cid),))[0][0]
                    receipt = expected_receipt(frozen, expected_sha, cid)
                    query(db, 'INSERT INTO local_character_receipt_appends(character_id,append_no,receipts_json) VALUES(%s,%s,%s)',
                          (int(cid), number, encoded({key: receipt})))
                    if receipts(db, int(cid), key) != [receipt]:
                        raise ValueError('The durable repair receipt differs')
            except BaseException as primary:
                cleanup(db.rollback, primary, 'transaction rollback')
                raise
            # A commit exception is deliberately not called a rollback or retried.
            db.commit()
            verify_committed(profile, frozen, expected_sha, current)
            result = dict(status='Committed', operationId=frozen['operationId'], planSha256=expected_sha,
                          count=len(frozen['items']), databaseIdentity=current)
            seal(audit / 'result.json', result)
            return result
        finally:
            cleanup(lambda: query(db, 'SELECT RELEASE_LOCK(%s)', (lock,)), sys.exception(), 'maintenance lock release')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('mode', choices=('plan', 'apply'))
    parser.add_argument('--profile', required=True, type=Path)
    parser.add_argument('--input', required=True, type=Path)
    parser.add_argument('--output', required=True, type=Path)
    parser.add_argument('--plan-sha256')
    parser.add_argument('--mysqldump', type=Path)
    args = parser.parse_args()
    profile = json.loads(args.profile.read_text(encoding='utf-8-sig'))
    source = json.loads(args.input.read_text(encoding='utf-8-sig'))
    if args.mode == 'plan':
        frozen = plan(profile, source)
        seal(args.output, frozen)
        print(json.dumps(dict(status='Planned', planSha256=digest(frozen), count=len(frozen['items']))))
    else:
        if not args.plan_sha256 or not args.mysqldump:
            parser.error('apply requires the reviewed plan digest and matching mysqldump')
        print(json.dumps(apply(profile, source, args.plan_sha256, args.output, args.mysqldump)))


if __name__ == '__main__':
    main()
