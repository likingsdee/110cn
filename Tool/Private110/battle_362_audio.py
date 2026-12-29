"""Offline 34.3.6.2 Exticion event and sound bank adapter.

The Stage directory metadata and 875 other effects are preserved exactly.
Only the Ogg streams in four existing slots change. No XML or voice writes.
"""
from dataclasses import dataclass
from hashlib import sha256
from io import BytesIO
import json
from pathlib import Path
import re
from struct import unpack_from
from subprocess import run
from tempfile import TemporaryDirectory
from xml.etree import ElementTree as ET

from battle_stage import LAB, WORK, delta
from battle_stage_talisman import decode
from battle_eleven import frames, get
from battle_ten import check

NATIVE=LAB/'BattleMage-Native362'
STAGE=WORK/'voice'
ASM=Path(__file__).resolve().parents[2]/'Plugins/BattleMage110/battle_362_audio.asm'
SITE=0x1661289
PAGE=0xde1f000
PRE=bytes.fromhex('488d0dd01f2906')
STOCK='4ed85262c53ef79cc083b5b592c8b1b2e247a0e03baed26ba78d38bad0cbd3aa'
DONOR='02239b6aa2950314f76c01b15ac7f0cd1884dafa201ac5ed0a41293c580fd54c'
OUTPUT='c66e12747d05c61aaa0199283c9597648459628cb2167e610d3cd57fdc4668c6'
SPEECH='f34652187f0abd6f15ee8232d53b6102f4acf6e61b656e38e2ef3f7212c649a2'
AUDIO='8dab641920752be6d5281533d562a3f98c923b04c97144e9001f2a4bb706df25'
NAMES={644:'1_LEFT',645:'1_RIGHT',647:'2_LEFT',648:'2_RIGHT',649:'3',650:'CUTSCENE'}
SWAP=(644,645,649,650)
SFX={i:'PRECENCIA_EXTICION_'+s for i,s in NAMES.items()}
VOICES={579+i*2+j:f'WZ_VO_PRECENCIA_EXTICION_{i+1:02}_{letter}'
        for i in range(4) for j,letter in enumerate('AB')}
SAY='RG_WZ_VO_PRECENCIA_EXTICION_'
TARGET=[(0,SAY+'01'),(120,'direction sound 1'),(1680,'direction sound 2'),
        (1920,SAY+'02'),(3240,SFX[650]),(3990,SAY+'03'),(4320,SFX[649]),(5520,SAY+'04')]


def sha(buf):
    return sha256(buf).hexdigest()


def native_dir():
    data=json.loads((NATIVE/'audit/inputs.json').read_text(encoding='utf-8-sig'))
    check(data['exe'].lower()=='490f80ea090eb5964aac4c29d531f0200e25e3db85c90a87c6e7a5bd90ff5648',
          '362 EXE reference')
    return Path(data['directory'])


def native_code():
    # Validate the comparison, direction and playback routines against the
    # reference. No source executable code is copied into the target.
    with (native_dir()/'DNF.exe').open('rb') as f:
        for first,end,expected in (
            (0x1e8642f,0x1e86537,'0ad4608238c8e62e7912814cc503d3b23317cdc574dc2b23577c13b487a1e90c'),
            (0x4938b50,0x4938b90,'37665f1feec708903b12f4631aae1c159b800891297592376dc99417e5564b6d'),
            (0x493d130,0x493d1c8,'4473510759820dfba753cb7f2a6561a927cd7bbfb0bbcafd6036fb0cfe2cf3ca')):
            f.seek(first)
            check(sha(f.read(end-first))==expected,'362 cue code '+hex(first))


def compiled():
    with TemporaryDirectory() as temp:
        output=Path(temp)/'audio.bin'
        run(['nasm','-Werror','-f','bin','-o',output,ASM],check=True,timeout=30)
        image=output.read_bytes()
    jump,body=image[:len(PRE)],image[len(PRE):]
    check(jump[0]==0xe9 and SITE+5+unpack_from('<i',jump,1)[0]==PAGE and
          0<len(body)<=0x1000 and body.startswith(bytes.fromhex('48837f1811')),
          '398 audio jump')
    return jump,body


