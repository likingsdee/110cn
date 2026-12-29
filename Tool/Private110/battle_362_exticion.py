"""PvE 398 routing for Stage. Address space is the unrelocated old image."""
from pathlib import Path
import re
import struct
import subprocess
import tempfile
from hashlib import sha256

from battle_review import LAB, check, decode, encode, get, num, path, read, tokens
from battle_ten_one import rotation
from battle_twelve_levels import total, OLD_HITS
from battle_source34 import CAM, camera
from battle_stage_cinema import map_sheet
from battle_timing import CINEMA, Pose
from battle_review import Review, STEPS, frames, GLOW, clock, PORTRAIT

REFERENCE=LAB/'BattleMage-Native362'/'reference362'
ID=3551112
HITS=(5,1,1,1,15)
BIRTH=(660,1500,2880,3840,5520)
STATIC=[500,80,5,100,15,1000,160,0,30,320,30,150,450,140]


def exe_changes(image):
    # 1e86de0 owner test, 1e86e60 lifetime, 1e86f60 coefficient + timer.
    # Lifetime waits on both predicates for 1,4,5. Exit still cleans 4.
    edits=[]
    def edit(addr,old,new):
        before,after=bytes.fromhex(old),bytes.fromhex(new)
        check(len(before)==len(after) and image[addr:addr+len(before)]==before,hex(addr))
        edits.append((addr,before,after))
    for addr,old,new in [(0x1661764,4,1),(0x1661777,2,5),
                         (0x16617e0,1,2),(0x166181c,2,1),
                         (0x16618f8,1,2),(0x1661986,2,1),
                         (0x1661ac9,4,5),(0x1661be5,5,4)]:
        edit(addr,f'3d{79+old:02x}328006',f'3d{79+new:02x}328006')
    # Reuse the existing timer owners, including the two distinct
    # interval/count pairs. The stack payload is a zero-based level column.
    # The third object shares the stack store, but sets EDX independently.
    edit(0x16619c0,'8bd6','33d2')
    edit(0x1661a6e,'48c744244c01000000','48c744244c00000000')
    edit(0x1661afe,'8d5503','8d5504')
    edit(0x1661bb3,'48c744244c03000000','48c744244c04000000')
    edit(0x1661c16,'8d5504','8d5503')
    # Both paths start with ebp=0. Reuse a byte from the common store
    # by moving the third object's join over the extra byte of LEA.
    edit(0x166190d,'33d2c7442428ffffffff','8d5501834c2428ff9090')
    edit(0x1661ab8,'e952feffff','e953feffff')
    # State zero owns one unbroken controller as on 362. 418 is local,
    # 419 is party. Only replace the slot test, not the later form check.
    edit(0x166251c,'bba0010000','bba3010000')
    edit(0x1662543,'498bcfe8b5759003b9a101000084c00f45d9',
         '488bcfe8'+struct.pack('<i',0x406e4d0-0x166254b).hex()+'b9a201000084c00f45d9')
    # At animation end reuse the terminal substate's request, after
    # releasing both frame references. 1661470 still supplies the 500ms tail.
    edit(0x1661dbb,'4533c94533c0','e9'+struct.pack('<i',0x1662289-0x1661dc0).hex()+'90')
    src=Path(__file__).resolve().parents[2]/'Plugins/BattleMage110/battle_362_scene.asm'
    with tempfile.TemporaryDirectory() as temp:
        output=Path(temp)/'scene.bin'
        subprocess.run(['nasm','-Werror','-f','bin','-o',output,src],check=True,timeout=20)
        prev=image[0x16627ab:0x166285f]
        check(sha256(prev).hexdigest()=='75d574bc91dc1f6f660e3a9eb0eb1e7b05fec4417357c553668ab13ca206fef0','398 startup')
        edit(0x16627ab,prev.hex(),output.read_bytes().hex())
    return edits


def text(key):
    return (REFERENCE/(key+'.txt')).read_text(encoding='utf-8-sig')


