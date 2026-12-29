"""Check the C14 to final skill-icon overlay without assembling or running the game."""
from pathlib import Path
import argparse
import csv
import re
import struct

from battle_ten import restore, digest, encode, tokens
from battle_eleven import decoded, path
from battle_fourteen_pack import NAME
import battle_final_icons as icons


class Overlay:
    """Apply only the raw skill records, preserving the original string pools."""
    def __init__(self,a,edits):
        self.raw=lambda i: edits[i] if i in edits else a.raw(i)
        self.row=a.row
        self.string=a.string


def reject(f,*args):
    try:
        f(*args)
    except ValueError:
        return
    raise AssertionError('Bad input accepted')


def test(images):
    root=Path(__file__).resolve().parents[3]
    lab=root/'Lab'
    target=lab/'BattleMage-Final/icons'
    target.mkdir(exist_ok=True,parents=True)
    source=lab/'BattleMage-C14/pvf'
    original=(source/NAME).read_bytes()
    updated=icons.build(images,original)
    frames=icons.verify_pack(original,updated)
    # The actual registered index contains the v2 source stream unchanged.
    at,cap=struct.unpack_from('<II',original,20+264)
    with (images/'sprite_character_mage_effect.NPK').open('rb') as f:
        f.seek(20+59*264)
        pos,length=struct.unpack('<II',f.read(8))
        f.seek(pos)
        assert f.read(length)==updated[at:at+length]
    assert length<=cap and original[:at]==updated[:at] and original[at+cap:]==updated[at+cap:]
    for where in (30,at,at+length,at+cap):
        corrupt=bytearray(updated)
        corrupt[where]^=1
        reject(icons.verify_pack,original,corrupt)
    del corrupt
    reject(icons.build,images,updated)
    print('PASS 868 native entries, 327 real icons, exact IMG stream, slot bounds, negative cases')

    pvf=(source/'Script.pvf').read_bytes()
    assert digest(pvf)=='9d8e2a39d3060d4451028901a30bbc7a873707ffdb61864fd20c89547e169756'
    env=restore.pvf.Client100Envelope((root/'input/sk.dat').read_bytes(),
                                      root/'server/Server/Data/Client110Profile.json')
    a=restore.pvf.Archive(pvf,env)
    changes=icons.changes(a)
    b=Overlay(a,changes)
    icons.verify(a,b)
    assert set(changes)==set(icons.TARGETS.values()) and len(changes)==45
    # Compare separately with the Chinese audit. The export index in the
    # build and the review table in this test must agree about each skill.
    refs=lab/'BattleMage-UTPro34'
    with (refs/'01-技能核验.csv').open(encoding='utf-8-sig',newline='') as f:
        audit={int(row['技能号']):row for row in csv.DictReader(f)}
    assert set(audit)==set(icons.RECORDS)
    names={35:'战斗法师武器精通',112:'煌龙天临',123:'超级炫纹',223:'强化 - 超级炫纹',
           320:'炫纹',327:'强化 - 煌龙天临',397:'太古化身',416:'实战型替身草人'}
    rows=[]
    for sid,row in audit.items():
        rid=icons.RECORDS[sid]
        old=decoded(a,rid)
        new=decoded(b,rid)
        k=old.index('[icon]')+1
        assert tokens(a,rid)[:k]==tokens(b,rid)[:k]
        assert tokens(a,rid)[k+2:]==tokens(b,rid)[k+2:]
        active=sid in icons.TARGETS
        if not active:
            assert a.raw(rid)==b.raw(rid)
        text=(refs/row['原始文本']).read_text(encoding='utf8')
        label=re.search(r'(?m)^\[name\]\s+[^\n]*?//\s*([^\n\r]+)',text)
        assert label and label[1].strip()==row['中文名']
        frame=int(re.search(r'\[icon\]\s+\x60[^\x60]+\x60\s+(\d+)',text)[1])
        assert new[k+1]==frame and frame in frames
        if frame!=old[k+1]:
            assert row['中文名']==names[sid] and frames[old[k+1]]!=frames[frame]
        assert (frame!=old[k+1])==(sid in names)
        rows.append([sid,row['中文名'],path(a,rid),old[k+1],new[k+1],
                     '晚期图集' if active else '保留原共用图集',frames[frame]])
    # Simulate a wrong active skill, shared icon and unrelated field change.
    for sid in (112,147,397):
        rid=icons.RECORDS[sid]
        t=tokens(b,rid)
        j=decoded(b,rid).index('[icon]')+2
        if sid==397:
            j=0
        t[j]=(t[j][0],t[j][1]+1)
        reject(icons.verify,a,Overlay(a,changes|{rid:encode(t)}))
    with (target/'icon-audit.csv').open('w',encoding='utf-8-sig',newline='') as f:
        writer=csv.writer(f)
        writer.writerow(['技能号','名称','原技能文件','C14图位','目标图位','绑定方式','晚期28×28原始像素SHA256'])
        writer.writerows(rows)
    print('PASS 53 names and icon IDs against late export, 8 index changes, 37 same-index imports, 8 shared records preserved')
    print('PASS current skill trees and registry, no unrelated field changes, corrupt SKL rejected')


if __name__=='__main__':
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('images',type=Path)
    if not __debug__:
        raise RuntimeError('Enable assertions')
    test(parser.parse_args().images)
