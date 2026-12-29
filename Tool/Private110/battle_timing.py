"""3A7956C9 presentation only. Reuse the existing Lab archive and renderer."""
from dataclasses import replace
from pathlib import Path
import json
import posixpath
import struct
import sys

from battle_stage import LAB, ROOT, WORK, delta
from battle_sync import attr, shift
from battle_ten import restore, digest, check, tokens, encode
from battle_eleven import decoded, get, path, num, frames
from battle_final_motion import CINEMA, Pose, clock, duration, source, from_layer, window
from battle_stage_motion import Motion, sampled, donor
from battle_stage_cinema import map_sheet, visible
from battle_stage_second import FRONT, BURST, BOTTOM, layer, starts, with_delay

BASE=LAB/'BattleMage-Sync'
OUT=LAB/'BattleMage-Timing'
SHA='3a7956c9b78095cbabbb14fa10c6eed3b8901798d431ff1d39f14bf7539414c9'
ART='09be0eb41d35affe4e10eb008b73bb1eedcbdb64a15e0b4e56e4a0cb896d5fdc'
# Visual absolute clock. Phases change where the 110 controller changes.
# The final screen owner keeps its complete 1800 ms track.
EDGES=(0,1900,3400,4800,6600)
OWNERS=((629177,629171),(629189,629183),(629205,629195),(629211,629210))
LINKS=((405842,405841),(405847,405845),(405850,405849),(405852,405851))
MASTERS=(620003,620004,620007,620551,2476158,620598,620631,620634,
         620328,620329,620330,620331,620332,620333,620334)
GATES=((404752,0),(404721,7))
CUT='[SKILL CUTSCENE]'


def data(p):
    return json.loads(p.read_text(encoding='utf-8-sig'))


def projections(group,index,p,ms):
    # Retain 3A's measured screen transforms. Apply the same transform to
    # both halves of a source frame that crosses a controller boundary.
    if not p.sheet:
        return p
    p=map_sheet(p)
    if ms>=4740:
        sy=float(dict(p.attrs).get('IMAGE RATE',(1,1))[1])*4/3
        check(abs(sy)>.01,'cinema layer collapsed')
        return shift(p,dy=round((132-334)/sy),scale=4/3)
    if group=='front' and index in (7,20,34,40,41,46) and ms>=1980:
        r,g,b,a=dict(p.attrs).get('RGBA',('255',)*4)
        return attr(shift(p,dx=-395 if index in (7,20,46) else 395,dy=-94,scale=.52),
                    'RGBA',(r,g,b,min(int(a),115)))
    if group=='actor' and ms>=3540:
        return Pose(p.time) if 'new03ok' in p.sheet.lower() else shift(p,dy=-115)
    if group=='front' and index in (52,53,55,56,57,58) and ms>=3540:
        return shift(p,dy=-154)
    if group=='front' and index in (10,11,12,27,36) and 1980<=ms<3540:
        return shift(p,dy=-92)
    return p


def timelines():
    for group,limit in [('background',13),('bottom',3),('back',3),('front',74)]:
        if group=='front':
            for k,name in enumerate(('animation/exticionnewbody_body',CINEMA+'body_01',CINEMA+'body_02')):
                yield 'actor',k,0,source(name)
        for i in range(limit):
            start=from_layer(CINEMA+group+'_00',i)[0] if i else 0
            yield group,i,start,source(CINEMA+group+f'_{i:02}')


def clip(group,index,off,seq,lo,hi):
    # Source times are integral milliseconds. Cut at exact edges, never
    # rescale, and never restart a sprite that belongs to a previous phase.
    splits=[lo]+[t for t in (1980,3540,4740) if lo<t<hi]+[hi]
    out=[]
    for begin,end in zip(splits,splits[1:]):
        for p in window(seq,begin-off,end-off):
            out.append(projections(group,index,p,begin))
    return out


