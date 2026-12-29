"""Independent checks for skill data and preservation of previous behaviour."""
from battle_eleven import decoded, check
from battle_twelve_skills import SHIFT, STRIKE, PASSIVE, SUPER, CHINESE, SKILLS
import re


def verify(a,b):
    for rid in (SHIFT, STRIKE, SUPER, PASSIVE):
        orig, now = decoded(a,rid),decoded(b,rid)
        if '[pvp]' in orig:
            l,r=orig.index('[pvp]'),now.index('[pvp]')
            check(orig[l:orig.index('[/pvp]')+1]==now[r:now.index('[/pvp]')+1], 'PvP data changed')
        if rid == SHIFT:
            pos = orig.index('[cool time]')+3
            check(now[pos:pos+5]==['[grow type cool time]',3,25000,6000,'[/grow type cool time]'],
                  'Specialization or cooldown')
            del now[pos:pos+5]
        elif rid == SUPER:
            first=orig.index('[pre required skill]')
            check('[pre required skill]' not in now, 'Deprecated prerequisite')
            del orig[first:first+4]
            start=now.index('[level info]')+2
            ref=(SKILLS/'superchaser.skl.txt').read_text(encoding='utf8')
            rows=re.search(r'(?ms)^\[level info\]\s*1\s+(.*?)^\[/level info\]',ref)[1].split()
            check(len(rows)==70 and now[start:start+490:7]==list(map(int,rows)), '123 rank mismatch')
            for j in range(70):
                orig[start+7*j]=int(rows[j])
            check(now[start]==6865 and now[start+483]==54909 and now[1]==223,'123 TP link')
        else:
            k=orig.index('[static data]')+1
            if rid == STRIKE:
                check(orig[k+5]==500,'Press old value')
                orig[k+5]=400
            else:
                check(orig[k]==1,'Armonia old value')
                orig[k]=0
        check(orig==now,'Unexpected field change '+str(rid))
    src,dst=[obj.raw(CHINESE[0]).decode('utf-16le').split('\r\n') for obj in (a,b)]
    changed=[x.split('>',1)[0] for x,y in zip(src,dst,strict=True) if x!=y]
    check(len(changed)==7 and 'phase_shift_special_option' in changed,'Unexpected language edit')
    print('skill checks: 70 ranks, TP, 3 class cooldown, 10 and 395, language, PvP preserved')
