"""Map 34.3.5.6 Battle Mage talismans to the Final PvE layout.

Only 112's two unique stones carry a stock count. Its two rare stones keep
their original options. Keep the item IDs, grade, sockets, gift pools and
other class data intact. The two dependencies must be installed together.
"""
from hashlib import sha256
import json
from pathlib import Path
import re
from struct import pack, unpack
from subprocess import run
from tempfile import TemporaryDirectory

from battle_eleven import path
from battle_ten import tokens, encode, check, digest

EXE = '2b4e1075d3300c162b49b8e7b5a884ade9b363ecf5e90829844dd37acb12ba23'
LATE = '1dc61e9992dbf26a922bb36b251bb70bbb0fe75b54e6532ea4e829b2bfa02ef5'
SKILL = 3551222
EQU, STK = 3812292, 3812311
PREFIX = 'equipment/character/common/talisman/'
DRAGON = {
    100400166: (3048424, 'c7f151e6a1dbac320a599f912dcad345c35143868420a952fafa754f30c07f87'),
    100400471: (3048729, '12df4d242f8968c6544dea2187893a4ebdf51069c5e59f5410d71a1e81f1e9b3'),
    100400845: (3049098, 'a50ea4ea6d90ddf1f111e60dce062c36024745f2dbcf5fdf1f32b43c206f0775'),
    100401272: (3049525, '7752ab495762a53be1e7dc5a49d9e06d93c5acad281719276d9b3498dd4cfed6'),
}
UNIQUE = {100400166: 4, 100401272: 12}
DATA = 0xaffd000
FIELD = 0x2f8
STATE, END = 0xca55720, 0xca55760
CODE = 0xde11200
ASM = Path(__file__).resolve().parents[2]/'Plugins/BattleMage110/battle_stage_talisman.asm'
WINDOWS = {
    0xde11033: '498b04244c89e1',
    0xde11100: '4c89e1e82c000000',
    0xde11120: 'e80f000000',
}


def changes(image: bytes) -> dict[int, bytes]:
    """Use only the three existing standalone 112 callbacks and their own page."""
    if (sha256(image).hexdigest() != EXE or image[FIELD:FIELD+4] != pack('<I', STATE-DATA)
            or any(image[STATE:END]) or any(image[CODE:0xde12000])):
        raise ValueError('Expected Final Battle Mage standalone controller')
    with TemporaryDirectory() as folder:
        target = Path(folder)/'talisman.bin'
        run(['nasm', '-Werror', '-f', 'bin', '-o', target, ASM], check=True, timeout=30)
        raw = target.read_bytes()
    parts = {FIELD: pack('<I', END-DATA)}
    for rva, original in WINDOWS.items():
        length = len(original)//2
        chunk, raw = raw[:length], raw[length:]
        target = rva+5+int.from_bytes(chunk[1:5], 'little', signed=True)
        if (image[rva:rva+length] != bytes.fromhex(original) or not CODE <= target < 0xde12000
                or chunk[0] != 0xe9 or chunk[5:] != b'\x90'*(length-5)):
            raise ValueError('Invalid 112 controller edit '+hex(rva))
        parts[rva] = chunk
    if not 0 < len(raw) <= 0xde12000-CODE:
        raise ValueError('112 controller overflow')
    parts[CODE] = raw
    return parts


def decode(a, seq):
    return [a.string(v) if k in (3, 6, 8) else
            unpack('<f', pack('<i', v))[0] if k == 2 else v for k, v in seq]


def options(seq):
    groups = []
    for i, label in enumerate(seq):
        if label != '[skill data up]':
            continue
        end = seq.index('[/skill data up]', i)
        check((end-i-1) % 7 == 0, 'Malformed talisman modifiers')
        groups.append([tuple(seq[j:j+7]) for j in range(i+1, end, 7)])
    return groups


def projected(text):
    words = re.findall(r'`([^`]+)`|(\[[^\]]*\])|(-?\d+(?:\.\d+)?)',
                       text[text.index('[rune skillIndex]'):])
    return options([literal or tag or float(number) for literal, tag, number in words])


def adapt(a, sources, item):
    # The late 0/2/25000 static tuple is absent from the legacy skill.
    # Its [static] 10 already holds 100, so writing +1 there is unsafe.
    # Use the zero-valued, non-TP PvE auxiliary column 2 as the count.
    # The old terminal attack reads column 4 or 5. Apply both identically.
    v = sources[item]
    row = decode(a, v)
    start = row.index('[skill data up]')+1
    end = row.index('[/skill data up]')
    extra = row.index('[skill data up]', end)+1
    stop = row.index('[/skill data up]', extra)
    symbols = {a.string(value): (kind, value) for raw in sources.values()
               for kind, value in raw if kind == 6}

    def option(column, op, value, table='[level]'):
        n = (2, unpack('<i', pack('<f', value))[0]) if isinstance(value, float) else (0, value)
        return [symbols['[mage]'], (0, 112), symbols['[all]'], symbols[table], (0, column),
                symbols[op], n]

    base = option(2, '+', 2)+option(4, '%', -42.5)+option(5, '%', -42.5)
    added = (option(0, '%', -10, '[cooltime]')+option(4, '%', UNIQUE[item])
             +option(5, '%', UNIQUE[item]))
    return encode(v[:start]+base+v[end:extra]+added+v[stop:])