def section(v,name):
    return v[v.index('['+name+']')+1:v.index('[/'+name+']')]


def dungeon(a):
    raw=tokens(a,ID)
    v=read(a,ID)
    src=text(path(a,ID)).split('[pvp]')[0]
    for tag,old in [('level info',351),('static data',5)]:
        new=list(map(int,src.split('['+tag+']')[1].split('[/'+tag+']')[0].split()))
        prev=section(v,tag)
        check(len(prev)==old,'old '+tag)
        if tag=='level info':
            check(len(new)==351 and new[0]==prev[0]==5,'398 columns')
            for j in range(1,351,5):
                check(total(prev[j:j+5],OLD_HITS)==total(new[j:j+5],HITS),'398 total')
        else:
            check(new==STATIC and new[:5]==prev,'398 static')
        k=v.index('['+tag+']')+1
        raw[k:k+old]=[num(z) for z in new]
        v=decode(a,raw)
    k=v.index('[level property]')+5
    check(v[k:k+15:3]==[0,1,4,2,3],'398 tooltips')
    raw[k:k+15:3]=[num(z) for z in range(5)]
    return encode(raw)


# Local and spectator controllers. Only the local track ever carries offsets.
# World drawings follow the existing character direction via 1660c11/1660c1b.
ACTORS={620330:('body',404594,107),620331:('partybody',404595,110)}
ROOTS={'front':(629171,405841,74),'back':(629170,405840,3),
       'bottom':(629181,405844,3),'background':(629177,405842,13),
       'partyfront':(629267,405857,14),'partyback':(629221,405856,1)}
ANIM='character/mage/animation/exticionnew'
EFFECT='character/mage/'+CINEMA
LABELS={'Exticion_level_property':r'连续斩击攻击力 <int>%% × 5\n移动斩击攻击力 <int>%%\n下落攻击力 <int>%%\n银河横扫攻击力 <int>%%\n炫纹银河爆炸攻击力 <int>%% × 15'}
FIELDS=re.compile(r'\[[^]\r\n]+\]|\x60[^\x60]*\x60|-?\d+(?:\.\d+)?')
SKIP=('[ONLY IN SCREEN]','[TEX SAMPLER]','[SHADER EFFECT]','[DAMAGE TYPE]')


def script_rows(data):
    for line in data.splitlines():
        line=line.strip()
        if not line or line.startswith('#'):
            continue
        if line.startswith('['):
            yield [line]
        else:
            yield FIELDS.findall(line)


def origin(g,k):
    return (ANIM+g+'_body.ani' if g.endswith('body') and not k else EFFECT+g+'_%02d.ani'%k)


def render(a,name,intern,*,skip=SKIP):
    # Old builds omitted four kinds of tokens. Final362 verifies and writes
    # them using existing typed Stage examples, including per-frame shaders.
    rows=list(script_rows(text(name)))
    out=[]
    key=None
    for row in rows:
        for x in row:
            if x.startswith('['):
                key=x
                if key not in skip:
                    out.append(intern(key))
            elif key not in skip:
                if x.startswith(chr(96)):
                    value=x[1:-1]
                    if key=='[IMAGE PATH]':
                        from battle_final_motion import ART
                        value=ART.get(Path(value).stem.lower(),map_sheet(Pose(1,value,0)).sheet)
                    out.append(intern(value,6))
                elif key in ('[IMAGE RATE]','[IMAGE ROTATE]'):
                    out.append(rotation(float(x)))
                else:
                    out.append(num(int(x)))
    return out


def bindings(g):
    als=text(origin(g,0)+'.als')
    defs={alias:fname for fname,alias in re.findall(r'\[use animation\]\s+\x60([^\x60]+)\x60\s+\x60([^\x60]+)\x60',als)}
    rows=re.findall(r'\[(none effect add|no apply global alpha|add)\]\s+(\d+)\s+(-?\d+)\s+\x60([^\x60]+)\x60',als)
    check(len(rows)==len(defs)==len({s[-1] for s in rows}),'native layers '+g)
    for kind,start,depth,alias in rows:
        check(Path(defs[alias]).name.lower()==Path(origin(g,int(alias))).name and kind=='none effect add','native ALS '+alias)
        yield int(alias),int(start),int(depth)


