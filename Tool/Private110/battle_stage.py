"""Offline 7326ED30 -> Stage. Only writes a fresh directory in the private lab."""
from pathlib import Path
import json
import posixpath
import struct
import sys
import zlib

from battle_eleven import path, decoded, get
from battle_ten import restore, check, digest
from battle_fourteen_pack import NAME
import battle_stage_chaser as chaser
import battle_stage_cinema as cinema
import battle_stage_talisman as stones
import battle_stage_motion as motion
import battle_stage_second as second
import battle_stage_voice as voice

BASE='7326ed3002849ba1da3748d1a1689c587dfe0678e83088841be92ee013c8cb00'
ROOT=Path(__file__).resolve().parents[3]
LAB=ROOT/'Lab'
WORK=LAB/'BattleMage-Stage'
PREVIOUS=LAB/'BattleMage-Final/pvf'
LATE=LAB/'BattleMage-UTPro34/text'


def delta(old,new):
    # Index short anchors in the original, then copy the exact common runs.
    # A reassembled directory may move the entire tail of a large archive.
    stream=bytearray(b'BMC5'+bytes.fromhex(digest(old))+bytes.fromhex(digest(new)))
    step=16384
    anchors={old[i:i+20]:i for i in range(0,len(old),step)}
    pos=shift=0
    while pos<len(new):
        size=min(step,len(new)-pos)
        block=new[pos:pos+size]
        start=pos+shift
        if start<0 or block!=old[start:start+size]:
            start=-1
            if size==step:
                # The next old block boundary can be at any byte within
                # this slice, including after a large insertion. A nearby
                # match is used only as a hint, then checked byte-for-byte.
                for guess in (pos+shift,pos):
                    at=old.find(block[:64],max(0,guess-131072),guess+131072)
                    if at>=0 and old[at:at+size]==block:
                        start=at
                        break
                if start<0:
                    for j in range(size-19):
                        p=anchors.get(bytes(block[j:j+20]))
                        if p is not None and p>=j and old[p-j:p-j+size]==block:
                            start=p-j
                            break
        if start>=0:
            shift=start-pos
            stream.extend(struct.pack('<iii',start,size,0))
        else:
            stream.extend(struct.pack('<iii',0,0,size))
            stream.extend(block)
        pos+=size
    return zlib.compress(stream,level=6,wbits=-15)


def program(source):
    edits=chaser.controller(source,stones.changes(source))
    game=bytearray(source)
    end=0
    for j,block in sorted(edits.items()):
        check(j>=end and j+len(block)<=len(source),'Overlapping controller edits')
        game[j:j+len(block)]=block
        end=j+len(block)
    return game,edits


def manifest(exe,edits,pvf,art):
    lines=['using System.IO;','internal static class StageData {',
           'internal const string Hash = "'+digest(pvf).upper()+'";',
           'internal const long Length = '+str(len(pvf))+';',
           'internal const string Images = "'+digest(art).upper()+'";',
           'internal const long Size = '+str(len(art))+';',
           'internal static void Upgrade(Stream s) {',
           'if (s.Length != 0xde18000) throw new InvalidDataException("程序版本不一致。");']
    for j,block in sorted(edits.items()):
        old=exe[j:j+len(block)]
        lines.append(f'PrecenciaTrial.WriteWindow(s, {j:#x}, "{old.hex()}", "{block.hex()}");')
    return '\n'.join(lines+['}', '}',''])


def compile_tracks(a):
    tracks=cinema.Cinema(a)
    tracks.prepare(LAB)
    bolt=chaser.Chaser(a)
    bolt.prepare(LATE)
    form=motion.Motion(a)
    form.run()
    hit=second.Second(a)
    hit.run(LAB)
    modules={'cinema':tracks.changes,'projectile':bolt.changes,'form':form.changes,'slash':hit.changes}
    gear=stones.build(a,LAB,LATE)
    ids=[stones.EQU,stones.STK]+[stones.DRAGON[i][0] for i in stones.UNIQUE]
    modules['talismans']={i:gear[path(a,i)] for i in ids}
    changes={}
    for key,part in modules.items():
        check(not changes.keys() & part.keys(),'Record overlap '+key)
        changes.update(part)
    calls=voice.build(a,LAB,LATE,{path(a,i):row for i,row in changes.items()})
    sound={i:calls[path(a,i)] for i in voice.SPECIAL+voice.REGULAR}
    check(set(changes)&set(sound)=={620004,620551,632675},'Unexpected sound combination')
    changes.update(sound)
    modules['voice']=sound
    print('Modules',[(key,len(group)) for key,group in modules.items()],'distinct',len(changes),flush=True)
    return changes,tracks,bolt,modules