class Timing(Motion):
    def __init__(self,a):
        super().__init__(a)
        self.detached={}
        self.scenes=[]
        self.native={}

    def release(self,link,anchors):
        # Replace ALS attachments in place. Preserve aliases, hit frames and
        # the relative drawing order. Existing draw-only objects stay intact.
        a=self.a
        d=decoded(a,link)
        raw=tokens(a,link)
        seen=set()
        defs={key:posixpath.normpath(posixpath.join(posixpath.dirname(path(a,link)),ref.lower()))
              for ref,key in get(d,'[use animation]',2)}
        for j in reversed(range(len(d))):
            if d[j] not in ('[add]','[none effect add]','[no apply global alpha]'):
                continue
            frame,depth,key=d[j+1:j+4]
            if key not in anchors:
                continue
            expected,child=anchors[key]
            check(frame==expected and defs[key]==path(a,child) and key not in seen,'ALS source '+key)
            seen.add(key)
            raw[j:j+4]=[self.intern('[create draw only object]'),num(frame),raw[j+3],
                        num(0),num(-1 if depth<0 else 1),num(0)]
        check(seen==set(anchors),'missing attachment '+str(link))
        self.put(link,encode(raw))
        self.detached[link]=anchors

    def dragon(self):
        # AttackFrontC_00/01 begin at the existing impact, not at wind-up.
        # Standalone draws expire themselves after the last 60 ms cell.
        for k,i in enumerate((632653,632666)):
            seq=donor('effect/animation/dragonspearadvent/dragonspearadventattackfrontc_%02d'%k)
            check(duration(seq)==(840,780)[k],'blade source')
            check([p.index for p in seq if p.sheet]==[p.index for p in sampled(self.a,i) if p.sheet],
                  'blade order')
            self.native[i]=seq
            self.draw(i,seq)
        for link,hit in GATES:
            self.release(link,{f'DA{i}':(hit,i) for i in (632653,632666)})

    def slash(self):
        folder=WORK/'motion/second'
        offset=starts(folder,'effectfront',len(FRONT))
        # Only impact-relative visuals use this clock. Preparation remains
        # tied to the actual player and its original attack-speed gates.
        for j,i in enumerate(FRONT):
            if offset[j]==0:
                continue
            seq=layer(folder,f'effectfront_{j:02}')
            if j in (19,20):
                # Preserve the tested 110 additive blend and supported tint.
                installed=sampled(self.a,i)
                check([q.index for q in installed]==[q.index for q in seq],'arc indices')
                seq=[replace(q,time=p.time) for p,q in zip(seq,installed,strict=True)]
            seq=with_delay(seq,max(0,offset[j]-1620))
            self.native[i]=seq
        self.native[BOTTOM]=layer(folder,'effectbottom_00')
        offsets=starts(folder,'hit',len(BURST))
        for k,i in enumerate(BURST):
            self.native[i]=with_delay(layer(folder,f'hit_{k:02}'),offsets[k])
        for i,seq in self.native.items():
            if i in self.tracks:
                continue
            check(not seq[-1].sheet,'slash clear')
            self.draw(i,seq)
        # Unlink only effects that would otherwise be cut off at recovery.
        for link,hit,life in ((404488,10,720),(404489,10,720),(404678,11,780)):
            ids=(*FRONT[2:5],BOTTOM)
            if link==404678:
                ids+=tuple(i for i in BURST if duration(self.native[i])>life)
            self.release(link,{f'BM{i}':(hit,i) for i in ids})

    def cutin(self):
        # 1900 + 1100 + 240 = 3240. Split only the terminal, box-free hold.
        # The lock remains at frame 8. Every original event stays in the
        # same frame at the same absolute ms except the single portrait cue.
        a=self.a
        t=self.intern
        head,rows=frames(a,620331)
        check(clock(a,620331)==[450,300,100,50,50,50,50,50,400],'second controller')
        check(len(rows)==9 and decoded(a,620331)[-5:]==['[OFFSET]','LockPartyPlayerCutScene',1,0,0],'lock')
        key=next(row for row in tokens(a,620332) if row[0]==3 and a.string(row[1])==CUT)
        last=rows[8]
        check(last[1:4]==[t('[IMAGE EX]'),num(0),num(27)] and len(last)==14,'hold fields')
        # This one surviving opaque actor duplicates the full-screen owner.
        last[2:4]=[num(-1),num(0)]
        last[last.index(t('[DELAY]'))+1]=num(240)
        rows.append([t('[FRAME009]'),*last[1:7],t('[DELAY]'),num(160),key,num(1)])
        head[head.index(t('[FRAME MAX]'))+1]=num(10)
        self.put(620331,encode(head+sum(rows,[])))
        head,rows=frames(a,620332)
        j=rows[3].index(key)
        check(rows[3][j+1]==num(1),'portrait index')
        del rows[3][j:j+2]
        self.put(620332,encode(head+sum(rows,[])))

    def cinema(self):
        self.cutin()
        old=data(WORK/'pvf/records.json')['scenes']
        used=data(BASE/'uses.json')
        # New boundaries move the last 20-80ms of four layers to the next
        # controller. Reserve only unreferenced private slots from Sin2.
        extras={(1,'background',9):629185,(1,'background',10):629186,
                (1,'front',13):629299,(1,'front',14):629187,(2,'front',41):629169}
        slots={(j,g,n):i for j,g,n,i,_,_ in old if g!='partyfront'}
        check(slots.pop((1,'front',40))==629299,'changed phase map')
        for slot in set(extras.values())-{629299}:
            check(not used.get(str(slot)) and '/exticion/' in path(self.a,slot),'occupied slot')
        slots.update(extras)
        check(len(set(slots.values()))==len(slots),'slot reuse')
        for phase,(lo,hi) in enumerate(zip(EDGES,EDGES[1:])):
            order=[[],[]]
            for group,n,off,seq in timelines():
                part=clip(group,n,off,seq,lo,hi)
                if not visible(part):
                    continue
                i=slots.pop((phase,group,n))
                check(duration(part)==hi-lo,'phase clock')
                self.draw(i,part)
                front=int(group in ('front','actor'))
                order[front].append(i)
                self.scenes.append((phase,group,n,i,off))
            for side,ids in enumerate(order):
                owner=OWNERS[phase][side]
                check(ids[0]==owner,'screen owner')
                link=LINKS[phase][side]
                self.bind(owner,link,[(i,0,10001+j,False) for j,i in enumerate(ids[1:])])
        check(not slots,'missing late track')

    def run(self):
        self.dragon()
        self.slash()
        self.cinema()
        self.changes={k:v for k,v in self.changes.items() if self.a.raw(k)!=v}
        return self.changes