def replace_labels(source, replacements):
    # The string table uses UTF-16LE and literal backslash+n. Avoid a
    # rewrite of the entire dictionary, including legacy line endings.
    check(b'\r\x00\n\x00' in source, 'Invalid Chinese string table')
    seen = set()
    keys = '|'.join(map(re.escape, replacements))
    pattern = re.compile(r'(?m)^('+keys+r')>[^\r\n]*')

    def update(match):
        key = match[1]
        check(key not in seen, 'Repeated localization '+key)
        seen.add(key)
        return key+'>'+replacements[key]

    result = pattern.sub(update, source.decode('utf-16le'))
    check(seen == set(replacements), 'Missing talisman text '+str(set(replacements)-seen))
    return result.encode('utf-16le')


def build(a, lab, late):
    """Return existing path -> bytes on the matched Final resource only."""
    reference = (Path(lab)/'BattleMage-Stage/talisman/late.json').read_bytes()
    check(digest(reference) == LATE, 'Expected the reviewed UTPro export of 24 Mage talismans')
    records = json.loads(reference)
    check(len(records) == 24 and all(not s['truncated'] for s in records), 'Short export')
    donor = {int(Path(s['path']).stem): s['text'] for s in records}
    text = (Path(lab)/'BattleMage-UTPro34/text/skill/mage/dragonspearadvent.skl.txt').read_text(
        encoding='utf-8-sig')
    static = text.split('[static data]')[1].split('[/static data]')[0].split()
    check(static[10:] == ['0', '2', '25000'], 'Expected two charges, 25000 ms')
    check(digest(a.raw(SKILL)) == '9b45b31472711c2f749374bd2651326a214658e1233332db774d976ee384f6d7',
          'Unexpected Final 112')
    skill = tokens(a, SKILL)
    check(skill[73:75] == [(0, 50000)]*2 and skill[130] == (0, 6)
          and skill[133:551:6] == [(0, 0)]*70
          and skill[135:551:6] == skill[136:551:6], '112 table layout')
    sources, labels = {}, {}
    for item, (index, sha) in DRAGON.items():
        check(path(a, index) == PREFIX+str(item)+'.equ' and digest(a.raw(index)) == sha,
              'Unexpected Final talisman '+str(item))
        seq = sources[item] = tokens(a, index)
        fields = decode(a, seq)
        fields_late = dict(re.findall(r'(?m)^\[([^\]]+)\]\s*`([^`]*)`', donor[item]))
        for j, (k, _) in enumerate(seq):
            if k != 8 or fields[j-1] == '[flavor text]':
                continue
            key = fields[j].removeprefix('<3::').removesuffix('>')
            val = fields_late[fields[j-1][1:-1]].replace('\xa0', ' ').replace('\n', r'\n')
            check(key.endswith('_'+str(item)) and labels.setdefault(key, val) == val,
                  'Inconsistent shared text reference')
        expected = projected(donor[item])
        if item in UNIQUE:
            check(expected == [[('[mage]', 112, '[all]', '[static]', 10, '+', 1),
                                ('[mage]', 112, '[all]', '[level]', 0, '%', -42.5)],
                               [('[mage]', 112, '[all]', '[cooltime]', 0, '%', -10),
                                ('[mage]', 112, '[all]', '[level]', 0, '%', UNIQUE[item])]],
                  'Unexpected late stock option')
        else:
            check(options(fields) == expected, 'Unexpected rare option')
    result = {path(a, DRAGON[item][0]): adapt(a, sources, item) for item in UNIQUE}
    eq = a.raw(EQU)
    check(path(a, EQU) == 'string/equipment.chn.str' and digest(eq)
          == 'b57f504534a0b6280ac6f30d4a459583f0e1185f2eb8f24a3fe7385065daef86', 'Equipment locale')
    result[path(a, EQU)] = replace_labels(eq, labels)
    stk = a.raw(STK)
    check(path(a, STK) == 'string/stackable.chn.str' and digest(stk)
          == '32f4886fadbb248c2182a3dd27d248ff277d661246464dfc80455b09995634c7', 'Item locale')
    # Only the Mage stone boxes, rune and badge labels for the existing IDs.
    old = stk.decode('utf-16le')
    items = {key: value.replace('雷神连击', '煌龙再临').replace('[流星雷连击]', '[煌龙天临]')
             for key, value in re.findall(r'(?m)^((?:name|explain)_10\d{6})>([^\r\n]*)', old)
             if '雷神连击' in value or '[流星雷连击]' in value}
    check(len(items) == 49, 'Unexpected Mage rune and box scope '+str(len(items)))
    result[path(a, STK)] = replace_labels(stk, items)
    return result
