"""Build and verify the local C13 test pair and offline installer inputs."""
from pathlib import Path
import argparse
import json
from battle_ten import check, digest, restore, delta
from battle_eleven import path, SOURCE
from battle_twelve import PREVIOUS
import battle_thirteen_tree as tree
import battle_thirteen_client as client
import test_battle_thirteen as test

BASE = '852c5251aaa812d89cb0a4b9efe61feacf324f1e093b7e1f3105e11db0c2e2dc'


def generate(image,parts,out,pvf):
    # Only the controller differences and compact PVF deltas are distributed.
    lines = ['using System.IO;', 'internal static class C13Data {',
             'internal const string Hash = "'+digest(pvf).upper()+'";',
             'internal const long Length = '+str(len(pvf))+';',
             'internal static void Upgrade(Stream s) {',
             'if (s.Length!=0xde11000) throw new InvalidDataException("测试程序长度不匹配。");',
             's.SetLength(0xde15000);']
    for p,change in sorted(parts.items()):
        old = image[p:p+len(change)] if p<client.BASE else bytes(len(change))
        lines.append('PrecenciaTrial.WriteWindow(s, '+hex(p)+', "'+old.hex()+'", "'+change.hex()+'");')
    (out/'C13Data.cs').write_text('\n'.join(lines+['}', '}','']),encoding='utf8')


def build(root,dest):
    lab = root/'Lab'
    work = lab/'BattleMage-C13'
    check(__debug__ and not dest.exists() and dest.resolve().is_relative_to(work.resolve()),
          'Use a new C13 lab directory and enable Python assertions')
    image = (work/'ref/DNF.exe').read_bytes()
    game,parts = client.build(image)
    base = (lab/'BattleMage-C12/pvf/Script.pvf').read_bytes()
    check(digest(base)==BASE,'Expected C12 PVF')
    env = restore.pvf.Client100Envelope((root/'input/sk.dat').read_bytes(),
                                        root/'server/Server/Data/Client110Profile.json')
    a = restore.pvf.Archive(base,env)
    updates = tree.changes(a)
    check(set(updates)=={tree.SP,tree.TP,tree.PASSIVE,tree.INDEX,tree.SHIFT,tree.CHINESE[0]},'Scope')
    print('C12 inputs OK, six records and',len(parts),'controller ranges',flush=True)
    keys = restore.encoded_names(a)
    raw = restore.assemble(a,updates,env,keys)
    b = restore.pvf.Archive(raw,env)
    restore.verify(a,b,updates,keys)
    test.verify(a,b,work)
    test.replay(game,b)
    records = [[i,path(a,i),digest(a.raw(i)),digest(v)] for i,v in sorted(updates.items())]
    del a,b,keys
    dest.mkdir(parents=True)
    (dest/'records.json').write_text(json.dumps(records,indent=2),encoding='utf8')
    (dest/'Script.pvf').write_bytes(raw)
    (dest/'DNF.exe').write_bytes(game)
    generate(image,parts,dest,raw)
    print('PASS paired readback',digest(raw),digest(game),flush=True)
    for name,ver,key in [('from12','C12',BASE),('from11','C11',PREVIOUS),('from101','C10.1',SOURCE)]:
        old=base if ver=='C12' else (lab/('BattleMage-'+ver)/'pvf/Script.pvf').read_bytes()
        check(digest(old)==key,'Bad upgrade source '+ver)
        payload=delta(old,raw)
        (dest/(name+'.delta')).write_bytes(payload)
        print(name,len(payload),digest(payload),flush=True)


if __name__=='__main__':
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument('--output',type=Path,required=True)
    build(Path(__file__).resolve().parents[3],p.parse_args().output)
