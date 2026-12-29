"""Local presentation update for Stage. No client program or gameplay changes."""
from colorsys import hsv_to_rgb
from dataclasses import replace
from pathlib import Path
from collections import Counter
import json
import posixpath
import re

import sys

from battle_stage import LAB, WORK, ROOT, LATE, delta
from battle_ten import restore, digest, check, tokens, encode, TOKEN
from battle_eleven import decoded, get, path, num, frames
from battle_final_motion import Pose, clock, duration, window, resize
from battle_stage_motion import Motion, sampled, terminate, ATTR


OUT=LAB/'BattleMage-Sync'
SOURCE='f27e9273719ace335b0d90658e0c599e01ac38a5198a5aabc3521f2cded4e310'
EFFECT=LATE/'passiveobject/character/mage/animation/dragonspearadvent'
IMPACT=176
# First remove the four local actor stacks. Only the screen and party owners
# survive. These private child slots may then hold the 28 impact layers.
FLOOR=(632674,632675,632680,632681,629176,629196,629197,629198)
BACK=(*range(629166,629170),629178,629179,*range(629190,629194),629199)
FRONT_FX=(*range(629200,629205),*range(629206,629210))
GATES=((404752,620631,0),(404721,620598,7))
JUMP=(0,14,34,49,59,64,68,77,85,92,95,93,87,76,58,27,0,0,0,0,0)
DUMMY=629184
BASE_MOTION=((620605,632431,404728),(620589,632422,404712),(620566,632410,404693))
EVENTS={'[PLAY SOUND]':1,'[SET FLAG]':1,'[OFFSET]':4,'[DAMAGE BOX]':6,
        '[ATTACK BOX]':6,'[DAMAGE TYPE]':1,'[SHAKE]':1,'[LOOP]':1,
        '[SKILL CUTSCENE]':1,'[DELAY]':1}


def attr(p,key,values):
    return replace(p,attrs=tuple(pair for pair in p.attrs if pair[0]!=key)
                   + ((key,tuple(map(str,values))),))


def shift(p,dx=0,dy=0,scale=1):
    if not p.sheet:
        return p
    p=replace(p,x=p.x+dx,y=p.y+dy)
    if scale!=1:
        p=attr(p,'IMAGE RATE',[float(n)*scale for n in dict(p.attrs).get('IMAGE RATE',(1,1))])
    return p


def explosion(group,index):
    f='explosion'+group+'_%02d.ani.txt'%index
    s=(EFFECT/f).read_text(encoding='utf8').strip()
    check(s==(OUT/'dragon'/f).read_text(encoding='utf8').strip(),'UTPro mismatch '+f)
    art=re.findall(r'\x60([^\x60\n]+\.img)\x60',s,re.I)
    out=[]
    for r in re.split(r'\[FRAME\d+\]',s)[1:]:
        tags=dict(re.findall(r'(?m)^\[([A-Z ]+)\]\s*\n[ \t]+([^\n]+)',r))
        t=int(tags.get('DELAY',0))
        if not t:
            continue
        ref,pic=map(int,tags['IMAGE EX'].split())
        if ref<0:
            out.append(Pose(t))
            continue
        xy=map(int,tags['IMAGE POS'].split())
        p=Pose(t,art[ref],pic,*xy,tuple((k,tuple(tags[k].replace(chr(96),'').split())) for k in ATTR if k in tags))
        # The old reader has no HSLCOLOURIZE. Preserve alpha, and tint the
        # source pixels with the HSV multiplier used for the second awakening.
        if 'SHADER EFFECT' in tags:
            mode,h,sat,v=tags['SHADER EFFECT'].replace(chr(96),'').split()
            check(mode=='HSLCOLOURIZE','shader')
            rgb=hsv_to_rgb(float(h)/360,float(sat)/100,float(v)/100)
            color=dict(p.attrs).get('RGBA',('255',)*4)
            p=attr(p,'RGBA',[round(float(c)*q) for c,q in zip(color,rgb)]+[color[3]])
        out.append(p)
    # No attack box from the donor passive object belongs on a draw object.
    return terminate(out)


