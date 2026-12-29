"""Offline maintenance for existing empty starter avatars. Keep plans and audit private."""
import hashlib
import json
import os
import re
import subprocess
import uuid
from pathlib import Path


def require(ok, reason):
    if not ok:
        raise ValueError(reason)


def raw(obj):
    return json.dumps(obj, sort_keys=True, ensure_ascii=True, separators=(',', ':')).encode()


def sha(buf):
    return hashlib.sha256(buf).hexdigest()


def durable(path, obj):
    with path.open('xb') as out:
        out.write(raw(obj))
        out.flush()
        os.fsync(out.fileno())
    if os.name == 'posix':
        fd = os.open(path.parent, os.O_RDONLY | os.O_DIRECTORY)
        try:
            os.fsync(fd)
        finally:
            os.close(fd)


class Session:
    """One mysql client connection, no reconnect, errors abort the batch."""
    def __init__(self, command):
        self.proc = subprocess.Popen([*command, '--batch', '--raw', '--quick', '--unbuffered',
                                      '--skip-column-names', '--skip-reconnect', '--max-allowed-packet=64M'],
                                     stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL)

    def __enter__(self):
        return self

    def __exit__(self, *exc):
        # A connection close rolls back uncommitted work and releases the service lock.
        try:
            self.proc.stdin.close()
        except BrokenPipeError:
            pass
        self.proc.stdout.close()
        try:
            self.proc.wait(timeout=10)
        except subprocess.TimeoutExpired:
            self.proc.kill()
            self.proc.wait()

    def sql(self, sql):
        mark = uuid.uuid4().hex
        self.proc.stdin.write((sql + ";\nSELECT '" + mark + "';\n").encode('ascii'))
        self.proc.stdin.flush()
        result = []
        while True:
            row = self.proc.stdout.readline()
            if not row:
                raise RuntimeError("MySQL batch terminated during " + sql.split()[0])
            row = row.rstrip(b'\r\n').decode('ascii')
            if row == mark:
                return result
            result.append(row.split('\t'))

    def single(self, sql):
        (row,) = self.sql(sql)
        return row


def identity(db):
    return db.single('SELECT @@server_uuid,DATABASE(),HEX(database_id),format_version,writer_generation,phase '
                     'FROM s9a1_storage_state WHERE singleton=1')


def repair_profile(blob, models):
    obj = json.loads(blob)
    changes = []
    # Replace only the exact empty array in the matching detail. No reserialization of other state.
    for item in obj.get('SpecialAssets', {}).get('Items', []):
        t = item['Template']
        m = models.get(str(t['TemplateId']))
        if not m or item['Location'] not in (1, 3):
            continue
        avatar = item['Avatar']
        att = item['Attributes']
        if (avatar['Sockets'] != [] or att.get('Locked') or att.get('UnlockAt') is not None
                or att.get('ExpiresAt') or t.get('ResourceExpiration') or t.get('RelativeLifetimeSeconds')):
            continue
        slot = m['slot']
        require(t['Kind'] == 0 and t['WornSlot'] == slot and slot in range(8)
                and m['resource'] == t['ResourceHash'] and t.get('InitialAvatarSocketCount', 0) == 0,
                'Loaded avatar differs from the verified starter model')
        sockets = m['sockets']
        require(len(sockets) == 30 and len(sockets) == len(bytes(sockets)), 'Invalid socket length')
        n = 3 if slot in (3,4) else 2
        require(all(sockets[i*6] in (1,2,4,8,16) and sockets[i*6+1:i*6+6] == [0,255,255,255,255]
                    for i in range(n)) and not any(sockets[6*n:]), 'Invalid socket data')
        detail = avatar['DetailId']
        require(uuid.UUID(detail).int and uuid.UUID(item['InstanceId']).int, 'Invalid identity')
        pattern = rb'"Avatar":\{[^{}]*"DetailId":"' + re.escape(detail.encode('ascii')) + rb'"[^{}]*\}'
        blocks = list(re.finditer(pattern, blob))
        require(len(blocks) == 1, 'Missing or ambiguous detail')
        block = blocks[0]
        part = block.group()
        require(part.count(b'"Sockets":[]') == 1 and json.loads(part[9:]) == avatar, 'Unexpected detail encoding')
        changes.append(dict(instance=item['InstanceId'], detail=detail, template=t['TemplateId'],
                            location=item['Location'], slot=item['Slot'], before=[], after=sockets))
        blob = blob[:block.start()] + part.replace(b'"Sockets":[]', b'"Sockets":'+raw(sockets)) + blob[block.end():]
        avatar['Sockets'] = sockets
    require(json.loads(blob) == obj, 'Unexpected change to another field')
    return blob, changes


