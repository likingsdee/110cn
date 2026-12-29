"""Post-Final PvE presentation. Retain every animation that owns an attack.

A 10-second delay in a master is a skippable input gate, not wall-clock
time. Put corresponding layers on the same frame index at both sides of
the gate. Never insert a movement, hit object or character state.
"""
from dataclasses import replace
from pathlib import Path
import posixpath
import re
import struct

from battle_ten import TOKEN

from battle_eleven import check, decoded, encode, frames, get, num, path
from battle_final_motion import (MAGE, SHEETS, Pose, Visual, clock, duration,
                                 resize, retime, source, window)


FX = 'effect/animation/'
GROUND = FX+'dragonspearadvent/groundscratch'
PUSH = FX+'dragonspear/addattack/dragondancepush_spearattack'
GLOW = ('GRAPHIC EFFECT', ('LINEARDODGE',))
GROUND_SLOTS = (632674, 632675, 632680, 632681)
MASTERS = (620558,620559,620563,*range(620571,620577),*range(620595,620600),
           *range(620606,620611),620631,620634)
ATTR = {'IMAGE RATE':2,'IMAGE ROTATE':1,'RGBA':4,'INTERPOLATION':1,'GRAPHIC EFFECT':1}


def donor(stem):
    # Some native ANI end with a zero-time clear or link. Do not hold their
    # last visible frame. Keep the source delays for all timed intervals.
    text = (MAGE/(stem+'.ani.txt')).read_text(encoding='utf8')
    names = re.findall(r'`([^`\n]+\.img)`',text,re.I)
    result=[]
    for row in re.split(r'\[FRAME\d+\]',text)[1:]:
        fields = dict(re.findall(r'(?m)^\[([A-Z ]+)\]\s*\n[ \t]+([^\n]+)',row))
        t=int(fields.get('DELAY',0))
        if not t:
            continue
        slot,index=map(int,fields['IMAGE EX'].split())
        if slot<0:
            result.append(Pose(t))
            continue
        attrs=tuple((key,tuple(fields[key].replace(chr(96),'').split()))
                    for key in ATTR if key in fields)
        result.append(Pose(t,names[slot],index,*map(int,fields['IMAGE POS'].split()),attrs))
    check(len(result)>0,'Missing visual '+stem)
    return result


def sampled(a,i):
    """Read native image geometry only, including numeric and float scale tokens."""
    head,rows=frames(a,i)
    pictures=[a.string(v) for k,v in head if k==6 and a.string(v).lower().endswith('.img')]
    seq=[]
    for row in rows:
        d=[a.string(v) if k in (3,6) else v for k,v in row]
        t=next((v for v, in get(d,'[DELAY]',1)),0)
        if t<=0:
            continue
        slot,index=get(d,'[IMAGE EX]',2)[0]
        if slot<0:
            seq.append(Pose(t))
            continue
        attrs=[]
        for key,w in ATTR.items():
            tag='['+key+']'
            if tag not in d:
                continue
            start=d.index(tag)+1
            args=[]
            for j in range(start,start+w):
                k,v=row[j]
                if k==2:
                    args.append(str(struct.unpack('<f',struct.pack('<i',v))[0]))
                else:
                    args.append(str(d[j]))
            attrs.append((key,tuple(args)))
        seq.append(Pose(t,pictures[slot],index,*get(d,'[IMAGE POS]',2)[0],tuple(attrs)))
    check(duration(seq)==sum(clock(a,i)),'Unexpected frame times '+str(i))
    return seq


def terminate(seq):
    # Standalone draw objects can continue until their own last frame. ALS
    # children can keep drawing the last frame until their owner recovers.
    if not seq[-1].sheet:
        return seq
    return seq[:-1]+[replace(seq[-1],time=seq[-1].time-1),Pose(1)]


def aligned(seq,times):
    return [replace(p,time=t) for p,t in zip(seq,times,strict=True)]


