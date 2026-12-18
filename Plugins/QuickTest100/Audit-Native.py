import argparse, hashlib, json, mmap, re, struct
from pathlib import Path
import capstone

p=argparse.ArgumentParser()
p.add_argument('--image',required=True)
p.add_argument('--out',required=True)
a=p.parse_args()
path=Path(a.image)
with path.open('rb') as f:
    digest=hashlib.file_digest(f,'sha256').hexdigest()
assert digest=='af04467894364a0224c6cb9adc4c1a89663e6dcc9191c813a067b46a6cb4507e'
source=(Path(__file__).parent/'native'/'quicktest100.c').read_text(encoding='utf-8')
audio_header=(Path(__file__).parent/'native'/'audio-trace.h').read_text(encoding='utf-8')
motion_header=(Path(__file__).parent/'native'/'motion-speed.h').read_text(encoding='utf-8')
town_multiplier=int(re.search(r'QT_TOWN_SPEED_MULTIPLIER=(\d+)',motion_header)[1])
with path.open('rb') as f, mmap.mmap(f.fileno(),0,access=mmap.ACCESS_READ) as data:
    pe=struct.unpack_from('<I',data,0x3c)[0]
    assert data[pe:pe+4]==b'PE\0\0'
    count, optional=struct.unpack_from('<H',data,pe+6)[0],struct.unpack_from('<H',data,pe+20)[0]
    base=struct.unpack_from('<Q',data,pe+24+24)[0]
    sections=[]
    for i in range(count):
        offset=pe+24+optional+i*40
        virtual_size,rva,raw_size,raw=struct.unpack_from('<IIII',data,offset+8)
        sections.append((rva,virtual_size,raw_size,raw))
    def read(rva,size):
        for start,virtual_size,raw_size,raw in sections:
            if start<=rva and rva+size<=start+raw_size:return data[raw+rva-start:raw+rva-start+size]
        raise ValueError('RVA has no disk bytes: '+hex(rva))
    signatures=[]
    for rva,hexbytes in re.findall(r'\{0x([0-9a-f]+),"([0-9A-F]+)"\}',source):
        rva=int(rva,16); expected=bytes.fromhex(hexbytes)
        assert read(rva,len(expected))==expected, f'Profile mismatch at {rva:x}'
        signatures.append({'RVA':hex(rva),'Bytes':expected.hex()})
    def call(rva,target):
        b=read(rva,5);assert b[0]==0xe8
        assert rva+5+struct.unpack_from('<i',b,1)[0]==target
    call(0x33e9cbf,0x33795f0)
    call(0x3a487e7,0x3a4bed0)
    call(0x2647458,0x3a4bed0)
    chat_calls=[(0x4053418,0x3614d30),(0x405342a,0x4053240),(0x33fc8ed,0x496ed90),
        (0x33fc8fc,0x4053400),(0x405331c,0x4051c10),(0x49687f3,0x405cf60),
        (0x4047285,0x4047a60),(0x512322f,0x12c300)]
    for at,target in chat_calls:call(at,target)
    # Independent constructor/binding evidence for the guarded runtime reads.
    assert read(0x49687f8,7)==bytes.fromhex('48898790000000')
    assert read(0x4047248,10)==bytes.fromhex('488D05A132FE03488907')
    assert 0x404724f+struct.unpack('<i',read(0x404724b,4))[0]==0x802a4f0
    assert read(0x404728f,7)==bytes.fromhex('488987B0030000')
    assert read(0x4047aae,10)==bytes.fromhex('488D05032DFE03498906')
    assert 0x4047ab5+struct.unpack('<i',read(0x4047ab1,4))[0]==0x802a7b8
    assert read(0x404d7bf,15)==bytes.fromhex('4D89BE5002000041C6864002000001')
    assert struct.unpack('<I',read(0x87676bc,4))[0]==0xff9bc8e6
    chat_output={'EntryRVA':'0x4053400','ABI':'Win64(this, NUL UTF16 text)',
        'ObjectChain':['global 0xa236fe8','manager+0x90','chat+0x3b0'],
        'Vtables':['0x802a4f0','0x802a7b8'],'ReadyFields':['child+0x240 byte','child+0x250 pointer'],
        'Category':30,'DefaultColor':'0xff9bc8e6','CallEdgesVerified':len(chat_calls),
        'Ownership':'ordinary text copied to node before return','Thread':'admitted scene Update, lock-free native callback',
        'QueueCapacity':32,'UTF16Units':512,'Batch':4,'IntervalMilliseconds':250,'UI':'NOT_OBSERVED'}
    md=capstone.Cs(capstone.CS_ARCH_X86,capstone.CS_MODE_64)
    # The audio observer reads an inline singleton, not a pointer slot. Pin
    # both getter return and lazy-constructor binding independently of source.
    assert read(0x5053412,7)==bytes.fromhex('488D0537724E05')
    assert 0x5053419+struct.unpack('<i',read(0x5053415,4))[0]==0xa53a650
    assert read(0x5053434,10)==bytes.fromhex('488D1D15724E05488BCB')
    assert 0x505343b+struct.unpack('<i',read(0x5053437,4))[0]==0xa53a650
    call(0x505343e,0x50507e0)
    audio_instructions={
        0x5056eba:('cmp','byte ptr [rcx + 0x31b8], 0'),
        0x5056ecc:('cmp','byte ptr [rcx + 0x32f0], 0'),
        0x5056ede:('mov','dword ptr [rcx + 0x30d0], edx'),
        0x5056e46:('mov','dword ptr [rcx + 0x30d4], edx'),
        0x5056fab:('mov','dword ptr [rcx + 0x30d8], edx'),
        0x50570d0:('mov','dword ptr [rcx + 0x31dc], edx'),
        0x50570e0:('mov','dword ptr [rcx + 0x31d8], edx'),
        0x50570e6:('mov','dword ptr [rcx + 0x31e0], edx'),
        0x50570f0:('mov','dword ptr [rcx + 0x31d4], edx'),
        0x5057023:('cmp','byte ptr [rbx + 0x970], 0'),
        0x5057005:('mov','rcx, qword ptr [rbx + 0x990]'),
        0x505f02d:('mov','byte ptr [rbx + 4], 1'),
        0x505f031:('mov','dword ptr [rbx], eax'),
        0x50569fb:('mov','byte ptr [rbx + 4], 0')}
    for at,expected in audio_instructions.items():
        instruction=next(md.disasm(read(at,15),base+at))
        assert (instruction.mnemonic,instruction.op_str)==expected,(hex(at),instruction.op_str)
    # Config singleton +D8 is a signed-short array. Schema indices 4,5,25
    # all register signed-short metadata with default=100,min=0,max=100.
    assert read(0x36c7212,7)==bytes.fromhex('488D05477FB506')
    assert 0x36c7219+struct.unpack('<i',read(0x36c7215,4))[0]==0xa21f160
    assert read(0x36c7d7e,7)==bytes.fromhex('488D8ED8000000')
    call(0x36c7d87,0x5253000)
    assert read(0x36c7d8c,16)==bytes.fromhex('0FBFC83B4F087C053B4F0C7E038B4F04')
    assert read(0x5253000,16)==bytes.fromhex('81FAB900000077084863C20FB70441C3')
    assert read(0x36c068a,2)==bytes.fromhex('33FF')
    for at,index in [(0x36c07f4,4),(0x36c0813,5),(0x36c0832,25)]:
        call(at,0x36c0540)
    schema=list(md.disasm(read(0x36c068a,0x36c0837-0x36c068a),base+0x36c068a))
    assert not any(i.op_str.startswith(('edi,','rdi,')) and i.mnemonic not in ('cmp','test') for i in schema[1:])
    for start,end,index in [(0x36c07da,0x36c07f4,4),(0x36c07f9,0x36c0813,5),(0x36c0818,0x36c0832,25)]:
        operands={(i.mnemonic,i.op_str) for i in md.disasm(read(start,end-start),base+start)}
        assert {('lea','edx, [rdi + 1]'),('mov','dword ptr [rsp + 0x28], 0x64'),
            ('lea','r9d, [rdi + 0x64]'),('mov','dword ptr [rsp + 0x20], edi'),
            ('lea',f'r8d, [rdi + {index if index<10 else hex(index)}]')}<=operands
    constants={name:int(value,16) for name,value in re.findall(r'#define (QT_AUDIO_[A-Z_]+_RVA) 0x([0-9a-f]+)u',audio_header)}
    assert constants=={'QT_AUDIO_MANAGER_RVA':0xa53a650,'QT_AUDIO_CONFIG_SFX_RVA':0xa21f160+0xd8+4*2,
        'QT_AUDIO_CONFIG_BGM_RVA':0xa21f160+0xd8+5*2,'QT_AUDIO_CONFIG_THIRD_RVA':0xa21f160+0xd8+25*2}
    adapter=source[source.index('static __declspec(noinline) void read_audio_snapshot('):source.index('static void trace_audio(')]
    assert 'const uint8_t *manager=g_base+QT_AUDIO_MANAGER_RVA;' in adapter
    assert '(*(const volatile type *)(address))' in adapter
    assert not any(token in adapter for token in ['FN(','VFN(','VirtualProtect','WriteProcessMemory'])
    trace_body=source[source.index('static void trace_audio('):source.index('static uint32_t slot_rva(')]
    assert 'qt_audio_trace_due(&g_audio_trace,now)' in trace_body and 'write_log_text(message)' in trace_body
    assert 'log_line(' not in trace_body and '__try{read_audio_snapshot(&sample,mode);}' in trace_body
    assert 'bind_audio_window(message.hwnd);' in source
    assert 'GetAncestor(window,GA_ROOT)!=window' in source and 'thread!=GetCurrentThreadId()' in source
    assert 'trace_audio(mode);' in source and '#define QT_AUDIO_TRACE_INTERVAL_MS 500u' in audio_header
    audio_trace={'Mode':'readonly file diagnostic; no audio methods or native writes',
        'ManagerRVA':'0xa53a650','ManagerStorage':'inline object',
        'Initialized':'byte +0x31b8','Active':'byte +0x32f0',
        'CachedSignedInt32':{'SFX':'+0x30d0','Third':'+0x30d4','BGM':'+0x30d8'},
        'BaselineSignedInt32':{'BGM':'+0x31d4','SFX':'+0x31d8','Third':'+0x31dc','AuxSFX':'+0x31e0'},
        'BGMGate':'byte +0x970','ChannelHandle':'opaque uint64 +0x990; never dereferenced',
        'Timer':{'Deadline':'uint32 +0','Pending':'byte +4'},
        'ConfigSignedInt16':{'SFX':'0xa21f240','Third':'0xa21f26a','BGM':'0xa21f242'},
        'ConfigRange':[0,100],'OutOfRange':'logged; no native call or repair',
        'MainWindow':'exact installation MSG.hwnd; validated PID/thread/root/unowned; unknown for direct-entry installs',
        'Foreground':'exact validated main HWND equality; no PID substitute',
        'Thread':'admitted scene-update gate','IntervalMilliseconds':500,'Dedup':'explicit field equality',
        'Failure':'stop diagnostic permanently and write one file line; preserve all other functionality',
        'GameChat':False,'FMOD':'NOT_SAMPLED','Runtime':'NOT_OBSERVED'}
    for rva,size in [(0x3a4bed0,6),(0x56ae700,5),(0x51fbf20,6),(0x3c2e050,6),(0x3c2e600,6)]:
        instructions=list(md.disasm(read(rva,size),base+rva))
        assert sum(i.size for i in instructions)==size
        assert all(i.mnemonic in ('push','sub') for i in instructions)
    town_calls=[(0x3c35349,0x56af810),(0x3c35a40,0x3c0b8c0),
        (0x3c0b8d2,0x3c2e050),(0x3c0b8dc,0x3c2e600),
        (0x3c0b8ea,0x3e7fb30),(0x3c0b909,0x3e7fb30)]
    for at,target in town_calls:call(at,target)
    assert read(0x3c0b8fe,4)==bytes.fromhex('41ff5020')
    assert read(0x3c0b92f,4)==bytes.fromhex('49ff6020')
    # The town identity method compares against a separate local actor global.
    assert 0x3c2c0f7+struct.unpack('<i',read(0x3c2c0f3,4))[0]==0xa4e3cc8
    for slot,target in [(0x660,0x3c35190),(0x8e8,0x3c2c0f0)]:
        assert struct.unpack('<Q',read(0x7fd5370+slot,8))[0]==base+target
    for rva,value in [(0x7e1940c,223.0),(0x7cea3c4,186.0),(0x7fd9090,149.0),(0x7cea3c0,122.0)]:
        assert struct.unpack('<f',read(rva,4))[0]==value
    assert '{0x3c2e050,0xe9,6,town_speed_x_hook,{0}}' in source
    assert '{0x3c2e600,0xe9,6,town_speed_y_hook,{0}}' in source
    town_motion={'LocalActorGlobal':'0xa4e3cc8','Vtable':'0x7fd5370',
        'AxisEntries':['0x3c2e050','0x3c2e600'],'AxisABI':'int32_t(void *actor)',
        'RefreshEntry':'0x3c0b8c0','RefreshABI':'void(void *actor)',
        'RawPath':'56af810 float+1 -> town+dd4 -> signed axis getters -> physics slot20',
        'Multiplier':town_multiplier,'Preserves':'signed direction, zero, diagonal constants and original stop logic',
        'CallEdgesVerified':len(town_calls),'GameMovement':'USER_ACCEPTANCE_PENDING'}
    # The sample hook replaces only the six-byte virtual GetDeviceState call.
    # Preserve the native device/buffer/length register setup and dispatch ABI:
    # RCX=device at keyboard+1320, EDX=256, R8=keyboard+115, vslot48.
    assert read(0x51fbfc8,25)==bytes.fromhex('488B8B201300004C8D8315010000BA00010000488B01FF5048')
    sample_instructions=list(md.disasm(read(0x51fbfdb,6),base+0x51fbfdb))
    assert [(i.size,i.mnemonic,i.op_str) for i in sample_instructions]==[
        (3,'mov','rax, qword ptr [rcx]'),(3,'call','qword ptr [rax + 0x48]')]
    assert '{0x51fbfdb,0xe8,6,keyboard_sample_hook,{0}}' in source
    # Acquire/Poll failures skip sample acquisition, so the entry hook remains
    # installed to observe focus loss even when no fresh sample is produced.
    assert read(0x51fbfaa,26)==bytes.fromhex('488B01FF503885C0782D488B8B20130000488B01FF90C8000000')
    assert read(0x51fbfc4,4)==bytes.fromhex('85C07819')
    keyboard_sample={'CallsiteRVA':'0x51fbfdb','ReplacementSize':6,
        'OriginalBytes':'488b01ff5048','ABI':'HRESULT(device, DWORD bytes, void *buffer)',
        'DeviceField':'keyboard+0x1320','BufferField':'keyboard+0x115',
        'BufferBytes':256,'Vslot':'0x48','FreshSampleRequires':'HRESULT >= 0',
        'FocusObservedAtEntry':True,'FeatureStateConsumer':'verified scene update'}
    # Current dungeon scene fallback, wrapper, controller and room-owner
    # vector layouts are independently pinned to the native getters below.
    assert read(0x3a4c49d,13)==bytes.fromhex('488B054CA77E064883C4205BC3')
    assert 0x3a4c4a4+struct.unpack('<i',read(0x3a4c4a0,4))[0]==0xa236bf0
    assert struct.unpack('<Q',read(0x871fc00+0xd8,8))[0]==base+0x2fa47a0
    assert read(0x3f29560,25)==bytes.fromhex('8B81380100008981041000008B813C010000898108100000C3')
    assert read(0x3e6e5e0,13)==bytes.fromhex('488B4118482B411048C1F803C3')
    assert read(0x3e6d9b0,40)==bytes.fromhex('4883EC284C8B4110488B4118492BC048C1F8033BD07D114863CA483BC87310498B04C84883C428C3')
    room_bootstrap={'LoadEvidence':'captured successful ACK37 in epoch 0 on the scene-update thread',
        'SceneGlobalRVA':'0xa236bf0','DungeonSceneVtableRVA':'0x871fc00','WrapperField':'scene+0xa8',
        'ControllerField':'wrapper+0xd0','OwnerField':'wrapper+0x128','OwnerBacklink':'group+0x198',
        'ActorOwnerField':'actor/controller+0x138','MapField':'controller+0x1968','XYFields':['wrapper+0x138','wrapper+0x13c'],
        'OwnerVector':['group+0x10','group+0x18'],'GroupLimit':2048,'ActorFamily':0x211,
        'LateInstallWithoutCapturedACK':'wait for the next normal room event','ModeAloneAuthorizesLoad':False}
    # Independent native consumers pin team semantics and source/target ABI;
    # this does not infer hostility from object family or a template/NPC ID.
    assert read(0x3de6370,7)==bytes.fromhex('8B81F80C0000C3')
    assert read(0x2724665,9)==bytes.fromhex('FF90C00800008945BB')
    assert read(0x2724a61,7)==bytes.fromhex('488B3590279607')
    assert 0x2724a68+struct.unpack('<i',read(0x2724a64,4))[0]==0xa0871f8
    assert struct.unpack('<Q',read(0xa0871f8,8))[0]==base+0x78412ac
    assert read(0x78412ac,5)==b'team\0'
    assert read(0x2724a83,6)==bytes.fromhex('8B55BB488B0F')
    call(0x2724a89,0xe8470)
    call(0x282d709,0x2a8f530)
    assert read(0x282d711,13)==bytes.fromhex('488BD7488BC841FF90F0080000')
    assert read(0x282d71e,2)==bytes.fromhex('84C0')
    # Native predicate's [100,200) category and its final signed team compare.
    assert read(0x3de7ab7,12)==bytes.fromhex('498D429C4883F863770EB201')
    assert read(0x3de7c53,31)==bytes.fromhex('488B06488BCEFF90C0080000498B17498BCF8BD8FF92C00800003BC30F95C0')
    guard_header=(Path(__file__).parent/'native'/'enemy-target.h').read_text(encoding='utf-8')
    assert 'player_team!=0' in guard_header and 'actor_team<100 || actor_team>=200' in guard_header
    assert 'hostile==1?QT_TARGET_HOSTILE' in guard_header
    assert guard_header.index('if(target!=QT_TARGET_HOSTILE)')<guard_header.index('return effect(context);')
    effect=source[source.index('static int apply_native_kill('):source.index('static int kill_actor(')]
    kill=source[source.index('static int kill_actor('):source.index('static void process_hotkeys(')]
    probe=source[source.index('static int probe_native_target('):source.index('static int apply_native_kill(')]
    bootstrap=source[source.index('static __declspec(noinline) int read_bootstrap_room('):source.index('static void bootstrap_room(')]
    assert source.count('apply_native_kill')==2
    assert 'qt_guarded_kill(&target,probe_native_target,apply_native_kill)' in kill
    for mutation in ['FN(void (*)(void *,void *),0x3f04a70)(controller,canonical)', 'VFN(HpSetter,actor,0xa18)(actor,0,canonical,1)']:
        assert mutation in effect and source.count(mutation)==1 and mutation not in kill and mutation not in probe
    for obj in ['canonical','actor']:
        for slot,target in [('8c0','3de6370'),('8f0','3de7a20')]:
            assert f'vslot(target->{obj},0x{slot},0x{target})' in probe
    assert 'qt_target_relation(' in probe
    assert 'target->canonical,0x8f0)(target->canonical,target->actor)' in source
    assert bootstrap.index('probe_native_target(&target)!=QT_TARGET_HOSTILE')<bootstrap.index('snapshot->keys[snapshot->count++]')
    enemy_target={'TeamGetter':{'Slot':'0x8c0','RVA':'0x3de6370','ABI':'int32_t(actor)','Field':'actor+0xcf8'},
        'Relation':{'Slot':'0x8f0','RVA':'0x3de7a20','ABI':'uint8_t(source player, target actor)','RequiredReturn':1},
        'LocalTeam':0,'EnemyTeamRange':[100,200],'UpperExclusive':True,
        'Evidence':['native Lua debug team consumer 0x27244b0','native predicate caller 0x282d717','native relation category 0x3de7ab7'],
        'Protection':'same-side, special friendly, neutral, unsupported getters/teams and rejected native relations have no plugin attribution/HP writes',
        'Paths':['normal room live guard','late bootstrap filter and live guard'],
        'TemplateBlacklist':False,'GameUI':'NOT_OBSERVED'}
    slots={0x80:0x3bd5a90,0x8c0:0x3de6370,0x8c8:0x3c7df40,0x8f0:0x3de7a20,0xa18:0x3ce3fb0,0xa20:0x3c762c0,0xf8:0x3d5bd40}
    for table in [0x7f78f20,0x7fe0820,0x77bd078]:
        for slot,target in slots.items():assert struct.unpack('<Q',read(table+slot,8))[0]==base+target
        assert struct.unpack('<Q',read(table+0xf0,8))[0]==base+0x3bd2d80
    player={hex(slot):hex(struct.unpack('<Q',read(0x838f190+slot,8))[0]-base) for slot in [0x4e8,0x780,0x8c0,0x8f0,0xf88,0x16b8]}
    assert player=={'0x4e8':'0x3c7c1d0','0x780':'0x3d5bb40','0x8c0':'0x3de6370','0x8f0':'0x3de7a20','0xf88':'0x3d4b200','0x16b8':'0x3cb7200'}
    rdata_start=0x7155000
    rdata=read(rdata_start,0x2f30000)
    u32=lambda r:struct.unpack('<I',read(r,4))[0]
    u64=lambda r:struct.unpack('<Q',read(r,8))[0]
    short_slots={0x80:0x3bd5a90,0x4e8:0x3c7c1d0,0x780:0x3e31cb0,0xf0:0x3bd2d80,0xf8:0x3bd40d0,0x8c0:0x3de6370,0x8c8:0x3c7df40,0x8f0:0x3de7a20,0xa20:0x3c762c0}
    ordinary_tables={}
    for target,expected_count in [(0x3e4d750,249),(0x4725820,173)]:
        tables=[]; pos=-1; needle=struct.pack('<Q',base+target)
        while True:
            pos=rdata.find(needle,pos+1)
            if pos<0:break
            table=rdata_start+pos-0xa18
            col=u64(table-8)-base
            if not 0x7155000<=col<0xa085000:continue
            sig,off,cd,td,ch,self_rva=struct.unpack('<6I',read(col,24))
            if sig!=1 or off!=0 or self_rva!=col:continue
            count,arr=u32(ch+8),u32(ch+12)
            assert 1<=count<=64
            ancestors=[u32(u32(arr+j*4)) for j in range(count)]
            assert 0xa0b4b58 in ancestors,(hex(table),hex(td))
            for slot,value in short_slots.items():assert u64(table+slot)==base+value
            end=table
            while 0x1000<=u64(end)-base<0x7155000:end+=8
            assert end-table<0x22b8
            tables.append(table)
        assert len(tables)==expected_count,(hex(target),len(tables))
        ordinary_tables[hex(target)]=[hex(t) for t in tables]
    wrapper=read(0x472594b,5)
    assert wrapper[0]==0xe9 and 0x4725950+struct.unpack_from('<i',wrapper,1)[0]==0x3e4d750
