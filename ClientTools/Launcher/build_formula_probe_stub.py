"""Regenerate the opt-in native observation wrapper; no game state writes."""
import pathlib,hashlib
from keystone import Ks,KS_ARCH_X86,KS_MODE_64
code='''
sub rsp,0x38
mov qword ptr [rsp+0x20],r8
mov qword ptr [rsp+0x28],rcx
mov rax,0x1111111111111111
call rax
pushfq
push rax
push rcx
push rdx
push r8
push r9
push r10
push r11
mov r10,0x2222222222222222
cmp dword ptr [r10+8],1
jne done
mov eax,1
lock xadd qword ptr [r10],rax
mov rdx,rax
inc rdx
and eax,63
shl eax,5
lea r11,[r10+rax+0x20]
mov qword ptr [r11],0
mov rcx,qword ptr [rsp+0x68]
mov qword ptr [r11+8],rcx
mov r8,qword ptr [rsp+0x60]
mov ecx,dword ptr [r8]
mov dword ptr [r11+16],ecx
mov rcx,qword ptr [rsp+0x78]
mov qword ptr [r11+24],rcx
mov qword ptr [r11],rdx
done:
pop r11
pop r10
pop r9
pop r8
pop rdx
pop rcx
pop rax
popfq
lea rsp,[rsp+0x38]
ret
'''
damage_code='''
sub rsp,0x38
mov qword ptr [rsp+0x20],rcx
mov rax,0x1111111111111111
call rax
pushfq
push rax
push rcx
push rdx
push r8
push r9
push r10
push r11
mov r10,0x2222222222222222
cmp dword ptr [r10+8],1
jne done
mov eax,1
lock xadd qword ptr [r10],rax
mov rdx,rax
inc rdx
and eax,63
shl eax,9
lea r11,[r10+rax+0x20]
mov r10,rdx
mov qword ptr [r11],0
mov rax,qword ptr [rsp+0x30]
mov qword ptr [r11+8],rax
mov rcx,qword ptr [rsp+0x78]
mov qword ptr [r11+16],rcx
mov qword ptr [r11+24],rdi
mov qword ptr [r11+32],rsi
mov rdx,qword ptr [rsp+0x60]
mov qword ptr [r11+40],rdx
lea r8,[r11+48]
mov ecx,48
copy_context:
mov r9,qword ptr [rdx]
mov qword ptr [r8],r9
add rdx,8
add r8,8
dec ecx
jne copy_context
mov qword ptr [r11],r10
done:
pop r11
pop r10
pop r9
pop r8
pop rdx
pop rcx
pop rax
popfq
lea rsp,[rsp+0x38]
ret
'''
def chain_code(kind):
 # No stack parameters occur at either proven call site. LEA and MOV keep
 # entry flags/arguments intact. Logging does not alter any XMM register.
 panel=kind=='panel'
 call='call qword ptr [r10+0x1148]' if panel else 'call qword ptr [rip+native_target]'
 target='mov rax,qword ptr [r10+0x1148]' if panel else 'mov rax,qword ptr [rip+native_target]'
 return f'''
pushfq
lea rsp,[rsp-0x60]
mov qword ptr [rsp+0x20],rcx
mov qword ptr [rsp+0x28],rdx
mov qword ptr [rsp+0x30],r8
mov qword ptr [rsp+0x38],r9
mov qword ptr [rsp+0x40],r10
mov qword ptr [rsp+0x50],rax
{('mov rax,qword ptr [rdx]' + chr(10) + 'mov qword ptr [rsp+0x58],rax') if kind=='hp' else ''}
{target}
mov qword ptr [rsp+0x48],rax
mov rax,qword ptr [rsp+0x50]
{call}
pushfq
push rax
push rcx
push rdx
push r8
push r9
push r10
push r11
mov r10,0x2222222222222222
cmp dword ptr [r10+8],1
jne chain_done
lock bts dword ptr [r10+12],0
jc chain_busy
cmp dword ptr [r10+8],1
jne chain_unlock
cmp qword ptr [r10],1000000
jae chain_unlock
mov rdx,qword ptr [r10]
mov rax,rdx
inc rdx
and eax,63
shl eax,8
lea r11,[r10+rax+0x20]
mov qword ptr [r11],0
mov rax,qword ptr [rsp+0xA8]
mov qword ptr [r11+8],rax
mov rax,qword ptr [rsp+0x88]
mov qword ptr [r11+16],rax
mov rax,qword ptr [rsp+0x60]
mov qword ptr [r11+24],rax
mov rax,qword ptr [rsp+0x68]
mov qword ptr [r11+32],rax
mov rax,qword ptr [rsp+0x70]
mov qword ptr [r11+40],rax
mov rax,qword ptr [rsp+0x78]
mov qword ptr [r11+48],rax
mov rax,qword ptr [rsp+0x80]
mov qword ptr [r11+56],rax
movdqu xmmword ptr [r11+64],xmm0
mov rax,qword ptr [rsp+0x30]
mov qword ptr [r11+80],rax
mov rax,qword ptr [rsp+0x38]
mov qword ptr [r11+88],rax
mov rax,qword ptr gs:[0x48]
mov qword ptr [r11+120],rax
{'''mov rax,qword ptr [rsp+0x98]
mov qword ptr [r11+96],rax
mov qword ptr [r11+104],rsi
mov qword ptr [r11+112],r12
mov rax,qword ptr [rsp+0x60]
mov rcx,qword ptr [rax]
mov qword ptr [r11+128],rcx
mov rcx,qword ptr [rax+8]
mov qword ptr [r11+136],rcx''' if kind=='hp' else ''}
mov rcx,rdx
rdtsc
mov dword ptr [r11+144],eax
mov dword ptr [r11+148],edx
mov rdx,rcx
mov qword ptr [r11],rdx
mov qword ptr [r10],rdx
chain_unlock:
mov dword ptr [r10+12],0
jmp chain_done
chain_busy:
lock inc qword ptr [r10+16]
chain_done:
pop r11
pop r10
pop r9
pop r8
pop rdx
pop rcx
pop rax
popfq
lea rsp,[rsp+0x68]
ret
''' + ('' if panel else 'native_target:\n.quad 0x1111111111111111\n')

