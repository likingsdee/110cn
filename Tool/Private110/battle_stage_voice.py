"""Battle Mage Stage sound cues and narrowly scoped audio.xml additions."""
from pathlib import Path
import hashlib
import re
import xml.etree.ElementTree as ET

from battle_ten import TOKEN, check, encode
from battle_eleven import path

# Native Precencia requests that are not [PLAY SOUND] tokens still pass through
# the old wizard VOICE leaves. Preserve RANDOM IDs and probabilities. A dedicated
# timed replacement below owns Ikkitousen, Lay and Exticion in both branches.
ALIASES = {
    'ATK_1':'R_WZ_ATK', 'ATK_2':'R_WZ_ATK', 'ATK_3':'R_WZ_LAST_ATK',
    'ATK_4':'R_WZ_ATK', 'ATK_5':'R_WZ_LAST_ATK', 'DMG':'R_WZ_DMG',
    'AVATARDANCE_1':'R_WZ_ATK','AVATARDANCE_2':'R_WZ_AVATAR_DANCE_FIN',
    'AVATARDANCE_3':'R_WZ_ATK','CHANGE':'R_WZ_VO_PRECENCIA_CHANGE',
    'CHASER_EVOLUTION':'WZ_EVOLUTIONCHASER_START',
    'CHASER_EVOLUTION_SHOT':'WZ_EVOLUTIONCHASER_LAUNCH',
    'CHASER_PRIMITIVE_SHOT':'R_WZ_VO_LAUNCH',
    'CHASERCLUSTER_1':'R_WZ_CHASER_CLUSTER', 'CHASERCLUSTER_2':'WZ_CHASER_EXPLOSION',
    'CHASERPRESS_1':'WZ_CHASERP_01', 'CHASERPRESS_2':'WZ_CHASERP_02',
    'DOUBLESWING_1':'WZ_DOUBLE_SWING_01', 'DOUBLESWING_2':'R_WZ_DOUBLE_SWING_02',
    'DRAGONDANCE_1':'R_WZ_DRAGONDANCE', 'DRAGONDANCE_2':'R_WZ_DRAGONDANCE_FIN',
    'DRAGONSPEAR_1':'WZ_YELLOWD_01', 'FUSIONCHASER_1':'WZ_FUSION_01',
    'FUSIONCHASER_2':'WZ_FUSION_02','GODDNESSOFWAR':'R_WZ_GODDNESSOFWAR',
    'HANDSTRIKE':'R_WZ_PALMFLASH', 'PHASE_SHIFT':'R_WZ_VO_WARP_ON_DAMAGE',
    'PIERCESTRIKE_1':'R_WZ_SHOOTING_STAR_READY', 'PIERCESTRIKE_2':'R_WZ_SHOOTING_STAR',
    'PIERCESTRIKE_EX_1':'WZ_VO_DRAGON_SPEAR_ADVENT_01_A',
    'PIERCESTRIKE_EX_2':'WZ_VO_DRAGON_SPEAR_ADVENT_02_A',
    'POKETHROW':'R_WZ_THROWST','QUASAR_1':'WZ_VO_PRECENCIA_QUASAR_EXPLOSION_01',
    'QUASAR_2':'WZ_VO_PRECENCIA_QUASAR_EXPLOSION_02','SHIELD':'WZ_SHIELD',
    'SMASH':'R_WZ_VO_SWING','STRENGTHHANDSTRIKE_1':'WZ_PRE_HEAVENHIT',
    'STRENGTHHANDSTRIKE_2':'R_WZ_VO_PRECENCIA_HEAVEN_HIT',
    'THRUST':'R_WZ_PRICK','TIMERBOMB':'R_WZ_VO_TIMER_BOMB','TWINKLESMASH':'WZ_CIRCLED_02',
    'UPPERSWING':'R_WZ_LAST_ATK', 'ANCIENT_MEMORY':'WZ_ANCIENT_MEMORY',
    'UNYIELD_WILL':'WZ_UNYIELD_WILL',
}
# Only obsolete native phase calls for these three skills. The demonstration
# uses 01/02 + 01/02 + 01/02/03/04 on frame clocks, independent of native RNG.
RETIRED=('EXTICION_', 'IKKITOUSEN_', 'LAYOFPRIMITIVE_')
SFX = ('AVATAR_FINISH_CAST AVATAR_FINISH_FIN AVATAR_FINISH_WHIRL '
       'DRAGONSPEARADVENT_CAST DRAGONSPEARADVENT_END DRAGONSPEARADVENT_SLASH '
       'PRECENCIA_EXP PRECENCIA_EXTICION_1_LEFT PRECENCIA_EXTICION_1_RIGHT '
       'PRECENCIA_EXTICION_2_LEFT PRECENCIA_EXTICION_2_RIGHT PRECENCIA_EXTICION_3 '
       'PRECENCIA_EXTICION_CUTSCENE PRECENCIA_LAYOFPRIMITIVE_CHASER '
       'PRECENCIA_LAYOFPRIMITIVE_SHOT PRECENCIA_LAYOFPRIMITIVE_SLASH '
       'PRECENCIA_LAYOFPRIMITIVE_SPEAR_SPIN PRECENCIA_QUASAR_1_CAST '
       'PRECENCIA_QUASAR_2_QUASAR PRECENCIA_QUASAR_3_FINISH PRECENCIA_SWIRL '
       'SUPERCHASER_CAST SUPERCHASER_EXP SUPERCHASER_LAUNCH').split()
