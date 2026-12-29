"""Offline Review patch. The executable, NPK, skill IDs and saved builds are external."""
from pathlib import Path
import csv
import json
import sys

from battle_eleven import frames, path, get, num
from battle_final_motion import Visual, clock
from battle_stage import LAB, ROOT, WORK, delta
from battle_stage_motion import donor
from battle_stage_talisman import decode, replace_labels
from battle_ten import check, digest, encode, tokens, restore
from battle_ten_one import rotation
from battle_timing import ART, EDGES, data
import battle_review_levels as levels
import battle_review_rune as rune
import battle_review_slash as slash

BEFORE='0d0df6e9dcb07126b01d5558a31eda54e0fabdc45438839ac67ed6fb0d3a8e81'
BASE=LAB/'BattleMage-Timing'/'pvf'
OUT=LAB/'BattleMage-Review'
STEPS=(620330,620331,620332,620333)
GLOW={626384:34,626385:42,626386:48}
PORTRAIT=1526022
SKILL_TEXT=3812309
FINAL='createAttackDummy4Object'
LOCK='LockPartyPlayerCutScene'
ROCK={629249,629256,629299,629280}
PARTS=(levels,rune,slash)


def load():
    raw=(BASE/'Script.pvf').read_bytes()
    check(digest(raw)==BEFORE,'Timing 0D0DF6E9 required')
    check(digest(next((WORK/'pvf').glob('*.NPK')).read_bytes())==ART,'Stage NPK')
    env=restore.pvf.Client100Envelope((ROOT/'input/sk.dat').read_bytes(),ROOT/'server/Server/Data/Client110Profile.json')
    return raw,env,restore.pvf.Archive(raw,env)


def read(a,i):
    return decode(a,tokens(a,i))


def events(a):
    result=[]
    t=0
    for i in STEPS:
        for row in frames(a,i)[1]:
            v=decode(a,row)
            for k,size in (('[OFFSET]',4),('[SKILL CUTSCENE]',1),('[PLAY SOUND]',1)):
                result.extend((t,i,k,*r) for r in get(v,k,size))
            t+=v[v.index('[DELAY]')+1]
    return sorted(result),t


