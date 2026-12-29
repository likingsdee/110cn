"""Only accepts the verified C13 laboratory images and a fresh C14 output."""
import argparse
import json
from pathlib import Path
from struct import pack
import pefile

from battle_ten import check, delta, digest, restore, MOTIONS
from battle_eleven import decoded, path, get
import battle_fourteen_form as form
import battle_fourteen_pack as art
import battle_fourteen_shift as shift
import battle_fourteen_dash as dash
import battle_fourteen_chaser as chaser

PVF='8996535c323e12d2efb6298b69a9d703efc2c2ee0b7f2ed0c51223b0b628cfea'
EXE='ca7b5bf40621732c25942655229f94009da0f6164f8e42fb03a0ba3419992566'
BASE,END=0xde15000,0xde18000


def program(image):
    check(len(image)==BASE and digest(image)==EXE, 'Expected C13 lab controller')
    parts={p:pack('<I',v) for p,v in (
        (0x1b4,0x746e000),(0x1e8,END),(0x2f8,0xca556b0-0xaffd000),
        (0x410,0x7000),(0x418,0x7000))}
    for page,module in enumerate((shift,dash,chaser)):
        pos=BASE+4096*page
        changes=module.changes(image)
        check(pos in changes and 0<len(changes[pos])<=4096, 'Invalid page')
        for p,data in changes.items():
            check(p not in parts and (p==pos or 0x1000<=p<p+len(data)<=BASE),'Scope')
            parts[p]=data
    result=bytearray(image)+bytearray(END-BASE)
    last=0
    for p,data in sorted(parts.items()):
        check(last<=p, 'Overlap')
        result[p:p+len(data)]=data
        last=p+len(data)
    game=bytes(result)
    pe=pefile.PE(data=game,fast_load=True)
    last=pe.sections[-1]
    check(pe.FILE_HEADER.NumberOfSections==10 and last.Name.rstrip(b'\0')==b'.bm13'
          and last.Characteristics==0x60000020 and last.SizeOfRawData==last.Misc_VirtualSize==0x7000
          and pe.sections[2].VirtualAddress+pe.sections[2].Misc_VirtualSize==0xca556b0
          and last.VirtualAddress+last.SizeOfRawData==len(game)==pe.OPTIONAL_HEADER.SizeOfImage,
          'PE boundaries')
    for p,data in parts.items():
        check(pe.get_offset_from_rva(p)==p and game[p:p+len(data)]==data, 'Readback')
    return game,parts


def generate(dest,image,parts,pvf,packfile):
    lines=['using System.IO;','internal static class C14Data {',
           'internal const string Hash = "'+digest(pvf).upper()+'";',
           'internal const long Length = '+str(len(pvf))+';',
           'internal const string Images = "'+digest(packfile).upper()+'";',
           'internal const long Size = '+str(len(packfile))+';',
           'internal static void Upgrade(Stream s) {',
           'if(s.Length!=0xde15000) throw new InvalidDataException("C13 程序长度异常。");',
           's.SetLength(0xde18000);']
    for p,data in sorted(parts.items()):
        expected=image[p:p+len(data)] if p<BASE else bytes(len(data))
        lines.append(f'PrecenciaTrial.WriteWindow(s, {p:#x}, "{expected.hex()}", "{data.hex()}");')
    (dest/'C14Data.cs').write_text('\n'.join(lines+['}', '}','']),encoding='utf8')


