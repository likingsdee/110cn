"""Read back the deliverable components without a running game or server."""
import csv
import hashlib
import json
import struct
from pathlib import Path

from battle_362_final import OUT, FileViews, GROWTH, replay, core, tables
from battle_362_audio import OUTPUT
from battle_ten import check, digest


def verify():
    root=OUT/'pvf'
    def csv_rows(name):
        with (root/name).open(encoding='utf-8-sig', newline='') as f:
            return list(csv.reader(f))[1:]
    def report(name):
        return json.loads((root/name).read_text(encoding='utf-8'))
    meta=report('records.json')
    tests=report('integrated.json')
    film=report('proof.json')
    check((film['layers'],film['frames'],film['pictures'])==(115,3771,1951) and
          sum(film['attributes'].values())==len(csv_rows('三觉逐帧特效.csv'))==356,
          '398 layers and shader fields')
    check(tests['effects']==OUTPUT and tests['exe_readback'] and tests['corrected_cells']==2100,
          'integration checks incomplete')
    audit=csv_rows('技能数值核查.csv')
    check(len(audit)==84 and sum(int(r[4]) for r in audit if r[4]!='—')==2855 and
          all('差异列' not in r[2] and '表结构不同' not in r[2] for r in audit),'rank audit')
    check({int(r[0]) for r in audit if r[7]=='不同'}=={35,112,123,320,397,511},
          'unexpected static difference')
    effective=csv_rows('战法生效数值.csv')
    check(len(effective)==853 and all(r[5]==r[6] for r in effective),'actual dungeon rank results')
    check(len(meta['changes'])==153 and len(meta['edits'])==46,'unexpected patch scope')
    check((root/'Script.pvf').stat().st_size==meta['length'],'PVF length')
    with (root/'Script.pvf').open('rb') as f:
        check(hashlib.file_digest(f,'sha256').hexdigest()==meta['pvf'],'PVF bytes')
    with FileViews() as cache:
        raw=cache.open(core.WORK/'pvf/DNF.exe')
        check(digest(raw)==core.EXE==meta['stage'],'wrong baseline')
        patch=(root/'changes.bin').read_bytes()
        start,extra,count=struct.unpack_from('<III',patch)
        check(start==len(raw) and extra==GROWTH and count==len(meta['edits']),'delta header')
        image=bytearray(raw)
        image.extend(bytes(extra))
        k=12
        end=0
        for entry in meta['edits']:
            p,n=struct.unpack_from('<II',patch,k)
            k+=8
            before,after=patch[k:k+n],patch[k+n:k+2*n]
            check(p>=end and n>0 and p+n<=len(image) and image[p:p+n]==before and
                  entry==[hex(p),n,digest(before),digest(after)],'delta record')
            image[p:p+n]=after
            end=p+n
            k+=n*2
        check(k==len(patch) and digest(image)==meta['exe']==tests['executable'],'EXE identity')
        replay(raw,bytes(image),OUT)
        print('PASS release readback',meta['pvf'],meta['exe'],tests['effects'])


if __name__=='__main__':
    verify()
