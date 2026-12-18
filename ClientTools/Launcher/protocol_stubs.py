# Protocol compatibility for the pinned 97,925,648-byte client.
# Shared by the normal launcher and the diagnostic launcher.
import pathlib,struct
from keystone import Ks,KS_ARCH_X86,KS_MODE_64
ks=Ks(KS_ARCH_X86,KS_MODE_64)
def asm(s): return bytes(ks.asm(s)[0]).hex().upper()
items={}
def plain_cipher(encode, map_name=True):
 s='''
push rbx
push rsi
push rdi
sub rsp,32
mov rbx,r8
mov esi,r9d
mov [rip+last_opcode],edx
mov [rip+last_length],esi
inc dword ptr [rip+count]
'''
 if encode:
  if map_name:
   s+='''
cmp word ptr [rbx-12],684
jne name_mapped
mov word ptr [rbx-12],692
name_mapped:
'''
  s+='''
cmp word ptr [rbx-12],16
jne encode_length_ready
cmp esi,25
jne encode_length_ready
cmp dword ptr [rbx+21],0
jne encode_length_ready
# 4F8A104 appends the newer client's optional selector value. Its zero
# value has no counterpart in the old server's 21-byte request.
mov esi,21
encode_length_ready:
lea eax,[rsi+13]
mov [rbx-10],eax
lea rcx,[rbx-2]
lea edx,[rsi+2]
mov rax,0x1111111111111111
call rax
mov [rbx-6],eax
'''
 s+='''
mov rax,[rsp+0x68]
mov [rax],esi
mov ecx,esi
mov rsi,rbx
mov rdi,[rsp+0x60]
rep movsb
mov eax,1
add rsp,32
pop rdi
pop rsi
pop rbx
ret
last_opcode:
.long 0
last_length:
.long 0
count:
.long 0
'''
 return asm(s)
