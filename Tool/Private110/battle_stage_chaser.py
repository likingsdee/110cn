"""Separate 123 visuals. The ordinary chaser motion, attack and sound stay intact."""
from pathlib import Path
from tempfile import TemporaryDirectory
from subprocess import run
import re
from struct import pack

from battle_final_motion import Visual, Pose, window, duration, resize, source, EFFECT
from battle_eleven import decoded, frames, encode, get, num, path
from battle_ten import tokens, digest, check
from battle_stage_talisman import EXE, DATA, END, FIELD
from battle_fourteen_form import clock

STAGE=0xde17a00
LIMIT=0xca55870
SITES={
    0x4d672ae:'498b8ef0010000',
    0x4d61347:'498b8ef0010000',
    0x4d5e5b8:'e9435a0b099090',
    0x4f4ce91:'e99871ec0890909090',
    0x4d67302:'4183bec829000002',
}
ROOT=Path(__file__).resolve().parents[2]
# Unused right-hand copies of the retired 123 charge. Each copy receives
# exactly the hit boxes of its original motion, never those of the donor.
FLIGHT=(2479969,2479975,2479985)
IMPACT=(2479991,2479995)
CLONES=dict(zip((*FLIGHT,*IMPACT),(2476500,2476504,2481310,2476436,2481319)))
LINKS=dict(zip(CLONES,(516093,516095,516098,516100,516102)))
OBJECTS={3458747:(14,0,0),3458748:(10,0,0),3458750:(10,1,0),3458751:(10,0,0),
         3458754:(10,0,0),3458949:(6,2,1)}
PARENT='passiveobject/character/mage/'
START=(2479965,2479966,2479967,2479968)
BOOM=(2479973,2479974)
FUSION=2479983


def controller(image,parts):
    check(digest(image)==EXE and parts[FIELD]==pack('<I',END-DATA) and
          not any(image[END:LIMIT]) and not any(image[STAGE:]),'Final controller layout')
    with TemporaryDirectory() as folder:
        out=Path(folder)/'stage.bin'
        run(['nasm','-Werror','-f','bin','-o',out,
             ROOT/'Plugins/BattleMage110/battle_stage_chaser.asm'],check=True,timeout=30)
        data=out.read_bytes()
    edits={FIELD:pack('<I',LIMIT-DATA)}
    for off,old in SITES.items():
        n=len(old)//2
        block,data=data[:n],data[n:]
        target=off+5+int.from_bytes(block[1:5],'little',signed=True)
        check(image[off:off+n].hex()==old and block[:1]==b'\xe9' and STAGE<=target<len(image)
              and block[5:]==b'\x90'*(n-5),'Unexpected launch '+hex(off))
        edits[off]=block
    check(0<len(data)<=len(image)-STAGE,'Visual selector length')
    edits[STAGE]=data
    return parts|edits


def passive(late,name):
    doc=(late/PARENT/'animation/superchaser'/(name+'.ani.txt')).read_text(encoding='utf8')
    img=re.findall(r'\x60([^\x60]+\.img)\x60',doc)
    result=[]
    for part in re.split(r'\[FRAME\d+\]',doc)[1:]:
        fields=dict(re.findall(r'(?m)^\[([A-Z ]+)\]\s*\n[ \t]+([^\n]+)',part))
        slot,idx=map(int,fields['IMAGE EX'].split())
        if 'DELAY' not in fields:
            check(slot==-1,'Undelayed visible sprite')
            continue
        delay=int(fields['DELAY'])
        if slot<0:
            result.append(Pose(delay))
        else:
            attrs=tuple((key,tuple(fields[key].replace(chr(96),'').split()))
                        for key in ('IMAGE RATE','RGBA','GRAPHIC EFFECT') if key in fields)
            x,y=map(int,fields['IMAGE POS'].split())
            result.append(Pose(delay,img[slot],idx,x,y,attrs))
    return result


def geometry(a,i):
    # Exact per-frame combat record, including the terminal undelayed pose.
    head,parts=frames(a,i)
    def keep(seq):
        row=[a.string(v) if k in (3,6) else v for k,v in seq]
        return [(z,row[j+1:j+1+w]) for j,z in enumerate(row)
                if (w:={'[LOOP]':1,'[DELAY]':1,'[ATTACK BOX]':6,'[SET FLAG]':1}.get(z))]
    return [keep(head)]+[keep(q) for q in parts]