class Sync(Motion):
    def rawframes(self,i,edit):
        head,parts=frames(self.a,i)
        for j,part in enumerate(parts):
            edit(j,part)
        self.put(i,encode(head+sum(parts,[])))

    def dragon(self):
        a=self.a
        groupings=[('bottom',FLOOR,-2),('back',BACK,-1),('front',FRONT_FX,1)]
        # Keep the delayed end cue on the same layer at 720 ms.
        for group,ids,_ in groupings:
            for j,i in enumerate(ids):
                seq=explosion(group,j)
                if i==632675:
                    check(get(decoded(a,i),'[PLAY SOUND]',1)==[['DRAGONSPEARADVENT_END']],'end sound')
                    check(sum(p.time for p in seq[:12])==720,'end cue time')
                    # Borrow a blank writer slot so the generic visual writer
                    # continues to refuse accidental removal of audio events.
                    self.draw(629185,seq)
                    self.tracks[i]=self.tracks.pop(629185)
                    data=list(TOKEN.iter_unpack(self.changes.pop(629185)))
                    at=data.index(self.intern('[FRAME013]'))
                    data[at:at]=[self.intern('[PLAY SOUND]'),self.intern('DRAGONSPEARADVENT_END',6)]
                    self.put(i,encode(data))
                else:
                    self.draw(i,seq)
        for link,owner,hit in GATES:
            raw=tokens(a,link)
            seq=decoded(a,link)
            # F27E9273 appended four GroundScratch draws and definitions.
            stop=seq.index('[create draw only object]')
            raw=raw[:stop]
            for i in FLOOR[:4]:
                k=seq.index('BMdraw'+str(i))
                check(seq[k-2]=='[use animation]','draw link')
                raw[k-2:k+1]=[None]*3
            self.put(link,encode([row for row in raw if row is not None]))
            self.extra(owner,link,[(hit,i,IMPACT,depth,0) for _,ids,depth in groupings for i in ids])
        # The previous standalone ShockWaveB was centered at +350. Both new
        # copies are already in the native floor stack, centered on the blade.
        self.draw(632652,[Pose(sum(clock(a,632652)))])
        # Keep the blade itself and the trail on their existing hand track.

    def movement(self):
        a=self.a
        for i in (632952,632953):
            # The actor emits at (80,0,102); in 34 the effect coordinates
            # already include body height. Compensate only in the drawings.
            check(get(decoded(a,620608),'[OFFSET]',4)==[['shooting',80,0,102]],'shoot offset')
            self.draw(i,[shift(p,dy=102) for p in sampled(a,i)])
        for i in (627368,627369,627370,627371):
            seq=sampled(a,i)
            check(len(seq)==(17 if i==627371 else 21) and seq[6].time==10000,'press gate')
            self.draw(i,[shift(p,dy=-JUMP[j]) for j,p in enumerate(seq)])
        # Restore a real master body for the native overhead label bounds.
        # Replace only repeated idle/travel frames with identical collision
        # data. Keep the exact 4/10/4 movement poses, weapon and loop periods.
        for owner,body,link in BASE_MOTION:
            head,parts=frames(a,owner)
            sig=[p[p.index(self.intern('[DAMAGE TYPE]')):] for p in parts]
            check(all(s==sig[0] for s in sig) and all(len(p)==18 for p in parts),'locomotion events')
            seq=sampled(a,body)
            check(duration(seq)==sum(clock(a,owner)),'stride duration')
            check(all(p.sheet==seq[0].sheet and not p.attrs for p in seq),'locomotion sprite')
            t=self.intern
            head[head.index(t('[FRAME MAX]'))+1]=num(len(seq))
            head[head.index(t('[IMAGE PATH]'))+1]=t(seq[0].sheet,6)
            output=list(head)
            for n,p in enumerate(seq):
                output.extend([t('[FRAME%03d]'%n),t('[IMAGE EX]'),num(0),num(p.index),
                               t('[IMAGE POS]'),num(p.x),num(p.y),t('[DELAY]'),num(p.time),*sig[0]])
            self.put(owner,encode(output))
            self.bind(owner,link,[(body+1,0,10002,True),(body+2,0,10003,False)])

    def finish(self):
        a=self.a
        # The main 406 and its older registered AvatarFinish_Body controller
        # have matching frame clocks. Reuse the same drawing links, while
        # retaining each controller's flash, audio and event stream.
        check(clock(a,620003)==clock(a,620004),'alternative cast')
        self.actor(620003,sampled(a,620004))
        for owner,link,hit in ((620004,404489,10),(620551,404678,11)):
            table=decoded(a,link)
            rows=tokens(a,link)
            # Long casts shrink under attack speed. A transient sprite
            # anchored on the impact must not be erased by actor recovery.
            free={626571,626572,626574,626575}
            # Rebuild the draw definitions on the same controller.
            for alias in (f'BM{i}' for i in free):
                j=table.index(alias,table.index(alias)+1)
                check(table[j-3]=='[none effect add]' and table[j-2]==hit,'hit anchor')
                rows[j-3:j+1]=[None]*4
                k=table.index(alias)
                check(table[k-2]=='[use animation]','old cast reference')
                rows[k-2:k+1]=[None]*3
            # Start the bright sword edge and point light before the small
            # sparks in the binding list. Make these independent of actor fade.
            for j,w in enumerate(table):
                if w in ('[none effect add]','[no apply global alpha]') and rows[j]:
                    child=int(table[j+3][2:])
                    if child in {626573,626537,626538,626553,626554,2480005,2480006,2480007}:
                        rows[j]=self.intern('[no apply global alpha]')
            self.put(link,encode([r for r in rows if r is not None]))
            self.extra(owner,link,[(hit,n,0,1,0) for n in sorted(free)])
        check(posixpath.dirname(path(a,620003))==posixpath.dirname(path(a,620004)),'alternate path')
        self.put(404488,self.changes[404489])
        # AvatarFinishAdd is an independent secondary motion. Its seven
        # original layers include a spear and are not the new sweeping arc.
        # Keep them, attach just the light at the swing, no attack object.
        check(len(clock(a,620007))==22,'finish add clock')
        self.extra(620007,404492,[(10,idx,0,1,0) for idx in (626571,626572,626574,626575)])
        for i in (626572,626573):
            seq=sampled(a,i)
            # A white-hot rim is followed by a pink/gold sweep. This is
            # light-emitting art, not opaque actor equipment.
            def tint(p):
                if not p.sheet:
                    return p
                q=attr(p,'GRAPHIC EFFECT',('LINEARDODGE',))
                return attr(q,'RGBA',(255,211,251,dict(p.attrs).get('RGBA',[255])[-1]))
            self.draw(i,[tint(p) for p in resize(seq,540 if i==626572 else 135)])
        # Do not depend on a successful Star_B hit for the large cast light.
        # The star still exclusively owns all of its original attack boxes.
        for owner,impact in ((620004,10),(620551,11)):
            def flash(j,part):
                t=self.intern
                if j!=impact:
                    return
                if t('[FLASH]') in part:
                    at=part.index(t('[FLASH]'))
                    alpha=part.index(t('[MAX ALPHA]'),at)
                    rgb=part.index(t('[RGB]'),at)
                    part[alpha+1]=num(174)
                    part[rgb+1:rgb+4]=[num(255),num(208),num(239)]
                else:
                    reference=decoded(a,owner)
                    at=reference.index('[FLASH]')
                    end=reference.index('[/FLASH]',at)
                    burst=tokens(a,owner)[at:end+1]
                    for key,val in [('IN TIME',15),('STAY TIME',32),('OUT TIME',200),('MAX ALPHA',154)]:
                        burst[burst.index(t('['+key+']'))+1]=num(val)
                    pos=burst.index(t('[RGB]'))
                    burst[pos+1:pos+4]=[num(255),num(214),num(245)]
                    layer=burst.index(t('[LAYER]'))
                    burst[layer+1]=t('[cover]',6)
                    part.extend(burst)
            self.rawframes(owner,flash)

    def cinema(self):
        a=self.a
        scenes=json.loads((WORK/'pvf/records.json').read_text(encoding='utf8'))['scenes']
        # 110 draws actor-local ALS even with the fullscreen cinema active.
        # The four links must remain valid. Keep the independent party set.
        self.draw(DUMMY,[Pose(1)])
        for phase in range(4):
            self.bind(620330+phase,404594+phase,[(DUMMY,0,10001,False)])
        # Retain the running version's 28 frame cut-in and 4 phase clocks.
        # Late camera follows the spear; 110 anchors the final scene low.
        # Normalize both captures to 1422 x 800. The foreground and backdrop
        # move together from a +334 to a +132 anchor. Layer scaling applies
        # to IMAGE POS as well, including mirrored and additive layers.
        for phase,group,n,slot,owner,z in scenes:
            if group=='partyfront':
                continue
            seq=sampled(a,slot)
            if phase==3:
                def reframe(p):
                    if not p.sheet:
                        return p
                    scale=4/3
                    sy=float(dict(p.attrs).get('IMAGE RATE',(1,1))[1])*scale
                    check(abs(sy)>.01,'cinema layer collapsed')
                    return shift(p,dy=round((132-334)/sy),scale=scale)
                self.draw(slot,[reframe(p) for p in seq])
            elif phase in (1,2) and group=='front' and n in (7,20,34,40,41,46):
                # The native camera pans past these foreground boulders.
                # Without that pan they cover the face and the diving spear.
                def side(p):
                    if not p.sheet:
                        return p
                    opacity=int(dict(p.attrs).get('RGBA',['255'])[-1])
                    rgb=dict(p.attrs).get('RGBA',('255',)*4)[:3]
                    return attr(shift(p,dx=-395 if n in (7,20,46) else 395,dy=-94,scale=.52),
                                'RGBA',(*rgb,min(opacity,115)))
                self.draw(slot,[side(p) for p in seq])
            elif phase==2 and group=='actor':
                # The camera close-up already lives on front 55. Keep the
                # diving body, hand and weapon until that exact transition.
                self.draw(slot,[Pose(p.time) if 'new03ok' in p.sheet.lower()
                                else shift(p,dy=-115) for p in seq])
            elif phase==2 and group=='front' and n in (52,53,55,56,57,58):
                self.draw(slot,[shift(p,dy=-154) for p in seq])
            elif phase==1 and group=='front' and n in (10,11,12,27,36):
                self.draw(slot,[shift(p,dy=-92) for p in seq])
        # No second full-frame cut-in controller. The 28 image records are
        # played once by 620332, and the last flash belongs to 620333.
        check(get(decoded(a,620332),'[SKILL CUTSCENE]',1)==[[1]],'cut owner')

    def run(self):
        self.cinema()
        self.dragon()
        self.movement()
        self.finish()
        return self.changes