route='''
push rbx
sub rsp,32
mov eax,1
lock xadd dword ptr [rip+sequence],eax
mov r11d,eax
and eax,63
shl eax,5
lea rbx,[rip+buffer]
add rbx,rax
mov [rbx],r11d
mov [rbx+4],edx
mov dword ptr [rbx+12],0
mov rax,[rcx+24]
mov rax,[rax]
mov rax,[rax+0x80]
mov [rbx+16],rax
mov rax,0x1111111111111111
call rax
mov [rbx+8],eax
# This launcher is bound to the loopback offline server. TerSafe's opcode
# blacklist includes the normal town/dungeon lifecycle (24/27/28/29/36),
# so local protocol delivery must follow the game's own dispatch table.
mov eax,1
mov [rbx+24],eax
mov dword ptr [rbx+12],1
add rsp,32
pop rbx
ret
sequence:
.long 1
buffer:
.zero 2048
'''
from gm_apc_stub import SOURCE as gm_apc_source
name_response=gm_apc_source+'''
# All three transport callers pass the complete frame length in r9d.
# The pinned receiver uses a 16-byte header (3A41CAC..3A41CB0).
cmp r9d,16
jb original
cmp byte ptr [r8],1
jne notices
cmp word ptr [r8+1],692
jne blacklist
mov word ptr [r8+1],684
jmp original
blacklist:
cmp word ptr [r8+1],120
jne original
cmp r9d,18
jne original
cmp word ptr [r8+16],0
jne original
mov byte ptr [r8+16],1
jmp original
notices:
cmp byte ptr [r8],0
jne original
cmp word ptr [r8+1],27
jne legacy_notices
# The server's empty selector context has 37 bytes. This client reads
# 47 bytes: an added dword, two empty lists, a wider scalar and a final list.
# Translate only the verified all-zero context, using a private stack copy.
cmp r9d,53
jne original
mov rax,[r8+16]
or rax,[r8+24]
or rax,[r8+32]
or rax,[r8+40]
jnz original
cmp dword ptr [r8+48],0
jne original
cmp byte ptr [r8+52],0
jne original
sub rsp,104
movups xmm0,[r8]
movups [rsp+32],xmm0
mov dword ptr [rsp+35],63
xorps xmm0,xmm0
movups [rsp+48],xmm0
movups [rsp+64],xmm0
movups [rsp+80],xmm0
lea r8,[rsp+32]
mov r9d,63
mov rax,0x1111111111111111
call rax
add rsp,104
ret
legacy_notices:
cmp word ptr [r8+1],356
jne quests
mov word ptr [r8+1],342
jmp original
quests:
# Current N358 is native linked chat. Native Overseer still uses N344.
cmp word ptr [r8+1],359
jne action_table
mov word ptr [r8+1],345
jmp original
action_table:
cmp word ptr [r8+1],376
jne story_digest
# Only the legacy three-byte scene index uses native362. The native
# skill command configuration also uses376, with a 516-byte body.
cmp r9d,19
jne original
cmp dword ptr [r8+3],19
jne original
mov word ptr [r8+1],362
jmp original
story_digest:
cmp word ptr [r8+1],1378
jne original
mov word ptr [r8+1],1370
original:
# Common class1 failure envelope: legacy Fail sends result:u8 + error:u8,
# but 3A4201E calls the pinned U16 reader 5079800. Without widening, it
# reads the next buffer byte as the high error byte and exhausts the body.
# Translate every exact legacy failure, after opcode/blacklist adaptation.
# Keep the input allocation unchanged and dispatch a private 19-byte frame.
cmp r9d,18
jne dispatch
cmp dword ptr [r8+3],18
jne dispatch
cmp byte ptr [r8],1
jne dispatch
cmp byte ptr [r8+16],0
jne dispatch
sub rsp,56
movups xmm0,[r8]
movups [rsp+32],xmm0
mov dword ptr [rsp+35],19
movzx eax,word ptr [r8+16]
mov word ptr [rsp+48],ax
mov byte ptr [rsp+50],0
lea r8,[rsp+32]
mov r9d,19
mov rax,0x1111111111111111
call rax
add rsp,56
ret
dispatch:
mov rax,0x1111111111111111
jmp rax
'''
town_byte=asm('mov dword ptr [rcx],0; mov edx,1; mov rax,0x1111111111111111; jmp rax')
items['SceneRaw71']=asm('mov edx,0x47; mov rax,0x1111111111111111; jmp rax')
items['SceneRaw140']=asm('mov edx,0x8c; mov rax,0x1111111111111111; jmp rax')
items['ActorRaw16']=asm('mov edx,16; mov rax,0x1111111111111111; jmp rax')
items['Experience32']=asm('mov qword ptr [rcx],0; mov rax,0x1111111111111111; jmp rax')
items['Absent8']=asm('mov byte ptr [rcx],0; mov eax,1; ret')
# Reserved native-reader slots preserve paired experience offsets without patching.
items['OriginalOnly']=''
items['Absent16']=asm('mov word ptr [rcx],0; mov eax,1; ret')
items['Absent32']=asm('mov dword ptr [rcx],0; mov eax,1; ret')
# Keep the historical registry label/slot stable. Native030D8D90 classifies
# the current template from loaded resources: Odd47 and AccountCompass48.
# Ordinary/gold/clear rows keep119B; these two native families use full153B.
# Our paired compact selection extension uses slot bit15 and119+4B.
# It is a local wire bridge, not a native protocol field.
# Check remaining before any peek or memcpy. The original counter preserves
# native malformed-frame diagnostics without advancing the source cursor.
items['ItemRaw119']=asm('''
push rbx
push rsi
sub rsp,40
mov rbx,rcx
mov esi,119
mov rax,0x2222222222222222
cmp dword ptr [rax],esi
jl short_row
mov rax,0x3333333333333333
mov rax,[rax]
movzx edx,word ptr [rax]
mov [rsp+32],edx
mov ecx,[rax+2]
test ecx,ecx
jz chosen
cmp ecx,-1
je chosen
mov rax,0x4444444444444444
call rax
cmp eax,47
je extended
cmp eax,48
je extended
test word ptr [rsp+32],0x8000
jz chosen
mov esi,123
jmp chosen
extended:
test word ptr [rsp+32],0x8000
jnz invalid_marker
mov esi,153
chosen:
mov rax,0x2222222222222222
cmp dword ptr [rax],esi
jl short_row
mov rcx,rbx
mov edx,esi
cmp esi,123
jne read_prefix
mov edx,119
read_prefix:
mov rax,0x1111111111111111
call rax
cmp esi,123
jne done
test al,al
jz done
and word ptr [rbx],0x7fff
lea rcx,[rbx+0x90]
mov edx,4
mov rax,0x1111111111111111
call rax
jmp done
invalid_marker:
# Force the native malformed-frame counter negative without advancing.
mov rax,0x2222222222222222
mov esi,[rax]
inc esi
short_row:
mov ecx,esi
mov rax,0x5555555555555555
call rax
done:
add rsp,40
pop rsi
pop rbx
ret
''')
items['ActorPanelRaw8']=asm('mov edx,8; mov rax,0x1111111111111111; jmp rax')
items['AbsentFlagOne']=asm('mov byte ptr [rcx],1; mov eax,1; ret')
items['AbsentFlag255']=asm('mov byte ptr [rcx],255; mov eax,1; ret')
for count in (1,4):
 items[f'Skip{count}']=asm(f'''mov r10,0x3333333333333333; add qword ptr [r10],{count}; mov r10,0x2222222222222222; sub dword ptr [r10],{count}; mov rax,0x1111111111111111; jmp rax''')

