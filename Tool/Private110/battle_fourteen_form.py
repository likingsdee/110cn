"""C14: sample human actor tracks onto independent visual layers only."""
import posixpath
import re

from battle_eleven import (POSES, path, frames, get, decoded, tokens, check, encode,
                           num, EXT, BODY, NORMAL, DODGE)
from battle_ten import HUMAN_START, HUMAN_END, MOTIONS
from battle_twelve_dragon import MAGE, Dragon, PLAIN, SOLID
from battle_fourteen_pack import SHEETS

# Plain numbers are existing 110 human actors. Strings are the later PVF's
# ordinary skin animation exports. Composites model a multi-stage skill.
ACTIONS = {
    547:'battlemageattack1', 548:'battlemageattack2', 549:'battlemageattack3',
    551:'avatarfinishadd_body', 554:'avatardance_a', 555:'avatardance_b',
    556:'avatardance_c', 557:'avatardance_chaserpush', 558:'avatardance_d',
    559:'avatardance_e01 avatardance_e02 avatardance_f01 avatardance_f02',
    560:95, 561:'chaserclusterbodystart_09',562:'chaserclusterbodyend_06',
    563:'chasersexplosion',564:247,565:248,566:'dash',567:250,
    568:'doubleswing1',569:'doubleswing2',570:267,
    571:'dragondance_05',572:'dragondance_02 dragondance_03 dragondance_04',
    573:'dragondance_02 dragondance_03 dragondance_04',574:'dragondance_01',
    575:'dragonspear',576:'dragonspear',581:355,582:361,583:'goddnessofwar_body',
    584:366,585:366,586:366,587:394,588:396,589:'move',
    590:525,591:527,592:'pokethrowsmashfront',593:530,594:533,
    595:'randompiercestrikenewfinishbody_body',596:'randompiercestrikenewloopbody_body',
    597:'randompiercestrikenewready_body',600:636,601:636,603:644,604:672,605:'stay',
    606:'strengthhandstrikeend_body',607:'strengthhandstrikeend_body',
    608:'strengthhandstrikeready_body strengthhandstrikeattack_body',
    609:'strengthhandstrikestart_body strengthhandstrikeloop_body',
    610:'strengthhandstrikestart_body strengthhandstrikeloop_body',
    611:698,612:685,613:685,614:716,615:718,616:698,
    617:'timerbomb_body',618:'twinklesmashpush twinklesmashattack',619:726,
}
# Preserve phase boundaries for the charge, thrust, and guard.
SLICES={576:(0,4),575:(4,None),584:(7,None),585:(5,7),586:(0,5),611:(0,3),614:(0,1)}
OLD = [(EXT+x+'.img').lower() for x in (BODY,NORMAL,DODGE)]


def exported(stem):
    src = (MAGE/'animation'/(stem+'.ani.txt')).read_text(encoding='utf8')
    check('mg_body' in src.lower(), 'Not a human base '+stem)
    result=[]
    for block in re.split(r'\[FRAME\d+\]',src)[1:]:
        fields=dict(re.findall(r'(?m)^\[([A-Z ]+)\]\s*\n[ \t]+([^\n]+)',block))
        slot,pose = map(int,fields['IMAGE EX'].split())
        x,y=map(int,fields['IMAGE POS'].split())
        check(slot in (0,-1) and 0<=pose<174 and 'FLIP TYPE' not in fields,stem)
        result.append((pose if slot>=0 else -1,x,y,
                       tuple(map(float,fields.get('IMAGE RATE','').split())),
                       float(fields.get('IMAGE ROTATE',0)),int(fields['DELAY'])))
    check(result and len(result)==int(re.search(r'\[FRAME MAX\]\s+(\d+)',src)[1]),stem)
    return result


def native(a,i):
    import struct
    head,rows=frames(a,i)
    check(any(k==6 and 'mg_body' in a.string(v).lower() for k,v in head), 'Bad source '+str(i))
    result=[]
    for row in rows:
        d=[a.string(v) if k in (3,6) else v for k,v in row]
        def attr(key):
            if key not in d:
                return ()
            ix=d.index(key)+1
            return tuple(struct.unpack('<f',struct.pack('<i',n))[0]
                         for n in d[ix:ix+(2 if key=='[IMAGE RATE]' else 1)])
        slot,pose=get(d,'[IMAGE EX]',2)[0]
        x,y=get(d,'[IMAGE POS]',2)[0]
        check(slot in (0,-1) and 0<=pose<174, 'Pose '+str(i))
        result.append((pose if slot>=0 else -1,x,y,attr('[IMAGE RATE]'),
                       (attr('[IMAGE ROTATE]') or (0,))[0],get(d,'[DELAY]',1)[0][0]))
    return result


