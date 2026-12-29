"""Rebind the four existing 398 scenes. Preserve player and hit object clocks."""
from dataclasses import replace
from pathlib import Path
import json
import re
import struct

from battle_final_motion import Visual, Pose, CINEMA, EFFECT, source, from_layer, window, resize, duration
from battle_eleven import EXT, check, decoded, encode, get, num, path
from battle_fourteen_form import clock
from battle_fourteen_pack import NAME
from battle_ten import digest

FINAL='c3985ac0f08f79fbf1f0d0bc5d623ffc4c455d5bfc12196c1359748f7d969c05'
CUT='Character/Mage/Effect/cutin/ExticionCutScene.img'
# These three original slots are occupied by the two QC tracks and the
# Avatar blade on Final. Retired Sin1 tracks are private to old scene one.
ALIASES={'new07':'Sin1Aura01','new08':'Sin1Aura02','new09':'Sin1Aura03'}
EDGES=(0,1980,3540,4860,6600)
LENGTHS=(1900,1500,1400,1400)
ROOTS=(629221,629267,629294,629340)


def art(lab,images):
    # Copy registered IMG names and complete streams, unchanged. No pixels are
    # re-encoded. One existing pack is replaced and restored by the installer.
    original=(lab/'BattleMage-Final/pvf'/NAME).read_bytes()
    check(digest(original)==FINAL,'Final images')
    def items(buf):
        n=struct.unpack_from('<I',buf,16)[0]
        rows=[]
        for j in range(n):
            k=20+264*j
            off,size=struct.unpack_from('<II',buf,k)
            check(off>=20+n*264 and off+size<=len(buf),'NPK entry bounds')
            rows.append((buf[k+8:k+264],buf[off:off+size]))
        return rows
    stock=items((images/NAME).read_bytes())
    records=items(original)
    for old,target in ((19,28),(20,29),(21,30)):
        records[target]=(records[target][0],stock[old][1])
    for cat,indices in (('avatar',[32,33,37]),('cutin',[24]),('strengthhandstrike',[1,2]),('superchaser',range(9))):
        raw=(images/('sprite_character_mage_effect_'+cat+'.NPK')).read_bytes()
        src=items(raw)
        records.extend(src[i] for i in indices)
    check(len(records)==69 and len({x[0] for x in records})==69,'Pack registration')
    offset=20+264*len(records)+32
    index=bytearray(original[:16]+struct.pack('<I',len(records)))
    for name,buf in records:
        index.extend(struct.pack('<II',offset,len(buf))+name)
        offset+=len(buf)
    # UTPro NpkSafePatchEngine.ComputeStandardHeaderHash on this exact index.
    # Fail closed if any input is changed. Cold verified via npk_verify_archive.
    directory_digest=bytes.fromhex('A1EADAC56167883E02622EE6C1E347013E9332864C25B49F3FB678E73C287F40')
    data=bytes(index)+directory_digest+b''.join(r[1] for r in records)
    check(digest(data)=='09be0eb41d35affe4e10eb008b73bb1eedcbdb64a15e0b4e56e4a0cb896d5fdc','Revalidate changed image pack with UTPro')
    check(items(data)==records and len(data)==offset,'NPK readback')
    return data


def map_sheet(p):
    if not p.sheet.lower().startswith(EXT.lower()):
        return p
    alias=ALIASES.get(Path(p.sheet).stem.lower())
    return replace(p,sheet=EXT+alias+'.img') if alias else p


def visible(seq):
    return any(p.sheet and not any(k=='RGBA' and args[-1]=='0' for k,args in p.attrs) for p in seq)