class Motion(Visual):
    def __init__(self,a):
        super().__init__(a)
        self.extras={}
        self.spans={}

    def layers(self,owner,first,seq):
        check(duration(seq)==sum(clock(self.a,owner)),'Costume clock '+str(first))
        for k in range(3):
            self.draw(first+k,self.costume(seq,k))
        self.spans[owner]=first

    def extra(self,owner,als,objects):
        """World-space visual objects. The two floor layers sort behind the actor."""
        a=self.a
        t=self.intern
        check(path(a,owner)+'.als'==path(a,als),'Unrelated ALS')
        src=self.changes.get(als,a.raw(als))
        # Add all use directives before the first action.
        rows=list(TOKEN.iter_unpack(src))
        j=0
        while j<len(rows) and a.string(rows[j][1])=='[use animation]':
            j+=3
        defs=[]
        actions=[]
        for frame,child,x,y,z in objects:
            ref=posixpath.relpath(path(a,child),posixpath.dirname(path(a,owner)))
            name=t('BMdraw'+str(child),6)
            defs.extend((t('[use animation]'),t(ref,6),name))
            actions.extend((t('[create draw only object]'),num(frame),name,num(x),num(y),num(z)))
        self.changes[als]=encode(rows[:j]+defs+rows[j:]+actions)
        self.extras[als]=objects

    def advent(self):
        a=self.a
        # 404725 was the C12 wind-up. C14 put the human cast back on
        # 620634. Detach the four retired sweep layers before reusing them.
        self.bind(620602,404725,[(i,0,10001+k,False)
                               for k,i in enumerate((632665,632668,632669,632670))])
        low=[donor(GROUND+'bottom_0'+str(n)) for n in (0,1)]
        high=[donor(GROUND+'front_0'+str(n)) for n in range(4)]
        # Sparkle 0/1 end exactly as the debris 2/3 enter. Share two slots
        # without shortening the floor crack or the debris's 1140 ms decay.
        for m in (0,1):
            cut=duration(high[m])
            q=high[m+2]
            check(cut==180 and duration(q)==1140 and
                  not any(p.sheet for p in window(q,0,cut)),'GroundScratch overlap')
            low.append(high[m]+window(q,cut,duration(q)))
        for i,seq in zip(GROUND_SLOTS,low,strict=True):
            check(duration(seq)==1140,'Ground duration')
            self.draw(i,terminate(seq))
        for owner,als,hit in ((620631,404752,0),(620598,404721,7)):
            # No effect until the existing attack frame. Do not reparent the
            # floor to the player (the player may move during its fade).
            self.extra(owner,als,[(hit,i,0,-1 if j<2 else 1,0)
                                  for j,i in enumerate(GROUND_SLOTS)])
        # The last ready sprite used to stay visible through the 690 ms
        # recovery. End every blade and sweep explicitly, before the weapon
        # returns to the transformed hand.
        for i in (632684,632685,632676,632677,632670,
                  632692,632693,632694,632678,632679,632652,632667,632653,632666):
            self.draw(i,terminate(sampled(a,i)))

    def dance(self):
        # Human animation E/F follows an independent jump controller.
        # Precencia's equivalent D and E embed the arc in image positions.
        a=self.a
        take=aligned(source('animation/avatardance_d'),clock(a,620558))
        land=clock(a,620559)
        box=get(decoded(a,620558),'[DAMAGE BOX]',6)
        for j in (4,5):
            x,_,z,w,_,_=box[j]
            take[j]=replace(take[j],x=take[j].x+x+w//2,y=take[j].y-z)
        for j in (3,4):
            take[j]=replace(take[j],attrs=(('INTERPOLATION',('1',)),))
        self.layers(620558,626663,take)
        high=sum((source('animation/avatardance_'+stem) for stem in ('e01','e02','f01')),[])
        # The release, camera shake and first hit are all owned by frame 5.
        # Keep E's existing actor and target positions; lower only the poses
        # in the final 120 ms of the descent.
        body=[]
        edges=(0,1,2,5,9,13)
        boxes=get(decoded(a,620559),'[DAMAGE BOX]',6)
        for j,(lo,hi) in enumerate(zip(edges,edges[1:])):
            part=resize(high[lo:hi],land[j])
            height=boxes[j][2]
            for n,p in enumerate(part):
                depth=height if j<4 else round(height*(1-n/len(part)))
                body.append(replace(p,y=p.y-depth))
        end=source('animation/avatardance_f02')
        body+=aligned(end[:2],land[5:7])+resize(end[2:],sum(land[7:]))
        self.layers(620559,626677,body)

    def press(self):
        a=self.a
        d=clock(a,620563)
        check(len(d)==21 and d[6]==10000,'Press input gate')
        ref=source('animation/chasersexplosion')
        # Match the native 11-frame human wind-up and 21-frame release by
        # phase, not by the fraction of the entire 10-second wait time.
        poses=ref[:7]+[ref[7]]*5+[ref[8]]*3+[ref[9]]+[ref[10]]*5
        self.layers(620563,627368,aligned(poses,d))
        # The old Precencia circle floats at -293. Start at the human
        # weapon's raised tip and follow it until the smash marker.
        circle=sampled(a,627367)
        positions=[(-48,-152),(-50,-159),(-54,-161),(-55,-162),(-55,-162),(-54,-161),
                   (-55,-161),(-47,-159),(-46,-159),(-43,-158),(-40,-156),(-34,-154),
                   (-22,-147),(-10,-135),(8,-118),(20,-90)]
        power=[replace(circle[j%6],time=d[j],x=x,y=y)
               for j,(x,y) in enumerate(positions)]
        self.draw(627371,power+[Pose(sum(d[16:]))])
        self.draw(627372,terminate(sampled(a,627380)))
        self.bind(620563,404690,[(627368,0,10001,False),(627369,0,10002,True),
                                (627370,0,10003,False),(627371,0,10004,False),
                                (627372,16,10005,False)])
        # These three detached objects are invoked independently of ALS by
        # the transformed cast. Reuse the ordinary pressure burst sheets.
        for i,src in ((627375,627380),(627376,627378),(627377,627379)):
            self.draw(i,terminate(resize(sampled(a,src),sum(clock(a,i)))))

    def pierce(self):
        a=self.a
        # The four old loop layers included a Bellatrix thrust, its startup
        # flare and Exticion weapon glints. The later weapon variations are
        # human-pose tracks and must be mapped onto the spear, never skin.
        d=sum(clock(a,620596))
        for n,i in enumerate((632639,632640,632644,632645)):
            seq=donor('animation/randompiercestrikenewloopweapon_%02d'%n)
            check(duration(seq)==720 and all(p.index in (-1,105) for p in seq),
                  'Pierce weapon')
            track=self.costume(seq,1 if n%2==0 else 2)
            self.draw(i,resize(track,d))
        # Smoke and native human swing instead of the old form's enormous
        # AvatarDance arcs. Synchronise the last swing and its body to hit 2.
        d=clock(a,620595)
        mid=sum(d[:2])
        body=source('animation/randompiercestrikenewfinishbody_body')
        self.layers(620595,632632,resize(body[:3],mid)+resize(body[3:],sum(d)-mid))
        self.draw(632635,terminate(resize(sampled(a,632649),sum(d)-mid)))
        self.draw(632638,terminate(resize(sampled(a,632630),sum(d)-mid)))
        self.bind(620595,404718,[(632638,2,-1,False),(632632,0,10001,False),
                                (632633,0,10002,True),(632634,0,10003,False),
                                (632635,2,10004,False)])

    def rush(self):
        a=self.a
        start=source('animation/strengthhandstrikestart_body')
        loop=source('animation/strengthhandstrikeloop_body')
        ready=source('animation/strengthhandstrikeready_body')
        thrust=source('animation/strengthhandstrikeattack_body')
        for owner,first in ((620609,632975),(620610,632978)):
            d=clock(a,owner)
            check(d[:3]==[60,60,10000],'Unexpected charge')
            seq=[start[0],start[-1],loop[0]]
            if owner==620609:
                seq+=thrust*2
            self.layers(owner,first,aligned(seq,d))
        # Shooting offset on frame 4, then camera shake on 5.
        d=clock(a,620608)
        self.layers(620608,632981,aligned(loop*2+ready+thrust*5,d))
        # Independent attack objects already own a 450 ms clock and their
        # own front-layer link. Do not create another one on the actor.
        for i,n in ((632952,1),(632953,2)):
            seq=donor(FX+'strengthhandstrike/strengthhandstrikeattack_%02d'%n)
            check(len(seq)==6 and duration(seq)==360,'Strength effects')
            self.draw(i,seq+[Pose(90)])
        # Match the long charge and talisman glow to the human canvas.
        for dst,src in ((632954,632949),(632955,632950),(632956,632947),
                        (632957,632947),(632958,632949),(632959,632950)):
            self.draw(dst,resize(sampled(a,src),sum(clock(a,dst))))
        for i in (632965,632966):
            seq=sampled(a,i)
            pos=sampled(a,632949 if i==632965 else 632950)[0]
            self.draw(i,[replace(p,x=pos.x,y=pos.y,attrs=tuple(x for x in p.attrs
                         if x[0]!='IMAGE RATE')) for p in seq])
        # Replace detached TigerStrike sprites with a fading afterimage of
        # the actual transformed pose, preserving each effect's duration.
        for i in (632970,632974):
            base=self.costume(thrust,0)[0]
            fade=[replace(base,time=60,attrs=(GLOW,('RGBA',('255','255','255',str(v)))))
                  for v in (120,90,60,30,0)]
            self.draw(i,fade+[Pose(sum(clock(a,i))-duration(fade))])

    def spear(self):
        a=self.a
        # No passive. The ordinary push uses the same hand positions as
        # DragonSpear's 13-frame source. Stretch the casting glow and strike
        # with the body, leave the skippable hold at index 14.
        p=source('animation/dragondance_push')
        attack=[donor(PUSH+str(n)) for n in (1,2,3)]
        d=clock(a,620576)
        self.draw(628726,self.costume(aligned([p[0]]*len(d),d),0))
        for i,seq in ((628727,attack[0]),(628728,attack[1])):
            self.draw(i,resize(window(seq,0,720),sum(d)))
        self.draw(628730,sampled(a,628730))
        self.bind(620576,404703,[(628726,0,10001,False),(628727,0,10002,True),
                                (628728,0,10003,False),(628730,0,10005,False)])
        d=clock(a,620575)
        check(d[14]==10000,'Spear release gate')
        # Each attack frame maps to the corresponding exact pose on the
        # human cast. Retire the normal spear while the golden one is held.
        indices=[0,0,0,0,0,1,2,3,5,7,8,9,10,10,10,10,10,10,10,10,10]
        self.draw(628713,self.costume(aligned([p[k] for k in indices],d),0))
        points=(0,720,800,880,960,1040,1120,1200,1280,1360,1440,1760)
        for n,i in enumerate((628716,628717,628722)):
            seq=attack[n]
            track=[replace(window(seq,points[k],points[k]+1)[0],time=t)
                   for k,t in zip(indices,d)]
            # Preserve five master indices before the thrust, even if the
            # source sparkle uses a different number of casting frames.
            track[:5]=[
                replace(window(seq,j*144,j*144+1)[0],time=d[j]) for j in range(5)]
            if n==2:
                track[12:]=[Pose(sum(d[12:]))]
            else:
                vanish=sampled(a,i)
                collapse=[p for p in vanish if 'disappear_' in p.sheet.lower()]
                check(collapse,'Missing spear dissolve')
                # Retain the human grip offset during disappearance.
                end=track[14]
                fade=resize(collapse,sum(d[15:]))
                track[15:]=[replace(q,x=end.x,y=end.y) for q in fade]
            self.draw(i,terminate(track))
        self.bind(620575,404702,[(628713,0,10001,False),(628716,0,10004,True),
                                (628717,0,10005,False),(628721,1,10009,False),
                                (628722,0,10010,False)])
        self.extra(620575,404702,[(9,i,0,1,0) for i in (628719,628720)])

    def dragon_dance(self):
        a=self.a
        # 303 modifies 69. Sample the actual matching human attack with its
        # own weapon, rather than laying the old transformed blade on top of
        # the separate DragonDance_0x poses. Both branches share the start
        # and recovery. Between them the talisman has its own extra swing.
        def section(src,owner,als,anchors,body,slots,objects):
            old=clock(a,src)
            new=clock(a,owner)
            cut=[(sum(old[:x]),sum(new[:y])) for x,y in anchors]
            check(cut[-1][1]==sum(new),'Dragon phase')
            master=self.costume(retime(sampled(a,src),cut),0)
            self.draw(body,master)
            refs=[(body,0,10000,True)]
            for target,layer,offset,depth in slots:
                tail=sampled(a,layer)
                pos=sum(old[:offset])
                track=retime([Pose(pos)]+tail if pos else tail,cut)
                if any(p.sheet for p in track):
                    self.draw(target,track)
                    if '[SKILL AUTO SCALE LAYER]' in decoded(a,layer):
                        payload=self.changes[target]
                        header=TOKEN.size*4
                        self.changes[target]=(payload[:header]+
                            encode([self.intern('[SKILL AUTO SCALE LAYER]')])+payload[header:])
                    refs.append((target,0,depth,False))
            self.bind(owner,als,sorted(refs,key=lambda x:x[2]))
            if objects:
                self.extra(owner,als,objects)
            return master
        section(620277,620574,404701,[(0,0),(2,5)],628708,[
            (628709,628632,0,-4),(628710,628634,0,-3),(628711,628636,0,-2),
            (628712,628638,0,-1)],[])
        for talisman in (False,True):
            if talisman:
                mid=620573
                pairs=[(2,0),(3,1),(8,5),(10,8),(12,11),(14,13),(17,19),(19,23)]
                body=628736
                data=[(628733,628767,0,-4),(628734,628768,0,-3),(628735,628770,0,-1),
                      (628737,628771,3,10001),(628738,628773,3,10003),
                      (628739,628774,3,10004),(628740,628775,2,10005),
                      (628741,628776,0,10006),(628744,628777,2,10007),
                      (628745,628778,3,10008),(628746,628779,8,10009),
                      (628747,628780,10,10010),(628748,628781,12,10011),
                      (628749,628783,0,10012),(628754,628784,12,10013),
                      (628755,628782,0,10014)]
                dust=(628742,628743,628750,628751,628752,628753)
            else:
                mid=620572
                pairs=[(2,0),(3,1),(8,5),(10,8),(11,11),(15,16),(17,20)]
                body=628689
                data=[(628685,628632,0,-4),(628686,628634,0,-3),(628687,628638,0,-1),
                      (628690,628640,3,10001),(628691,628644,3,10003),
                      (628692,628646,3,10004),(628693,628648,2,10005),
                      (628694,628650,0,10006),(628697,628652,2,10007),
                      (628698,628654,3,10008),(628699,628656,8,10009),
                      (628700,628658,10,10010),(628701,628660,12,10011)]
                dust=(628695,628696,628704,628705,628706,628707)
            spots=(2,1,8,8,15,15)
            section(620278 if talisman else 620277,mid,404700 if talisman else 404699,
                    pairs,body,data,[(f,i,0,-1,0) for i,f in zip(dust,spots)])
        section(620277,620571,404698,[(17,0),(18,2),(19,4),(20,10)],628672,[
            (628673,628640,3,10001),(628674,628642,17,10002),(628675,628648,2,10005),
            (628676,628660,12,10011),(628677,628662,17,10012)],
            [(2,628670,0,-1,0),(2,628668,0,1,-1000),(2,628669,0,1,-1000),
             (2,628680,0,1,-1),(2,628681,0,1,-1)])

        # Standalone costume previews have their own ALS. Do not combine
        # the old echo pose with the corrected blade during those previews.
        for owner,als,live,body in ((628667,405820,404698,628672),
                                    (628682,405821,404699,628689),
                                    (628725,405822,404703,628726)):
            seq=self.tracks[body]
            tail=sum(clock(a,owner))-duration(seq)
            check(tail>=0,'Short preview')
            self.draw(owner,seq+([Pose(tail)] if tail else []))
            self.bind(owner,als,[item for item in self.bindings[live][1] if item[0]!=body])

    def run(self):
        for part in (self.advent,self.dance,self.press,self.pierce,self.rush,
                     self.spear,self.dragon_dance):
            part()
        check(not set(self.changes).intersection(MASTERS),'Combat changed')
        return {path(self.a,i):data for i,data in self.changes.items()}


def build(a,lab,late):
    check((Path(late)/'character/mage').resolve()==MAGE.resolve(),'Different reference set')
    return Motion(a).run()
