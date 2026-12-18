"""Prepare an offline, hash-bound fatigue policy patch; never edits its inputs."""
import argparse
from collections import defaultdict
import json
from pathlib import Path
import struct
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'Festival2021'))
import patch_pvf as pvf

PRODUCT = 490000031
SHOP = 'itemshop/(r)equipmentshop7.shp'
FIELDS = {'name','explain','grade','rarity','usable job','/usable job','attach type','minimum level','cool time',
          'icon','icon mark','stackable type','move wav','action type','/action type','stack limit','use action packet',
          'cooltime maintenance','action usable place','/action usable place','total usable count','usable period',
          'flavor text','weight','field image','item group name','need material','/need material','expert type',
          'expiration date','item category','/item category','impossible contents','/impossible contents',
          'daily delete item','purchase limit','/purchase limit','maximum level','daily purchase limit',
          'reset daily purchase item','value','price','fatiguetime monthly delete'}


def sections(tokens):
    starts = [i for i, (kind, _) in enumerate(tokens) if kind == 3]
    return [(str(tokens[start][1]).strip('[]'), start, end)
            for start, end in zip(starts, starts[1:] + [len(tokens)])]


def rewrite_item(item, tokens):
    fields = sections(tokens)
    if any(name not in FIELDS for name, _, _ in fields):
        raise ValueError('Unknown fatigue field; review it before patching')
    actions = [tokens[start+1:end] for name,start,end in fields if name == 'action type']
    if len(actions) != 1 or len(actions[0]) != 2 or actions[0][0] not in ((6,'[add fatigue]'),(8,'[add fatigue]')):
        raise ValueError('Expected one complete add-fatigue action')
    kind, amount = actions[0][1]
    if kind != 0 or not 1 <= amount <= 156:
        raise ValueError('Fatigue recovery must be between 1 and 156')
    types = [tokens[start+1:end] for name,start,end in fields if name == 'stackable type']
    if len(types) != 1 or types[0] not in ([(6,'[expert town potion]'),(0,0)],[(6,'[unlimited waste]'),(0,0)]):
        raise ValueError('Unknown fatigue source type')
    attach = [(start,end) for name,start,end in fields if name == 'attach type']
    if len(attach) != 1 and not (item == 8221 and len(attach) == 2
            and tokens[attach[0][0]+1:attach[0][1]] == [(6,'[trade]')]
            and tokens[attach[1][0]+1:attach[1][1]] == [(6,'[account]')]):
        raise ValueError('Unreviewed conflicting attachment policy')
    if item == PRODUCT and any(name in ('expiration date','usable period','daily delete item','fatiguetime monthly delete') for name,_,_ in fields):
        raise ValueError('Seria product must have no acquisition expiry')
    contents = []
    for name,start,end in fields:
        if name != 'impossible contents': continue
        for pair in tokens[start+1:end]:
            if pair[0] not in (6,8) or pair[1] not in ('gift','ban redeemitem','charac cargo','hardcore mode','delete booster'):
                raise ValueError('Unknown source preservation or content restriction')
            if pair not in contents: contents.append(pair)
    output = []
    for name,start,end in fields:
        values = tokens[start+1:end]
        if name in ('total usable count','expert type','action usable place','/action usable place','impossible contents','/impossible contents'):
            if name == 'expert type' and values != [(6,'[alchemist]')]:
                raise ValueError('Unknown profession restriction')
            continue
        if name == 'attach type' and (start,end) != attach[-1]:
            continue
        if name == 'cool time': values = [(0,0)]
        if name == 'maximum level': values = [(0,100)]
        if name == 'stackable type': values = [(6,'[expert town potion]'),(0,0)]
        if name == 'item category':
            if any(value not in ('event','must use at pcbang') for _,value in values):
                raise ValueError('Unknown item category')
            values = [pair for pair in values if pair[1] != 'must use at pcbang']
        if name == 'explain':
            values = [(6,f'使用后恢复{amount}点疲劳值。不限使用次数，无冷却；城镇内使用，恢复后不能超过156点。')]
        if item == PRODUCT and name == 'name': values = [(6,'抗疲劳秘药（156点，无次数限制）')]
        if item == PRODUCT and name == 'price': values = [(0,1)]
        output.extend([(3,'['+name+']')]+values)
    output.extend([(3,'[action usable place]'),(6,'[village]'),(6,'[seria room]'),(3,'[/action usable place]')])
    if contents: output.extend([(3,'[impossible contents]')]+contents+[(3,'[/impossible contents]')])
    if item == PRODUCT and not any(name == 'price' for name,_,_ in fields):
        output.extend([(3,'[price]'),(0,1)])
    # Reusable sources retain their explicit do-not-consume flag.
    if types[0][0][1] == '[unlimited waste]' and not any(pair == (6,'delete booster') for pair in output):
        raise ValueError('Reusable source has no verified preservation flag')
    return output


