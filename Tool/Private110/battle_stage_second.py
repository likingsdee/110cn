"""Ikkitousen (406) independent visuals on the 110 cast and hit clocks."""
from colorsys import hsv_to_rgb
from pathlib import Path
import posixpath
import re

from battle_ten import check, encode, tokens
from battle_eleven import decoded, get, num, path
from battle_final_motion import (FINISH, MAGE, Pose, clock, duration, from_layer,
                                 replace, resize, retime, source, window)
from battle_stage_motion import ATTR, Motion, sampled, terminate

# The 34.3.5.6 front ALS attaches 01..22. Alternative 23..31 are not attached.
# Preserve the last legacy explosion layer on its own controller. Its other
# 14 draw-only children are not needed by the retired pre-Super-Chaser fusion.
FRONT=(*range(2480000,2480014),626549,626550,626556,*range(626570,626576))
BOTTOM=626576
BURST=(2476155,2476156,*range(2476159,2476167),626577)
BODY='animation/avatarfinishnew3rdbody_body'
# Existing shape-preserving body and blade channels in the Final archive.
EXTRA={620004:((626535,6),(626536,7),(626542,20),(626543,21),(626544,22)),
       620551:((626559,6),(626552,7),(626563,20),(626564,21),(626565,22))}
ACTORS=((620004,404489,10),(620551,404678,11))
LIMITS={'NewSword04.img':12,'NewEffect01.img':37,'NewEffect02.img':34}


def layer(folder,name):
    raw=(folder/('avatarfinishnew'+name+'.ani.txt')).read_text(encoding='utf8')
    sheets=re.findall(r'\x60([^\x60\n]+\.img)\x60',raw,flags=re.I)
    seq=[]
    for row in re.split(r'\[FRAME\d+\]',raw)[1:]:
        fields=dict(re.findall(r'(?m)^\[([A-Z ]+)\]\s*\n[ \t]+([^\n]+)',row))
        delay=int(fields.get('DELAY',0))
        if delay<=0:
            continue
        slot,index=map(int,fields['IMAGE EX'].split())
        if slot<0:
            seq.append(Pose(delay))
            continue
        sheet=sheets[slot]
        if Path(sheet).name in LIMITS:
            check(index<LIMITS[Path(sheet).name],'Avatar image slot')
        attrs=tuple((key,tuple(fields[key].replace(chr(96),'').split()))
                    for key in ATTR if key in fields)
        # The 110 ANI reader handles per-frame RGBA. Match the colour and
        # saturation of the newer hue filter without a custom shader.
        if 'SHADER EFFECT' in fields:
            kind,hue,sat,value=fields['SHADER EFFECT'].replace(chr(96),'').split()
            check(kind=='HSLCOLOURIZE' and 'RGBA' not in fields,'Unexpected colour filter')
            rgb=hsv_to_rgb(float(hue)/360,float(sat)/100,float(value)/100)
            attrs+=(('RGBA',tuple(str(round(x*255)) for x in rgb)+('255',)),)
        seq.append(Pose(delay,sheet,index,*map(int,fields['IMAGE POS'].split()),attrs))
    return seq


def starts(folder,group,count):
    data=(folder/('avatarfinishnew'+group+'_00.ani.als.txt')).read_text(encoding='utf8')
    times=layer(folder,group+'_00')
    refs={int(index):duration(times[:int(frame)]) for frame,index in
          re.findall(r'\[(?:none effect )?add\]\s+(\d+)\s+-?\d+\s+\x60(\d+)\x60',data)}
    check(set(refs)==set(range(1,count)),'Unexpected late ALS '+group)
    return {0:0,**refs}


def with_delay(seq,delay):
    return [Pose(delay)]+seq if delay else seq