class Review(Visual):
    def __init__(self,a):
        super().__init__(a)
        self.scenes=data(BASE/'proof.json')['scenes']
        self.mirrored=set()
        self.masked=set()
        self.events=[]
        for i in (620356,620333,629333,626386):
            for k,v in tokens(a,i):
                if k in (3,6) and v>=0:
                    self.names[k,a.string(v)]=(k,v)

    def body(self):
        # The legacy aura is a parent plus two children. The common 15-cell
        # AddA track moved 48 native pixels at .7 size. Keep the halo centred
        # by moving the entire set by the same screen distance, preserving X.
        late=donor('effect/animation/precencia/precenciabodyeffect_00')
        check(len(late)==15 and all(p.sheet.lower().endswith('/avatar_finish_adda.img')
              and p.y==-251 and float(dict(p.attrs)['IMAGE RATE'][1])==.7 for p in late),'397 donor')
        check(set(x.lower() for x,y in get(read(self.a,405591),'[use animation]',2)
                  if 'aurabody' in x.lower())=={'avataraurabody_eff_01.ani','avataraurabody_effadd.ani'},'397 ALS')
        for i,dy in GLOW.items():
            old={626384:-441,626385:-315,626386:-299}[i]
            head,rows=frames(self.a,i)
            check(len(rows)==15 and '[LOOP]' in read(self.a,i),'397 loop')
            for n,row in enumerate(rows):
                j=decode(self.a,row).index('[IMAGE POS]')+2
                check(row[j]==num(old),'397 anchor')
                row[j]=num(old+dy)
            self.put(i,encode(head+sum(rows,[])))
        # 396 dissolution still links two old TeanaSpawn shadow images.
        # Leave the start branch, human images and the other dissolution FX intact.
        v=read(self.a,631406)
        check('Dissolution_Body_00' in read(self.a,404629) and
              get(v,'[IMAGE EX]',2)==[[0,5],[0,5],[-1,0]] and
              any('teanaspawn_shadow.img' in str(x).lower() for x in v),'396 tail')
        self.hide(631406)

    def hide(self,i):
        head,rows=frames(self.a,i)
        for row in rows:
            j=decode(self.a,row).index('[IMAGE EX]')+1
            row[j:j+2]=[num(-1),num(0)]
        self.put(i,encode(head+sum(rows,[])))
        self.masked.add(i)

    def controller(self):
        # 110 uses a four-state actor. Its attached drawings already total
        # 6600 ms. Only the fourth actor state ended 400 ms too early.
        for i in STEPS:
            head,rows=frames(self.a,i)
            if i==620333:
                check(clock(self.a,i)==[50]*28,'unexpected ending clock')
                t=self.intern
                j=decode(self.a,rows[0]).index('[OFFSET]')
                offset=rows[0][j:j+5]
                check(decode(self.a,offset)==['[OFFSET]',FINAL,87,0,159],'final pulse')
                del rows[0][j:j+5]
                # 15 pulses, 100 ms apart. Last pulse at 6550. Leave one
                # entire frame before exiting. Delay the original shake too.
                k=decode(self.a,rows[0]).index('[SHAKE]')
                shake=rows[0][k:]
                check(decode(self.a,shake)[-1]=='[/SHAKE]','impact shake')
                del rows[0][k:]
                rows[7].extend(shake+offset)
                last=rows.pop()
                check(decode(self.a,last)[-5:]==['[OFFSET]',LOCK,0,0,0],'release')
                # Keep the party lock through the last visible frame.
                for n in range(27,35):
                    rows.append([t(f'[FRAME{n:03}]'),*rows[26][1:]])
                last[0]=t('[FRAME035]')
                rows.append(last)
                head[decode(self.a,head).index('[FRAME MAX]')+1]=num(len(rows))
            for row in rows:
                v=decode(self.a,row)
                check(not set(v).intersection(('[DAMAGE TYPE]','[DAMAGE BOX]','[ATTACK BOX]')),'398 box')
                # Same frame-local damage mode as Mage FusionCraftCast.
                # Nothing is attached to the character or to the idle state.
                j=v.index('[DELAY]')+2
                row[j:j]=[self.intern('[DAMAGE TYPE]'),self.intern('UNBREAKABLE',6)]
            self.put(i,encode(head+sum(rows,[])))

    def screen(self):
        for phase,group,n,i,off in self.scenes:
            if group=='front' and n in (13,20):
                check(i in ROCK and any('stone012.img' in str(x).lower() for x in read(self.a,i)),'398 rock')
                self.hide(i)
                continue
            if phase==3:
                continue
            head,rows=frames(self.a,i)
            ms=EDGES[phase]
            edited=False
            for j,row in enumerate(rows):
                v=decode(self.a,row)
                slot=v[v.index('[IMAGE EX]')+1]
                start=ms
                ms+=v[v.index('[DELAY]')+1]
                if slot<0:
                    continue
                pos=v.index('[IMAGE POS]')+1
                rate=v.index('[IMAGE RATE]')+1 if '[IMAGE RATE]' in v else None
                sx,sy=v[rate:rate+2] if rate else (1,1)
                if i==629309:
                    # Silver burst was additive on a pink galaxy. A full
                    # 470x300 background must span 1422x800 at the 110 pivot.
                    check(3840<=start<4740 and 2.49<sx<=5 and sy==sx,'New05 timing')
                    scale=max(3.1,sx)
                    row[rate:rate+2]=[rotation(scale),rotation(scale)]
                    row[pos:pos+2]=[num(-235),num(round(-150-334/scale))]
                    k=v.index('[GRAPHIC EFFECT]')
                    check(v[k+1]=='LINEARDODGE','New05 blend')
                    del row[k:k+2]
                    edited=True
                elif 4380<=start<4740 and group=='front' and n in (52,53,55,56,57,58) and sy>1:
                    # A world-to-screen correction of 154 pixels must not
                    # become 616 or 1232 pixels during the portrait zoom.
                    row[pos+1]=num(v[pos+1]+154-round(154/sy))
                    edited=True
                elif start<3840:
                    # Mirror all participating drawings as one. A signed
                    # horizontal scale keeps the pivot (Mage AvatarFinish).
                    # Do not mirror collision, facing, input, or the UI cut-in.
                    if '[IMAGE ROTATE]' in v:
                        k=v.index('[IMAGE ROTATE]')+1
                        row[k]=rotation(-v[k])
                    if rate:
                        row[rate]=rotation(-sx)
                    else:
                        row[pos+2:pos+2]=[self.intern('[IMAGE RATE]'),rotation(-1),rotation(1)]
                    self.mirrored.add((i,j))
                    edited=True
            check(ms==EDGES[phase+1],'cinema edge')
            if edited:
                self.put(i,encode(head+sum(rows,[])))

    def run(self):
        self.body()
        self.controller()
        self.screen()
        labels={}
        for module in PARTS:
            for i,buf in module.changes(self.a).items():
                self.put(i,buf)
            text=module.labels(self.a)
            check(not labels.keys() & text.keys(),'Duplicate skill text')
            labels.update(text)
        self.put(SKILL_TEXT,replace_labels(self.a.raw(SKILL_TEXT),labels))
        return self.changes