def plan(db, models, lock=False):
    rows = db.sql('SELECT id,revision,HEX(gameplay_json) FROM local_entry_characters '
                  'WHERE LOCATE(_binary \'"Sockets":[]\',gameplay_json)>0 ORDER BY id' + (' FOR UPDATE' if lock else ''))
    edits, seen = [], set()
    for cid, rev, original in rows:
        blob = bytes.fromhex(original)
        updated, changes = repair_profile(blob, models)
        if not changes:
            continue
        for hit in changes:
            for name in ('instance', 'detail'):
                require(hit[name] not in seen, 'Duplicate avatar identity')
                seen.add(hit[name])
        edits.append(dict(cid=int(cid), rev=int(rev), before=original, after=updated.hex(),
                          previous=sha(blob), updated=sha(updated), changes=changes))
    return edits


def scope(edits):
    return sorted((e['cid'], c['instance'], c['detail'], c['template']) for e in edits for c in e['changes'])


def receipt(edit, key, digest):
    facts = {k: v for k, v in edit.items() if k not in ('before', 'after')}
    return raw({key: dict(Key=key, Input=digest, Result=raw(facts).decode(), Revision=edit['rev']+1, Grants=[])})


def verify(db, frozen):
    key, digest = frozen['key'], sha(raw(frozen))
    require(identity(db) == frozen['identity'], 'Readback identity changed')
    for edit in frozen['edits']:
        cid = edit['cid']
        record = db.single(f'SELECT revision,HEX(gameplay_json) FROM local_entry_characters WHERE id={cid}')
        require(record == [str(edit['rev']+1), edit['after'].upper()], 'Readback mismatch')
        proofs = db.sql(f"SELECT HEX(receipts_json) FROM local_character_receipt_appends WHERE character_id={cid} "
                        f"AND LOCATE(_binary '{key}',receipts_json)>0")
        require(proofs == [[receipt(edit, key, digest).hex().upper()]], 'Missing or conflicting receipt')


def apply(command, reviewed, report, audit, backup):
    """Caller has already stopped and verified the owner. Backup must run under this lock."""
    with Session(command) as db:
        name = reviewed['identity'][1]
        lock = 's9a1:' + sha(name.encode()).upper()[:59]
        require(db.single(f"SELECT GET_LOCK('{lock}',0)") == ['1'], 'Database in use')
        require(identity(db) == reviewed['identity'] and reviewed['identity'][-1] == 'Active', 'Wrong target')
        require(db.single('SELECT COUNT(*) FROM local_entry_accounts WHERE owner IS NOT NULL') == ['0'], 'Live owners')
        require(sha(raw(report)) == reviewed['report'], 'Resource manifest changed')
        edits = plan(db, report['models'])
        require(edits and sha(raw(scope(edits))) == reviewed['scope'], 'Reviewed item scope changed')
        key = 'maintenance-dragon:' + str(uuid.UUID(reviewed['operation']))
        audit.mkdir(mode=0o700)
        saved = backup()
        require(saved and identity(db) == reviewed['identity'], 'Backup or identity failed')
        frozen = dict(identity=reviewed['identity'], key=key, edits=edits, backup=saved, report=reviewed['report'],
                      reason='Restore empty starter avatar sockets from verified gift model 4',
                      tool=sha(Path(__file__).read_bytes()))
        digest = sha(raw(frozen))
        durable(audit/'intent.json', dict(plan=frozen, sha256=digest))
        db.sql('SET SESSION innodb_lock_wait_timeout=4')
        db.sql('START TRANSACTION')
        require(identity(db) == frozen['identity'] and db.single(f"SELECT IS_USED_LOCK('{lock}')=CONNECTION_ID()") == ['1']
                and plan(db, report['models'], True) == edits, 'Frozen state changed')
        for edit in edits:
            cid, rev = edit['cid'], edit['rev']
            for table in ('local_character_receipt_appends','local_character_receipts'):
                require(db.single(f"SELECT COUNT(*) FROM {table} WHERE character_id={cid} "
                                  f"AND LOCATE(_binary '{key}',receipts_json)>0") == ['0'], 'Duplicate receipt')
            updated = db.single(
                f"UPDATE local_entry_characters SET revision=revision+1,gameplay_json=0x{edit['after']} "
                f"WHERE id={cid} AND revision={rev} AND SHA2(gameplay_json,256)='{edit['previous']}';\n"
                "SELECT ROW_COUNT()")
            require(updated == ['1'], 'Character revision changed')
            num = int(db.single(f'SELECT COALESCE(MAX(append_no),0)+1 FROM local_character_receipt_appends '
                                f'WHERE character_id={cid}')[0])
            payload = receipt(edit, key, digest).hex()
            db.sql(f'INSERT INTO local_character_receipt_appends(character_id,append_no,receipts_json) '
                   f'VALUES({cid},{num},0x{payload})')
        verify(db, frozen)
        durable(audit/'committing.json', dict(plan=digest))
        db.sql('COMMIT')
        with Session(command) as reader:
            reader.sql('START TRANSACTION READ ONLY')
            verify(reader, frozen)
            require(not plan(reader, report['models']), 'Eligible avatars left')
        durable(audit/'result.json', dict(status='Committed', plan=digest, key=key, items=len(scope(edits)),
                                          characters=len(edits), readback=True))
        return len(edits), len(scope(edits))
