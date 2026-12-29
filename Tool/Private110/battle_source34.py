"""Read-only 34.3.5.6 evidence bundle and independent 110 camera import.

The owner of a callback is not inferred from its name. This deliberately
does not distribute an installer or edit a live archive.
"""
import csv
import hashlib
import json
import posixpath
import re
import sys

from battle_review import LAB, BASE, BEFORE, load, read, events
from battle_ten import tokens, encode, check, digest

ROOT = LAB/'BattleMage-Source34'
SOURCE = '8fce332a3f0f8145210021550dc3b2c3dc02fb3722ba0544e9137521aafb62a8'
LATE = '5ae96e634090be91da3cbc6b3d88f66c6c121bb502620a0d69ce50271e7da23b'
CHR = 'character/mage/magecustomdata.chr'
CAM = ('character/cameradata/exticion(wide).cam', 'character/cameradata/exticion.cam')
MAIN = 'character/mage/animation/exticionnewbody_body.ani'
PARTY = MAIN.replace('newbody', 'newpartybody')
CINE = 'character/mage/effect/animation/exticionnew/exticionnew'
OBJECT = 'passiveobject/character/mage/'
FRAME = re.compile(r'(?m)^\[FRAME(\d+)\]\s*')
CLOCK = re.compile(r'\[DELAY\]\s+(-?\d+)')


def read_source():
    rows={}
    for part in sorted(ROOT.glob('part*.json')):
        for rec in json.loads(part.read_text(encoding='utf8')):
            key=rec['path']
            check(not rec.get('truncated') and rec.get('text') and key == key.lower()
                  and rows.get(key,rec['text'])==rec['text'] and not key.startswith('/') and ':' not in key
                  and '\\' not in key and '..' not in key.split('/'), 'incomplete or unsafe '+key)
            rows[key]=rec['text']
    check(len(rows)==1121 and digest(b''.join((k+'\0'+rows[k]+'\0').encode('utf8')
          for k in sorted(rows)))==SOURCE,'unrecognized UTPro export')
    with (LAB/'BattleMage-Sync/late/Script.pvf').open('rb') as stream:
        check(hashlib.file_digest(stream,'sha256').hexdigest()==LATE,'wrong 34.3.5.6 input')
    return rows


def csv_file(dest,name,head,rows):
    with (dest/(name+'.csv')).open('w',encoding='utf-8-sig',newline='') as f:
        csv.writer(f).writerows([head,*rows])


def section(s,tag):
    return s.split('['+tag+']',1)[1].split('[/'+tag+']',1)[0]