# Exact slots verified by UTPro in the two SHA-pinned 34.3.5.6 sound banks.
DONORS={
    'voice':('sounds_char_wizard.npk',
             'F34652187F0ABD6F15EE8232D53B6102F4ACF6E61B656E38E2EF3F7212C649A2',
             list(range(571,607))),
    'effect':('sounds_char_wizard_effect.npk',
              '4ED85262C53EF79CC083B5B592C8B1B2E247A0E03BAED26BA78D38BAD0CBD3AA',
              [73,75,76,232,233,234,643,644,645,647,648,649,650,661,662,663,664,
               671,672,673,675,781,782,783]),
}


def resources(sound,out):
    """Create private installer inputs, preserving each official bank whole."""
    sound,out=Path(sound),Path(out)
    out.mkdir(parents=True,exist_ok=True)
    bank=ET.fromstring((sound.parent/'audio.xml').read_bytes().decode('latin1'))
    tags={t.get('ID'):t for t in bank if t.get('ID')}
    root=ET.Element('Stage')
    add=ET.SubElement(root,'Add')
    required=set(SFX+list(ALIASES.values())+['R_WZ_VO_SUPERCHASER','R_WZ_VO_PRECENCIA_RETURN',
                                               'R_WZ_TEANA_QUASAR_EXPLOSION_FIN'])
    for k in tags:
        if k.startswith('WZ_VO_'):
            required.add(k)
    for k in list(required):
        if tags[k].tag=='RANDOM':
            required.update(c.get('TAG') for c in tags[k])
    for k in sorted(required,key=lambda k:(tags[k].tag=='RANDOM',k)):
        t=tags[k]
        check(t.tag in ('VOICE','EFFECT','RANDOM'),'Bad tag '+k)
        add.append(t)
    for group in bank.findall('RANDOMGROUP'):
        if any(t.get('ID','').startswith(('RG_WZ_VO_PRECENCIA_', 'RG_WZ_VO_DRAGON_SPEAR_ADVENT_'))
               for t in group.findall('PLAYTAG')):
            add.append(group)
    check(len(add.findall('RANDOMGROUP'))==3,'Missing voice groups')
    for k,t in tags.items():
        if t.tag!='VOICE' or not k.startswith('WZ_PRECENCIA_'):
            continue
        name=k[len('WZ_PRECENCIA_'):]
        if name.startswith(RETIRED):
            target='EMPTY_SOUND'
        else:
            part=re.sub(r'_\d\d$','',name)
            target=ALIASES[part]
            if tags[target].tag=='RANDOM':
                members=list(tags[target])
                num=int(name[-2:])-1 if part!=name else 0
                target=members[num%len(members)].get('TAG')
        ET.SubElement(root,'Alias',ID=k,FILE=tags[target].get('FILE'))
    for key,(filename,sha,slots) in DONORS.items():
        b=(sound/filename).read_bytes()
        check(hashlib.sha256(b).hexdigest().upper()==sha,'Unexpected original sound bank '+filename)
        ET.SubElement(root,key,sha256=sha).text=','.join(map(str,slots))
        (out/(key+'.npk')).write_bytes(b)
    (out/'voices.xml').write_bytes(ET.tostring(root,encoding='us-ascii'))
    return len(add),len(root.findall('Alias'))

def _tracks(a,raw):
    rows=list(TOKEN.iter_unpack(raw))
    indexes=[p for p,(k,v) in enumerate(rows)
             if k==3 and re.fullmatch(r'\[FRAME\d+\]',a.string(v))]
    check(indexes,'No sound track frames')
    frames=[rows[i:j] for i,j in zip(indexes,indexes[1:]+[len(rows)])]
    return rows[:indexes[0]],frames


def _clock(a,frames):
    times=[]
    t=0
    for cells in frames:
        times.append(t)
        delay,=[cells[j+1][1] for j,(k,v) in enumerate(cells) if k==3 and a.string(v)=='[DELAY]']
        t+=delay
    return times,t