def verify(a,b,s):
    all_links={}
    for owner in (404488,404489,404492,404678,404721,404752,404594,404595,404596,404597,404693,404712,404728):
        seq=decoded(b,owner)
        defs=get(seq,'[use animation]',2)
        refs={alias:posixpath.normpath(posixpath.join(posixpath.dirname(path(b,owner)),ref.lower())) for ref,alias in defs}
        check(len(refs)==len(defs),'ambiguous link')
        assigned=Counter(row[2] for key in ('[add]','[none effect add]','[no apply global alpha]')
                         for row in get(seq,key,3))
        assigned.update(row[1] for row in get(seq,'[create draw only object]',5))
        check(set(assigned)==set(refs) and max(assigned.values())==1,'unused/repeated attachment '+str(owner))
        for key in ('[add]','[none effect add]','[no apply global alpha]'):
            for at,z,alias in get(seq,key,3):
                check(alias in refs,'undefined child')
        for at,alias,x,y,z in get(seq,'[create draw only object]',5):
            check(alias in refs,'undefined draw')
        all_links[owner]=refs
    for link,owner,hit in GATES:
        draws=get(decoded(b,link),'[create draw only object]',5)
        check(len(draws)==28 and [(j,x,z) for j,_,x,y,z in draws]==[(hit,IMPACT,0)]*28,'impact position')
        check([all_links[link][alias] for _,alias,*_ in draws]==[path(b,i) for i in FLOOR+BACK+FRONT_FX],'impact paths')
        check(clock(a,owner)==clock(b,owner),'dragon cast')
    for i in FLOOR+BACK+FRONT_FX:
        check(not get(decoded(b,i),'[ATTACK BOX]',6) and sampled(b,i)[-1].sheet=='','visual-only donor')
    for j in range(4):
        check(get(decoded(b,404594+j),'[none effect add]',3)==[[0,10001,'BM'+str(DUMMY)]],'actor overlap')
        check(a.raw(620330+j)==b.raw(620330+j),'cinema events')
    for i in [620003,620004,620007,620550,620551,620563,620608,620598,620631,2476158]:
        for tag,size in EVENTS.items():
            check(get(decoded(a,i),tag,size)==get(decoded(b,i),tag,size),f'event {i} {tag}')
    for i in (620605,620589,620566):
        check(sum(clock(a,i))==sum(clock(b,i)) and all(p.sheet for p in sampled(b,i)),'active bounds')
        for tag,n in [('[DAMAGE BOX]',6),('[DAMAGE TYPE]',1)]:
            check({tuple(x) for x in get(decoded(a,i),tag,n)}=={tuple(x) for x in get(decoded(b,i),tag,n)},'locomotion bounds')
    for i in (627368,627369,627370,627371):
        check(clock(a,i)==clock(b,i) and clock(b,i)[6]==10000,'hold timing')
        for j,(p,q) in enumerate(zip(sampled(a,i),sampled(b,i),strict=True)):
            if p.sheet:
                check(p.y-q.y==JUMP[j] and p.x==q.x,'jump drift')
    for i in (632952,632953):
        check(all(q.y-p.y==102 for p,q in zip(sampled(a,i),sampled(b,i),strict=True) if p.sheet),'charge alignment')
    for i in [404488,404489,404492,404678]:
        check(sum(1 for j,k,*_ in get(decoded(b,i),'[create draw only object]',5)
                  if all_links[i][k]==path(b,626572))==1,'sweep lifetime')
    meta=json.loads((OUT/'allmeta.json').read_text(encoding='utf8'))
    # Keep the entire final backdrop in view, and put the cropped bust
    # below the viewport edge. Use actual UTPro bounds rather than canvas size.
    for p in sampled(b,629348)+sampled(b,629356):
        if not p.sheet:
            continue
        sheet=meta[p.sheet.lower()]['frames']
        f=sheet[p.index]
        if f['isLink']:
            f=sheet[f['linkTarget']]
        sx,sy=map(float,dict(p.attrs)['IMAGE RATE'])
        left=(p.x+f['x'])*sx
        top=334+(p.y+f['y'])*sy
        right=left+f['width']*sx
        bottom=top+f['height']*sy
        if 'new04ok' in p.sheet.lower():
            check(bottom>=400 and abs(sy-4/3)<1e-5,'bust lower edge')
        else:
            check(left<=-711 and right>=711 and top<=-400 and bottom>=400,'final coverage')
    used=set()
    for i,track in s.tracks.items():
        data=decoded(b,i)
        check(clock(b,i)==[p.time for p in track],'timing '+str(i))
        for p in sampled(b,i):
            if not p.sheet:
                continue
            sheet=p.sheet.lower()
            check(sheet in meta and 0<=p.index<meta[sheet]['frameCount'],f'art {i}: {sheet} {p.index}')
            used.add(sheet)
        check(not any(k in data for k in ('[ATTACK BOX]','[DAMAGE BOX]','[OFFSET]','[SET FLAG]')),'unsafe layer')
    check(get(decoded(b,632675),'[PLAY SOUND]',1)==[['DRAGONSPEARADVENT_END']],'landing cue')
    check(a.raw(1526022)==b.raw(1526022),'cut-in changed')
    print('Validated 28 impact layers per form, 4 cinema clocks, 3 movement loops, 4 slash links, charge + press,',len(used),'UTPro art records')