def rewrite_shop(tokens):
    if tokens.count((0,PRODUCT)):
        raise ValueError('Product is already present; review the current shop')
    endings = [i for i,pair in enumerate(tokens) if pair == (3,'[/item list]')]
    if len(endings) != 2:
        raise ValueError('Expected the two reviewed Seria product tabs')
    return tokens[:endings[-1]]+[(0,PRODUCT)]+tokens[endings[-1]:]


def decode(archive, index):
    return [(kind,archive.string(value) if kind in (3,6,8) else value)
            for kind,value in struct.iter_unpack('<Bi',archive.raw(index))]


def specification(archive, path, index, tokens):
    original = archive.raw(index)
    def encode(pair):
        kind,value = pair
        if kind == 0: return {'type':0,'int':value}
        if kind in (3,6,8): return {'type':kind,'string':value}
        return {'rawHex':struct.pack('<Bi',kind,value).hex()}
    return {'path':path,'expectedRawSha256':pvf.sha256(original),
            'tokenSplices':[{'at':0,'deleteCount':len(original)//5,'insert':[encode(pair) for pair in tokens]}]}


def prepare(source, sidecar, profile):
    envelope = pvf.Client100Envelope(Path(sidecar).read_bytes(),profile)
    archive = pvf.Archive(Path(source).read_bytes(),envelope)
    index_path = 'list/stackable.lst'
    index = archive.find_targets({index_path:index_path})[index_path]
    rows = decode(archive,index)
    mapping = {rows[i][1]:rows[i+1][1].replace('\\','/') for i in range(0,len(rows)-1,2) if rows[i][0] == 0}
    paths = {path.casefold():path for path in mapping.values()}
    paths[SHOP] = SHOP
    found = archive.find_targets(paths)
    groups = defaultdict(list)
    for item,path in mapping.items():
        idx = found[path.casefold()]
        if archive.row(idx)[5] == 1: groups[archive.row(idx)[2]].append((item,path,idx))
    replacements = []
    ids = []
    for entries in groups.values():
        for item,path,idx in entries:
            tokens = decode(archive,idx)
            if not any(kind in (6,8) and value == '[add fatigue]' for kind,value in tokens): continue
            replacements.append(specification(archive,path,idx,rewrite_item(item,tokens)))
            ids.append(item)
        archive._chunks.clear()
    if len(ids) != 398 or PRODUCT not in ids:
        raise ValueError('Expected the reviewed 398-item fatigue family')
    idx = found[SHOP]
    replacements.append(specification(archive,SHOP,idx,rewrite_shop(decode(archive,idx))))
    return {'format':pvf.FORMAT,'sourceSha256':pvf.file_sha256(source),'replacements':replacements},sorted(ids)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for field in ('source','sidecar','profile','manifest'): parser.add_argument('--'+field,required=True,type=Path)
    args = parser.parse_args()
    manifest,ids = prepare(args.source,args.sidecar,args.profile)
    with args.manifest.open('x',encoding='utf8') as target: json.dump(manifest,target,ensure_ascii=False)
    print(json.dumps({'fatigueItems':len(ids),'shopProduct':PRODUCT,'manifest':str(args.manifest)}))


if __name__ == '__main__': main()
