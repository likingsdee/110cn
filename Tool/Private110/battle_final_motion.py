"""Final PvE visual adapter. No skill callbacks, movement or hit tests on added tracks."""
from dataclasses import dataclass, replace
from functools import lru_cache
from pathlib import Path
import posixpath
import re

from battle_eleven import check, decoded, encode, frames, get, num, path, tokens, EXT
from battle_ten_one import rotation
from battle_twelve_dragon import MAGE
from battle_fourteen_form import clock
from battle_fourteen_pack import SHEETS

EFFECT='effect/animation/'
CINEMA=EFFECT+'exticionnew/exticionnew'
FINISH=EFFECT+'avatar/new/avatarfinishnew3rdbody_'
Q=EFFECT+'quasarexplosion/quasarexplosionnewbodya_'
PRIM=EFFECT+'layofprimitive/new/layofprimitivenewbody_'
BLADE=('newsword01','newsword02','newsword03')
QC=('new_qc_bodynew','new_qc_bodynew_effect')
# Image keys are reserved by the companion pack. Do not load them from the
# unmodified client. The active model and passive C14 tracks keep their slots.
ASSET=dict(zip((*BLADE,*QC),('New03','NewLine','New09','New07','New08')))
ART={key:EXT+value+'.img' for key,value in ASSET.items()}
ART.update(dict(zip(('mg_body%04d','mg_spear90000c','mg_spear90000c1'),SHEETS)))
ART.update({'mg_spear8000d':SHEETS[1],'mg_spear8000d1':SHEETS[2]})
# The later client supports some new sampler and shader directives. Use
# native alpha, colour, scale, rotation, interpolation and blend channels.
PROTECTED={'[SET FLAG]','[ATTACK BOX]','[DAMAGE BOX]','[OFFSET]','[PLAY SOUND]',
           '[X MOVE INFO]','[SHAKE]','[FLASH]','[SKILL CUTSCENE]','[LOOP START]'}
HIDDEN=-1


@dataclass(frozen=True)
class Pose:
    time: int
    sheet: str=''
    index: int=HIDDEN
    x: int=0
    y: int=0
    attrs: tuple=()


def duration(seq):
    return sum(p.time for p in seq)


def resize(seq,total):
    if not seq or not total:
        return []
    span=duration(seq)
    elapsed=start=0
    items=[]
    for p in seq:
        elapsed+=p.time
        end=round(total*elapsed/span)
        if end>start:
            items.append(replace(p,time=end-start))
        start=end
    check(duration(items)==total,'Layer length drift')
    return items


def window(seq,lo,hi):
    """Clip a half-open time interval, filling uncovered time with empty poses."""
    check(hi>lo,'Bad interval')
    out=[]
    if lo<0:
        out.append(Pose(min(-lo,hi-lo)))
    t=0
    for item in seq:
        length=min(t+item.time,hi)-max(t,lo)
        if length>0:
            out.append(replace(item,time=length))
        t+=item.time
        if t>=hi:
            break
    if hi>max(lo,t):
        out.append(Pose(hi-max(t,lo)))
    check(duration(out)==hi-lo,'Clock clipping')
    return out


@lru_cache(None)
def source(name):
    data=(MAGE/(name+'.ani.txt')).read_text(encoding='utf8')
    names=re.findall(r'\x60([^\x60\n]+\.img)\x60',data,flags=re.I)
    result=[]
    for row in re.split(r'\[FRAME\d+\]',data)[1:]:
        fields=dict(re.findall(r'(?m)^\[([A-Z ]+)\]\s*\n[ \t]+([^\n]+)',row))
        delay=int(fields['DELAY'])
        slot,index=map(int,fields['IMAGE EX'].split())
        if slot<0:
            result.append(Pose(delay))
            continue
        original=names[slot]
        sheet=ART.get(Path(original).stem.lower(),original)
        x,y=map(int,fields['IMAGE POS'].split())
        attrs=[]
        for key in ('IMAGE RATE','IMAGE ROTATE','RGBA','INTERPOLATION','GRAPHIC EFFECT','FLIP TYPE'):
            if key not in fields:
                continue
            args=fields[key].replace(chr(96),'').split()
            attrs.append((key,tuple(args)))
        result.append(Pose(delay,sheet,index,x,y,tuple(attrs)))
    check(len(result)==int(re.search(r'\[FRAME MAX\]\s+(\d+)',data)[1]),'Source frames '+name)
    return result