def inputs():
    raw=(BASE/'final/Script.pvf').read_bytes()
    check(digest(raw)==SHA,'expected Sync 3A7956C9')
    art=next((WORK/'pvf').glob('*.NPK'))
    check(digest(art.read_bytes())==ART,'art version')
    env=restore.pvf.Client100Envelope((ROOT/'input/sk.dat').read_bytes(),ROOT/'server/Server/Data/Client110Profile.json')
    return raw,env,restore.pvf.Archive(raw,env)

def check_actions(a,b):
    # No action record changes except the cut-in cue and the duplicated,
    # non-interactive held image. Check all nonvisual bytes, even unknowns.
    for i in MASTERS:
        if i not in (620331,620332):
            check(a.raw(i)==b.raw(i),'changed action '+str(i))
    h,r=frames(a,620331)
    head,rows=frames(b,620331)
    check(len(r)==9 and len(rows)==10 and rows[:8]==r[:8],'phase two frames')
    check(head[:1]+head[2:]==h[:1]+h[2:],'phase two header')
    check(clock(b,620331)==clock(a,620331)[:8]+[240,160],'hold duration')
    check(rows[8]==r[8][:2]+[num(-1),num(0)]+r[8][4:8]+[num(240)]+r[8][9:],'lock frame')
    check(decoded(b,620331)[-11:]==['[FRAME009]','[IMAGE EX]',-1,0,'[IMAGE POS]',-237,-539,
                                      '[DELAY]',160,CUT,1],'visual split')
    d=decoded(a,620332)
    j=d.index(CUT)
    old=tokens(a,620332)
    check(old[:j]+old[j+2:]==tokens(b,620332),'phase three changed outside visual cue')
    events=[]
    for arch in (a,b):
        t=0
        trace=[]
        for i in range(620330,620334):
            for row in frames(arch,i)[1]:
                tags=[arch.string(v) if k in (3,6) else v for k,v in row]
                for k,tag in enumerate(tags):
                    if tag in ('[OFFSET]','[ATTACK BOX]','[DAMAGE BOX]','[SET FLAG]',
                               '[PLAY SOUND]','[SHAKE]','[FLASH]','[SKILL CUTSCENE]'):
                        trace.append((i,t,tag,tags[k+1]))
                t+=tags[tags.index('[DELAY]')+1]
        check(t==6200,'action end')
        events.append(trace)
    check([r for r in events[0] if r[2]!=CUT]==[r for r in events[1] if r[2]!=CUT],'event drift')
    check([r[1] for r in events[1] if r[2]==CUT]==[3240],'cut sequence')
    check(a.raw(1526022)==b.raw(1526022) and clock(b,1526022)==[50]*28,'cut changed')
    return events