class Film(Review):
    omit = SKIP

    def __init__(self,a):
        super().__init__(a)
        self.layers={}
        self.links={}
        for i in [*STEPS,620329,620334,1526022,*range(2961155,2961160)]:
            for k,v in tokens(a,i):
                if k in (3,6) and v>=0:
                    self.names[k,a.string(v)]=(k,v)

    def actor_layer(self,i,group,index):
        seq=render(self.a,origin(group,index),self.intern,skip=self.omit)
        self.layers[i]=(group,index)
        self.put(i,encode(seq))

    def bundle(self,root,group,link,count,free):
        import posixpath
        from battle_eleven import path
        t=self.intern
        a=self.a
        self.actor_layer(root,group,0)
        main=path(a,root)
        check(path(a,link)==main+'.als','398 ALS '+main)
        refs=[]
        adds=[]
        attached=[]
        for k,frame,z in bindings(group):
            i=next(free)
            check('/exticion/party/' in path(a,i),'private 398 bank')
            self.actor_layer(i,group,k)
            alias=t('FX'+str(i),6)
            relative=posixpath.relpath(path(a,i),posixpath.dirname(main))
            refs.extend([t('[use animation]'),t(relative,6),alias])
            adds.extend([t('[none effect add]'),num(frame),num(z),alias])
            attached.append((i,frame,z))
        check(len(attached)==count-1,'398 count '+group)
        self.links[link]=(root,attached)
        if attached or read(a,link):
            self.put(link,encode(refs+adds))

    def attack(self,i):
        old=read(self.a,i)
        # Preserve native type of the hit info multiplier (float token).
        result=[]
        key=''
        for row in script_rows(text(path(self.a,i))):
            for j,x in enumerate(row):
                if x.startswith('['):
                    key=x
                    check(x in old or x in ('[down]','[damage]','[force hit stun time]','[blow]'),'unknown atk '+x)
                    result.append(self.intern(x))
                elif x.startswith(chr(96)):
                    result.append(self.intern(x[1:-1],6))
                else:
                    hit=key in ('[no blood]','[blood]') and j==1
                    result.append(rotation(float(x)) if hit else num(int(x)))
        check(decode(self.a,result)[-2:]==old[-2:]==['[pvp]','[/pvp]'],'398 atk PvP')
        return encode(result)

    def assemble(self):
        self.body()
        self.put(ID,dungeon(self.a))
        for i in range(2961155,2961160):
            self.put(i,self.attack(i))
        for i,buf,_ in camera(self.a,{k:text(k) for k in CAM}):
            self.put(i,buf)
        # Reuse only the retired private 398 party shards. Keep every ALS
        # owner out of the child pool and remove stale lists on reused roots.
        free=iter(i for i in range(629221,629367) if i not in (629221,629267,629294,629340))
        self.bundle(620330,'body',404594,3,free)
        self.bundle(620331,'partybody',404595,4,free)
        for g,(i,link,n) in ROOTS.items():
            self.bundle(i,g,link,n,free)
        return self.changes