def build(dest):
    check(__debug__ and dest.parent.resolve()==OUT.resolve() and not dest.exists(),'new output directory required')
    data=(WORK/'pvf/Script.pvf').read_bytes()
    check(digest(data)==SOURCE,'Requires Stage PVF')
    env=restore.pvf.Client100Envelope((ROOT/'input/sk.dat').read_bytes(),ROOT/'server/Server/Data/Client110Profile.json')
    a=restore.pvf.Archive(data,env)
    uses=json.loads((OUT/'uses.json').read_text())
    for i in FLOOR+BACK+FRONT_FX+(DUMMY,):
        check(set(uses.get(str(i),[]))<={404594,404595,404596,404597,404721,404752},'shared record '+str(i))
    s=Sync(a)
    changes=s.run()
    print('writing',len(changes),'records',flush=True)
    names=restore.encoded_names(a)
    raw=restore.assemble(a,changes,env,names)
    b=restore.pvf.Archive(raw,env)
    restore.verify(a,b,changes,names)
    verify(a,b,s)
    report=dict(old=SOURCE,pvf=digest(raw),length=len(raw),art=digest(next((WORK/'pvf').glob('*.NPK')).read_bytes()),
                changes=[[i,path(a,i),digest(a.raw(i)),digest(buf)] for i,buf in sorted(changes.items())])
    check(report['art'].startswith('09be0eb4'),'art version')
    dest.mkdir()
    (dest/'records.json').write_text(json.dumps(report,indent=2),encoding='utf8')
    (dest/'Script.pvf').write_bytes(raw)
    (dest/'SyncData.cs').write_text('internal static class SyncData {\n'
        +'internal const string Before="'+SOURCE.upper()+'", After="'+report['pvf'].upper()
        +'", Art="'+report['art'].upper()+'";\ninternal const long Length='+str(len(raw))+';\n}\n',encoding='utf8')
    (dest/'tracks.json').write_text(json.dumps({i:[(p.time,p.sheet,p.index,p.x,p.y,p.attrs)
        for p in sampled(b,i)] for i in s.tracks},ensure_ascii=False),encoding='utf8')
    (dest/'pvf.delta').write_bytes(delta(data,raw))
    print('PVF',report['pvf'],'delta', (dest/'pvf.delta').stat().st_size,flush=True)


if __name__=='__main__':
    build(OUT/sys.argv[1])
