"""Build from a verified, read-only Timing install. No server access."""
from pathlib import Path
import json
import csv
import struct
import sys

from battle_stage import LAB, WORK, delta
from battle_review import BEFORE, ART, SKILL_TEXT, load, replace_labels
from battle_ten import check, digest, restore
from battle_eleven import path
import battle_362_exticion as cinematic
import battle_362_chaser as chaser
import battle_362_slash as slash
import battle_362_rune as rune

OUT=LAB/'BattleMage-Release362'
EXE='2f66ef2f9acbae5dbf77948c141267354aab26585835b32e90bfbd70e2f70176'
PARTS=(chaser,slash,rune)
SIZE=0xde18000
ADD=0x1000


def program(extra=(), growth=ADD):
    import pefile
    raw=(WORK/'pvf/DNF.exe').read_bytes()
    check(len(raw)==SIZE and digest(raw)==EXE,'Stage executable')
    pe=pefile.PE(data=raw,fast_load=True)
    last=pe.sections[-1]
    check(last.Name.rstrip(b'\0')==b'.bm13' and last.VirtualAddress==last.PointerToRawData==0xde11000
          and last.Misc_VirtualSize==last.SizeOfRawData==0x7000 and last.Characteristics==0x60000020
          and pe.OPTIONAL_HEADER.SizeOfImage==SIZE,'Stage section')
    image=bytearray(raw)
    image.extend(bytes(growth))
    edits=[]
    def header(p):
        n=struct.unpack_from('<I',raw,p)[0]
        edits.append((p,raw[p:p+4],struct.pack('<I',n+growth)))
    header(pe.OPTIONAL_HEADER.get_field_absolute_offset('SizeOfImage'))
    header(last.get_file_offset()+8)
    header(last.get_file_offset()+16)
    for at,before,after in edits:
        image[at:at+4]=after
    for part in (*PARTS,cinematic,*extra):
        edits.extend(part.exe_changes(image))
    end=0
    for at,before,after in sorted(edits):
        check(end<=at and before!=after and len(before)==len(after)>0 and
              (raw[at:at+len(before)] if at<SIZE else bytes(len(before)))==before,'overlap '+hex(at))
        end=at+len(after)
        check(end<=SIZE+growth,'overflow')
        image[at:end]=after
    candidate=bytes(image)
    slash.verify_exe(candidate)
    post=pefile.PE(data=candidate,fast_load=True)
    check(post.OPTIONAL_HEADER.SizeOfImage==len(candidate) and
          post.sections[-1].Misc_VirtualSize==post.sections[-1].SizeOfRawData==0x7000+growth and
          post.OPTIONAL_HEADER.AddressOfEntryPoint==pe.OPTIONAL_HEADER.AddressOfEntryPoint and
          post.get_offset_from_rva(len(candidate)-1)==len(candidate)-1,'PE layout')
    return raw,candidate,sorted(edits)


def prove(a,b,film,dest,image):
    for part in PARTS:
        part.verify(a,b,dest)
    motion=cinematic.verify(a,b,film)
    with (dest/'三觉动作事件.csv').open('w',encoding='utf-8-sig',newline='') as f:
        csv.writer(f).writerows([['帧','时间毫秒','类型','事件','参数一','参数二','参数三'],*motion['events']])
    import test_battle_362_rune as runes
    runes.replay(b,image)
    return motion


def build(dest, *, out=OUT, extra=(), growth=ADD, verify=None, movie=cinematic.Film, cache=None, tables=()):
    check(__debug__ and dest.parent.resolve()==out.resolve() and not dest.exists(),'fresh directory')
    raw,env,a=load()
    if cache:
        del raw
        raw=cache.open(cache.baseline)
        a.data=cache.temporary(a.data)
    for part in extra:
        if part not in tables and hasattr(part,'changes'):
            check(not part.changes(a) and not part.labels(a), 'extension must not edit the verified PVF')
    base,image,edits=program(extra, growth)
    if cache:
        del base
        base=cache.open(WORK/'pvf/DNF.exe')
        image=cache.temporary(image)
    print('EXE',digest(image),len(edits),'ranges',flush=True)
    film=movie(a)
    film.assemble()
    labels=dict(cinematic.LABELS)
    for part in (*PARTS,*tables):
        for i,buf in part.changes(a).items():
            film.put(i,buf)
        words=part.labels(a)
        check(not (words.keys()&labels.keys()),'duplicate text')
        labels.update(words)
    film.put(SKILL_TEXT,replace_labels(a.raw(SKILL_TEXT),labels))
    changes={i:v for i,v in film.changes.items() if a.raw(i)!=v}
    print('PVF',len(changes),'records',flush=True)
    class View:
        def raw(self,i):
            return changes[i] if i in changes else a.raw(i)
        def __getattr__(self,k):
            return getattr(a,k)
    cinematic.verify(a,View(),film)
    print('motion preflight passed',flush=True)
    names=restore.encoded_names(a)
    buf=restore.assemble(a,changes,env,names)
    if cache:
        buf=cache.temporary(buf)
    b=restore.pvf.Archive(buf,env)
    restore.verify(a,b,changes,names)
    dest.mkdir(parents=True)
    motion=prove(a,b,film,dest,image)
    if hasattr(film,'validate'):
        motion['attributes']=film.validate(b,dest)
    for part in tables:
        part.verify(a,b,dest)
    if verify is not None:
        verify(a,b,base,image,motion,dest)
    print('Readback: ',motion['layers'],motion['pictures'],flush=True)
    report=dict(old=BEFORE,pvf=digest(buf),length=len(buf),art=ART,exe=digest(image),stage=EXE,
                edits=[[hex(at),len(x),digest(x),digest(y)] for at,x,y in edits],
                changes=[[i,path(a,i),digest(a.raw(i)),digest(val)] for i,val in sorted(changes.items())])
    (dest/'records.json').write_text(json.dumps(report,indent=2),encoding='utf8')
    (dest/'proof.json').write_text(json.dumps(motion,indent=2),encoding='utf8')
    (dest/'Script.pvf').write_bytes(buf)
    (dest/'pvf.delta').write_bytes(delta(raw,buf))
    (dest/'SyncData.cs').write_text('internal static class SyncData {\n'
        +'internal const string Before="'+BEFORE.upper()+'", After="'+report['pvf'].upper()
        +'", Art="'+ART.upper()+'", Exe="'+digest(image).upper()+'";\n'
        +'internal const long Length='+str(len(buf))+';\n}\n',encoding='utf8')
    with (dest/'changes.bin').open('wb') as f:
        f.write(struct.pack('<III',SIZE,growth,len(edits)))
        for at,old,new in edits:
            f.write(struct.pack('<II',at,len(old))+old+new)
    print('Verified',report['pvf'],report['exe'],flush=True)


if __name__=='__main__':
    build(OUT/sys.argv[1])
