"""Assemble an offline C12 test archive, with deltas for both existing test copies."""
import argparse
from pathlib import Path
import json
import battle_twelve_form as form
import battle_twelve_dragon as dragon
import battle_twelve_levels as levels
import battle_twelve_skills as skills
from battle_eleven import SOURCE, path
from battle_ten import check, restore, digest, delta

PREVIOUS = '188f8ba4119e99b7b75c4146188656a48bb7dc431575d8383d3ab3245534ac51'
KEEP = (620620, 404743, 632451, 632452, 632456, 632458, 3551246, 3551213,
        3551222, 3551223, 3551126, 3551215, 3551173, 3551032, 3551033, 3551041,
        3550997, 3551035, 3342851, 2925780, 2925781)

def build(root, output):
    check(__debug__, 'Do not disable resource verification with Python optimization')
    lab = root/'Lab'
    check(not output.exists() and output.resolve().is_relative_to(lab.resolve()/'BattleMage-C12'),
          'Provide a fresh directory within Lab/BattleMage-C12')
    base = (lab/'BattleMage-C10.1/pvf/Script.pvf').read_bytes()
    check(digest(base) == SOURCE, 'Incorrect C10.1 archive')
    env = restore.pvf.Client100Envelope((root/'input/sk.dat').read_bytes(),
                                        root/'server/Server/Data/Client110Profile.json')
    a = restore.pvf.Archive(base, env)
    updates, records = {}, []
    for group, mod in (('form',form), ('dragon',dragon), ('levels',levels), ('skills',skills)):
        part = mod.changes(a)
        check(not updates.keys() & part.keys(), 'Competing changes in '+group)
        updates.update(part)
        for i, value in sorted(part.items()):
            records.append([group,i,path(a,i),digest(a.raw(i)),digest(value)])
        print(group, len(part), flush=True)
    check(set(KEEP).isdisjoint(updates), 'Protected record')
    keys = restore.encoded_names(a)
    result = restore.assemble(a, updates, env, keys)
    b = restore.pvf.Archive(result, env)
    restore.verify(a, b, updates, keys)
    for i in KEEP:
        check(a.raw(i)==b.raw(i), 'Changed protected record '+str(i))
    from test_battle_twelve_dragon import verify as verify_dragon
    from test_battle_twelve_form import verify as verify_form
    from test_battle_twelve import verify as verify_skills
    verify_form(a,b)
    verify_dragon(a,b)
    verify_skills(a,b)
    print('readback',len(records),digest(result),len(result),flush=True)
    previous = (lab/'BattleMage-C11/pvf/Script.pvf').read_bytes()
    check(digest(previous)==PREVIOUS, 'Incorrect C11 archive')
    output.mkdir(parents=True)
    (output/'Script.pvf').write_bytes(result)
    (output/'records.json').write_text(json.dumps(records,indent=1),encoding='utf-8')
    for name, source in (('from101',base),('from11',previous)):
        payload = delta(source,result)
        (output/(name+'.delta')).write_bytes(payload)
        print(name,len(payload),digest(payload),flush=True)
    descriptor = 'internal static class C12Data { internal const string Hash = "'+digest(result).upper()
    (output/'C12Data.cs').write_text(descriptor+'"; internal const long Length = '+str(len(result))+'; }\n',
                                     encoding='utf-8')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output',type=Path,required=True)
    build(Path(__file__).resolve().parents[3],parser.parse_args().output)
