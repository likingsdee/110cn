"""Combine only C12 game-specific skill differences, for isolated offline tests."""
from hashlib import sha256
from struct import pack, unpack_from
import pefile
import battle_thirteen_dash as dash
import battle_thirteen_shift as shift
import battle_thirteen_target as target
import battle_thirteen_timer as timer

REF = '211ccff720278555791c19f27e58a520b5bdec85a8c44f6d7bd49c4a4e1ca32c'
BASE = 0xde11000
SIZE = 0x4000
STATE = (0xca55430,0xca55680)


def require(test, msg):
    if not test:
        raise ValueError(msg)


def plan(image):
    require(len(image)==BASE and sha256(image).hexdigest()==REF, 'Only the C12 reference is supported')
    require(not any(image[0x408:0x430]) and not any(image[slice(*STATE)]), 'C12 layout occupied')
    # The last .data page is already present in the file. Claim the needed
    # zero padding, keep its permissions and all existing section boundaries.
    parts = {
        0x19e: pack('<H',10), 0x1b4: pack('<I',0x7467000+SIZE),
        0x1e8: pack('<I',BASE+SIZE), 0x2f8: pack('<I',STATE[1]-0xaffd000),
        0x408: pack('<8sIIIIIIHHI',b'.bm13',SIZE,BASE,SIZE,BASE,0,0,0,0,0x60000020),
    }
    for page, component in enumerate((dash,shift,target,timer)):
        block = BASE + page*4096
        changes = component.changes(image)
        require(block in changes and 0<len(changes[block])<=4096, 'Page overflow')
        for p,data in changes.items():
            require(p==block or 0x1000<=p<p+len(data)<=0x7468000, 'Invalid game skill location')
            require(p not in parts, 'Conflicting components')
            parts[p]=data
    end = 0
    for start,data in sorted(parts.items()):
        require(end<=start,'Overlapping changes')
        end = start+len(data)
    return parts


def build(image):
    parts = plan(image)
    candidate = bytearray(image)
    candidate.extend(bytes(SIZE))
    for pos,data in parts.items():
        candidate[pos:pos+len(data)] = data
    result = bytes(candidate)
    pe = pefile.PE(data=result,fast_load=True)
    require(pe.FILE_HEADER.NumberOfSections==10 and pe.OPTIONAL_HEADER.SizeOfImage==len(result)
            and pe.sections[2].VirtualAddress+pe.sections[2].Misc_VirtualSize==STATE[1]
            and pe.sections[-1].Name.rstrip(b'\0')==b'.bm13'
            and pe.sections[-1].Characteristics==0x60000020,'Invalid C13 layout')
    for p,data in parts.items():
        require(pe.get_offset_from_rva(p)==p and result[p:p+len(data)]==data, 'Bad readback')
        if p>=0x1000 and p<BASE:
            n=2 if data[0]==15 else 1
            require(data[0] in (15,232,233) and BASE<=p+n+4+unpack_from('<i',data,n)[0]<BASE+SIZE
                    or p in (0x4f9a5cd,dash.DIRECTION), 'Unknown entry '+hex(p))
    return result,parts