def validate(a,b,patch):
    traces=check_actions(a,b)
    meta=data(BASE/'allmeta.json')
    for i,seq in patch.tracks.items():
        actual=sampled(b,i)
        check(len(seq)==len(actual),'missing frames')
        for p,q,row in zip(seq,actual,frames(b,i)[1],strict=True):
            check((p.time,p.sheet.lower(),p.index,p.x,p.y)==(q.time,q.sheet.lower(),q.index,q.x,q.y),
                  'visual drift '+str(i))
            if not p.sheet:
                continue
            check(0<=p.index<meta[p.sheet.lower()]['frameCount'],'picture range')
            # The older sampler reads a single GRAPHIC EFFECT argument.
            # Check the full encoded row, including MONOCHROME RGB and flip.
            attrs=[]
            for kind,value in row[7:-2]:
                if kind in (3,6):
                    attrs.append(b.string(value))
                elif kind==2:
                    attrs.append(struct.unpack('<f',struct.pack('<i',value))[0])
                else:
                    attrs.append(value)
            want=[x for key,args in p.attrs for x in ('['+key+']',*args)]
            check(len(want)==len(attrs),'graphic tags '+str(i))
            for expected,got in zip(want,attrs,strict=True):
                check(expected==got if isinstance(got,str) else abs(float(expected)-got)<.0001,
                      'graphic values '+str(i))
        check(not any(tag in decoded(b,i) for tag in ('[ATTACK BOX]','[DAMAGE BOX]','[OFFSET]',
                  '[SET FLAG]','[PLAY SOUND]','[SKILL CUTSCENE]','[SHAKE]','[LOOP START]')),'nonvisual draw')
    for i in patch.native:
        check(not get(decoded(b,i),'[LOOP]',1),'looping effect')
    for link in set(patch.detached)|set(patch.bindings)|{404492}:
        seq=decoded(b,link)
        defs=get(seq,'[use animation]',2)
        refs={alias:posixpath.normpath(posixpath.join(posixpath.dirname(path(b,link)),ref.lower()))
              for ref,alias in defs}
        draws=get(seq,'[create draw only object]',5)
        keys=[row[1] for row in draws]
        for mode in ('[add]','[none effect add]','[no apply global alpha]'):
            keys.extend(row[2] for row in get(seq,mode,3))
        check(len(defs)==len(keys)==len(set(keys)) and set(keys)==set(refs),'duplicate or dangling ALS')
        if link in patch.bindings:
            owner,items=patch.bindings[link]
            check([refs[key] for key in keys]==[path(b,i) for i,_,_,_ in items],'screen layers')
        for alias,(hit,child) in patch.detached.get(link,{}).items():
            check(refs[alias]==path(b,child) and [j for j,k,*_ in draws if k==alias]==[hit],'world anchor')
        if link in (404752,404721):
            before=get(decoded(a,link),'[create draw only object]',5)
            check(len(before)==28 and [r for r in draws if r[1].startswith('BMdraw')]==before,'impact')
        if link in (404488,404489,404492,404678):
            check(sum(refs[k]==path(b,626572) for _,k,*_ in draws)==1,'sweep multiplicity')
    check(clock(b,626572)==[60]*12 and duration(sampled(b,632653))==840 and
          duration(sampled(b,632666))==780,'native timing')
    check({i for i in patch.changes if i not in patch.tracks and i not in patch.bindings
           and i not in patch.detached}=={620331,620332},'unexpected writes')
    edges={}
    for phase,g,n,i,_ in patch.scenes:
        t=EDGES[phase]
        for p in sampled(b,i):
            if p.sheet:
                name=Path(p.sheet).stem.lower()
                if (g,n) in (('background',1),('front',55),('front',57)):
                    edges.setdefault((g,n,name),t)
                if (g,n)==('background',1) and t>=4740 or name=='new04ok':
                    bounds=meta[p.sheet.lower()]['frames']
                    f=bounds[p.index]
                    if f['isLink']:
                        f=bounds[f['linkTarget']]
                    sx,sy=map(float,dict(p.attrs)['IMAGE RATE'])
                    x=(p.x+f['x'])*sx
                    y=334+(p.y+f['y'])*sy
                    check(y+f['height']*sy>=400,'lower edge')
                    if name!='new04ok':
                        check(x<=-711 and x+f['width']*sx>=711 and y<=-400,'screen coverage')
            t+=p.time
        check(t==EDGES[phase+1],'phase drift')
    for key,ms in [(('front',55,'new04ok'),4740),(('front',57,'new04ok'),5520),
                   (('background',1,'new06'),4740),(('background',1,'sin4'),5820)]:
        check(edges[key]==ms,'late screen switch')
    return dict(events=traces,edges=[[*k,t] for k,t in edges.items()],scenes=patch.scenes,
                native={i:duration(q) for i,q in patch.native.items()})