def fit(samples,clock,cycle=False):
    """Keep each source pose. Synchronize to the C13 parent, including holds."""
    if cycle and len(samples)!=len(clock):
        # One source cycle per actor cycle. No truncation of 10-step walks.
        times=[round(i*sum(clock)/len(samples)) for i in range(len(samples)+1)]
        ds=[y-x for x,y in zip(times,times[1:])]
    elif len(samples)==len(clock):
        ds=clock
    else:
        # Interpolate *times*, never artwork. Lock the first and final poses.
        ends=[0]
        for delay in clock:
            ends.append(ends[-1]+delay)
        times=[]
        for i in range(len(samples)):
            k,j=divmod(i*len(clock),len(samples))
            times.append(ends[k]+round(clock[k]*j/len(samples)))
        ds=[b-a for a,b in zip(times,times[1:]+ends[-1:])]
    check(sum(ds)==sum(clock) and min(ds)>=0, 'Clock drift')
    return [(*s[:-1],v) for s,v in zip(samples,ds) if v>0]


def clock(a,i):
    return [n for n, in get(decoded(a,i),'[DELAY]',1)]


def visual(dr,sheet,samples,glow=False,loop=False):
    data=dr.track(sheet, [(*s[:-1],glow and s[0]>=0,s[-1]) for s in samples])
    return encode([dr.tags['[LOOP]'],num(1)])+data if loop else data


def figure(a, record):
    short=record-620000
    source=ACTIONS[short]
    seq=(native(a,620000+source) if isinstance(source,int) else
         sum((exported(z) for z in source.split()),[]))
    seq=seq[slice(*SLICES.get(short,(0,None)))]
    loop=bool(get(decoded(a,record),'[LOOP]',1))
    delays=clock(a,record)
    samples=fit(seq,delays,short in (589,605,566,603))
    if short in (609,610):
        samples=fit(seq[:-1],delays[:2])+[(*seq[-1][:-1],delays[2])]
        if len(delays)>3:
            samples+=fit(exported('strengthhandstrikeready_body'),delays[3:])
    return samples,loop


def render(a,dr,out):
    names={path(a,i):i for lo,hi in ((404675,404753),(620000,633838)) for i in range(lo,hi)}
    check({620000+i for i in ACTIONS}==set(POSES)-{620550,620598,620599,620602},'Roster')
    report={}
    for key in sorted(ACTIONS):
        record=620000+key
        owner=path(a,record)
        timeline,loop=figure(a,record)
        als=names[owner+'.als']
        links=decoded(a,als)
        roster=[]
        for ref,alias in get(links,'[use animation]',2):
            filename=posixpath.normpath(posixpath.join(posixpath.dirname(owner),ref.lower().replace('\\','/')))
            idx=names[filename]
            sheets=get(decoded(a,idx),'[IMAGE PATH]',1)
            if not sheets or sheets[0][0].lower() not in OLD:
                continue
            at=links.index(alias,links.index(alias)+1)
            which=OLD.index(sheets[0][0].lower())
            start,depth=links[at-2:at]
            roster.append((idx,which,start,depth))
        check(sum(k==0 for _,k,_,_ in roster)==1, 'Body coverage '+owner)
        shown=set()
        # One weapon and glint only. C12 split weapons include duplicate echoes.
        for child,k,start,depth in sorted(roster,key=lambda v:(v[2],-v[3])):
            check(not set(decoded(a,child)).intersection(
                ('[ATTACK BOX]','[DAMAGE BOX]','[OFFSET]','[SET FLAG]','[PLAY SOUND]')),
                'Not a private visual '+str(child))
            if k in shown:
                out[child]=visual(dr,SHEETS[k],[(-1,0,0,(),0,1)])
                continue
            check(start==0,'Unexpected visual start '+str(child))
            shown.add(k)
            data=visual(dr,SHEETS[k],timeline,k==2,loop)
            check(child not in out or out[child]==data,'Conflicting shared layer '+str(child))
            out[child]=data
        check(shown==({0,1} if key in (590,591) else {0,1,2}), 'Missing weapon '+owner)
        report[record]=dict(source=ACTIONS[key],name=owner,clock=sum(clock(a,record)),
                            poses=[s[0] for s in timeline],layers=roster)
    return report

