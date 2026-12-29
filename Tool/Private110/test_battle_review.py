"""Validate the independent Serve100 readback, also exercising failure cases."""
import csv
import re
from battle_review import OUT, STEPS, ROCK, GLOW, FINAL, LOCK, BEFORE, data, check


def validate(getfile):
    # Extract exact offsets from rendered ANI, not the builder event manifest.
    t=0
    offsets=[]
    for i,edge in zip(STEPS,[1900,3400,4800,6600],strict=True):
        text=getfile(i)
        pieces=re.split(r'\[FRAME\d{3}\]',text)
        check(int(re.search(r'\[FRAME MAX\]\s+(\d+)',pieces[0])[1])==len(pieces)-1,'frame count')
        for frame in pieces[1:]:
            check(re.findall(r'\[DAMAGE TYPE\]\s+`([^`]+)`',frame)==['UNBREAKABLE'],'frame mode')
            for key,x in re.findall(r'\[OFFSET\]\s+`([^`]+)`\s+(-?\d+)',frame):
                offsets.append((t,key,int(x)))
            if '[SKILL CUTSCENE]' in frame:
                offsets.append((t,'cutin',1))
            t+=int(re.search(r'\[DELAY\]\s+(\d+)',frame)[1])
        check(t==edge,'phase drift')
    check([t for t,k,x in offsets if k.startswith('createAttackDummy')]==
          [100,550,950,1450,1900,2750,3600,5150], 'damage schedule')
    check([(t,k,x) for t,k,x in offsets if k in (LOCK,FINAL,'cutin')]==
          [(3000,LOCK,1),(3240,'cutin',1),(5150,FINAL,87),(6550,LOCK,0)],'cinema cues')
    for i in ROCK|{631406}:
        slots=re.findall(r'\[IMAGE EX\]\s+(-?\d+)',getfile(i))
        check(slots and set(slots)=={'-1'},'old image still visible')
    for i,y in zip(GLOW,[-407,-273,-251],strict=True):
        check(re.findall(r'\[IMAGE POS\]\s+-?\d+\s+(-?\d+)',getfile(i))==[str(y)]*15,'aura anchor')
    for i in (629247,629273,629275,629285):
        check(re.search(r'\[IMAGE RATE\]\s+-[0-9]',getfile(i)),'attack direction')
    text=getfile(3551032)
    check('37级' not in text and '精通1级' in text and '命中增益' in text and
          re.search(r'\[growtype maximum level\]\s+0 0 0 1 0 0',text),'Chaser legacy text or mastery')
    check('连续施放上限' in getfile(3551222) and '[skill attack data]' in getfile(3049525),'capacity')
    check(re.search(r'\[attack enemy\]\s+0',getfile(2925703)) and
          '伤痕爆炸' not in getfile(3550998),'406 explosion')


def test():
    check(__debug__,'run without optimization')
    manifest=data(OUT/'pvf/records.json')
    check(manifest['old']==BEFORE and len(manifest['changes'])==140,'review baseline')
    content={i:(OUT/'read'/f'{i}.txt').read_text(encoding='utf8') for i,*_ in manifest['changes']}
    validate(content.__getitem__)
    cases=[(620333,FINAL,'lost'),(620333,'UNBREAKABLE','NORMAL'),(620331,'SKILL CUTSCENE','lost'),
           (631406,'-1 0','0 5'),(629249,'-1 0','0 1'),(626386,'-251','-299'),
           (3551032,'精通1级','精通60级'),(3551222,'连续施放上限','旧说明'),
           (2925703,'attack enemy','old')]
    for i,needle,value in cases:
        corrupted=content.copy()
        corrupted[i]=content[i].replace(needle,value,1)
        check(corrupted[i]!=content[i],'invalid fixture '+str(i))
        try:
            validate(corrupted.__getitem__)
        except ValueError:
            continue
        raise AssertionError('Accepted damaged '+str(i))
    with (OUT/'pvf/技能数值核查.csv').open(encoding='utf-8-sig',newline='') as f:
        rows=list(csv.reader(f))[1:]
    check(len(set(r[0] for r in rows))==84 and all(r[-1] for r in rows),'incomplete audit')
    print('PASS:',manifest['pvf'],'Serve100 readback, 84 skill references,',len(cases),'negative cases')


if __name__=='__main__':
    test()
