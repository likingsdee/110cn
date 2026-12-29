"""Offline regression for the source-only capture. No game process is started."""
import re
from battle_source34 import (ROOT, CAM, MAIN, PARTY, CHR, CINE, section, bindings,
                             test_398 as check_chain, timeline, read_source, check,
                             csv_file)


def reject(action):
    try:
        action()
    except (ValueError,KeyError):
        return
    raise AssertionError('Negative sample did not fail')


def trace(doc):
    result=[]
    for parent,mode,args,path,ok in bindings(doc):
        if not parent.startswith(CINE):
            continue
        check(ok and mode=='none effect add','unexpected cinematic layer')
        frame,z,label=args.split()
        j=int(frame)
        root=list(timeline(doc[parent[:-4]]))
        start=root[j][1]
        sprite=doc[path]
        check(start is not None,'indeterminate layer offset')
        result.append([parent.split('/')[-1],j,start,int(z),label.strip(chr(96)),
                       path.split('/')[-1],sprite.count('[SHADER EFFECT]'),sprite.count('[TEX SAMPLER]')])
    return sorted(result)


def verify(doc):
    check_chain(doc)
    check(CAM[0] in doc and doc[CAM[0]]==doc[CAM[1]],'camera pair')
    check('[zoom]' not in doc[CAM[0]] and '[recover]' in doc[CAM[0]],'camera commands')
    check([t for i,t,dt,s in timeline(doc[MAIN]) if '[SKILL CUTSCENE]' in s]==[3240],'blink time')
    check('createAttackDummy' not in doc[PARTY],'party actor damage')
    check('[tool Invincible]' in doc['skill/mage/exticion.skl'],'tool declaration')
    check('AvatarFinishExp' not in section(doc[CHR],'etc attack info'),'late attack registry')
    check('AvatarFinish.atk' in section(doc[CHR],'etc attack info'),'slash missing')
    check(len(section(doc['skill/mage/exticion.skl'],'static data').split())==14,'398 static')
    static=section(doc['skill/mage/dragonspearadvent.skl'],'static data').split()
    check(static[10:13]==['0','2','25000'],'112 static')
    stone=doc['equipment/character/common/talisman/100401272.equ']
    opt=re.findall(r'\[skill data up\]([\s\S]*?)\[/skill data up\]',stone)
    check(len(opt)==2 and '`[static]` 10 `+` 1' in ' '.join(opt[0].split()),'112 option')
    rows=trace(doc)
    front={r[4]:r for r in rows if r[0]=='exticionnewfront_00.ani.als'}
    check(len(front)==73,'398 layer count')
    for layer,t in [('13',1500),('20',1560)]:
        check(front[layer][2]==t and 'Stone012.img' in doc[CINE+'front_'+layer+'.ani'],'original debris')
    check('GRAY' in doc[CINE+'background_02.ani'],'original galaxy shader')
    return rows


def run(folder):
    data=read_source()
    rows=verify(data)
    for key in [MAIN,PARTY,CAM[0],CINE+'front_13.ani',CINE+'front_20.ani',
                'passiveobject/character/mage/attackinfo/exticionattackdummy5.atk']:
        damaged=data.copy()
        del damaged[key]
        reject(lambda:verify(damaged))
    for key,before,after in [(MAIN,'createAttackDummy5Object','createAttackDummy4Object'),
            (CINE+'background_02.ani','GRAY',''),
            ('skill/mage/dragonspearadvent.skl','25000','10000')]:
        damaged=dict(data)
        damaged[key]=damaged[key].replace(before,after)
        reject(lambda:verify(damaged))
    for key,value in data.items():
        check((folder/'source'/(key+'.txt')).read_bytes()==value.encode('utf8'),'changed '+key)
    csv_file(folder,'08-三觉原生图层时钟',
             ['父层','父帧','挂接毫秒','层级','别名','子层','着色器指令数','采样指令数'],rows)
    print('PASS',len(data),'files',len(rows),'timed bindings, 9 negative samples')


if __name__=='__main__':
    run(ROOT/'Native')