def verify(a,b,film):
    from battle_timing import data
    import posixpath
    meta=data(LAB/'BattleMage-Sync/allmeta.json')
    prior=set()
    for snapshot in ('stage','old'):
        for entry in data(LAB/f'BattleMage-Sync/{snapshot}.json').values():
            v=entry[1]
            if not isinstance(v,list) or '[IMAGE PATH]' not in v:
                continue
            names=section(v,'IMAGE PATH')
            prior.update((names[k].lower(),n) for k,n in get(v,'[IMAGE EX]',2) if 0<=k<len(names))
    fallback=set()
    totals={}
    log=[]
    pictures=0
    for i,(g,index) in film.layers.items():
        head,rows=frames(b,i)
        d=decode(b,head)
        images=section(d,'IMAGE PATH')
        check(len(rows)==d[d.index('[FRAME MAX]')+1],'frame count '+str(i))
        time=0
        for j,row in enumerate(rows):
            v=decode(b,row)
            check(v[0]==f'[FRAME{j:03}]','frame index '+str(i))
            slot,cell=get(v,'[IMAGE EX]',2)[0]
            if slot>=0:
                name=images[slot].lower()
                if name in meta:
                    check(0<=cell<meta[name]['frameCount'],f'image {i} {name} {cell}')
                else:
                    check((name,cell) in prior,f'unregistered image {i} {name} {cell}')
                    fallback.add(name)
                pictures+=1
            for tag,n in [('[OFFSET]',4),('[SKILL CUTSCENE]',1),('[PLAY SOUND]',1),('[CAMERA]',1)]:
                for args in get(v,tag,n):
                    check(i==620330,'event on non-local layer')
                    log.append([j,time,tag,*args])
            if (g,j)==('partyback',108):
                check('[DELAY]' not in v and time==6800,'native party interpolation endpoint')
                continue
            dt=get(v,'[DELAY]',1)[0][0]
            check(dt>0,'bad delay')
            time+=dt
        totals[i]=time
        if i in ACTORS:
            check(len(rows)==ACTORS[i][-1] and time==6600,'398 controller length')
    check(len(totals)==115,'source layers')
    children=set()
    for link,(root,items) in film.links.items():
        v=read(b,link)
        refs=get(v,'[use animation]',2)
        adds=get(v,'[none effect add]',3)
        check(len(v)==7*len(items)==7*len(refs)==7*len(adds),'398 binding count')
        for (i,f,z),(rel,key),(frame,depth,alias) in zip(items,refs,adds,strict=True):
            resolved=posixpath.normpath(posixpath.join(posixpath.dirname(path(b,root)),rel))
            check(key==alias and path(b,i)==resolved and i not in children and
                  (f,z)==(frame,depth) and 0<=frame<len(clock(b,root)),'398 layer order')
            children.add(i)
    check(children|{root for root,_ in film.links.values()}==set(totals),'398 detached')
    check([(j,ms,s) for j,ms,k,s,*_ in log if k=='[OFFSET]' and s.startswith('createAttack')]==
          [(j,ms,f'createAttackDummy{n}Object') for n,(j,ms) in enumerate(zip([10,24,45,61,89],BIRTH),1)],'398 dummy clocks')
    check([[j,ms,s] for j,ms,k,s,*_ in log if k=='[SKILL CUTSCENE]']==[[51,3240,1]] and
          a.raw(PORTRAIT)==b.raw(PORTRAIT) and clock(b,PORTRAIT)==[50]*28,'398 portrait')
    for i,_,expected in camera(a,{k:text(k) for k in CAM}):
        check(read(b,i)==expected,'camera timing')
    check(section(read(b,ID),'static data')==STATIC and a.raw(2479675)==b.raw(2479675),'398 hit box')
    for j in range(5):
        i=2961155+j
        check(a.raw(3458834+j)==b.raw(3458834+j),'398 object registration')
        expected=[x.strip(chr(96)) if x[0] in ('[',chr(96)) else float(x) for row in script_rows(text(path(b,i))) for x in row]
        check(read(b,i)==expected,'398 ATK '+str(i))
    check(a.raw(631406)!=b.raw(631406) and clock(a,631406)==clock(b,631406) and
          get(read(b,631406),'[IMAGE EX]',2)==[[-1,0]]*3,'396 shadow')
    for i,dy in GLOW.items():
        check([[x,y+dy] for x,y in get(read(a,i),'[IMAGE POS]',2)]==get(read(b,i),'[IMAGE POS]',2)
              and clock(a,i)==clock(b,i),'397 glow')
    return dict(frames=sum(len(frames(b,i)[1]) for i in totals),pictures=pictures,layers=len(totals),events=log,
                prior_references=sorted(fallback))