def identity(image,patched=False):
    for first,end,expected in (
        (0x406aec0,0x406af00,'04348b7416a218b8e742e881167d6b57fa16beadfda466ebd03bb64d6e321ffa'),
        (0x406f0c0,0x406f158,'18cfe1126a1a8e7b9270bf38b0cd316d90f9b72eeabdae6eb156dd06e131a304')):
        check(sha(image[first:end])==expected,'110 cue helper '+hex(first))
    check(sha(PRE+image[SITE+len(PRE):0x1661405])==
          'f2eccf898247e9aa5da6782cca70e48808eb701b67e2051a15bc9a50803194b7','398 cue tail')
    jump,body=compiled()
    edits=[(SITE,PRE,jump),(PAGE,bytes(len(body)),body)]
    for offset,old,new in edits:
        check(image[offset:offset+len(old)]==(new if patched else old),'398 cue preimage '+hex(offset))
    return edits


def exe_changes(image):
    native_code()
    return identity(image)


def verify_exe(image):
    identity(image,True)


def cue_clock(archive):
    result=[]
    cut=[]
    for i,key,start,total in (
        (620330,'character/mage/animation/exticionnewbody_body.ani',0,6600),
        (620331,'character/mage/animation/exticionnewpartybody_body.ani',0,6600),
        (1526022,'etc/ultimateskillani/mage_battlemage_neo.ani',3240,1400)):
        src=(NATIVE/'reference362'/(key+'.txt')).read_text(encoding='utf-8-sig')
        expected=re.split(r'\[FRAME\d{3}\]',src)[1:]
        rows=frames(archive,i)[1]
        check(len(rows)==len(expected),'398 sound owner '+key)
        t=start
        for row,ref in zip(rows,expected,strict=True):
            view=decode(archive,row)
            delay=int(re.search(r'\[DELAY\]\s+(\d+)',ref)[1])
            check(get(view,'[DELAY]',1)==[[delay]],'398 cue time')
            for tag in ('PLAY SOUND','OFFSET'):
                want=re.findall(r'\['+tag+r'\]\s+\x60([^\x60]+)\x60',ref)
                actual=[r[0] for r in get(view,'['+tag+']',1)]
                if tag=='OFFSET':
                    want=[s for s in want if 'sound' in s.lower()]
                    actual=[s for s in actual if 'sound' in s.lower()]
                check(want==actual,'398 sound name '+str((i,t)))
                result.extend((t,s) for s in actual)
            if '[SKILL CUTSCENE]' in view:
                cut.append((i,t,get(view,'[SKILL CUTSCENE]',1)))
            t+=delay
        check(t==start+total,'398 duration')
    check(cut==[(620330,3240,[[1]])],'398 cut-in')
    check(sorted(result)==TARGET,'398 sound events')
    return sorted(result)


def labels(archive):
    return {}


def changes(archive):
    return {}


def check_xml(blob):
    root=ET.fromstring(blob.decode('latin-1'))
    groups=[g for g in root.findall('.//RANDOMGROUP') if g.find('PLAYTAG[@ID="'+SAY+'01"]') is not None]
    check(len(groups)==1,'398 voice group')
    group=groups[0]
    check([(e.get('ID'),e.get('PROB')) for e in group.findall('GROUP/ITEM')]==
          [('PRECENCIA_EXTICION_A','50'),('PRECENCIA_EXTICION_B','50')],'398 group weights')
    for k in range(4):
        tag=SAY+f'{k+1:02}'
        check([(e.get('TAG'),e.get('GROUP')) for e in group.findall('PLAYTAG[@ID="'+tag+'"]/ITEM')]==
              [(VOICES[579+2*k+j],'PRECENCIA_EXTICION_'+c) for j,c in enumerate('AB')],'398 group '+tag)
    for kind,items in [('VOICE',VOICES),('EFFECT',SFX)]:
        lookup={e.get('ID'):e for e in root.findall('.//'+kind)}
        for tag in items.values():
            row=lookup[tag]
            name='sounds/char/wizard/'+('effect/' if kind=='EFFECT' else '')+tag.lower()+'.ogg'
            check(row.get('FILE').lower().replace(chr(92),'/')==name and row.get('SUBGROUP')=='CHARACTER',
                  '398 missing audio leaf '+tag)


@dataclass(frozen=True)
class Ogg:
    at: int
    data: bytes
    key: bytes


def bank(data,count):
    check(data[:16]==b'NeoplePack_Bill\0' and unpack_from('<I',data,16)[0]==count,'audio NPK')
    entries=[]
    last=52+count*264
    for j in range(count):
        off,n,key=unpack_from('<II256s',data,20+264*j)
        check(last<=off and off+n<=len(data) and data[off:off+4]==b'OggS','bank slot '+str(j))
        entries.append(Ogg(off,data[off:off+n],key))
        last=off+n
    check(len({e.key for e in entries})==count,'duplicate Ogg')
    return entries