def _cues(i,times,duration):
    # Cast, speech, slash, and debris release are separate in the official
    # demo. The transformed wind-up spans two 110 animation records.
    def at(ms):
        return min(range(len(times)),key=lambda j:abs(times[j]-ms))
    if i==620634:
        return [(0,'DRAGONSPEARADVENT_CAST'),(2,'RG_WZ_VO_DRAGON_SPEAR_ADVENT_01')]
    if i==620599:
        return [(0,'DRAGONSPEARADVENT_CAST'),(1,'RG_WZ_VO_DRAGON_SPEAR_ADVENT_01')]
    if i in (620631,620598):
        j=0 if i==620631 else 7
        return [(j,'DRAGONSPEARADVENT_SLASH'),(j,'RG_WZ_VO_DRAGON_SPEAR_ADVENT_02')]
    if i==632675:
        check(duration==1140,'Missing ground effect')
        return [(at(704),'DRAGONSPEARADVENT_END')]
    if i==620620:
        return [(0,'PRECENCIA_SWIRL'),(13,'R_WZ_VO_PRECENCIA_CHANGE'),(13,'PRECENCIA_EXP')]
    if i==620621:
        return [(0,'PRECENCIA_CHANGE_END'),(0,'R_WZ_VO_PRECENCIA_RETURN')]
    if i in (620004,620551):
        hit=10 if i==620004 else 11
        return [(0,'WZ_VO_PRECENCIA_AVATAR_FINISH_01'),(0,'AVATAR_FINISH_WHIRL'),
                (at(times[hit-1]/2),'AVATAR_FINISH_CAST'),(hit-2,'AVATAR_FINISH_FIN'),
                (hit-1,'WZ_VO_PRECENCIA_AVATAR_FINISH_02')]
    if i==620423:
        return [(0,'RG_WZ_VO_PRECENCIA_LAY_OF_PRIMITIVE_01'),
                (2,'PRECENCIA_LAYOFPRIMITIVE_SLASH'),(7,'PRECENCIA_LAYOFPRIMITIVE_CHASER'),
                (8,'PRECENCIA_LAYOFPRIMITIVE_SPEAR_SPIN')]
    if i==620420:
        return [(0,'RG_WZ_VO_PRECENCIA_LAY_OF_PRIMITIVE_02'),(0,'PRECENCIA_LAYOFPRIMITIVE_SHOT')]
    if i==620330:
        return [(0,'RG_WZ_VO_PRECENCIA_EXTICION_01'),(at(120),'PRECENCIA_EXTICION_1_LEFT'),
                (at(120),'PRECENCIA_EXTICION_1_RIGHT'),(at(1650),'PRECENCIA_EXTICION_2_LEFT'),
                (at(1650),'PRECENCIA_EXTICION_2_RIGHT')]
    if i==620331:
        return [(0,'RG_WZ_VO_PRECENCIA_EXTICION_02')]
    # Sentence 03 belongs only to the dedicated cut-in 1526022.
    if i==620332:
        return [(at((4320-3540)*duration/1320),'PRECENCIA_EXTICION_3')]
    if i==620333:
        return [(at((5520-4860)*duration/1740),'RG_WZ_VO_PRECENCIA_EXTICION_04')]
    return None


SPECIAL=(620634,620599,620631,620598,632675,620620,620621,620004,620551,
         620423,620420,620330,620331,620332,620333)
REGULAR=tuple(620000+n for n in
              (547,548,549,561,562,563,568,569,571,574,575,581,583,584,591,592,593,
               595,597,612,613,616,617,618,619))


def build(a,lab,late,changed):
    """Apply last, preserving every non-audio token of the assembled stage."""
    result={}
    play=next((k,v) for k,v in TOKEN.iter_unpack(a.raw(620620))
              if k==3 and a.string(v)=='[PLAY SOUND]')
    for i in SPECIAL+REGULAR:
        name=path(a,i)
        if i==632675 and name not in changed:
            continue  # isolated audio review without the optional new crack layer
        data=changed.get(name,a.raw(i))
        head,frames=_tracks(a,data)
        times,total=_clock(a,frames)
        cues=_cues(i,times,total)
        edits=0
        for cells in frames:
            j=0
            while j<len(cells):
                k,v=cells[j]
                if k!=3 or a.string(v)!='[PLAY SOUND]':
                    j+=1
                    continue
                check(cells[j+1][0]==6,'Unrecognized sound token')
                event=a.string(cells[j+1][1])
                if cues is not None:
                    del cells[j:j+2]
                    continue
                match=re.fullmatch(r'(?:R_)?WZ_PRECENCIA_(.*)',event)
                if match:
                    cells[j+1]=(6,a.append_string(ALIASES[match[1]]))
                    edits+=1
                j+=2
        if cues is not None:
            for j,event in cues:
                frames[j].extend([play,(6,a.append_string(event))])
        else:
            check(edits==1,'Expected one original Precencia call '+name)
        result[name]=encode(head+sum(frames,[]))
    return result
