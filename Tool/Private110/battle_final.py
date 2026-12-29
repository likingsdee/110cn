"""Build the C13/C14 -> final offline PvE bundle in a new Lab directory."""
import argparse
import json
from pathlib import Path
import struct
import pefile

from battle_eleven import path, decoded, get
from battle_ten import check, restore, delta, digest
from battle_fourteen import PVF as THIRTEEN
from battle_fourteen_pack import NAME,BASE
from battle_final_motion import Visual,ASSET,EXT
import battle_final_icons as icons
import battle_final_chaser as controller
from test_battle_final_tree import verify as verify_tree

FOURTEEN='9d8e2a39d3060d4451028901a30bbc7a873707ffdb61864fd20c89547e169756'
FIGURE='d0961709b287e9e1155363c52a9bda90756a7318854dfcab613b9ef59ea37e4d'
SOURCES={
    'newsword01':('avatar',34,13,2,'a8c54fa8eea8687624e64177097cf4da52fedf38e4dc89b32b163719e68c2a86'),
    'newsword02':('avatar',35,26,16,'10e4aa73db0e9b48f32886474280608384eeace7ff8876b2d8f33cdb16ec0158'),
    'newsword03':('avatar',36,21,12,'ca2081b714e137461746f075205fb4e0a009b12973d8404fee4e057b893b27ae'),
    'new_qc_bodynew':('quasarexplosion',5,19,8,'e60f07ea9209d9a40a070a26cc11576532e03e04f84569b293d3c283f20850c1'),
    'new_qc_bodynew_effect':('quasarexplosion',6,20,8,'fe43b39f1d2737aef6488c78bfbce517099e0e0ab6e1241c2f5f969334e0dc02'),
}


def entry(table,i):
    return struct.unpack_from('<II',table,20+264*i)


def art(images,before,index):
    # All five original keys are absent from the C14 script pool. Do not
    # reuse Yuna01..03: even outside Mage they have live animation references.
    check(digest(before)==FIGURE,'Requires C14 figure')
    result=bytearray(before)
    audit=[]
    for key,(category,origin,target,count,sha) in SOURCES.items():
        donor=images/('sprite_character_mage_effect_'+category+'.NPK')
        with donor.open('rb') as f:
            f.seek(20+264*origin)
            offset,size=struct.unpack('<II',f.read(8))
            f.seek(offset)
            data=f.read(size)
        check(digest(data)==sha and struct.unpack_from('<II',data,24)==(5,count),'Unexpected '+key)
        offset,limit=entry(before,target)
        check(index[target][0]=='sprite/'+(EXT+ASSET[key]+'.img').lower()
              and list(index[target][1][:2])==[offset,limit] and limit>=size,'Image slot '+key)
        result[offset:offset+limit]=data.ljust(limit,b'\0')
        audit.append([key,target,count,sha,size])
    intermediate=bytes(result)
    final=icons.build(images,intermediate)
    icons.verify_pack(intermediate,final)
    check(len(final)==len(before) and final[:14308]==before[:14308],'Pack changed shape')
    for k in range(len(index)):
        start,cap=entry(before,k)
        if k not in {1,13,19,20,21,26}:
            check(before[start:start+cap]==final[start:start+cap],'Unrelated image '+str(k))
    for key,k,count,sha,size in audit:
        start,cap=entry(before,k)
        check(digest(final[start:start+size])==sha and
              not any(final[start+size:start+cap]),'Stream import '+key)
    return final,audit


def sheets(b,model,index):
    limits={v[0].removeprefix('sprite/'):v[1][-1] for v in index}
    for _,_,target,count,_ in SOURCES.values():
        limits[index[target][0].removeprefix('sprite/')]=count
    for k in (0,2,3):
        limits[index[k][0].removeprefix('sprite/')]=174
    limits[index[1][0].removeprefix('sprite/')]=868
    hits=set()
    other=set()
    for i in sorted(set(model.tracks)|model.parents):
        d=decoded(b,i)
        paths=d[d.index('[IMAGE PATH]')+1:d.index('[/IMAGE PATH]')]
        for slot,n in get(d,'[IMAGE EX]',2):
            if slot==-1:
                continue
            check(0<=slot<len(paths),'Image table '+str(i))
            name=paths[slot].lower()
            if name.startswith(EXT.lower()):
                check(name in limits and 0<=n<limits[name], 'Unavailable image '+str((i,name,n)))
                hits.add(name)
            else:
                other.add(name)
    check(all(index[target][0].removeprefix('sprite/') in hits
              for _,_,target,_,_ in SOURCES.values()),'Missing new art')
    return sorted(hits),sorted(other)