class Second(Motion):
    def startup(self,owner,impact):
        a=self.a
        delays=clock(a,owner)
        split=sum(delays[:impact-1])
        # Five short spin and hand glints fit before the existing trail/arc
        # slots start. Their depth order still separates back and front.
        for target,n in EXTRA[owner]:
            offset,_=from_layer(BODY,n)
            start=round(offset*split/1560)
            seq=source(FINISH+f'{n:02}')
            stop=round((offset+duration(seq))*split/1560)
            original=sampled(a,target)
            check(not any(p.sheet for p in window(original,0,stop)),'Early visual overlap')
            track=with_delay(resize(seq,stop-start),start)+window(original,stop,duration(original))
            self.draw(target,terminate(track))
        # End the three long blade traces explicitly before the human
        # equipment resolver or the transformed weapon becomes visible.
        first=626537 if owner==620004 else 626553
        for i in (first,first+1):
            self.draw(i,terminate(sampled(a,i)))

    def supplemental(self,folder):
        a=self.a
        check(all('/fusionchaser/precencia/explosion/' in path(a,i) for i in FRONT[:14]),
              'Expected legacy Fusion children')
        check(all(not get(decoded(a,i),'[LOOP]',1) for i in (*FRONT,BOTTOM,*BURST)),
              'Looping FX cannot be moved to an impact')
        self.bind(2479999,516104,[(2480014,0,10015,False)])
        # Both actors dispatch their own front and floor anchors. Keep the
        # first frame of NewSword04 on the wind-up and the eleven visible
        # frames of the sweep exactly on impact, not attached to casting.
        start=starts(folder,'effectfront',23)
        for j,i in enumerate(FRONT):
            seq=layer(folder,'effectfront_%02d'%j)
            if start[j]==0:
                # Shared leading smoke and ember cues. The new foreground
                # begins 960ms into the 3060ms source, an estimated 500ms
                # into both 110 casts. Use the common intersection of their
                # 1610/1695ms cast lengths so neither holds a stale sprite.
                seq=retime(seq,[(0,0),(960,500),(1560,815),(1620,890),(3060,1610)])
            elif start[j]==1560:
                check(j==20,'Unexpected pre-hit arc')
                seq=resize(seq,105)
            else:
                check(start[j] in (1620,2460),'Unexpected front offset')
                seq=resize(with_delay(seq,start[j]-1620),
                           round((duration(seq)+start[j]-1620)*0.5))
            self.draw(i,terminate(seq))
        self.draw(BOTTOM,terminate(resize(layer(folder,'effectbottom_00'),630)))
        # A single set of hit visuals, shared by two mutually exclusive
        # controllers. No new attack object or extra hit is introduced.
        hit=starts(folder,'hit',11)
        for j,i in enumerate(BURST):
            seq=with_delay(layer(folder,'hit_%02d'%j),hit[j])
            self.draw(i,terminate(resize(seq,round(duration(seq)*0.75))))
        # The human hit is resolved by Star_B. Drop the old exploding star
        # but keep its 36-frame clock and every hit/damage field identical.
        raw=tokens(a,2476158)
        for j,v in enumerate(decoded(a,2476158)):
            if v=='[IMAGE EX]':
                raw[j+1:j+3]=[num(-1),num(0)]
        self.put(2476158,encode(raw))
        self.bind(2476158,515649,[(i,10,10001+n,False) for n,i in enumerate(BURST)])
        return start

    def attach(self,owner,link,impact,starts):
        a=self.a
        table=decoded(a,link)
        ids={path(a,i):i for i in range(626532,626578)}
        lookup={key:ids[posixpath.normpath(posixpath.join(posixpath.dirname(path(a,owner)),
                     name.lower()))] for name,key in get(table,'[use animation]',2)}
        refs=[]
        for mode in ('[none effect add]','[no apply global alpha]'):
            for j,z,key in get(table,mode,3):
                # 626551 is a second old PRCENCIA_AVATAR_CAST cue and a
                # 1600ms white veil. The master itself owns the new cue.
                if lookup[key]!=626551:
                    refs.append((lookup[key],j,z,mode=='[no apply global alpha]'))
        check(len(refs)==17,'Final body ownership changed')
        for k,i in enumerate(FRONT):
            if starts[k]==2460:
                continue
            frame=0 if starts[k]==0 else impact-1 if starts[k]==1560 else impact
            refs.append((i,frame,10011+k,False))
        refs.append((BOTTOM,impact,-14,False))
        if owner==620551:
            refs.extend((i,impact,10040+k,False) for k,i in enumerate(BURST))
        self.bind(owner,link,sorted(refs,key=lambda x:x[2]))
        # The four late tails outlive the 110 cast by 0.5s. Let their own
        # visual objects finish on the original impact point.
        self.extra(owner,link,[(impact,i,0,1,0) for i in FRONT[14:18]])

    def flash(self,owner):
        # Match the later alpha ceilings. The old all-white flashes
        # obscured the leading edge of the purple sweep. Do not change
        # camera callbacks, hit boxes, cue positions or the scene owner.
        a=self.a
        d=decoded(a,owner)
        t=tokens(a,owner)
        for j,v in enumerate(d):
            if v!='[FLASH]':
                continue
            check(d[j+7]=='[MAX ALPHA]' and d[j+9]=='[RGB]','Unexpected flash')
            dark=d[j+10]==0
            t[j+8]=num(178 if dark else 153)
            if not dark:
                t[j+2]=num(0)
                t[j+4]=num(40)
                t[j+6]=num(150 if d[j+16]=='[cover]' else 0)
        self.put(owner,encode(t))

    def run(self,lab):
        folder=Path(lab)/'BattleMage-Stage/motion/second'
        starts=self.supplemental(folder)
        for owner,als,impact in ACTORS:
            self.startup(owner,impact)
            self.attach(owner,als,impact,starts)
            self.flash(owner)
        return {path(self.a,i):v for i,v in self.changes.items()}


def build(a,lab,late):
    check((Path(late)/'character/mage').resolve()==MAGE.resolve(),'Unexpected export')
    return Second(a).run(lab)


