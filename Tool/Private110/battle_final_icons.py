"""Final battle mage icons from the user's late skill exports and original icon IMG.

Only the class-specific skill image references change. The shared mage atlas
on disk remains untouched, including all other class specializations.
"""
import re
import struct
import zlib

from battle_eleven import check, decoded, digest, encode, get, path, tokens
from battle_thirteen_tree import INDEX, SP, TP
from battle_twelve_skills import SKILLS

# C14 IDs, including active skills and the TP entries that refer to the same art.
RECORDS = {
    1:3551100, 3:3551335, 4:3551314, 10:3551045, 12:3551328, 13:3551296,
    14:3551131, 35:3551246, 36:3551213, 39:3551041, 40:3551033, 65:3551211,
    66:3551221, 67:3551114, 68:3551248, 69:3551082, 84:3551056,
    112:3551222, 117:3551297, 123:3551125, 125:3551079, 126:3551202,
    127:3551320, 128:3551038, 146:3551132, 147:3551336, 155:3551212,
    162:3551249, 210:3551329, 212:3551315, 221:3551046, 222:3551080,
    223:3551126, 224:3551224, 225:3551299, 226:3551083, 227:3551321,
    247:3550996, 300:3550999, 303:3551081, 304:3550997, 305:3551219,
    306:3551128, 320:3551032, 321:3551035, 326:3551298, 327:3551223,
    395:3550980, 396:3551173, 397:3551215, 398:3551112, 406:3550998,
    416:3551020,
}
# 147 has an all-mage maximum-level column even though only battle mage
# currently lists that TP skill. Keep it on the same sheet as skill 3.
SHARED = frozenset((3,4,12,14,146,147,210,212))
TARGETS = {sid:rid for sid,rid in RECORDS.items() if sid not in SHARED}
RENUMBERED = {
    35:(130,863), 112:(282,866), 123:(340,864), 223:(340,864),
    320:(656,150), 327:(282,866), 397:(808,867), 416:(2,862),
}
ORIGINAL = 'Character/Mage/Effect/SkillIcon.img'
SHEET = 'Character/Mage/Effect/Exticion/AwakeBody_battlemage_0000_Glow.img'
# C14's existing string, for the now unused legacy highlight slot.
SHEET_ID = 86653579
LATE_INDEX = 'bd70db39da20c01463d94b6880f3e8a5167e576c505d99dcafb61fae5a6788fd'
SOURCE_IMG = 'a938f31c48c43e1837302ce10ab12e7668fdb156ccadd10fba2827c4ad03ebe3'
OLD_SLOT = '5db3e30f78dbb4da3721f68b1cf4680c11fbde2471300331f7e2c6e73d62d5fe'
DIRECTORY = 'd186b0ee8d8183702a0028ab5645957c6b290a7d6aaed23663cb684ad0da7ea9'


def donor():
    raw=(SKILLS.parent/'mageskill.lst.txt').read_bytes()
    check(digest(raw)==LATE_INDEX,'Unrecognized late mage skill registry')
    registry={int(k):p.lower() for k,p in re.findall(
        r'(?mi)^(\d+)\s+\x60mage/([a-z0-9_]+\.skl)\x60',raw.decode('utf-8-sig'))}
    result={}
    for sid in RECORDS:
        source=SKILLS/(registry[sid]+'.txt')
        text=source.read_text(encoding='utf8')
        pairs=re.findall(r'(?m)^\[icon\]\s+\x60([^\x60]+)\x60\s+(\d+)',text)
        check(len(pairs)==1 and pairs[0][0]==ORIGINAL,'Late skill icon '+str(sid))
        result[sid]=int(pairs[0][1])
        if sid in RENUMBERED:
            check(result[sid]==RENUMBERED[sid][1], 'Wrong donor '+str(sid))
    check(result[39]==result[320]==150 and result[123]==result[223]==864
          and result[112]==result[327]==866, 'Mismatched active / TP icons')
    return result