def controller_data(dest,source,parts,game,archive,pack):
    lines=['using System.IO;','internal static class FinalData {',
           'internal const string Hash = "'+digest(archive).upper()+'";',
           'internal const long Length = '+str(len(archive))+';',
           'internal const string Images = "'+digest(pack).upper()+'";',
           'internal const long Size = '+str(len(pack))+';',
           'internal static void Upgrade(Stream s) {',
           'if(s.Length!=0xde18000) throw new InvalidDataException("程序版本异常。");']
    for pos,data in sorted(parts.items()):
        old=source[pos:pos+len(data)]
        check(len(old)==len(data) and game[pos:pos+len(data)]==data,'Controller range')
        lines.append(f'PrecenciaTrial.WriteWindow(s, {pos:#x}, "{old.hex()}", "{data.hex()}");')
    (dest/'FinalData.cs').write_text('\n'.join(lines+['}', '}','']),encoding='utf8')


def program(original):
    parts=controller.changes(original)
    result=bytearray(original)
    end=0
    for pos,data in sorted(parts.items()):
        check(pos>=end and pos+len(data)<=len(result),'Invalid program range')
        result[pos:pos+len(data)]=data
        end=pos+len(data)
    game=bytes(result)
    pe=pefile.PE(data=game,fast_load=True)
    check(pe.OPTIONAL_HEADER.SizeOfImage==len(original)==len(game)
          and pe.sections[2].VirtualAddress+pe.sections[2].Misc_VirtualSize==controller.STATE_END
          and pe.sections[-1].Characteristics==0x60000020
          and digest(game)=='2b4e1075d3300c162b49b8e7b5a884ade9b363ecf5e90829844dd37acb12ba23',
          'Controller readback failed')
    return game,parts


def build(root,dest,images):
    lab=root/'Lab'
    src=lab/'BattleMage-C14/pvf'
    work=lab/'BattleMage-Final'
    check(__debug__ and not dest.exists() and dest.resolve().is_relative_to(work.resolve()),
          'Use a new Final directory with assertions')
    original=(src/'DNF.exe').read_bytes()
    game,parts=program(original)
    print('Controller',digest(game),flush=True)
    del game
    before=(src/NAME).read_bytes()
    index=json.loads((lab/'BattleMage-C9/exticion.json').read_text(encoding='utf8'))
    image,items=art(images,before,index)
    print('Art',digest(image),flush=True)
    base=(src/'Script.pvf').read_bytes()
    check(digest(base)==FOURTEEN,'C14 PVF')
    env=restore.pvf.Client100Envelope((root/'input/sk.dat').read_bytes(),
                                      root/'server/Server/Data/Client110Profile.json')
    a=restore.pvf.Archive(base,env)
    visual=Visual(a)
    moves=visual.build()
    symbols=icons.changes(a)
    check(not set(moves).intersection(symbols),'Overlapping edits')
    updates=moves|symbols
    names=restore.encoded_names(a)
    print('Visual records',len(moves),'skills',len(symbols),flush=True)
    raw=restore.assemble(a,updates,env,names)
    b=restore.pvf.Archive(raw,env)
    restore.verify(a,b,updates,names)
    visual.verify(b)
    icons.verify(a,b)
    verify_tree(a,b)
    refs,other=sheets(b,visual,index)
    records=[[k,path(a,k),digest(a.raw(k)),digest(value)] for k,value in sorted(updates.items())]
    report=dict(records=records,assets=items,sheets=refs,external=other,aliases=visual.bindings,
                actors=sorted(visual.parents),baseline=FOURTEEN,pvf=digest(raw),npk=digest(image))
    print('Verified',digest(raw),len(refs),'sheets. Other references',other,flush=True)
    del a,b,names,visual
    dest.mkdir(parents=True)
    (dest/'records.json').write_text(json.dumps(report,ensure_ascii=False,indent=2),encoding='utf8')
    (dest/'Script.pvf').write_bytes(raw)
    (dest/NAME).write_bytes(image)
    game=program(original)[0]
    (dest/'DNF.exe').write_bytes(game)
    controller_data(dest,original,parts,game,raw,image)
    del game,original
    for number in (14,13):
        if number==13:
            base=(lab/'BattleMage-C13/pvf/Script.pvf').read_bytes()
            before=(images/NAME).read_bytes()
            check(digest(base)==THIRTEEN and digest(before)==BASE,'C13 sources')
        for key,old,new in (('pvf',base,raw),('art',before,image)):
            payload=delta(old,new)
            (dest/f'{key}{number}.delta').write_bytes(payload)
            print(key,number,len(payload),digest(payload),flush=True)


if __name__=='__main__':
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('output',type=Path)
    parser.add_argument('images',type=Path)
    args=parser.parse_args()
    build(Path(__file__).resolve().parents[3],args.output,args.images)