def fixture_original():
 return '''
mov qword ptr [rcx+0x10],rdx
mov qword ptr [rcx+0x18],r8
mov qword ptr [rcx+0x20],r9
pushfq
pop qword ptr [rcx+0x28]
mov qword ptr [rcx+0x30],rax
mov qword ptr [rcx+0x38],r10
mov qword ptr [rcx+0x40],r11
inc qword ptr [rcx]
movd xmm0,dword ptr [rcx+8]
''' + '\n'.join(f'movdqu xmm{i},xmmword ptr [rcx+{0x50+(i-1)*16}]' for i in range(1,6)) + '''
mov rax,0x8123456789abcdef
mov rcx,0x1122334455667788
mov rdx,0x2233445566778899
mov r8,0x33445566778899aa
mov r9,0x445566778899aabb
mov r10,0x5566778899aabbcc
mov r11,0x66778899aabbccdd
cmp rax,rax
stc
ret
'''

def fixture_driver(hp=False):
 # Windows x64 fixture: capture every post-call GPR/flags/XMM, preserving
 # the managed caller's nonvolatile registers. Original receives 4 args.
 nonvolatile=['rbx','rbp','rsi','rdi','r12','r13','r14','r15']
 regs=['rax','rcx','rdx','rbx','rbp','rsi','rdi','r8','r9','r10','r11','r12','r13','r14','r15']
 code='\n'.join('push '+r for r in nonvolatile)+'\nlea rsp,[rsp-0xe8]\n'
 code+='\n'.join(f'movdqu xmmword ptr [rsp+{0x20+(i-6)*16}],xmm{i}' for i in range(6,16))
 code+='''
mov qword ptr [rsp+0xc0],rdx
mov qword ptr [rsp+0xc8],rcx
mov qword ptr [rsp+0xd0],r8
mov qword ptr [rsp+0xd8],r9
'''
 code+='\n'.join(f'pcmpeqd xmm{i},xmm{i}\npslld xmm{i},{i}' for i in range(16))+'\n'
 code+='\n'.join(f'mov {r},{0x11110000+i}' for i,r in enumerate(nonvolatile))
 code+='''
mov rcx,qword ptr [rsp+0xc8]
mov rdx,0x1234
mov r8,0x5678
mov r9,0x9abc
mov r10,qword ptr [rsp+0xd8]
mov r11,0x778899aabbccddee
mov rax,0x8899aabbccddeeff
cmp rax,rax
stc
call qword ptr [rsp+0xd0]
pushfq
'''
 code+='\n'.join('push '+r for r in regs)+'\n'
 code+='mov rdi,qword ptr [rsp+0x140]\n'
 for n in range(16): code+=f'mov rax,qword ptr [rsp+{n*8}]\nmov qword ptr [rdi+{n*8}],rax\n'
 code+='\n'.join(f'movdqu xmmword ptr [rdi+{128+i*16}],xmm{i}' for i in range(16))+'\n'
 code+='lea rsp,[rsp+0x80]\n'
 code+='\n'.join(f'movdqu xmm{i},xmmword ptr [rsp+{0x20+(i-6)*16}]' for i in range(6,16))+'\n'
 code+='lea rsp,[rsp+0xe8]\n'+'\n'.join('pop '+r for r in reversed(nonvolatile))+'\nret\n'
 if hp: code=code.replace('mov rdx,0x1234\nmov r8,0x5678','lea rdx,[rcx+0xd0]\nlea r8,[rcx+8]')
 return code

def main():
 p=pathlib.Path(__file__);raw=bytes(Ks(KS_ARCH_X86,KS_MODE_64).asm(code)[0]);sha=hashlib.sha256(p.read_text(encoding='utf-8').replace('\r\n','\n').encode('utf-8')).hexdigest().upper()
 damage=bytes(Ks(KS_ARCH_X86,KS_MODE_64).asm(damage_code)[0])
 extra=''
 for name,asm in [('ChainPanelCode',chain_code('panel')),('ChainPhysicalCode',chain_code('physical')),('ChainHpCode',chain_code('hp')),('ChainFixtureOriginal',fixture_original()),('ChainFixtureDriver',fixture_driver()),('ChainFixtureHpDriver',fixture_driver(True))]:
  blob=bytes(Ks(KS_ARCH_X86,KS_MODE_64).asm(asm)[0])
  extra+=' public const string '+name+'="'+blob.hex().upper()+'";\n'
 (p.parent/'FormulaProbeStub.cs').write_text('// Generated by build_formula_probe_stub.py SHA256: '+sha+'\nstatic class FormulaProbeStub {\n public const string Code="'+raw.hex().upper()+'";\n public const string DamageCode="'+damage.hex().upper()+'";\n'+extra+'}\n',encoding='utf-8')
if __name__=='__main__':main()