def _check_roles(a):
    check(a.string(SHEET_ID)==SHEET,'Expected C14 retired highlight')
    data=decoded(a,INDEX)
    index=dict(zip(data[::2],data[1::2]))
    own=set()
    for i in (SP,TP):
        seq=decoded(a,i)
        for j,x in enumerate(seq):
            if x!='[character job]':
                continue
            block=seq[j+3:seq.index('[/character job]',j)]
            ids={n for n, in get(block,'[index]',1)}
            if seq[j+2]=='battlemage':
                own.update(ids)
            else:
                check(not ids.intersection(TARGETS),'Cross-class icon change')
    check(own.issuperset(RECORDS),'Missing battle mage skill')
    for sid,rid in RECORDS.items():
        check('skill/'+index[sid].lower()==path(a,rid), 'Unexpected skill '+str(sid))
        levels,=get(decoded(a,rid),'[growtype maximum level]',6)
        check((sid in SHARED)==any(levels[:3]+levels[4:]),'Unexpected growth '+str(sid))


def changes(a):
    _check_roles(a)
    art=donor()
    result={}
    for sid,rid in RECORDS.items():
        fields=decoded(a,rid)
        seq=tokens(a,rid)
        old=RENUMBERED[sid][0] if sid in RENUMBERED else art[sid]
        check(get(fields,'[icon]',2)==[[ORIGINAL,old]],'Source art '+str(sid))
        j=fields.index('[icon]')+1
        check(seq[j][0]==6 and seq[j+1][0]==0,'Source icon types')
        if sid in TARGETS:
            seq[j:j+2]=[(6,SHEET_ID),(0,art[sid])]
            result[rid]=encode(seq)
    return result


def verify(a,b):
    """Validate 53 icon pairs plus exact byte identity outside icon fields."""
    art=donor()
    expected=changes(a)
    for sid,rid in RECORDS.items():
        check(path(a,rid)==path(b,rid) and b.raw(rid)==expected.get(rid,a.raw(rid)),
              'Unexpected skill data change '+str(sid))
        sheet=SHEET if sid in TARGETS else ORIGINAL
        check(get(decoded(b,rid),'[icon]',2)==[[sheet,art[sid]]],
              'Final skill icon '+str(sid))


def _atlas(img):
    check(digest(img)==SOURCE_IMG and img[:16]==b'Neople Img File\0','Unexpected icon IMG')
    table,_,version,count=struct.unpack_from('<4I',img,16)
    check((version,count,table)==(2,868,868*36),'Atlas geometry')
    offset=32+table
    frames={}
    for i in range(count):
        kind,mode,w,h,n,x,y,cw,ch=struct.unpack_from('<9I',img,32+i*36)
        block=img[offset:offset+n]
        offset+=n
        check(kind==14 and mode in (5,6) and len(block)==n,'Frame format')
        data=zlib.decompress(block) if mode==6 else block
        check(len(data)==w*h*2,'Unexpected pixel format')
        if (w,h,x,y,cw,ch)==(28,28,0,0,28,28) and len(set(data))>1:
            frames[i]=digest(data)
    check(offset==len(img) and len(frames)==327,'Unexpected atlas length')
    check(all(i in frames for i in donor().values()),'Missing or blank skill art')
    for old,new in RENUMBERED.values():
        check(frames[old]!=frames[new],'Old art retained')
    return frames


def _slot(before):
    check(digest(before[:14308])==DIRECTORY,'Unexpected Exticion pack directory')
    start,length=struct.unpack_from('<II',before,20+264)
    end=start+length
    check((start,length)==(539683,642956) and digest(before[start:end])==OLD_SLOT,
          'Expected unused slot 1')
    return start,end


def verify_pack(before,after):
    start,end=_slot(before)
    stop=start+327336
    check(len(after)==len(before) and before[:start]==after[:start]
          and before[end:]==after[end:] and not any(after[stop:end]),'Unrelated art changed')
    return _atlas(after[start:stop])


def build(images,before):
    """Insert the exact donor v2 IMG in the retired C14 slot, keeping offsets."""
    with (images/'sprite_character_mage_effect.NPK').open('rb') as f:
        f.seek(20+59*264)
        offset,size=struct.unpack('<II',f.read(8))
        check((offset,size)==(1631136,327336),'Unexpected source pack')
        f.seek(offset)
        image=f.read(size)
    start,end=_slot(before)
    after=before[:start]+image.ljust(end-start,b'\0')+before[end:]
    verify_pack(before,after)
    return after
