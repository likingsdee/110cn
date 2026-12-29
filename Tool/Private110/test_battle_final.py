"""Independent on-disk checks for the final 110CN PvE pack."""
import json
import posixpath
import sys
from pathlib import Path

from battle_ten import restore, digest, MOTIONS
from battle_eleven import path, decoded, get, POSES
from battle_fourteen_form import clock
from battle_fourteen_pack import NAME, SHEETS
from battle_final_motion import EXT,ART
from battle_final_icons import TARGETS, SHARED, SHEET, RECORDS, ORIGINAL, RENUMBERED


def poses(a,record):
    d=decoded(a,record)
    images=d[d.index('[IMAGE PATH]')+1:d.index('[/IMAGE PATH]')] if '[IMAGE PATH]' in d else []
    frames=get(d,'[IMAGE EX]',2)
    assert len(frames)==get(d,'[FRAME MAX]',1)[0][0]==len(clock(a,record))
    return [(images[k].lower(),n) if k>=0 else None for k,n in frames]


def links(a,record,lookup):
    link=lookup[path(a,record)+'.als']
    parent=posixpath.dirname(path(a,record))
    d=decoded(a,link)
    mapped=[]
    for ref,key in get(d,'[use animation]',2):
        target=posixpath.normpath(posixpath.join(parent,ref.lower().replace('\\','/')))
        child=lookup[target]
        assert target.startswith('character/mage/')
        mapped.append(child)
        used=[i for i,v in enumerate(d) if v==key and d[i-2]!='[use animation]']
        assert used, (record,key)
        for i in used:
            start=d[i-1] if d[i-2]=='[create draw only object]' else d[i-2]
            assert isinstance(start,int) and 0<=start<len(clock(a,record)), (record,key,start)
    return set(mapped)


def verify(a):
    byname={path(a,i):i for start,end in ((404475,404876),(405837,405860),(619950,634000))
            for i in range(start,end)}
    roots=set(POSES)-{620550,620602}
    roots.update((620004,620328,620330,620331,620332,620333,620420,620421,620423,
                  620625,620626,620627,620628,620629,620630,620631,629171,629183,629195,629210))
    roster={k:links(a,k,byname) for k in sorted(roots)}
    print('PASS',len(roster),'root animations,',sum(map(len,roster.values())),'direct effects; paths and start frames')
    for sid,rid in RECORDS.items():
        (sheet,n),=get(decoded(a,rid),'[icon]',2)
        assert (sheet==SHEET and sid in TARGETS) or (sheet==ORIGINAL and sid in SHARED)
        if sid in RENUMBERED:
            assert n==RENUMBERED[sid][1]
    print('PASS',len(TARGETS),'dedicated and',len(SHARED),'shared skill icons,',len(RENUMBERED),'frame changes')
    assert decoded(a,MOTIONS)[115].lower()=='animation/randompiercestrikefinishex.ani'
    assert len(poses(a,620634))==11 and len(poses(a,620631))==8
    for owner in (620634,620631):
        q=[i for i in range(1494200,1507300) if path(a,i).endswith('/'+posixpath.basename(path(a,owner)))]
        assert len(q)==80
        for child in q:
            assert clock(a,owner)==clock(a,child)
            if '/avatar/' in path(a,child):
                assert [v[1] for v in poses(a,child)]==[v[1] for v in poses(a,owner)]
    for owner,expect in ((620605,[14,15,16,17]),(620589,list(range(10))),(620566,[18,19,20,21]),
                         (620547,[98,101,102,103]),(620548,[158,159,160,164,165]),(620549,[36,37,38,39,40,41])):
        for sheet in SHEETS:
            channels=[j for j in roster[owner] if sheet in decoded(a,j)]
            assert len(channels)==1
            j=channels[0]
            assert poses(a,j)==[(sheet.lower(),n) for n in expect]
            assert sum(clock(a,j))==sum(clock(a,owner))
    print('PASS 160 equipment tracks, idle, walk, run and all three normal attacks')
    # No intended invisibility in these body tracks. The third awakening
    # intentionally transfers the actor to the full-screen layers.
    for master,child in [(620551,626557),(620627,632551),(620625,632615),(620423,631492),
                         (620421,631453),(620420,631416),(620598,632671),(620599,632683)]:
        assert child in roster[master] and all(poses(a,child)),(master,child)
        if master!=620625:
            assert sum(clock(a,master))==sum(clock(a,child))
    first=poses(a,626557)
    assert first[13][0]==(EXT+'NewBody.img').lower()
    assert sum(clock(a,626557)[:14])==sum(clock(a,620551)[:11])
    assert all(p[0]==ART['new_qc_bodynew'].lower() for p in poses(a,632551)+poses(a,632615))
    assert [p[1] for p in poses(a,631416)]==[97,101,155,155,155,155,155,156,157]
    assert [p[1] for p in poses(a,631492)][8:]==[8,11,12,9,10,11,12,9,10,11,12,9,10]
    for k in (620330,620331,620332,620333):
        for j in roster[k]:
            if j in (629169,629193):
                continue
            assert sum(clock(a,k))==sum(clock(a,j))
    assert not roster[629195].intersection(roster[629210])
    for i in (629171,629183,629195,629210):
        assert any(any(poses(a,j)) for j in roster[i])
    print('PASS first awakening frame 11, QC both forms, 396 turn and ending, 4 cinematic stages')


def run(root,folder):
    assert __debug__ and folder.resolve().is_relative_to((root/'Lab/BattleMage-Final').resolve())
    report=json.loads((folder/'records.json').read_text(encoding='utf8'))
    pack=(folder/NAME).read_bytes()
    raw=(folder/'Script.pvf').read_bytes()
    assert digest(pack)==report['npk'] and digest(raw)==report['pvf']
    env=restore.pvf.Client100Envelope((root/'input/sk.dat').read_bytes(),root/'server/Server/Data/Client110Profile.json')
    a=restore.pvf.Archive(raw,env)
    for i,name,before,after in report['records']:
        assert path(a,i)==name and digest(a.raw(i))==after
    verify(a)


if __name__=='__main__':
    run(Path(__file__).resolve().parents[3],Path(sys.argv[1]))
