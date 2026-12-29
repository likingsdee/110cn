"""Independent verifier for the Serve100 text readbacks. No binary writer imports."""
from pathlib import Path
import csv
import json
import re

LAB=Path(__file__).resolve().parents[3]/'Lab'
BEFORE=LAB/'BattleMage-Frames'
AFTER=LAB/'BattleMage-Timing'
SOURCE=LAB/'BattleMage-UTPro34/text/character/mage'


def require(test,reason):
    if not test:
        raise ValueError(reason)


def read(p):
    return p.read_text(encoding='utf-8-sig')


def track(s):
    if isinstance(s,int):
        s=read(AFTER/'read'/f'{s}.txt')
    sheets=re.findall(r'\x60([^\x60\n]+\.img)\x60',s,re.I)
    t=0
    parts=re.split(r'\[FRAME\d+\]',s)[1:]
    require(len(parts)==int(re.search(r'\[FRAME MAX\]\s+(\d+)',s)[1]),'frame count')
    for i,part in enumerate(parts):
        delay=re.search(r'\[DELAY\]\s+(\d+)',part)
        ms=int(delay[1]) if delay else 0
        image=re.search(r'\[IMAGE EX\]\s+(-?\d+)\s+(-?\d+)',part)
        slot,index=map(int,image.groups()) if image else (-1,-1)
        yield i,t,ms,(Path(sheets[slot]).stem.lower(),index) if slot>=0 else ('',-1),part
        t+=ms


def sequence(s):
    return [(t,ms,image) for _,t,ms,image,_ in track(s) if ms]


def clock(s):
    return sum(row[1] for row in sequence(s))


def trace(root):
    time=0
    cues=[]
    for i in range(620330,620334):
        raw=read(root/'read'/f'{i}.txt')
        for j,start,ms,img,p in track(raw):
            for key,value in re.findall(r'\[(OFFSET|SKILL CUTSCENE|PLAY SOUND|ATTACK BOX|DAMAGE BOX|SET FLAG)\]\s*([^\n]+)',p):
                cues.append([i,j,time+start,key,value.strip()])
        time+=clock(raw)
    require(time==6200,'action duration')
    return cues


def compare():
    rows=json.loads(read(BEFORE/'verify.json'))['changes']
    manifest=json.loads(read(AFTER/'pvf/records.json'))
    writes={i for i,*_ in manifest['changes']}
    diff={i for i,_ in rows if read(BEFORE/'read'/f'{i}.txt')!=read(AFTER/'read'/f'{i}.txt')}
    require(len(rows)==447 and diff<=writes and writes<=set(dict(rows)),'record scope')
    require(all(p.endswith(('.ani','.ani.als')) for _,p,*_ in manifest['changes']),'asset scope')
    for job,level in ((112,70),(406,85),(398,100)):
        require(f'Job 3 id {job} active True requiredLevel {level}' in read(AFTER/'reader.log'),'skill level')
    old=trace(BEFORE)
    now=trace(AFTER)
    def nonvisual(events):
        return [e for e in events if e[3]!='SKILL CUTSCENE']
    require(nonvisual(old)==nonvisual(now),'game event changed')
    require([e[2] for e in now if e[3]=='SKILL CUTSCENE']==[3240],'cut-in trigger')
    require([e[2] for e in old if e[3]=='SKILL CUTSCENE']==[3600],'baseline trigger')
    require(1526022 not in diff and [q[1] for q in sequence(1526022)]==[50]*28,'portrait sequence')
    allowed={620331,620332}
    for i in diff-allowed:
        s=read(AFTER/'read'/f'{i}.txt')
        require(not re.search(r'\[(ATTACK BOX|DAMAGE BOX|SET FLAG|OFFSET|PLAY SOUND|SKILL CUTSCENE)\]',s),
                'unexpected events '+str(i))
    folder=SOURCE/'effect/animation/dragonspearadvent'
    for k,i in enumerate((632653,632666)):
        donor=read(folder/f'dragonspearadventattackfrontc_{k:02}.ani.txt')
        require(sequence(donor)==sequence(i),'blade images and times')
    for key,index in [(404752,0),(404721,7)]:
        s=read(AFTER/'read'/f'{key}.txt')
        draws=re.findall(r'\[create draw only object\]\s+(\d+)\s+\x60([^\x60]+)\x60\s+(-?\d+)',s)
        require(len(draws)==30 and all(int(i)==index for i,_,_ in draws),'impact gate')
        require(sum(x=='176' for _,_,x in draws)==28,'ground anchor')
        require({name for _,name,x in draws if x=='0'}=={'DA632653','DA632666'},'free blade')
    folder=LAB/'BattleMage-Stage/motion/second'
    for j,i in [(18,626571),(19,626572),(20,626573),(21,626574),(22,626575)]:
        require(sequence(i)==sequence(read(folder/f'avatarfinishneweffectfront_{j:02}.ani.txt')),'sweep track')
    require([clock(i) for i in range(620330,620334)]==[1900,1500,1400,1400],'actions')
    proof=json.loads(read(AFTER/'pvf/proof.json'))
    times=(0,1900,3400,4800,6600)
    switches={}
    export=[]
    for phase,group,n,i,offset in proof['scenes']:
        start=times[phase]
        require(clock(i)==times[phase+1]-start,'scene duration')
        for j,t,ms,(sheet,img),_ in track(i):
            export.append((phase+1,group,n,i,j,t+start,ms,sheet,img))
            if sheet:
                switches.setdefault((group,n,sheet),start+t)
    for group,n,sheet,ms in [('front',55,'new04ok',4740),('background',1,'new06',4740),
                             ('front',57,'new04ok',5520),('background',1,'sin4',5820)]:
        require(switches[group,n,sheet]==ms,'screen start '+sheet)
    # Full, unscaled donor sequence for the decisive portrait and background.
    # Split cells at segment edges are compared every millisecond.
    for group,n,delay in [('front',55,4380),('background',1,120)]:
        p=SOURCE/'effect/animation/exticionnew'/f'exticionnew{group}_{n:02}.ani.txt'
        target={t+delay+u:s for t,d,s in sequence(read(p)) for u in range(d)}
        screen={t+u:(sheet,img) for _,g,k,_,_,t,d,sheet,img in export if (g,k)==(group,n)
                for u in range(d)}
        for t in range(4740,6600):
            require(screen.get(t,('',-1))==target.get(t,('',-1)),'pixel sequence '+str(t))
    for filename,header,items in [
        ('screen.csv',['阶段','分组','原层','现记录','本层帧','视觉毫秒','延迟','图片','图片索引'],export),
        ('events.csv',['动作记录','本段帧','动作毫秒','事件','参数'],now)]:
        with (AFTER/filename).open('w',encoding='utf-8-sig',newline='') as fp:
            w=csv.writer(fp)
            w.writerow(header)
            w.writerows(items)
    print('Readbacks:',len(rows),'records;',len(writes),'writes;',len(diff),'text changes.')
    print('112 blade 840/780 ms, 406 arc 720 ms, 398 cut 3240..4640, bust 4740, burst 5820.')
    print('398 actions 6200 ms, visual tracks 6600 ms,',len(export),'screen rows.')
    print('PASS: 112/406/398 readback and timeline checks.')


if __name__=='__main__':
    compare()