def verify_motion(a,b,patch):
    old,total=events(a)
    now,end=events(b)
    wanted=[]
    for t,i,key,*args in old:
        if args[0]==FINAL:
            check(t==4800,'old final')
            t=5150
        if args[:2]==[LOCK,0]:
            check(t==6150,'old unlock')
            t=6550
        wanted.append((t,i,key,*args))
    check(total==6200 and end==6600 and now==sorted(wanted),'398 changed an unrelated event')
    check(len([r for r in now if str(r[3]).startswith('createAttackDummy')])==8 and
          (3240,620331,'[SKILL CUTSCENE]',1) in now,'398 cut-in or attack count')
    for i,msec in zip(STEPS,(1900,1500,1400,1800),strict=True):
        head,rows=frames(b,i)
        check(sum(clock(b,i))==msec and decode(b,head)[1]==len(rows),'398 state length')
        check(all(get(decode(b,r),'[DAMAGE TYPE]',1)==[['UNBREAKABLE']] for r in rows),'398 frame mode')
        check(len(set(r[0] for r in rows))==len(rows),'duplicate frame ID')
    check(a.raw(PORTRAIT)==b.raw(PORTRAIT) and clock(b,PORTRAIT)==[50]*28,'blink')
    check(patch.masked==ROCK|{631406},'removed wrong effect')
    for i in patch.masked:
        check(clock(a,i)==clock(b,i) and all(slot==-1 for slot,k in get(read(b,i),'[IMAGE EX]',2)),
              'visible stone or shadow '+str(i))
    for i,dy in GLOW.items():
        check([[x,y+dy] for x,y in get(read(a,i),'[IMAGE POS]',2)]==get(read(b,i),'[IMAGE POS]',2)
              and clock(a,i)==clock(b,i),'397 aura')
    checked=set()
    for phase,group,n,i,_ in patch.scenes:
        check(clock(a,i)==clock(b,i) and sum(clock(b,i))==EDGES[phase+1]-EDGES[phase],'visual drift')
        t=EDGES[phase]
        for j,(r0,r1) in enumerate(zip(frames(a,i)[1],frames(b,i)[1],strict=True)):
            u,v=decode(a,r0),decode(b,r1)
            if get(v,'[IMAGE EX]',2)[0][0]>=0:
                check(get(u,'[IMAGE EX]',2)==get(v,'[IMAGE EX]',2),'changed picture')
                if t<3840:
                    sx,sy=(get(u,'[IMAGE RATE]',2) or [[1,1]])[0]
                    check(get(v,'[IMAGE RATE]',2)==[[-sx,sy]] and
                          get(v,'[IMAGE POS]',2)==get(u,'[IMAGE POS]',2) and
                          get(v,'[IMAGE ROTATE]',1)==[[-x] for x, in get(u,'[IMAGE ROTATE]',1)],'attack mirror')
                    checked.add((i,j))
                if i==629309:
                    x,y=get(v,'[IMAGE POS]',2)[0]
                    sx,sy=get(v,'[IMAGE RATE]',2)[0]
                    check('[GRAPHIC EFFECT]' not in v and x*sx<=-711 and (x+470)*sx>=711
                          and y*sy+334<=-400 and (y+300)*sy+334>=400,'New05 bounds')
            t+=get(v,'[DELAY]',1)[0][0]
    check(checked==patch.mirrored and len(checked)==923,'incomplete mirror')
    check(all(a.raw(i)==b.raw(i) for i in (620328,620329,620334,631479,620420,620421,
          620423,2978457,3551112,2479675,*range(2961155,2961160),*range(3458834,3458839))),'unrelated changes')
    return dict(before=old,after=now,duration=end,mirrored=len(checked),layers=len(patch.scenes),
                hidden=sorted(patch.masked),glow=GLOW)


def build(dest):
    check(__debug__ and dest.parent.resolve()==OUT.resolve() and not dest.exists(),'fresh review directory required')
    raw,env,a=load()
    patch=Review(a)
    changes=patch.run()
    check(len(changes)==140 and all(a.raw(i)!=v for i,v in changes.items()),'write set')
    print('Review',len(changes),'records',flush=True)
    names=restore.encoded_names(a)
    result=restore.assemble(a,changes,env,names)
    b=restore.pvf.Archive(result,env)
    restore.verify(a,b,changes,names)
    motion=verify_motion(a,b,patch)
    dest.mkdir()
    for part in PARTS:
        part.verify(a,b,dest)
    with (dest/'三觉时序.csv').open('w',encoding='utf-8-sig',newline='') as f:
        csv.writer(f).writerows([['动作毫秒','记录','事件','内容','X或开关','Y','Z'],*motion['after']])
    report=dict(old=BEFORE,pvf=digest(result),length=len(result),art=ART,
                changes=[[i,path(a,i),digest(a.raw(i)),digest(buf)] for i,buf in sorted(changes.items())])
    patchdata=delta(raw,result)
    (dest/'records.json').write_text(json.dumps(report,indent=2),encoding='utf8')
    (dest/'proof.json').write_text(json.dumps(motion,indent=2),encoding='utf8')
    (dest/'Script.pvf').write_bytes(result)
    (dest/'SyncData.cs').write_text('internal static class SyncData {\n'
        +'internal const string Before="'+BEFORE.upper()+'", After="'+report['pvf'].upper()
        +'", Art="'+ART.upper()+'";\ninternal const long Length='+str(len(result))+';\n}\n',encoding='utf8')
    (dest/'pvf.delta').write_bytes(patchdata)
    print('Review verified',report['pvf'],len(patchdata))


if __name__=='__main__':
    build(OUT/sys.argv[1])