report={'ImageSHA256':digest,'ProfileSignatures':signatures,'NativeCallsVerified':3,'KeyboardSampleHook':keyboard_sample,'RoomBootstrap':room_bootstrap,'EnemyTarget':enemy_target,'ChatOutput':chat_output,'TownMotion':town_motion,'AudioTrace':audio_trace,'TrampolinesWholeNonRelativeInstructions':True,'ProxyTablesVerified':3,'OrdinaryMonsterTablesVerified':422,'OrdinaryTables':ordinary_tables,'PlayerTable':player,'NativeUI':'NOT_OBSERVED','RunningMemory':'NOT_OBSERVED','Scope':'Readonly AF static research image; runtime loader additionally pins C1 executable and DLL verifies signatures before installing'}
Path(a.out).write_text(json.dumps(report,indent=2),encoding='utf-8')
print(json.dumps({'StaticAudit':'PASS','Signatures':len(signatures),'CallTargets':3,'EnemyTarget':'PASS','ChatOutput':'PASS','ChatCallEdges':len(chat_calls),'TownMotion':'PASS','TownCallEdges':len(town_calls),'KeyboardSampleHook':'PASS','AudioTrace':'PASS','OrdinaryMonsterTables':422,'ProxyTables':3,'NativeUI':'NOT_OBSERVED'}))
