"""Offline Stage audio regression. Accept the assembled PVF or run a lab build."""
import argparse
from pathlib import Path
import hashlib
import re
import xml.etree.ElementTree as ET

from battle_eleven import decoded, path, get
from battle_ten import restore, check, digest
from battle_stage_voice import REGULAR, SPECIAL, SFX, DONORS, build


def events(a,i):
    row=decoded(a,i)
    frame=None
    found=[]
    for k,key in enumerate(row):
        if type(key)==str and re.fullmatch(r'\[FRAME\d+\]',key):
            frame=int(key[6:-1])
        if key=='[PLAY SOUND]':
            assert frame is not None and type(row[k+1])==str and row[k+1]
            found.append((frame,row[k+1]))
    return found


def strip(a,i):
    row=decoded(a,i)
    return [z for j,z in enumerate(row) if z!='[PLAY SOUND]' and (not j or row[j-1]!='[PLAY SOUND]')]


def verify(a,b):
    check(__debug__,'Enable Python assertions')
    for i in SPECIAL+REGULAR:
        if i!=632675:
            expected=strip(a,i)
            if i in (620004,620551):
                # Second.flash owns four fields, retaining every other field and event.
                for j,v in enumerate(expected):
                    if v=='[FLASH]':
                        assert expected[j+7]=='[MAX ALPHA]' and expected[j+9]=='[RGB]'
                        if expected[j+10]==0:
                            expected[j+8]=178
                        else:
                            expected[j+2],expected[j+4],expected[j+8]=0,40,153
                            expected[j+6]=150 if expected[j+16]=='[cover]' else 0
            assert expected==strip(b,i),i
        assert not any(re.fullmatch(r'(?:R_)?WZ_PRECENCIA_.*',s) for _,s in events(b,i)),i
    assert sum(t for t, in get(decoded(b,632675),'[DELAY]',1))==1140
    assert events(b,632675)==[(12,'DRAGONSPEARADVENT_END')]
    for i,hit in [(620631,0),(620598,7)]:
        assert events(b,i)==[(hit,'DRAGONSPEARADVENT_SLASH'),(hit,'RG_WZ_VO_DRAGON_SPEAR_ADVENT_02')]
    for i,voice in [(620634,2),(620599,1)]:
        assert events(b,i)==[(0,'DRAGONSPEARADVENT_CAST'),(voice,'RG_WZ_VO_DRAGON_SPEAR_ADVENT_01')]
    assert events(b,620620)==[(0,'PRECENCIA_SWIRL'),(13,'R_WZ_VO_PRECENCIA_CHANGE'),(13,'PRECENCIA_EXP')]
    assert (0,'R_WZ_VO_PRECENCIA_RETURN') in events(b,620621)
    print('PASS human and form advent with a single shared debris tail at 720 ms; transform and return')
    for i,hit in [(620004,10),(620551,11)]:
        assert events(b,i)==[(0,'WZ_VO_PRECENCIA_AVATAR_FINISH_01'),(0,'AVATAR_FINISH_WHIRL'),
            (5,'AVATAR_FINISH_CAST'),(hit-2,'AVATAR_FINISH_FIN'),(hit-1,'WZ_VO_PRECENCIA_AVATAR_FINISH_02')]
    assert (0,'RG_WZ_VO_PRECENCIA_LAY_OF_PRIMITIVE_01') in events(b,620423)
    assert (0,'RG_WZ_VO_PRECENCIA_LAY_OF_PRIMITIVE_02') in events(b,620420)
    series=((620330,0),(620331,0),(1526022,15),(620333,11))
    all_events=[(i,j,s) for i in (620330,620331,620332,620333,1526022) for j,s in events(b,i)]
    for n,(i,j) in enumerate(series,1):
        cue='RG_WZ_VO_PRECENCIA_EXTICION_0'+str(n)
        assert [(r,t) for r,t,s in all_events if s==cue]==[(i,j)]
    assert (1526022,0,'PRECENCIA_EXTICION_CUTSCENE') in all_events
    assert events(b,620332)==[(10,'PRECENCIA_EXTICION_3')]
    print('PASS 2 Ikkitousen branches, both primitive calls, 4 unique Exticion lines with cut-in 03')
    for i in REGULAR:
        current=events(b,i)
        original=events(a,i)
        assert [k for k,s in current]==[k for k,s in original]
        assert sum(x!=y for x,y in zip(original,current))==1
    print('PASS',len(REGULAR),'normal skill VO replacements. Combat tokens unchanged, Ikkitousen flash settings checked')


