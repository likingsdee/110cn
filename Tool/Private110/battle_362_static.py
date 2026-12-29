"""Confirmed dungeon static layouts. Never copy a relocated or shared table by position."""
from pathlib import Path
import csv
import re
import struct
import subprocess
import tempfile

from battle_362_chaser import old, references, decode, encode, tokens, SOURCE, check, STATIC, LEVEL
from battle_362_clone import SCRATCH, ASM as CLONE

# For same-slot skills, the donor's suffix may be longer. The old 66 and
# 69 controllers already operate with a zero delay in their alternate table.
BASE = {
    13: [100,110],
    60: [700,100,0,150],
    66: [100,0,250,15,15,0,100,100],
    68: [800,-500,400,300,0,100,40,1,0,1000,800,100,0,100,30,130],
    69: [7,1,150,0,100,100,100,0,120,180],
    117:[0,110,100,0],
    127:[480,7,100],
    303:[200,0,0,0,0,0,250,-1200,800,-1800,100,-20,120000,5,90,2000,-35,40,300,500,1,100,0],
    305:[100,100]
}
TOUCH = {13:(),60:(),66:(0,6),68:(0,1,3,5),69:(2,),117:(),127:(0,),303:(),305:(1,)}
SIZE = {13:3,60:5,66:8,68:31,69:10,117:5,127:4,303:27,305:3}
SITE, END, PAGE = 0x4f71df7, 0x4f71e1a, 0xde24800
BEFORE = bytes.fromhex('4c8bc7ba01000000498bcee879e2aaffbb010000003bc30f4fd8418bc799f7fb0fb7d0')


def changes(a):
    result={}
    docs=references()
    idx=old.indexes(a)
    for skill,before in BASE.items():
        rid=idx[skill]
        after=docs[skill][2][STATIC]
        body=tokens(a,rid)
        view=decode(a,body)
        p=view.index('[static data]')+1
        q=view.index('[/static data]',p)
        check(body[p:q]==[(0,n) for n in before] and len(after)==SIZE[skill] and
              tuple(j for j,(x,y) in enumerate(zip(before,after)) if x!=y)==TOUCH[skill],
              '362 static layout '+str(skill))
        if skill in (66,69):
            j=view.index('[static data]',view.index('[pvp]'))+1
            check(view[j+TOUCH[skill][-1]]==after[TOUCH[skill][-1]]==0, 'alternate zero delay')
        if skill==60:
            j=view.index('[required level]')+1
            live=old.native(a,rid)
            check(j<p and body[j]==(0,1) and live['purchase cost']==[0] and
                  live['growtype maximum level']==docs[60][2]['growtype maximum level']==[0,0,0,1,0,0]
                  and docs[60][2]['required level']==[10] and after[-1]==1,'60 passive')
            body[j]=(0,10)
        result[rid]=encode(body[:p]+[(0,n) for n in after]+body[q:])
    return result


def labels(a):
    return {}


def verify(a,b,folder):
    docs=references()
    idx=old.indexes(b)
    expected=changes(a)
    check(old.native(b,idx[60])==docs[60][2],'60 passive fields')
    for i in BASE:
        check(b.raw(idx[i])==expected[idx[i]] and old.native(b,idx[i])[STATIC]==docs[i][2][STATIC]
              and old.native(a,idx[i])[LEVEL]==old.native(b,idx[i])[LEVEL], '362 static field '+str(i))
    name=docs[127][1]
    data=(SOURCE/(name+'.txt')).read_text(encoding='utf-8-sig')
    rates=[(int(r[0]),int(r[2])) for r in (line.split() for line in
           re.findall(r'\[tool AttackRate Level Data\]\s+(.+)',data))]
    check(rates==[(0,1),(2,13),(3,1)], '362 TimerBomb damage tool')
    tick=docs[127][2][STATIC][0]
    ranks=old.matrix(old.native(b,idx[127])[LEVEL])
    check(len(ranks)==70 and tick==300 and ranks==old.matrix(docs[127][2][LEVEL]),
          '127 coefficient table')
    rows=[]
    for rank,(hit,duration,pulse,finish) in enumerate(ranks,1):
        check(duration==4000 and duration//tick==rates[1][1], '127 interval')
        rows.append([rank,hit,duration,tick,duration//tick,pulse,finish,hit+13*pulse+finish])
    with (folder/'炫纹爆弹段数.csv').open('w',encoding='utf-8-sig',newline='') as f:
        csv.writer(f).writerows([['等级','首击','持续毫秒','间隔毫秒','配置次数','单次','末击','配置总系数'],*rows])
    print('PASS static',list(BASE),'127: 70 ranks at 300 ms x 13')


def patches():
    SCRATCH.mkdir(parents=True,exist_ok=True)
    with tempfile.TemporaryDirectory(dir=SCRATCH) as folder:
        file=Path(folder)/'interval.bin'
        subprocess.run(['nasm','-Werror','-f','bin','-o',file,CLONE.with_name('battle_362_bomb.asm')],check=True)
        code=file.read_bytes()
    check(0<len(code)<0x800 and len(BEFORE)==END-SITE,'127 span')
    jump=struct.pack('<Bi',0xe9,PAGE-SITE-5).ljust(len(BEFORE),b'\x90')
    return [(SITE,BEFORE,jump),(PAGE,bytes(len(code)),code)]


def exe_changes(image):
    data=patches()
    for pos,prior,_ in data:
        check(image[pos:pos+len(prior)]==prior,'127 original '+hex(pos))
    return data