def timeline(text):
    parts=FRAME.split(text)
    check(int(re.search(r'\[FRAME MAX\]\s+(\d+)',parts[0])[1])==len(parts)//2,'frame count')
    t=0
    for j,(frame,block) in enumerate(zip(parts[1::2],parts[2::2],strict=True)):
        check(int(frame)==j,'non-sequential frames')
        time=CLOCK.search(block)
        dt=int(time[1]) if time else None
        yield j,t,dt,block
        if dt is None or dt<0:
            t=None
        elif t is not None:
            t+=dt


def bindings(doc):
    for filename,s in doc.items():
        if not filename.endswith('.als'):
            continue
        pairs=re.findall(r'\[use animation\]\s+`([^`]+)`\s+`([^`]+)`',s)
        refs={label:posixpath.normpath(posixpath.join(posixpath.dirname(filename),
              path.replace('\\','/').lower())) for path,label in pairs}
        check(len(refs)==len(set(pairs)),'conflicting label '+filename)
        for mode,line in re.findall(r'\[(add|none effect add|no apply global alpha|create draw only object)\]\s+([^\[]+)',s):
            line=' '.join(line.split())
            key=re.search(r'`([^`]+)`',line)[1]
            child=refs[key]
            yield filename,mode,line.strip(),child,child in doc


def motion_slots(doc,a):
    # Empty entries are indexed. Dropping them moves the 398 main slot by 47.
    slots=re.findall(r'`([^`]*)`\s+(-?\d+)',section(doc[CHR],'etc motion'))
    current=read(a,2978457)
    seq=current[current.index('[etc motion]')+1:current.index('[/etc motion]')]
    old=list(zip(seq[::2],seq[1::2],strict=True))
    check(len(slots)==447 and len(old)==466,'motion registry')
    check([('character/mage/'+slots[i][0]).lower() for i in (443,444)]==[MAIN,PARTY]
          and old[443]==old[444]==('',-1),'398 dispatch')
    for i,(name,group) in enumerate(slots):
        target,tag=old[i]
        same=[j for j,(q,n) in enumerate(old) if name and name.lower()==q.lower()]
        yield i,name,group,target,tag,' '.join(map(str,same))


def camera(a,doc):
    # Use the legacy tag tokens verbatim, including the no-zoom section.
    # Never append unsupported instructions to a live controller.
    symbols={}
    for i in (2978122,2978123):
        for value,token in zip(read(a,i),tokens(a,i),strict=True):
            if isinstance(value,str):
                symbols[value]=token
    for path,i in zip(CAM,(2978122,2978123),strict=True):
        seq=[int(x) if x[0]!='[' else x for x in re.findall(r'\[[^\]]+\]|-?\d+',doc[path])]
        check(seq==['[move camera]','[move]',0,0,100,'[pause]',6450,'[recover]',50,
                    '[/move camera]','[zoom camera]','[/zoom camera]'],'camera mismatch')
        yield i,encode([symbols[x] if isinstance(x,str) else (0,x) for x in seq]),seq


def camera_ms(seq):
    result=[]
    for k,x in enumerate(seq):
        if x in ('[move]','[pause]','[zoom]','[recover]'):
            result.append(seq[k+{'[move]':3,'[zoom]':2}.get(x,1)])
    return sum(result)


def verify_cam(a,doc,out):
    from battle_stage_talisman import decode
    from battle_ten import TOKEN
    log=[]
    for i,buf,expected in camera(a,doc):
        v=read(a,i)
        old=v[v.index('[move camera]'):v.index('[/move camera]')+1]
        zoom=v[v.index('[zoom camera]'):v.index('[/zoom camera]')+1]
        check(camera_ms(old)==camera_ms(zoom)==7550,'old camera duration')
        p=out/f'{i}.cam.tokens'
        p.write_bytes(buf)
        final=decode(a,list(TOKEN.iter_unpack(p.read_bytes())))
        check(final==expected and camera_ms(final)==6600,'camera round trip')
        log.append([i,digest(a.raw(i)),digest(buf),old,zoom,final])
    return log


def time_events(doc):
    for name,text in sorted(doc.items()):
        if not name.endswith('.ani'):
            continue
        for j,t,dt,block in timeline(text):
            for key,arg in re.findall(r'(?m)^\[(OFFSET|SKILL CUTSCENE|CAMERA|ATTACK BOX|DAMAGE TYPE|SET FLAG|PLAY SOUND)\]\s+([^\n]+)',block):
                yield name,j,t,dt,key,arg.strip()


def test_398(doc):
    def check_time(key,count,ms):
        seq=list(timeline(doc[key]))
        check(len(seq)==count and seq[-1][1]+seq[-1][2]==ms,'clock '+key)
    check_time(MAIN,107,6600)
    check_time(PARTY,110,6600)
    check_time('etc/ultimateskillani/mage_battlemage_neo.ani',28,1400)
    hits=[]
    for j,t,dt,row in timeline(doc[MAIN]):
        m=re.search(r'createAttackDummy([1-5])Object',row)
        if not m:
            continue
        n=int(m[1])
        obj=OBJECT+f'exticionattackdummy{n}.obj'
        atk=OBJECT+f'attackinfo/exticionattackdummy{n}.atk'
        ani=OBJECT+'animation/exticion/exticiondummy.ani'
        check(atk in doc and ani in doc and atk[len(OBJECT):] in doc[obj].lower() and
              ani[len(OBJECT):] in doc[obj].lower(),'missing attack chain')
        hits.append([n,j,t,obj,atk,ani])
    check([(n,j,t) for n,j,t,*_ in hits]==[(1,10,660),(2,24,1500),(3,45,2880),
          (4,61,3840),(5,89,5520)],'late spawn timing')
    check('[DAMAGE TYPE]' not in doc[MAIN] and
          'UNBREAKABLE' not in doc[MAIN],'unexpected 398 state')
    return hits


def run(dest):
    check(__debug__ and dest.parent.resolve()==ROOT.resolve() and not dest.exists(),'fresh lab output only')
    doc=read_source()
    links=list(bindings(doc))
    missing=[r for r in links if not r[-1]]
    check(not any('exticionnew' in r[0] for r in missing),'missing 398 attachment')
    check(len(links)==824 and len(missing)==30,'verify ALS scope')
    entries=list(time_events(doc))
    hits=test_398(doc)
    raw,_,a=load()
    slots=list(motion_slots(doc,a))
    check(digest(raw)==BEFORE,'wrong legacy build')
    actions,total=events(a)
    check(total==6200 and [t for t,i,k,x,*_ in actions if str(x).startswith('createAttackDummy')]
          ==[100,550,950,1450,1900,2750,3600,4800],'legacy attack clock')
    dest.mkdir()
    cameras=verify_cam(a,doc,dest)
    inventory=[]
    for key in sorted(doc):
        p=dest/'source'/(key+'.txt')
        p.parent.mkdir(exist_ok=True,parents=True)
        data=doc[key].encode('utf8')
        p.write_bytes(data)
        check(p.read_bytes()==data,'copy mismatch')
        inventory.append([key,len(data),digest(data)])
    csv_file(dest,'01-原始文本',['34.3.5.6 路径','UTF-8 字节','文本 SHA-256'],inventory)
    csv_file(dest,'02-女法动作登记',['索引从0起','晚期路径','晚期标签','旧端同槽','旧端标签','旧端同路径槽位'],slots)
    csv_file(dest,'03-原始动作事件',['路径','帧','帧起点毫秒','帧长毫秒','事件','原值'],entries)
    csv_file(dest,'04-动画挂接',['父层','模式','参数','子层','本次可读'],links)
    csv_file(dest,'05-三觉攻击对象',['对象','帧','创建毫秒','被动对象','攻击表','判定动画'],hits)
    csv_file(dest,'06-旧端三觉事件',['毫秒','动作','事件','名称','X','Y','Z'],actions)
    csv_file(dest,'07-相机对照',['记录','原记录 SHA-256','转换后 SHA-256','旧移动','旧缩放','原版转换回读'],cameras)
    print('PASS',len(inventory),'documents',len(entries),'events',len(links),'links',
          len(missing),'unresolved',len(hits),'spawns',len(cameras),'camera records')


if __name__=='__main__':
    run(ROOT/sys.argv[1])