class Cinema(Visual):
    def cutin(self,lab):
        # This animation is registered independently in ultimateskillcutscene.
        i=1526022
        check(path(self.a,i)=='etc/ultimateskillani/mage_battlemage_neo.ani','Cut scene owner')
        text=json.loads((lab/'BattleMage-Stage/mage_battlemage_neo.ani.json').read_text(encoding='utf8'))
        check(text['sha256']=='D68216AF985E5F97D8E0D04C9AACF1B2831B337B4BD191CE00691984EF37CC2B','Cut scene script')
        frames=re.split(r'\[FRAME\d+\]',text['text'])[1:]
        t=self.intern
        out=[t('[SHADOW]'),num(0),t('[FRAME MAX]'),num(28),t('[IMAGE PATH]'),t(CUT,6),t('[/IMAGE PATH]')]
        for j,frame in enumerate(frames):
            check(re.search(r'\[IMAGE EX\]\s+0\s+(\d+)',frame)[1]==str(j) and
                  re.search(r'\[DELAY\]\s+(\d+)',frame)[1]=='50','Cut scene timeline')
            out.extend([t(f'[FRAME{j:03}]'),t('[IMAGE EX]'),num(0),num(j),t('[DELAY]'),num(50)])
            for cue in re.findall(r'\[PLAY SOUND\]\s+\x60([^\x60]+)\x60',frame):
                out.extend([t('[PLAY SOUND]'),t(cue,6)])
        check(len(frames)==28,'28 cut scene pictures')
        self.put(i,encode(out))

    def prepare(self,lab):
        self.cutin(lab)
        self.audit=[]
        a=self.a
        # Reclaim the repeated shards in the old party burst, only after
        # replacing all four lists. Keep party rendering on party owners.
        free=[i for i in range(629221,629367) if i not in ROOTS]
        free.extend([629172,629173,629174,629175,629176,629184,629185,629186,629187,
                     *range(629196,629205),629206])
        pool=iter(free)
        check(all('exticion' in path(a,i) for i in free),'Unrelated layer')
        def cut(seq,offset,j):
            s=window(seq,EDGES[j]-offset,EDGES[j+1]-offset)
            return resize([map_sheet(p) for p in s],LENGTHS[j])
        def tracks(group,limit,j):
            root=CINEMA+group+'_00'
            for n in range(limit):
                offset,depth=from_layer(root,n) if n else (0,0)
                seq=cut(source(CINEMA+group+f'_{n:02}'),offset,j)
                if visible(seq):
                    yield group,n,depth,seq
        def compose(owner,link,j,layers):
            layers=list(layers)
            entries=[]
            for k,(group,n,z,seq) in enumerate(layers):
                slot=owner if k==0 else next(pool)
                self.draw(slot,seq)
                if k:
                    entries.append((slot,0,10000+k,False))
                self.audit.append((j,group,n,slot,owner,z))
            if not layers:
                self.draw(owner,[Pose(LENGTHS[j])])
            if entries or decoded(a,link):
                # A completely empty list can be omitted only on an empty
                # original. Leave a transparent layer for a one-entry list.
                if not entries:
                    slot=next(pool)
                    self.draw(slot,[Pose(LENGTHS[j])])
                    entries.append((slot,0,10001,False))
                self.bind(owner,link,entries)
        # Remove old weapon flare from the two character-local actor lists.
        # The other visible body pieces use the new party poses already.
        for actor,link,ids in ((620330,404594,(629166,629167,629168)),
                               (620332,404596,(629190,629191,629192))):
            self.bind(actor,link,[(i,0,10001+k,k==0) for k,i in enumerate(ids)])
        for i in (629169,629193):
            self.draw(i,[Pose(1)])
        # Use the screen-space owners for the two large foreground close-ups.
        # The later back/ground and perspective overlays must not inherit
        # another player's world position.
        for j,(bg,fg) in enumerate(zip(((629177,405842),(629189,405847),(629205,405850),(629211,405852)),
                                      ((629171,405841),(629183,405845),(629195,405849),(629210,405851)))):
            check(sum(clock(a,620330+j))==LENGTHS[j],'Phase length')
            behind=list(tracks('background',13,j))
            for group,count in (('bottom',3),('back',3)):
                behind.extend(tracks(group,count,j))
            compose(*bg,j,behind)
            fx=list(tracks('front',74,j))
            actors=[]
            for k,name in enumerate(('animation/exticionnewbody_body',CINEMA+'body_01',CINEMA+'body_02')):
                part=cut(source(name),0,j)
                if visible(part):
                    actors.append(('actor',k,k,part))
            compose(*fg,j,actors+fx)
        # Remove the old screen cut, the falling old spear and ground stamp.
        for i in (629170,629180,629181,629188,629194):
            self.draw(i,[Pose(sum(clock(a,i)))])
        self.draw(629182,[Pose(1)])
        for j,back,front in ((2,(629221,405856),(629267,405857)),(3,(629294,405858),(629340,405859))):
            seq=list(tracks('partyfront',14,j))
            compose(*back,j,(item for item in seq if item[1] in (10,11)))
            compose(*front,j,(item for item in seq if item[1] not in (10,11)))
        return self.changes
