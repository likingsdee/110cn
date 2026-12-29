"""C14 lab image payload. Copy three complete donor IMG streams, never edit pixels."""
from pathlib import Path
from struct import unpack_from
from battle_ten import check, digest

NAME = 'sprite_character_mage_effect_exticion.NPK'
BASE = 'c9c092a8cc4236005b58726888446027a01687b562b604c5efde5006d3d8df8f'
DONORS = (
    ('avatar_coat',2191,0, 'eedb5590e8550af4685cb053bc8abc1d2e75a984504eaa00650c1c60fa4ff252'),
    ('weapon_spear',471,2, 'e291b9856fe4fca3dec47e8234c87e14c7924dc74b0975d7aef38c6d279698ee'),
    ('weapon_spear',472,3, '2adc6840d4ce4fee164bb121c90c8a4aa962b4dbddc954846b0669c5b2b9710d'),
)
SHEETS = tuple('Character/Mage/Effect/Exticion/AwakeBody_battlemage_'+key+'.img'
               for key in ('0000','weapon','weapon_glow'))


def dimensions(img):
    """Read the v4 native palette and sprite directory. No decoding or rescaling."""
    check(img[:16] == b'Neople Img File\0', 'Not a native IMG')
    length, _, ver, count, colors = unpack_from('<5I',img,16)
    check(ver == 4 and count == 174 and 0 < colors <= 256, 'Unexpected figure')
    p = 36+4*colors
    end = p+length
    sizes = end
    result = []
    for i in range(count):
        kind, entry = unpack_from('<2I',img,p)
        if kind == 17:
            check(entry<count and entry != i, 'Bad link')
            result.append(entry)
            p += 8
        else:
            w,h,n,x,y,cw,ch = unpack_from('<7i',img,p+8)
            check((cw,ch) == (500,500) or w*h<=1, 'Canvas mismatch')
            result.append((x,y,w,h))
            sizes += n
            p += 36
    check(p==end and sizes == len(img), 'Invalid image lengths')
    for i in range(count):
        chain=set()
        while isinstance(result[i],int):
            check(result[i] not in chain, 'Cyclic frame')
            chain.add(result[i])
            result[i]=result[result[i]]
    return result


def build(folder: Path):
    before = (folder/NAME).read_bytes()
    check(digest(before) == BASE, 'Expected unmodified trial pack')
    after = bytearray(before)
    bounds = []
    for kind, src, dst, wanted in DONORS:
        pack = folder/('sprite_character_mage_equipment_'+kind+'.NPK')
        with pack.open('rb') as f:
            f.seek(20+264*src)
            offset,size = unpack_from('<II',f.read(8))
            f.seek(offset)
            item = f.read(size)
        check(digest(item)==wanted, 'Unrecognized 34.3.5.6 sprite')
        bounds.append(dimensions(item))
        # Old 700px series retired by C12. Preserve the full existing index,
        # registered names and slot capacities, including all following offsets.
        start,capacity=unpack_from('<II',before,20+264*dst)
        check(size <= capacity and unpack_from('<II',before,start+24)==(5,123), 'Wrong slot')
        after[start:start+capacity] = item.ljust(capacity,b'\0')
        check(digest(after[start:start+size])==wanted, 'Bad import')
    check(after[:14308]==before[:14308] and len(before)==len(after)
          and after[1938121:]==before[1938121:], 'Unrelated art changed')
    return before,bytes(after),bounds