def verify(a,b,art,cin,bolt):
    from test_battle_stage_motion import verify as verify_motion
    from test_battle_stage_voice import verify as verify_voice, banks
    from test_battle_stage_talisman import check_pvf
    verify_motion(a,b)
    second.verify(a,b)
    verify_voice(a,b)
    banks(WORK/'voice')
    check_pvf(a,LAB,b)
    chaser.verify(a,b)
    limits=json.loads((WORK/'art/verified.json').read_text())
    for j,(name,_) in enumerate(json.loads((LAB/'BattleMage-C9/exticion.json').read_text())):
        offset=struct.unpack_from('<I',art,20+264*j)[0]
        limits[name[7:]]=struct.unpack_from('<I',art,offset+28)[0]
    seen=set()
    for obj in (cin,bolt):
        for i,seq in obj.tracks.items():
            d=decoded(b,i)
            imgs=d[d.index('[IMAGE PATH]')+1:d.index('[/IMAGE PATH]')]
            check([f.time for f in seq]==cinema.clock(b,i),'Time '+str(i))
            for f,(idx,row) in zip(seq,get(d,'[IMAGE EX]',2),strict=True):
                if not f.sheet:
                    check(idx==-1,'Bad clear')
                    continue
                key=f.sheet.lower()
                check(idx>=0 and imgs[idx]==f.sheet and row==f.index,'Art mapping')
                if key in limits:
                    check(0<=row<limits[key],f'Unavailable frame {key} {row} in {i}')
                    seen.add(key)
        for als,(owner,items) in obj.bindings.items():
            data=decoded(b,als)
            refs=get(data,'[use animation]',2)
            for (ref,alias),(child,start,z,opaque) in zip(refs,items,strict=True):
                target=posixpath.normpath(posixpath.join(posixpath.dirname(path(b,owner)),ref))
                key='[no apply global alpha]' if opaque else '[none effect add]'
                check(path(b,child)==target and [start,z,alias] in get(data,key,3),'Bad link')
    d=decoded(b,1526022)
    check(get(d,'[IMAGE PATH]',1)==[[cinema.CUT]] and
          get(d,'[IMAGE EX]',2)==[[0,i] for i in range(28)] and
          cinema.clock(b,1526022)==[50]*28,'Cut scene')
    check(sum('/superchaser/' in n for n in seen)==9,'SuperChaser art')
    for i in (620330,620331,620332,620333):
        check(cinema.clock(a,i)==cinema.clock(b,i),'398 time')
    for i in (3551222,3551125,3551041,2978457,2978456):
        check(a.raw(i)==b.raw(i),'Changed skill definition')
    print('PASS 398',len(cin.audit),'scene placements, 28 cut-in pictures,',
          len(seen),'verified art paths. Six chaser definitions with exact hit frames.',flush=True)


def build(dest,images):
    check(__debug__ and dest.resolve().parent==WORK.resolve() and not dest.exists(),'Use new Stage path')
    art=cinema.art(LAB,images)
    report=json.loads((WORK/'art/packcheck.json').read_text(encoding='utf8'))
    check(report['valid'] and report['headerHashValid'] and report['decodedImgCount']==69
          and report['sha256'].lower()==digest(art),'Require UTPro readback')
    src=(PREVIOUS/'Script.pvf').read_bytes()
    check(digest(src)==BASE,'Requires 7326ED30')
    env=restore.pvf.Client100Envelope((ROOT/'input/sk.dat').read_bytes(),
                                      ROOT/'server/Server/Data/Client110Profile.json')
    a=restore.pvf.Archive(src,env)
    changes,cin,bolt,modules=compile_tracks(a)
    names=restore.encoded_names(a)
    raw=restore.assemble(a,changes,env,names)
    b=restore.pvf.Archive(raw,env)
    restore.verify(a,b,changes,names)
    verify(a,b,art,cin,bolt)
    records=dict(old=BASE,pvf=digest(raw),images=digest(art),scenes=cin.audit,
                 modules={key:sorted(items) for key,items in modules.items()},
                 changes=[[k,path(a,k),digest(a.raw(k)),digest(v)] for k,v in sorted(changes.items())])
    del a,b,names,cin,bolt,changes,modules
    source=(PREVIOUS/'DNF.exe').read_bytes()
    game,parts=program(source)
    records['exe']=digest(game)
    dest.mkdir()
    (dest/'records.json').write_text(json.dumps(records,ensure_ascii=False,indent=2),encoding='utf8')
    (dest/'StageData.cs').write_text(manifest(source,parts,raw,art),encoding='utf8')
    for filename,data in (('Script.pvf',raw),('DNF.exe',game),(NAME,art)):
        (dest/filename).write_bytes(data)
        print(filename,len(data),digest(data),flush=True)
    for name,before,after in (('pvf',src,raw),('art',(PREVIOUS/NAME).read_bytes(),art)):
        payload=delta(before,after)
        (dest/(name+'.delta')).write_bytes(payload)
        print(name,'delta',len(payload),digest(payload),flush=True)


if __name__=='__main__':
    build(Path(sys.argv[1]),Path(sys.argv[2]))