# 4FB1D9F optionally wraps selected game commands (including quest accept 31)
# into opaque opcode 1929 before the normal codec. Serve100's loopback profile
# uses the game's native command body and the plaintext codec above. Returning
# false selects that existing native path for every command; no quest outcome
# or gameplay eligibility is changed here.
items['LocalOutgoingRoute']=asm('xor eax,eax; ret')
items.update(CipherDecode=plain_cipher(False),CipherEncode=plain_cipher(True),LegacyCipherEncode=plain_cipher(True,False),NameResponse=asm(name_response),TownByte=town_byte,RouteResult=asm(route))
compat=[
 (0x374F7DB,'Skip1',0x374A160), # removed old mode0 byte immediately before equipment
 (0x374A24F,'Absent8',0x5078B10),(0x374A25D,'Absent8',0x5078B10),(0x374A2D6,'Absent32',0x5078CA0), # equipment additions
 (0x374F867,'Absent32',0x5078CA0),(0x374F8CB,'Absent32',0x5078CA0),(0x374FA0A,'Absent32',0x5078CA0),
 (0x374AA1E,'Absent16',0x5079800), # new organization field after name/chaos
 (0x374FC04,'Absent32',0x5078CA0),(0x374FC33,'Skip4',0x5078CA0), # removed old helper before honor EXP
 (0x3750B8D,'Absent8',0x5078B10),
 (0x37517D0,'Absent8',0x5078B10),(0x37517FD,'Absent8',0x5078B10),(0x375182A,'Absent8',0x5078B10),
 (0x37518F5,'Absent8',0x5078B10),(0x375191F,'Absent8',0x5078B10),(0x375193E,'Absent8',0x5078B10),
 (0x3751964,'Absent32',0x5078CA0),(0x375198D,'Absent8',0x5078B10),
 (0x33EEB4A,'Absent8',0x5078B10),(0x33EEE0F,'OriginalOnly',0x5078B10), # retain the native actor jade count; other extension remains absent
 (0x374DD62,'Absent32',0x5078CA0),(0x374DDC6,'Absent32',0x5078CA0), # actor detail additions
 (0x3749843,'Absent8',0x5078B10), # new final actor collection
 (0x338D3CB,'Absent8',0x5078B10), # select ACK extension absent in old wire
 (0x3426C13,'Absent32',0x5078CA0), # new enter-world state dword absent in old empty notice
 (0x33D940B,'Absent16',0x5079800), # op28 added final word after both legacy tail words
 # Native 33E32E7 initializes this signed parent selector to FF (-1).
 # Zero binds every ordinary monster to passive-object group 0 instead.
 (0x33E3355,'AbsentFlag255',0x5078B10), # op29 absent parent selector keeps the native default
 (0x33E9385,'ItemRaw119',0x5078CC0), # op38 ground-drop item row uses the legacy 0x77-byte record
 (0x33EDD82,'Absent8',0x5078B10),(0x33EDD91,'Absent8',0x5078B10),(0x33EDDBC,'Absent32',0x5078CA0), # equipment row additions
 (0x33EE1D7,'OriginalOnly',0x4FB40B0),(0x33EE1E1,'Absent8',0x4FB40B0),(0x33EE1EB,'OriginalOnly',0x4FB40B0), # native fusion flag blocks
 (0x33EE1F8,'OriginalOnly',0x5078CA0),(0x33EE201,'OriginalOnly',0x4FB40B0),(0x33EE20A,'Absent32',0x4FB40B0), # native fusion template and selection abilities
 (0x34022A7,'OriginalOnly',0x5078CC0), # N13 reads each complete native inventory core
 (0x3418486,'OriginalOnly',0x5078CC0), # N14 reads the same complete core for each update
 (0xB79B86,'ItemRaw119',0x5078CC0), # item detail path also receives the legacy row
 (0x34071BD,'OriginalOnly',0x5078B10),(0x34071CD,'OriginalOnly',0x5078B10), # native N9 readers: reserved positions, original calls retained
 (0x34075A8,'OriginalOnly',0x5078B10),(0x34075C7,'OriginalOnly',0x5078B10),(0x34075E6,'OriginalOnly',0x5078B10),
 (0x3407605,'OriginalOnly',0x5078B10),(0x3407627,'OriginalOnly',0x5078CA0),(0x3407648,'OriginalOnly',0x5078B10),
 (0x340766A,'OriginalOnly',0x5078B10),(0x340768C,'OriginalOnly',0x5078B10),(0x34076AE,'OriginalOnly',0x5078B10),(0x34076D0,'OriginalOnly',0x5078B10),
 (0x3408354,'OriginalOnly',0x5078B10),(0x3408373,'OriginalOnly',0x5078B10),(0x3408392,'OriginalOnly',0x5078B10),
 (0x34083B1,'OriginalOnly',0x5078B10),(0x34083D0,'OriginalOnly',0x5078B10),(0x34083F6,'OriginalOnly',0x5078B10),(0x3408418,'OriginalOnly',0x5078B10), # native N9 display fields remain in the complete server body
 (0x34080F6,'OriginalOnly',0x5078B10), # native N9 observer count reader retained
 (0x34088B0,'OriginalOnly',0x5078CA0), # native N9 per-member list count reader retained
 (0x34218E7,'TownByte',0x5078CA0), # op24 legacy town:u8, modern town:u32
 (0x342230C,'AbsentFlagOne',0x5078B10), # added row flag keeps the native default 1
 (0x375209B,'ActorPanelRaw8',0x5078CC0), # mode3 raw8 precedes actor key; modern raw13
 (0x37523A3,'Absent32',0x5078CA0),(0x3752407,'Absent32',0x5078CA0), # mode3 additions, like mode1
 (0x33FB3EB,'Experience32',0x4FB40F0), # op37 cumulative EXP widened to u64 in modern reader
 (0x25CAD46,'OriginalOnly',0x25D24C0), # native cell-state call retained; no compatibility code
 (0x25CAD76,'OriginalOnly',0x62EB1A0), # native cookie call retained; no default-state writer
 (0x4D3302A,'OriginalOnly',0x62EB1A0), # native result cookie call retained; no return bridge
 (0x4D32DE1,'OriginalOnly',0x4D40430), # native result guard retained; no return bridge
 (0x4D41FC3,'OriginalOnly',0x4D40430), # native button guard retained; no return bridge
]

def write_scene_sites(path):
 rows=[]
 for rva,stub,target in compat:
  expected=(b'\xe8'+struct.pack('<i',target-rva-5)).hex().upper()
  bound_target={'TownByte':0x5078B10,'Experience32':0x5078CA0}.get(stub,target)
  rows.append(f'(0x{rva:X},"{expected}",Stubs.{stub},0x{bound_target:X})')
 pathlib.Path(path).write_text('static class SceneCompatSites { public static readonly (int Rva,string Expected,string Stub,int Target)[] Values={'+','.join(rows)+'};}\n')