def verify(a,b):
    """Read the committed records; tolerate the independent audio changes."""
    def master(archive,i):
        d=decoded(archive,i)
        out=[]
        k=0
        while k<len(d):
            if d[k]=='[PLAY SOUND]':
                k+=2
            elif i==2476158 and d[k]=='[IMAGE EX]':
                k+=3
            elif d[k]=='[FLASH]':
                k=d.index('[/FLASH]',k)+1
            else:
                out.append(d[k])
                k+=1
        return out

    def links(owner,als):
        d=decoded(b,als)
        base=posixpath.dirname(path(b,owner))
        paths={key:posixpath.normpath(posixpath.join(base,file.lower()))
               for file,key in get(d,'[use animation]',2)}
        targets={}
        for tag in ('[none effect add]','[no apply global alpha]','[create draw only object]'):
            for row in get(d,tag,5 if tag=='[create draw only object]' else 3):
                key=row[1] if len(row)==5 else row[2]
                ref=paths[key]
                check(ref not in targets and 0<=row[0]<len(clock(b,owner)),'Duplicate FX')
                targets[ref]=(row[0],tag)
        check(len(targets)==len(paths),'Unbound FX')
        return targets

    for owner in (620551,620004,2476158):
        check(master(a,owner)==master(b,owner),'Combat event changed '+str(owner))
    check(len(get(decoded(b,2476158),'[ATTACK BOX]',6))==5 and
          all(s==-1 for s,_ in get(decoded(b,2476158),'[IMAGE EX]',2)),
          'Human hit volume or duplicate old star')
    check(a.raw(2476157)==b.raw(2476157) and a.raw(2479999)==b.raw(2479999),
          'Unrelated AOS or fusion controller')
    check(set(links(2479999,516104))=={path(b,2480014)},'Leaked borrowed layer')
    images=set()
    for i in (*BURST,*FRONT,BOTTOM):
        d=decoded(b,i)
        check(not set(d).intersection(('[ATTACK BOX]','[DAMAGE BOX]','[OFFSET]',
                                       '[SET FLAG]','[LOOP]','[PLAY SOUND]')),'Unsafe FX')
        slots=d[d.index('[IMAGE PATH]')+1:d.index('[/IMAGE PATH]')]
        cells=get(d,'[IMAGE EX]',2)
        check(len(cells)==len(clock(b,i))==get(d,'[FRAME MAX]',1)[0][0] and
              cells[-1][0]==-1,'Stale animation '+str(i))
        for slot,n in cells:
            if slot<0:
                continue
            name=Path(slots[slot]).name
            if name in LIMITS:
                check(0<=n<LIMITS[name],'Invalid sprite '+name)
                images.add(name)
    check(images==set(LIMITS),'Missing Avatar assets')
    check(all(get(decoded(b,i),'[RGBA]',4) for i in (FRONT[6],FRONT[7],BURST[7],BURST[8])),
          'Colour conversion')
    for owner,als,impact in ACTORS:
        refs=links(owner,als)
        check(path(b,626551) not in refs and all(path(b,i) in refs for i in FRONT),
              'Old cast or incomplete front')
        check(refs[path(b,FRONT[19])][0]==impact and refs[path(b,FRONT[20])][0]==impact-1
              and refs[path(b,BOTTOM)][0]==impact,'Blade phase')
        check(all(refs[path(b,i)]==(impact,'[create draw only object]') for i in FRONT[14:18]),
              'Shortened particle fade')
        for i,_ in EXTRA[owner]:
            check(path(b,i) in refs and sum(clock(b,i))==sum(clock(b,owner)),'Startup clock')
        check(all(x<=178 for x, in get(decoded(b,owner),'[MAX ALPHA]',1)),'Full white flash')
        if owner==620004:
            check(not any(path(b,i) in refs for i in BURST),'Double burst')
            refs=links(2476158,515649)
        check(all(refs[path(b,i)][0]==impact for i in BURST),'Hit phase')
    print('PASS 406 5 added startup channels per cast, 23 front, 1 floor, 11 impact, '
          'four particle fades, original human and transformed attack frames')


if __name__=='__main__':
    from battle_ten import restore, digest
    root=Path(__file__).resolve().parents[3]
    lab=root/'Lab'
    raw=(lab/'BattleMage-Final/pvf/Script.pvf').read_bytes()
    check(digest(raw).startswith('7326ed30'),'Final reference')
    env=restore.pvf.Client100Envelope((root/'input/sk.dat').read_bytes(),
                                     root/'server/Server/Data/Client110Profile.json')
    a=restore.pvf.Archive(raw,env)
    obj=Second(a)
    diff=obj.run(lab)
    names=restore.encoded_names(a)
    b=restore.pvf.Archive(restore.assemble(a,obj.changes,env,names),env)
    restore.verify(a,b,obj.changes,names)
    print('PASS',len(diff),'records read back')
    verify(a,b)