def pcm(blob):
    import av
    import numpy as np
    with av.open(BytesIO(blob)) as decoder:
        stream=decoder.streams.audio[0]
        samples=np.concatenate([f.to_ndarray() for f in decoder.decode(audio=0)],axis=1)
        check(samples.shape[1]>0 and np.isfinite(samples).all(),'Ogg decode')
        return stream.rate,samples.shape,sha(samples.tobytes())


def banks():
    source=native_dir()
    config=(source/'audio.xml').read_bytes()
    check(sha(config)==AUDIO,'audio.xml reference')
    check_xml(config)
    check_xml((STAGE/'voices.xml').read_bytes())
    stock=(STAGE/'effect.npk').read_bytes()
    late=(source/'SoundPacks/sounds_char_wizard_effect.npk').read_bytes()
    speech=(source/'SoundPacks/sounds_char_wizard.npk').read_bytes()
    check(sha(stock)==STOCK and sha(late)==DONOR and sha(speech)==SPEECH and
          speech==(STAGE/'voice.npk').read_bytes(),'398 bank identity')
    for key,items in (('effect',SFX),('voice',VOICES)):
        names=json.loads((STAGE/(key+'-index.json')).read_text(encoding='utf8'))
        check(all(names[leaf]==i for i,leaf in items.items()),'Stage UTPro sound index')
    old,new=bank(stock,879),bank(late,879)
    check([e.key for e in old]==[e.key for e in new],'sound lookup order')
    check(tuple(j for j in SFX if old[j].data!=new[j].data)==SWAP,'unexpected 398 revisions')
    changed=bytearray(stock)
    # Preserve every registered slot and directory byte. The new assets
    # all end earlier; the gap after each Ogg end-of-stream is zeroed.
    for j in SWAP:
        slot=old[j]
        n=len(slot.data)
        check(len(new[j].data)<n,'398 sound slot overflow')
        changed[slot.at:slot.at+n]=new[j].data.ljust(n,b'\0')
    output=bytes(changed)
    check(sha(output)==OUTPUT,'unexpected sound candidate')
    back=bank(output,879)
    check(tuple(j for j in range(879) if old[j]!=back[j])==SWAP and
          stock[:old[0].at]==output[:old[0].at],'unrelated effect')
    lengths={}
    for j,leaf in SFX.items():
        info=pcm(new[j].data)
        check(pcm(back[j].data)==info,'398 sample mismatch '+leaf)
        lengths[leaf]=round(1000*info[1][1]/info[0])
    lines=bank(speech,623)
    for j,leaf in VOICES.items():
        info=pcm(lines[j].data)
        lengths[leaf]=round(1000*info[1][1]/info[0])
    return stock,output,lengths


def verify(a,b,folder):
    folder=Path(folder)
    check(a.raw(1526022)==b.raw(1526022),'cut-in should stay intact')
    cues=cue_clock(b)
    stock,output,lengths=banks()
    folder.mkdir(parents=True,exist_ok=True)
    (folder/'effect362.delta').write_bytes(delta(stock,output))
    lines=['# 太古星河·殒灭声音核验','',
           '音效根据 34.3.6.2 主动作和独立眨眼过场的原始帧触发。前两组方向声每次都按当时朝向选择一侧。队友动作不重复触发。四段语音沿用原有的 A、B 联动分组，各占 50%。','',
           '|相对毫秒|声音或方向事件|','|---:|---|']
    lines.extend(f'|{ms}|{s}|' for ms,s in cues)
    lines.extend(['','标准 Stage 效果包只更新 644、645、649、650 四项。三个阶段的六条音效和两组八条语音均已逐项解码核对。四条缩短的原版 Ogg 在结束页之后预留零字节填充，原目录与另外 875 项保持原样。已经使用 34.3.6.2 整包的副本跳过音效更新。','',
                  '|音源|解码时长（毫秒）|','|---|---:|'])
    lines.extend(f'|{name}|{ms}|' for name,ms in lengths.items())
    lines.extend(['','离线核验覆盖原始资源、声道、采样内容和动作时钟。游戏内听感、音量配置及混音尚未实测。'])
    (folder/'三觉声音核验.md').write_text('\n'.join(lines)+'\n',encoding='utf8')
    print('PASS 398 audio: 8 cues, 6 effects and 8 voice samples, 4 changed slots, 875 untouched')
