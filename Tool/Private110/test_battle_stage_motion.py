"""Offline stage regression. Compare Final ANI/ALS to assembled output."""
import argparse
import posixpath
from pathlib import Path
from battle_eleven import decoded, get, path, check
from battle_ten import restore, digest
from battle_final_motion import SHEETS, PROTECTED, clock
from battle_stage_motion import MASTERS, GROUND_SLOTS, build


def without_audio(d):
    # The voice update runs independently after the motion module.
    out=[]
    j=0
    while j<len(d):
        if d[j]=='[PLAY SOUND]':
            j+=2
        else:
            out.append(d[j])
            j+=1
    return out


def verify(a,b):
    check(__debug__,'Enable Python assertions')
    for owner in MASTERS:
        assert without_audio(decoded(a,owner))==without_audio(decoded(b,owner)),owner
    print('PASS',len(MASTERS),'combat masters unchanged except independent voice events')
    names={path(b,i):i for lo,hi in ((404470,406500),(620000,633838))
                          for i in range(lo,hi)}

    def seq(i):
        d=decoded(b,i)
        assert not (PROTECTED-{'[PLAY SOUND]'}).intersection(d),i
        n=get(d,'[FRAME MAX]',1)[0][0]
        paths=d[d.index('[IMAGE PATH]')+1:d.index('[/IMAGE PATH]')]
        x=get(d,'[IMAGE EX]',2)
        y=get(d,'[IMAGE POS]',2)
        assert n==len(x)==len(y)==len(clock(b,i)) and min(clock(b,i))>0,i
        for slot,index in x:
            assert -1<=slot<len(paths) and index>=0
            if slot>=0 and paths[slot] in SHEETS:
                assert index<174
        return [(paths[k] if k!=-1 else '',v,x,y) for (k,v),(x,y) in zip(x,y)]

    def aliases(owner):
        root=path(b,owner)
        d=decoded(b,names[root+'.als'])
        refs=get(d,'[use animation]',2)
        table={name:names[posixpath.normpath(posixpath.join(posixpath.dirname(root),
                                 file.lower().replace('\\','/')))] for file,name in refs}
        acts={}
        for mode in ('[add]','[none effect add]','[no apply global alpha]',
                     '[create draw only object]'):
            for row in get(d,mode,5 if mode=='[create draw only object]' else 3):
                key=row[1] if len(row)==5 else row[2]
                assert 0<=row[0]<len(clock(b,owner))
                assert table[key] not in acts
                acts[table[key]]=(mode,row[0])
        assert len(refs)==len(table)==len(acts)
        return acts

    for owner in (620558,620559,620563,*range(620571,620577),620595,620596,
                  620598,620599,620602,620606,620607,620608,620609,620610,620631,
                  628667,628682,628725,632952,627377):
        for child in aliases(owner):
            assert path(b,child).startswith('character/mage/effect/animation/')
    for owner,frame in ((620598,7),(620631,0)):
        refs=aliases(owner)
        for i in GROUND_SLOTS:
            assert refs[i]==('[create draw only object]',frame)
            assert sum(clock(b,i))==1140 and not seq(i)[-1][0]
    assert not set(aliases(620602)).intersection(GROUND_SLOTS)
    images={p.split('/')[-1] for i in GROUND_SLOTS for p,*_ in seq(i) if p}
    assert images=={'Crack001.img','Ground005_ETC.img','Stone018.img','SparkA.img',
                    'DewManGrinderSparkPieceLoop_Line.img','DewManGrinderSparkPieceLoop_Glow.img'}
    for i in (632684,632685,632676,632677,632670,632692,632693,632694,632678,
              632679,632652,632667,632653,632666):
        assert not seq(i)[-1][0]
        assert sum(clock(a,i))==sum(clock(b,i))
    print('PASS 112 floor on hits 0/7, 6 source sheets, 1140 ms, 14 explicit clears')

    for first,owner in ((626663,620558),(626677,620559),(627368,620563),
                        (632975,620609),(632978,620610),(632981,620608)):
        for k in range(3):
            i=first+k
            assert i in aliases(owner) and all(row[0]==SHEETS[k] for row in seq(i)),i
            assert sum(clock(b,i))==sum(clock(b,owner))
            assert clock(b,i)==clock(b,first)
            assert [row[1:] for row in seq(i)]==[row[1:] for row in seq(first)]
    t=sum(clock(b,620559)[:5])
    assert t==456 and seq(626663)[-1][3]<=-570
    n=next(j for j in range(len(seq(626677))) if sum(clock(b,626677)[:j])==t)
    assert n==13 and seq(626677)[0][3]<=-610 and seq(626677)[n][3]>-400
    print('PASS 304 airborne D-E, 456 ms release, synchronized clothing and weapon')
    assert clock(b,627368)==clock(b,620563)
    assert [seq(627368)[j][1] for j in (6,7,12,15,16)]==[89,90,91,92,93]
    assert aliases(620563)[627372][1]==16
    for i in (627375,627376,627377):
        assert all(not p or '/ChasersExplosion/' in p for p,*_ in seq(i))
    assert clock(b,632975)==clock(b,620609) and clock(b,632978)==clock(b,620610)
    assert [row[1] for row in seq(632975)]==[64,66,69,72,72]
    assert seq(632981)[4][1]==72
    for i,k in ((632952,2),(632953,1)):
        assert sum(clock(b,i))==450
        assert [n for p,n,*_ in seq(i) if p.endswith('/AttackA%d.img'%k)]==list(range(6))
    print('PASS 10/68 held index 6/2, press and thrust release, both 6-frame FX')
    for i in (632639,632640,632644,632645):
        assert sum(clock(b,i))==477 and get(decoded(b,i),'[LOOP]',1)==[[1]]
        assert all(not p or (p in SHEETS[1:] and v==105) for p,v,*_ in seq(i))
    assert not set(aliases(620595)).intersection((632636,632637))
    assert aliases(620595)[632635][1]==2
    print('PASS 66 keeps 477 ms loop and hit 2, replaces Bellatrix and Exticion tracks')
    for i in (628713,628716,628717):
        assert clock(b,i)[:15]==clock(b,620575)[:15]
        assert sum(clock(b,i))==sum(clock(b,620575))
    assert seq(628713)[9][1]==101
    assert all(seq(i)[14][0].lower().endswith(('spear_none.img','spear_ldodge.img'))
               for i in (628716,628717))
    for owner,body,expected in ((620574,628708,42),(620572,628689,121),
                                (620573,628736,121),(620571,628672,124)):
        assert seq(body)[0][1]==expected
        active=[i for i,(mode,_) in aliases(owner).items() if mode!='[create draw only object]']
        assert all(sum(clock(b,i))==sum(clock(b,owner)) for i in active)
        assert any(p.endswith('NewSpear.img') for i in active for p,*_ in seq(i))
        assert not any('spear_none' in p.lower() for i in active for p,*_ in seq(i))
    for owner in (628667,628682,628725):
        assert all(not any(p==SHEETS[0] for p,*_ in seq(i)) for i in aliases(owner))
    print('PASS 69 grip, held frame 14, 303 base and talisman, 3 detached previews')


if __name__=='__main__':
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('candidate',nargs='?',type=Path)
    opts=parser.parse_args()
    root=Path(__file__).resolve().parents[3]
    lab=root/'Lab'
    base=lab/'BattleMage-Final/pvf/Script.pvf'
    env=restore.pvf.Client100Envelope((root/'input/sk.dat').read_bytes(),
                                     root/'server/Server/Data/Client110Profile.json')
    raw=base.read_bytes()
    check(digest(raw)=='7326ed3002849ba1da3748d1a1689c587dfe0678e83088841be92ee013c8cb00',
          'Unexpected baseline')
    a=restore.pvf.Archive(raw,env)
    if opts.candidate:
        b=restore.pvf.Archive(opts.candidate.read_bytes(),env)
    else:
        edits=build(a,lab,lab/'BattleMage-UTPro34/text')
        ids={path(a,i):i for lo,hi in ((404470,406500),(620000,633838)) for i in range(lo,hi)}
        changes={ids[k]:v for k,v in edits.items()}
        names=restore.encoded_names(a)
        b=restore.pvf.Archive(restore.assemble(a,changes,env,names),env)
        restore.verify(a,b,changes,names)
        print('PASS standalone reassembly,',len(edits),'visual records')
    verify(a,b)