def verify(a,b,report,updates,bounds):
    old,new=decoded(a,MOTIONS),decoded(b,MOTIONS)
    check([i for i,(x,y) in enumerate(zip(old,new)) if x!=y]==[115] and len(old)==len(new)
          and new[115].lower()=='animation/randompiercestrikefinishex.ani','Only slot 57')
    for i in updates:
        if i==MOTIONS or i in (404721,404722):
            continue
        seq=decoded(b,i)
        check(not set(seq).intersection(('[ATTACK BOX]','[DAMAGE BOX]','[SET FLAG]',
                        '[PLAY SOUND]','[OFFSET]','[X MOVE INFO]')),'Gameplay tag '+str(i))
        check(len(get(seq,'[DELAY]',1))==get(seq,'[FRAME MAX]',1)[0][0], 'Frame count')
        sheet=get(seq,'[IMAGE PATH]',1)[0][0]
        if sheet in art.SHEETS:
            for index,pose in get(seq,'[IMAGE EX]',2):
                if index!=-1:
                    check(index==0 and 0<=pose<174,'Pose range')
    for master,action in report['roster'].items():
        check(a.raw(master)==b.raw(master),'Parent changed')
        for i,k,offset,depth in action['layers']:
            data=decoded(b,i)
            poses=[pose for slot,pose in get(data,'[IMAGE EX]',2) if slot>=0]
            if poses:
                check(poses==[v for v in action['poses'] if v>=0] and
                      get(data,'[IMAGE PATH]',1)==[[art.SHEETS[k]]] and
                      sum(form.clock(b,i))==action['clock'],'Layer drift '+str(i))
                for pose in poses:
                    x,y,w,h=bounds[k][pose]
                    if k==0:
                        check(w>1 and h>1,'Empty body pose '+str(pose))
    for i,expected in ((620605,range(14,18)),(620589,range(10)),(620566,range(18,22)),
                       (620547,(98,101,102,103)),(620548,(158,159,160,164,165)),
                       (620549,(36,37,38,39,40,41))):
        check(report['roster'][i]['poses']==list(expected), 'Movement '+str(i))
    for i in (620620,404743,620634,620631,620598,620599,404752,620639,3551213,3551246,
              3551032,3551033,3551041,3551223,2925780,2925781):
        check(a.raw(i)==b.raw(i),'Unexpected change '+str(i))
    for i,t in ((632683,400),(632671,1040),(632692,350),(632693,350)):
        check(sum(form.clock(b,i))==t, '112 visual duration')
    for i in (404721,404722):
        link=decoded(b,i)
        for ref,key in get(link,'[use animation]',2):
            j=int(key[2:])
            check(ref.lower()=='../../'+path(b,j)[len('character/mage/'):],'Link target')
            if j in (632652,632653,632666,632667):
                check(link[link.index(key,link.index(key)+1)-2]==7,'Impact')
    for i in updates:
        if path(b,i).startswith('equipment/character/mage/avatar/'):
            owner=620634 if 'finishex' in path(b,i) else 620631
            for key,size in (('[IMAGE EX]',2),('[IMAGE POS]',2),('[IMAGE ROTATE]',1),('[DELAY]',1)):
                check(get(decoded(b,i),key,size)==get(decoded(b,owner),key,size),'Gear '+str(i))


def build(root,dest,images):
    lab=root/'Lab'
    source=lab/'BattleMage-C13/pvf'
    work=lab/'BattleMage-C14'
    check(__debug__ and not dest.exists() and dest.resolve().is_relative_to(work.resolve()),'New lab output required')
    before,packfile,bounds=art.build(images)
    image=(source/'DNF.exe').read_bytes()
    game,parts=program(image)
    print('Verified components',digest(game),digest(packfile),flush=True)
    del game
    base=(source/'Script.pvf').read_bytes()
    check(digest(base)==PVF, 'Expected C13 PVF')
    env=restore.pvf.Client100Envelope((root/'input/sk.dat').read_bytes(),root/'server/Server/Data/Client110Profile.json')
    a=restore.pvf.Archive(base,env)
    updates,report=form.changes(a)
    names=restore.encoded_names(a)
    print('Building',len(updates),'records',flush=True)
    raw=restore.assemble(a,updates,env,names)
    b=restore.pvf.Archive(raw,env)
    restore.verify(a,b,updates,names)
    verify(a,b,report,updates,bounds)
    report['records']=[[i,path(a,i),digest(a.raw(i)),digest(v)] for i,v in sorted(updates.items())]
    del a,b,names
    print('Verified PVF',digest(raw),flush=True)
    dest.mkdir(parents=True)
    (dest/'records.json').write_text(json.dumps(report,indent=2),encoding='utf8')
    (dest/'Script.pvf').write_bytes(raw)
    (dest/'DNF.exe').write_bytes(program(image)[0])
    (dest/art.NAME).write_bytes(packfile)
    generate(dest,image,parts,raw,packfile)
    for name,initial,final in [('from13',base,raw),('art13',before,packfile)]:
        data=delta(initial,final)
        (dest/(name+'.delta')).write_bytes(data)
        print(name,len(data),digest(data),flush=True)


if __name__=='__main__':
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('output',type=Path)
    parser.add_argument('images',type=Path)
    args=parser.parse_args()
    build(Path(__file__).resolve().parents[3],args.output,args.images)