def from_layer(root,index):
    """Read layer offset from its actual ALS and evaluate it on the master clock."""
    data=(MAGE/(root+'.ani.als.txt')).read_text(encoding='utf8')
    frame,depth,=next((int(start),int(depth)) for start,depth,alias in
        re.findall(r'\[[a-z ]+\]\s+(\d+)\s+(-?\d+)\s+\x60(\d+)\x60',data) if int(alias)==index)
    return duration(source(root)[:frame]),depth


def retime(seq,anchors):
    out=[]
    for (a,t),(b,u) in zip(anchors,anchors[1:]):
        out.extend(resize(window(seq,a,b),u-t))
    return out


class Visual:
    def __init__(self,a):
        self.a=a
        self.names={}
        self.changes={}
        self.tracks={}
        self.bindings={}
        self.parents=set()
        for i in (620634,620620,629177,632547,629171,404678,404721,632671):
            for k,v in tokens(a,i):
                if k in (3,6) and v>=0:
                    self.names[k,a.string(v)]=(k,v)

    def intern(self,key,kind=3):
        if (kind,key) not in self.names:
            self.names[kind,key]=(kind,self.a.append_string(key))
        return self.names[kind,key]

    def put(self,i,data):
        check(i not in self.changes,'Multiple owners '+str(i))
        self.changes[i]=data

    def draw(self,i,seq):
        prior=decoded(self.a,i)
        check(not PROTECTED.intersection(prior),'Event on visual layer '+str(i))
        check(0<len(seq)<256 and min(f.time for f in seq)>0,'Bad poses '+str(i))
        names=list(dict.fromkeys(f.sheet for f in seq if f.sheet)) or [SHEETS[0]]
        t=self.intern
        out=[t('[SHADOW]'),num(0),t('[FRAME MAX]'),num(len(seq))]
        for key in ('[OPERATION]','[LOOP]'):
            if key in prior:
                out.extend([t(key),num(prior[prior.index(key)+1])])
        out+=[t('[IMAGE PATH]'),*[t(x,6) for x in names],t('[/IMAGE PATH]')]
        for n,p in enumerate(seq):
            out.extend([t(f'[FRAME{n:03}]'),t('[IMAGE EX]'),
                        num(names.index(p.sheet) if p.sheet else HIDDEN),num(max(0,p.index)),
                        t('[IMAGE POS]'),num(p.x),num(p.y)])
            for key,args in p.attrs:
                out.append(t('['+key+']'))
                for x in args:
                    if key in ('IMAGE ROTATE','IMAGE RATE'):
                        out.append(rotation(float(x)))
                    elif re.fullmatch(r'-?\d+',x):
                        out.append(num(int(x)))
                    else:
                        out.append(t(x,6))
            out.extend([t('[DELAY]'),num(p.time)])
        self.put(i,encode(out))
        self.tracks[i]=seq

    def bind(self,owner,als,items):
        """Use only existing, private visual records in the same skill."""
        filename=path(self.a,owner)
        check(path(self.a,als)==filename+'.als','Binding owner '+filename)
        allowed={'[use animation]','[add]','[none effect add]','[no apply global alpha]',
                 '[create draw only object]'}
        check(all(z in allowed for z in decoded(self.a,als) if isinstance(z,str) and
                  z.startswith('[')), 'Unknown ALS event')
        t=self.intern
        refs=[]
        defs=[]
        keys=set()
        for child,frame,depth,opaque in items:
            check(0<=frame<len(clock(self.a,owner)) and child not in keys,'Layer frame')
            keys.add(child)
            target=posixpath.relpath(path(self.a,child),posixpath.dirname(filename))
            key=t('BM'+str(child),6)
            refs.extend([t('[use animation]'),t(target,6),key])
            defs.extend([t('[no apply global alpha]' if opaque else '[none effect add]'),
                         num(frame),num(depth),key])
        self.put(als,encode(refs+defs))
        self.bindings[als]=(owner,items)

    def actor(self,i,seq):
        """Retain every native event in its original frame. Edit only the sprite."""
        a=self.a
        head,parts=frames(a,i)
        t=self.intern
        first=head.index(t('[IMAGE PATH]'))+1
        last=head.index(t('[/IMAGE PATH]'))
        assets=list(dict.fromkeys(z.sheet for z in seq if z.sheet)) or [SHEETS[0]]
        head[first:last]=[t(v,6) for v in assets]
        track=resize(seq,sum(clock(a,i)))
        time=0
        for part,delay in zip(parts,clock(a,i),strict=True):
            p=window(track,time,time+1)[0]
            time+=delay
            j=part.index(t('[IMAGE EX]'))+1
            part[j:j+2]=[num(assets.index(p.sheet) if p.sheet else -1),num(max(0,p.index))]
            j=part.index(t('[IMAGE POS]'))+1
            part[j:j+2]=[num(p.x),num(p.y)]
            for key,width in (('[IMAGE ROTATE]',1),('[IMAGE RATE]',2)):
                if t(key) in part:
                    loc=part.index(t(key))
                    del part[loc:loc+width+1]
            for key,args in p.attrs:
                if key in ('IMAGE RATE','IMAGE ROTATE'):
                    part[j+2:j+2]=[t('['+key+']'),*[rotation(float(x)) for x in args]]
        self.put(i,encode(head+sum(parts,[])))
        self.parents.add(i)


    def first(self):
        # The later impact is frame 14. Keep the inherited impact trigger at 11
        # for Precencia and use the same phase boundary on the normal cast.
        master='animation/avatarfinishnew3rdbody_body'
        body=source(master)
        split=duration(body[:13])
        hit=duration(body[:14])
        total=duration(body)
        check((split,hit,total)==(1560,1620,3060),'First awakening reference changed')
        late=source(FINISH+'13')
        check(duration(late)==total-split,'First awakening ending')
        for owner,link,impact in ((620551,404678,11),(620004,404489,10)):
            d=clock(self.a,owner)
            mid=sum(d[:impact])
            anchors=((0,0),(split,mid-d[impact-1]),(hit,mid),(total,sum(d)))
            if owner==620551:
                slots=[626557,626558,626560,626559,626552,626553,626554,626555,626561,
                       626562,626563,626564,626565,626566,626567,626568,626569,626570,
                       626571,626572,626573,626574,626575]
                items=[(626551,0,-13,False)]  # contains the legacy audio cue
                # The active transformed parent is already invisible in C14.
                casting=body[:13]+late
            else:
                slots=[626532,626533,626534,626535,626536,626537,626538,626539,626540,
                       626541,626542,626543,626544,626545,626546,626547,626548,626549,626550]
                items=[]
                # Keep the normal player's skin and equipment resolver until
                # the transition. Do not draw a second outfit over the actor.
                original=decoded(self.a,owner)
                skin=get(original,'[IMAGE PATH]',1)[0][0]
                lead=[replace(p,sheet=skin) for p in body[:13]]
                self.actor(owner,retime(lead+[Pose(total-split)],anchors))
                casting=[Pose(split)]+late
            fig=slots.pop(0)
            self.draw(fig,retime(casting,anchors))
            items.append((fig,0,10001,True))
            # Shared low-version FX already present in the actor's archive.
            layers=[3,4,8,9,10,11,14,15,16,17,18,19,0,1,2,5]
            for n,child in zip(layers,slots):
                offset,depth=from_layer(master,n)
                part=source(FINISH+f'{n:02}')
                full=window(part,-offset,total-offset)
                self.draw(child,retime(full,anchors))
                items.append((child,0,depth,False))
            self.bind(owner,link,sorted(items,key=lambda x:x[2]))
        # Keep the pre-Precencia version of the skill on its native body.
        # Change only the short third-awakening preview, preserving its alpha.
        self.echo(626414,source('animation/precenciarelease_body'))

    def second(self):
        base='animation/quasarexplosionnewbodya'
        form=source(base+'_body')
        check(duration(form)==1560,'Unexpected QC body')
        # Both legacy branches have separate attack resolution. Triggering
        # their own effects would produce two sets of images on top of QC.
        # The actor/impact event and all original effect hooks stay put.
        for owner,records in ((620629,(632573,632572,632571)),(620626,(632510,632509,632508))):
            seq=source(base+('start_body' if owner==620629 else 'end_body'))
            for k,i in enumerate(records):
                self.draw(i,resize(self.costume(seq,k),sum(clock(self.a,owner))))
        for length,slots in ((1320,(632551,632550,632549)),(1560,(632615,632614,632613))):
            for index,seq in zip(slots,(form,source(Q+'05'),source(Q+'06')),strict=True):
                self.draw(index,resize(window(seq,0,1560),length))
        # 632612 also carries screen flashes and shakes. Retain their exact
        # parent frame and audio timing, dropping only the old duplicate body.
        self.actor(632612,[Pose(1560)])
        for i in (632547,632610,632611):
            self.draw(i,[Pose(sum(clock(self.a,i)))])
        # Old silhouettes in the pre-cast and off-axis copies.
        for i in (632507,632565,632570,632582):
            self.echo(i,source(base+('end_body' if i==632507 else 'start_body')))

    @staticmethod
    def costume(seq,k):
        effect=(('GRAPHIC EFFECT',('LINEARDODGE',)),)
        return [replace(p,sheet=SHEETS[k],attrs=p.attrs+(effect if k==2 and
            not any(name=='GRAPHIC EFFECT' for name,_ in p.attrs) else ()))
            if p.index>=0 else p for p in seq]

    def primitive(self):
        # 396. The human and weapon donors use the same 174-pose canvas as
        # the ordinary form. Only the 13-frame middle turn uses NewBody.
        base=source('animation/layofprimitivenewbody_body')
        check(len(base)==30 and all(p.index<0 for p in base[8:21]),'396 body phases')
        d=clock(self.a,620423)
        attack=clock(self.a,620420)
        for k,(summon,loop,finish) in enumerate(((631492,631453,631416),
                                               (631490,631454,631414),(631491,631455,631415))):
            main=base if not k else source(PRIM+f'{k:02}')
            turn=source(PRIM+f'{3+k:02}')[:13]
            check(duration(turn)==780 and len(main)==30,'396 donor')
            start=[replace(p,time=t) for p,t in zip(main[:8],d[:8],strict=True)]
            end=[replace(p,time=t) for p,t in zip(main[21:],attack,strict=True)]
            self.draw(summon,start+resize(turn,sum(d[8:])))
            self.draw(loop,resize(turn[1:5],sum(clock(self.a,620421))))
            self.draw(finish,end)
        for i in (631426,631427,631456,631493,631496):
            self.draw(i,[Pose(sum(clock(self.a,i)))])

    def echo(self,record,poses):
        # Preserve alpha, blending and the original presence mask. Mixed human
        # and transformed tracks retain their human portions unmodified.
        a=self.a
        head,parts=frames(a,record)
        t=self.intern
        start=head.index(t('[IMAGE PATH]'))+1
        end=head.index(t('[/IMAGE PATH]'))
        slots=[]
        for j in range(start,end):
            name=a.string(head[j][1]).lower()
            if '/exticion/newbody' in name or (record==626414 and 'mg_avatar' in name):
                k=2 if 'dodge' in name else 1 if 'weapon' in name else 0
                slots.append(j-start)
                head[j]=t(SHEETS[k],6)
        check(slots,'Unknown echo '+str(record))
        for j,part in enumerate(parts):
            index=part.index(t('[IMAGE EX]'))+1
            if part[index][1] not in slots:
                continue
            p=poses[round(j*(len(poses)-1)/max(1,len(parts)-1))]
            check(0<=p.index<174,'Echo frame '+str(record))
            part[index+1]=num(p.index)
            pos=part.index(t('[IMAGE POS]'))+1
            part[pos:pos+2]=[num(p.x),num(p.y)]
        self.put(record,encode(head+sum(parts,[])))
        self.parents.add(record)

    def shadows(self):
        from battle_fourteen_form import native
        for i,stem in ((628667,'dragondance_05'),(628671,'dragondance_05'),
                       (628682,'dragondance_02 dragondance_03 dragondance_04'),(628725,'dragonspear')):
            seq=sum((source('animation/'+name) for name in stem.split()),[])
            self.echo(i,seq[:4] if i==628725 else seq)
        for i,ref in ((629582,620355),(632469,620095),(632470,620095),(632471,620095)):
            seq=[Pose(ms,SHEETS[0],idx,x,y) for idx,x,y,_,_,ms in native(self.a,ref)]
            self.echo(i,seq)


    def third(self):
        # 6600ms in the source splits at changes of scene on the original
        # clock. Leave the four hit-object/camera owners at their native length.
        edges=(0,1980,3540,4860,6600)
        owners=(620330,620331,620332,620333)
        times=[sum(clock(self.a,i)) for i in owners]
        check(times==[1900,1500,1400,1400],'Third awakening phases')
        def cut(seq,j):
            return resize(window(seq,edges[j],edges[j+1]),times[j])

        # Actor-local tracks use the party view. The large coordinate
        # cinematics are exclusively on the original screen-space controllers.
        party=source('animation/exticionnewpartybody_body')
        check(duration(party)==6600,'Party master')
        body=source(CINEMA+'partybody_01')
        tail=window(party,4620,6600)
        check(duration(body)==4680 and all(p.sheet for p in tail),'Party handoff')
        figure=window(body,0,4620)+tail
        group=[figure]
        for k in (1,2):
            pole=source(CINEMA+f'partybody_0{k+1}')
            group.append(window(pole,0,4620)+self.costume(tail,k))
        self.actor(620329,source('animation/exticionstart_body'))
        for j,slots in enumerate(((629166,629167,629168),(None,629178,629179),
                                  (629190,629191,629192),(629207,629208,629209))):
            for k,item in enumerate(slots):
                seq=cut(group[k],j)
                if item is None:
                    self.actor(owners[j],seq)
                else:
                    self.draw(item,seq)
        self.bind(620331,404595,[(629178,0,10001,False),(629179,0,10002,False)])
        self.draw(629165,cut(group[1],3))
        for k,i in enumerate((629158,629159,629160)):
            self.draw(i,[replace(self.costume(tail,k)[-1],time=10)])

        # Compute every effect start from the exported parent ALS. Split
        # children straddling an old state boundary instead of restarting them.
        def screen(j,group,n):
            root=CINEMA+group+'_00'
            offset,_=from_layer(root,n)
            track=source(CINEMA+group+f'_{n:02}')
            return cut([Pose(offset)]+track if offset else track,j)
        for j,i in enumerate((629177,629189,629205,629211)):
            self.draw(i,screen(j,'background',1))
        self.draw(629206,screen(2,'background',2))
        # Existing black canvas and ground cover remain on their original
        # controllers. The four foreground lists share no loop or actor event.
        self.draw(629173,screen(0,'front',10))
        self.draw(629174,screen(0,'front',11))
        self.draw(629175,screen(0,'front',56))
        self.bind(629171,405841,[(i,0,10000+k,False)
                                for k,i in enumerate((629172,629173,629174,629175,629176),1)])
        for i,n in zip((629184,629185,629186,629187),(10,11,27,36)):
            self.draw(i,screen(1,'front',n))
        self.bind(629183,405845,[(i,0,10001+k,False)for k,i in enumerate(range(629184,629188))])
        # Retain the native chaser burst on the screen controller. The large
        # local body sprites belong in front of it and never on the party view.
        for i,stem in enumerate(('exticionnewbody_body','exticionnewbody_01','exticionnewbody_02')):
            ref='animation/' if i==0 else EFFECT+'exticionnew/'
            self.draw(629196+i,cut(source(ref+stem),2))
        self.draw(629199,screen(2,'front',55))
        self.draw(629200,screen(2,'front',57))
        self.bind(629195,405849,[(i,0,10001+k,False)for k,i in enumerate(range(629196,629201))])
        # The last state has an independent screen controller. Reuse the
        # remaining four private children, not any party or actor slots.
        for i,n in zip(range(629201,629205),(52,53,55,57)):
            self.draw(i,screen(3,'front',n))
        self.draw(629210,screen(3,'front',50))
        self.bind(629210,405851,[(i,0,10001+k,False)for k,i in enumerate((629201,629202,629203,629204))])

    def build(self):
        for part in (self.first,self.second,self.primitive,self.third,self.shadows):
            part()
        return self.changes

    def verify(self,b):
        # Keep nonvisual tokens in place even on mixed tracks with flags, hit
        # boxes, shakes, scripted object creation, audio and camera movements.
        for i in self.parents:
            check(self.events(self.a,i)==self.events(b,i),'Changed actor callback '+str(i))
            check(clock(self.a,i)==clock(b,i),'Actor delay '+str(i))
        for i,seq in self.tracks.items():
            d=decoded(b,i)
            check(not PROTECTED.intersection(d),'Effect got callbacks')
            check(len(get(d,'[IMAGE EX]',2))==len(seq)==get(d,'[FRAME MAX]',1)[0][0],'Frame count')
            check(clock(b,i)==[p.time for p in seq], 'Track delays')
            sheets=d[d.index('[IMAGE PATH]')+1:d.index('[/IMAGE PATH]')]
            for f,(slot,n),(x,y) in zip(seq,get(d,'[IMAGE EX]',2),get(d,'[IMAGE POS]',2),strict=True):
                check((x,y)==(f.x,f.y) and ((slot<0 and not f.sheet) or
                      (slot>=0 and sheets[slot]==f.sheet and n==f.index)),'Frame data '+str(i))
        for als,(owner,items) in self.bindings.items():
            refs=get(decoded(b,als),'[use animation]',2)
            check(len(set(key for _,key in refs))==len(items),'Alias collision')
            for (ref,key),(child,j,layer,opaque) in zip(refs,items,strict=True):
                target=posixpath.normpath(posixpath.join(posixpath.dirname(path(b,owner)),ref))
                check(target==path(b,child) and key=='BM'+str(child),'Missing child '+target)
                tag='[no apply global alpha]' if opaque else '[none effect add]'
                check([j,layer,key] in get(decoded(b,als),tag,3),'Layer start')
        # Keep C14 equipment and all unaltered combat controllers byte exact.
        for i in (*range(620547,620622),620420,620421,620423,620625,620627,620630,620330,
                  620332,620333,620631,620634,2978456,2978457):
            check(i not in self.changes and self.a.raw(i)==b.raw(i),'C14 master '+str(i))
        for i in (620420,620423):
            check(len(get(decoded(b,i),'[ATTACK BOX]',6)) in (3,4),'396 attack')
        check(all(self.tracks[631416+n][0].index==97 for n in (-2,-1,0)),'396 return')
        for owner,body in ((620551,626557),(620627,632551),(620420,631416),
                           (620421,631453),(620423,631492)):
            seq=self.tracks[body]
            check(all(p.sheet for p in seq) and duration(seq)==sum(clock(b,owner)),
                  'Uncovered actor '+str(owner))

    @staticmethod
    def events(a,i):
        data=decoded(a,i)
        rest=[]
        widths={'[IMAGE EX]':2,'[IMAGE POS]':2,'[IMAGE ROTATE]':1,'[IMAGE RATE]':2}
        j=0
        while j<len(data):
            k=data[j]
            if k=='[IMAGE PATH]':
                j=data.index('[/IMAGE PATH]',j)+1
            elif k in widths:
                j+=1+widths[k]
            else:
                rest.append(k)
                j+=1
        return rest