def build(dest):
    check(__debug__ and dest.parent.resolve()==OUT.resolve() and not dest.exists(),'fresh lab directory required')
    data0,env,a=inputs()
    patch=Timing(a)
    changes=patch.run()
    print('Preparing',len(changes),'records',flush=True)
    names=restore.encoded_names(a)
    raw=restore.assemble(a,changes,env,names)
    b=restore.pvf.Archive(raw,env)
    restore.verify(a,b,changes,names)
    proof=validate(a,b,patch)
    report=dict(old=SHA,pvf=digest(raw),length=len(raw),art=ART,
                changes=[[i,path(a,i),digest(a.raw(i)),digest(buf)] for i,buf in sorted(changes.items())])
    patchdata=delta(data0,raw)
    dest.mkdir(parents=True)
    (dest/'records.json').write_text(json.dumps(report,indent=2),encoding='utf8')
    (dest/'proof.json').write_text(json.dumps(proof,indent=2),encoding='utf8')
    (dest/'Script.pvf').write_bytes(raw)
    (dest/'SyncData.cs').write_text('internal static class SyncData {\n'
        +'internal const string Before="'+SHA.upper()+'", After="'+report['pvf'].upper()
        +'", Art="'+ART.upper()+'";\ninternal const long Length='+str(len(raw))+';\n}\n',encoding='utf8')
    (dest/'pvf.delta').write_bytes(patchdata)
    print('Verified visual clocks and unchanged attacks. PVF',report['pvf'],'delta',len(patchdata))


if __name__=='__main__':
    build(OUT/sys.argv[1])