def equipment(a,dr,out):
    # Return the human casting slot to its registered ordinary actor. Its
    # old clothing tracks are 12 and 5 frames vs 11 and 8 on the new attack.
    check(a.raw(620602)==a.raw(HUMAN_START), 'Unexpected wind-up')
    t=tokens(a,MOTIONS)
    check(a.string(t[115][1]).lower().endswith('/randompiercestrikeexloopc_body.ani'),
          'Not C13 human 112')
    t[115]=dr.text('Animation/RandomPierceStrikeFinishEx.ani')
    out[MOTIONS]=encode(t)
    counts=[]
    for master in (HUMAN_START,HUMAN_END):
        name=posixpath.basename(path(a,master))
        poses=native(a,master)
        avatar=weapon=0
        for i in range(1494200,1507300):
            f=path(a,i)
            if not f.endswith('/'+name):
                continue
            if '/avatar/' in f:
                sheet,=get(decoded(a,i),'[IMAGE PATH]',1)
                check('/avatar/' in sheet[0].lower(), 'Bad gear '+str(i))
                out[i]=visual(dr,sheet[0],poses)
                avatar+=1
            elif '/weapon/' in f:
                # Actual spear/staff model and its c1/d1 channels. Keep the
                # blade on the same hand transform as in the verified C13.
                layer=f.split('/')[-2]
                if master==HUMAN_START:
                    if layer.endswith('c1'):
                        out[i]=a.raw(632668)
                    elif layer.endswith('d1'):
                        out[i]=a.raw(632669)
                    else:
                        out[i]=a.raw(632665)
                else:
                    # The actor ALS already supplies the entire strike blade.
                    # Don't put the equipped weapon on top of it.
                    out[i]=visual(dr,SHEETS[1],[(-1,0,0,(),0,x[-1]) for x in poses])
                weapon+=1
            else:
                raise ValueError(f)
        check((avatar,weapon)==(64,16), 'Equipment coverage '+str((avatar,weapon)))
        counts.append([master,avatar,weapon,len(poses)])
    return counts


def advent(a,dr,out):
    # Do not change frame-index callbacks. Hit starts 350ms into the second
    # parent. Fit 6+5 human wind-up poses onto those two existing clocks.
    from battle_twelve_dragon import donor
    ready=native(a,HUMAN_START)
    slash=native(a,HUMAN_END)
    check(clock(a,620599)==[100,100,200] and clock(a,620598)==[50]*7+[90]*3+[60]*7,
          'Transformed 112 clock changed')
    pre=[67,66,67,67,66,67]
    swing=[70]*5
    end=slash+[(*slash[-1][:-1],210)]
    a1=[(*x[:-1],d) for x,d in zip(ready[:6],pre)]
    a2=[(*x[:-1],d) for x,d in zip(ready[6:],swing)]+end
    out[632683]=visual(dr,SHEETS[0],a1)
    out[632671]=visual(dr,SHEETS[0],a2)
    first=[(632683,0,10000,SOLID)]
    second=[(632671,0,10000,SOLID)]
    # Keep all retired lightning resources silent. Reuse only the form's
    # EX-only art slots and its retired loop C, which lost its bindings in C12.
    for key,left,right,depth,offset in (
            ('02',632684,632692,10001,0), ('03',632685,632693,10002,0),
            ('04',632676,632694,10003,0), ('09',632677,632678,10008,3),
            ('11',None,632679,10010,3)):
        sheet,source=donor('ready_'+key)
        def clip(idx,start,times,links):
            seq=[]
            for j,d in enumerate(times,start):
                if 0<=j-offset<len(source):
                    seq.append((*source[j-offset][:-1],d))
                else:
                    seq.append((-1,0,0,(),0,False,d))
            out[idx]=dr.track(sheet,seq)
            links.append((idx,0,depth,PLAIN))
        if left:
            clip(left,0,pre,first)
        clip(right,6,swing,second)
    first.append((632670,0,10004,PLAIN))
    # The existing human impact and wave tracks, starting at the actual hit.
    for depth,idx in enumerate((632652,632667,632653,632666),10011):
        second.append((idx,7,depth,PLAIN))
    for n,idx in enumerate((632672,632673),1):
        # Actor frame 14 starts 510ms after the hit; the slash has finished.
        out[idx]=visual(dr,SHEETS[n],[(*slash[-1][:-1],180)],glow=n==2)
        second.append((idx,14,10015+n,PLAIN))
    out[404722]=dr.bind(first)
    out[404721]=dr.bind(second)
    return [sum(s[-1] for s in a1),sum(s[-1]for s in a2),sum(swing)]


def changes(a):
    dr=Dragon(a)
    result={}
    roster=render(a,dr,result)
    gear=equipment(a,dr,result)
    strike=advent(a,dr,result)
    check(strike==[400,1040,350],'112 times')
    check(not set(result).intersection(POSES) and not set(result).intersection(
          (620620,404743,620631,620634,404752,632652,632653,632666,632667)), 'Actor changes')
    return result,dict(roster=roster,equipment=gear,advent=strike)