class Chaser(Visual):
    def layer(self,i,seq,cues):
        self.draw(i,seq)
        # The legacy R-spin loops are no longer independent clocks.
        from chaser_eight import TOKEN
        stream=list(TOKEN.iter_unpack(self.changes[i]))
        t=self.intern
        if t('[LOOP]') in stream:
            j=stream.index(t('[LOOP]'))
            del stream[j:j+2]
        for frame,cue in cues:
            at=stream.index(t(f'[FRAME{frame:03}]'))
            j=stream.index(t('[DELAY]'),at)+2
            stream[j:j]=[t('[PLAY SOUND]'),t(cue,6)]
        self.changes[i]=encode(stream)

    def clone(self,i,original):
        a=self.a
        t=self.intern
        head,parts=frames(a,original)
        out=([t('[LOOP]'),num(1)] if '[LOOP]' in decoded(a,original) else [])
        out.extend([t('[SHADOW]'),num(0),t('[FRAME MAX]'),num(len(parts))])
        for j,seq in enumerate(parts):
            out.extend([t(f'[FRAME{j:03}]'),t('[IMAGE EX]'),num(-1),num(0)])
            for k,(kind,value) in enumerate(seq):
                if kind!=3:
                    continue
                key=a.string(value)
                if key in ('[DELAY]','[ATTACK BOX]'):
                    out.extend(seq[k:k+(7 if key=='[ATTACK BOX]' else 2)])
                else:
                    check(key in ('[IMAGE EX]','[IMAGE POS]','[IMAGE RATE]','[IMAGE ROTATE]',
                                  '[INTERPOLATION]','[GRAPHIC EFFECT]','[RGBA]','[PLAY SOUND]')
                          or key.startswith('[FRAME0'),'Unexpected chaser event '+key)
        self.put(i,encode(out))

    def prepare(self,late):
        a=self.a
        for n,i in enumerate(START):
            start=resize(passive(late,f'superchaserstart_{n:02}'),150)
            loop=passive(late,f'superchaserloop_{n:02}')
            # The native projectile travels for at most its own lifetime.
            seq=start+loop
            cues={0:[(0,'SUPERCHASER_CAST'),(len(start),'SUPERCHASER_LAUNCH')],
                  1:[(0,'R_WZ_VO_SUPERCHASER')]}.get(n,[])
            self.layer(i,seq,cues)
        self.layer(FUSION,resize(source(EFFECT+'superchaser/superchaserfusion_00'),180),[])
        for n,i in enumerate(BOOM):
            self.layer(i,passive(late,f'explosiona_{n:02}'),[(0,'SUPERCHASER_EXP')] if n else [])
        for i,original in CLONES.items():
            self.clone(i,original)
            ids=(*START,FUSION) if i in FLIGHT else BOOM
            self.bind(i,LINKS[i],[(slot,0,10001+j,False) for j,slot in enumerate(ids)])
        for i,(count,f,b) in OBJECTS.items():
            d=decoded(a,i)
            k=d.index('[etc motion]')+1
            end=d.index('[/etc motion]')
            check(end-k==count,'Chaser motion count')
            orig=next(j for j in (2476493,2476500,2476504,2476627,2476634,2481310)
                      if path(a,j)==PARENT+d[k+2].lower())
            check(geometry(a,orig)==geometry(a,CLONES[FLIGHT[f]]) and
                  path(a,CLONES[IMPACT[b]])==PARENT+d[k+3].lower(),'Unsupported collision')
            row=tokens(a,i)
            row[end:end]=[self.intern(path(a,j).removeprefix(PARENT),6) for j in (FLIGHT[f],IMPACT[b])]
            self.put(i,encode(row))
        return self.changes


def verify(a,b):
    for i,original in CLONES.items():
        check(geometry(b,i)==geometry(a,original),'Changed collision '+str(i))
        check(a.raw(original)==b.raw(original),'Changed original')
    for i,(count,f,s) in OBJECTS.items():
        d=decoded(b,i)
        end=d.index('[/etc motion]')
        check(d[end-2:end]==[path(b,j).removeprefix(PARENT) for j in (FLIGHT[f],IMPACT[s])]
              and d[:end-2]+d[end:]==decoded(a,i),'Original launch changed')
    cues=[]
    for i in (*START,*BOOM,FUSION):
        d=decoded(b,i)
        check(not any(k in d for k in ('[LOOP]','[ATTACK BOX]','[SET FLAG]')),'Visual events')
        cues.extend(x for x, in get(d,'[PLAY SOUND]',1))
    check(sorted(cues)==sorted(['SUPERCHASER_CAST','SUPERCHASER_LAUNCH','SUPERCHASER_EXP',
                               'R_WZ_VO_SUPERCHASER']),'Chaser audio')
