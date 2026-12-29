"""Verify an in-memory C14 -> final battle mage book without touching a character.

The actual registrar and training simulation are separate. This check compares the
persisted skill identities and every catalog field relevant to learning. Cosmetic
edits (icons, action names, localizations) need not be byte-identical.
"""
from collections import defaultdict
from battle_ten import check, tokens
from battle_eleven import decoded, path
from battle_thirteen_tree import GRID, LEGACY, SP, TP, INDEX, PASSIVE, SHIFT
from test_battle_thirteen import group

CHARACTER = 2978456
# All entries referenced by MageSkill.lst, including its four common skills.
RECORDS = (*range(3549316, 3549321), *range(3550969, 3551342))
RULES = {
    'type', 'skill type', 'skill class', 'fixed level skill', 'expert skill',
    'guild skill', 'feature skill type', 'feature skill index', 'purchase cost',
    'special purchase cost', 'required level', 'required level range',
    'maximum level', 'growtype maximum level', 'awakening maximum level',
    'second growtype maximum level', 'skill fitness growtype',
    'skill fitness second growtype', 'pre required skill', 'sp discount quest',
    'enable by third awakening quest', 'is apply contract skillmaster',
    'special level up', 'special level up by section', 'command', 'executable states',
}
GRANTS = {
    'initial value', 'growtype name', 'skill', 'awakening skill',
    'preset skill', 'presetskill level', 'sync skill level list',
    'awakening quest reward', 'second awakening quest reward',
    *('growtype '+str(i) for i in range(1,7)),
    *('awakening '+str(i) for i in range(1,4)),
}


def selected(a, record, names):
    """Keep tag order, empty markers, duplicates and native value types."""
    output = []
    keep = False
    for k,v in tokens(a,record):
        if k in (3,6) and v>=0:
            v = a.string(v)
        if k==3:
            keep = v.strip('[]').lstrip('/') in names
        if keep:
            output.append((k,v))
    return output


def register(a):
    index = decoded(a,INDEX)
    lookup = {path(a,i):i for i in RECORDS}
    entries = {}
    for key,name in zip(index[::2],index[1::2]):
        target = 'skill/'+name.replace('\\','/').lower()
        check(0<key<=511 and key not in entries and target in lookup,
              'Duplicate or unmapped mage skill '+str(key))
        entries[key] = lookup[target]
    check(len(index)==664 and len(entries)==332 and entries[416]==PASSIVE and
          entries[3]==SHIFT, 'Changed 3 / 416 or incomplete registration')
    return entries


def book(a,rid,entries):
    rows = group(decoded(a,rid))
    cells = defaultdict(list)
    check(set(rows)==set(GRID[rid])|set(LEGACY[rid]),'Unreachable skill book entry')
    for key,(x,y,*links) in (GRID[rid]|LEGACY[rid]).items():
        expected = ('[cell pos]',x,y)+tuple(v for link in links for v in ('[next skill]',link))
        check(key in entries and rows[key]==expected and all(k in rows for k in links)
              and 0<=x<11 and 0<=y<16,'Skill book position or link '+str(key))
        cells[x,y].append(key)
    shared={tuple(sorted(row)) for row in cells.values() if len(row)>1}
    check(shared==({(376,395),(381,398),(386,396)} if rid==SP else set()),
          'Unexpected shared cells')
    return set(rows)


def verify(a,b):
    """a = approved C14 PVF, b = candidate. Does not modify either archive."""
    check(__debug__, 'Run without -O for skill-book validation')
    entries = register(b)
    check(entries==register(a) and decoded(a,INDEX)==decoded(b,INDEX),'Mage skill IDs changed')
    sp,tp = (book(b,rid,entries) for rid in (SP,TP))
    check(len(sp)==59 and len(tp)==25 and not sp.intersection(tp),'Book coverage')
    for rid in (SP,TP):
        check(decoded(a,rid)==decoded(b,rid),'Skill tree changed '+str(rid))
    check(selected(a,CHARACTER,GRANTS)==selected(b,CHARACTER,GRANTS),'Character grants changed')
    for key,rid in entries.items():
        check(selected(a,rid,RULES)==selected(b,rid,RULES),
              'Skill learning, cost or command changed '+str(key))
    print('PASS 332 mage registrations and learning rules, 59 SP and 25 TP entries, '
          'three paired awakening cells, initial and advancement grants',flush=True)