def banks(folder):
    root=ET.parse(folder/'voices.xml').getroot()
    tags={e.attrib['ID']:e for e in root.find('Add') if 'ID' in e.attrib}
    for item in root.findall('Add/RANDOMGROUP/PLAYTAG'):
        tags[item.attrib['ID']]=item
        assert len(item)==2 and len({t.attrib['GROUP'] for t in item})==2
    assert len(root.findall('Add/RANDOMGROUP'))==3
    assert len(root.findall('Add/RANDOMGROUP/PLAYTAG'))==8
    assert sum(k.startswith('WZ_VO_') for k in tags)==36
    assert set(SFX).issubset(tags)
    for elem in tags.values():
        for ref in elem.findall('ITEM'):
            assert ref.attrib['TAG'] in tags
    assert len(root.findall('Alias'))==114
    for item in root.findall('Alias'):
        assert item.attrib['ID'].startswith('WZ_PRECENCIA_')
        assert 'wz_precencia_' not in item.attrib['FILE'].lower()
        if item.attrib['FILE'].endswith('empty_sound.ogg'):
            assert item.attrib['ID'].startswith(('WZ_PRECENCIA_IKKITOUSEN_', 'WZ_PRECENCIA_EXTICION_',
                                                 'WZ_PRECENCIA_LAYOFPRIMITIVE_'))
    for key,(_,sha,slots) in DONORS.items():
        raw=(folder/(key+'.npk')).read_bytes()
        assert hashlib.sha256(raw).hexdigest().upper()==sha==root.find(key).get('sha256')
        assert list(map(int,root.find(key).text.split(',')))==slots
    print('PASS two SHA-pinned banks, 3 linked A/B sets, 36 new voices, 24 effects, 114 scoped legacy aliases')


if __name__=='__main__':
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('candidate',nargs='?',type=Path)
    opt=parser.parse_args()
    root=Path(__file__).resolve().parents[3]
    lab=root/'Lab'
    late=lab/'BattleMage-UTPro34/text'
    banks(lab/'BattleMage-Stage/voice')
    base=lab/'BattleMage-Final/pvf/Script.pvf'
    env=restore.pvf.Client100Envelope((root/'input/sk.dat').read_bytes(),
                                     root/'server/Server/Data/Client110Profile.json')
    raw=base.read_bytes()
    check(digest(raw)=='7326ed3002849ba1da3748d1a1689c587dfe0678e83088841be92ee013c8cb00','Baseline')
    a=restore.pvf.Archive(raw,env)
    if opt.candidate:
        b=restore.pvf.Archive(opt.candidate.read_bytes(),env)
    else:
        import battle_stage_motion
        import battle_stage_second
        import test_battle_stage_motion
        from battle_stage_cinema import Cinema
        changes=battle_stage_motion.build(a,lab,late)
        second=battle_stage_second.Second(a)
        changes.update(second.run(lab))
        cinema=Cinema(a)
        cinema.cutin(lab)
        changes.update({path(a,i):data for i,data in cinema.changes.items()})
        updates=build(a,lab,late,changes)
        changes.update(updates)
        ids={path(a,i):i for lo,hi in ((404470,406500),(620000,633838),(1526022,1526023))
             for i in range(lo,hi)}
        ids.update({path(a,i):i for i in second.changes})
        merged={ids[k]:v for k,v in changes.items()}
        names=restore.encoded_names(a)
        b=restore.pvf.Archive(restore.assemble(a,merged,env,names),env)
        restore.verify(a,b,merged,names)
        print('PASS standalone reassembly',len(updates),'audio records')
        test_battle_stage_motion.verify(a,b)
        battle_stage_second.verify(a,b)
    verify(a,b)
