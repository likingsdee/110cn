"""Explicit LocalGmApc/v1 receive bridge for the pinned x64 client.

Reuse native compact opcode41 (49395B0), including its CRC/seed cipher,
40-byte APC body and native registration. No shared AIC resource is modified.
The normal transport router calls on the same engine dispatch boundary.
"""
SOURCE = r"""
cmp r9d,16
jb gm_passthrough
cmp byte ptr [r8],0
jne gm_passthrough
cmp word ptr [r8+1],0x7f43
je gm_feedback
cmp word ptr [r8+1],0x7f42
jne gm_passthrough
cmp r9d,30
jne gm_ignored
cmp dword ptr [r8+3],30
jne gm_ignored
cmp dword ptr [r8+16],0x31435041
jne gm_ignored
cmp word ptr [r8+20],402
jb gm_ignored
cmp word ptr [r8+20],65535
je gm_ignored
cmp dword ptr [r8+22],1
jb gm_ignored
cmp dword ptr [r8+22],80000
ja gm_ignored
cmp byte ptr [r8+26],1
jb gm_ignored
cmp byte ptr [r8+26],100
ja gm_ignored
cmp byte ptr [r8+27],2
ja gm_ignored
push rbx
push rsi
push rdi
push rbp
push r12
push r13
push r14
push r15
sub rsp,0x108
mov r13,r8
mov r12,0x1111111111111111
sub r12,0x3a41c50
lea rax,[r12+0x33795f0]
call rax
test rax,rax
jz gm_failed
mov rbp,rax
mov rcx,rax
lea rax,[r12+0x3a4bed0]
call rax
cmp eax,3
jne gm_failed
mov rcx,rbp
lea rax,[r12+0x3a4c750]
call rax
cmp eax,-1
je gm_failed
mov [rsp+0x98],eax
mov rcx,rbp
lea rax,[r12+0x3a4be40]
call rax
test rax,rax
jz gm_failed
mov rbp,rax
mov rcx,rbp
lea rax,[r12+0x3b7bbb0]
call rax
cmp al,[r13+28]
jne gm_failed
mov rcx,rbp
lea rax,[r12+0x3b7bbc0]
call rax
cmp al,[r13+29]
jne gm_failed
lea rax,[r12+0x3f7c580]
call rax
test rax,rax
jz gm_failed
mov r14,rax
mov r15,[r12+0xa4f6048]
test r15,r15
jz gm_failed
mov rcx,[r15+0x20a050]
test rcx,rcx
jz gm_failed
lea rax,[r12+0x3a329d0]
call rax
test rax,rax
jz gm_failed
mov rbx,rax
mov rcx,rbx
mov edx,0x111
movzx r8d,word ptr [r13+20]
mov r9d,1
lea rax,[r12+0x3e6d9f0]
call rax
test rax,rax
jnz gm_done
mov rcx,rbx
mov edx,0x110
movzx r8d,word ptr [r13+20]
mov r9d,1
lea rax,[r12+0x3e6d9f0]
call rax
test rax,rax
jnz gm_failed
# All optional APC fields, condition count and header flags start empty.
xor eax,eax
mov [rsp+0x40],rax
mov [rsp+0x48],rax
mov [rsp+0x50],rax
mov [rsp+0x58],rax
mov [rsp+0x60],rax
mov [rsp+0x68],rax
mov [rsp+0x70],rax
mov word ptr [rsp+0x41],41
lea rdi,[rsp+0x47]
mov esi,40
mov rcx,rbp
lea rax,[r12+0x3b7c4f0]
call rax
test rax,rax
jz gm_body
cmp byte ptr [rax+0xa08],0
je gm_body
mov ax,[r13+28]
mov [rdi],ax
add rdi,2
add esi,2
gm_body:
mov eax,[r13+22]
mov [rdi],eax
mov al,[r13+26]
mov [rdi+6],al
# Native compact41 reads U16 team at +4 and U8 level override at +6.
mov edx,200
cmp byte ptr [r13+27],1
je gm_body_team
mov edx,100
cmp byte ptr [r13+27],2
je gm_body_team
mov rcx,r14
mov rax,[rcx]
call qword ptr [rax+0x8c0]
mov edx,eax
gm_body_team:
mov [rdi+4],dx
mov word ptr [rdi+7],0x111
mov ax,[r13+20]
mov [rdi+9],ax
mov byte ptr [rdi+17],4
mov word ptr [rdi+23],65535
mov rcx,r14
lea rax,[r12+0x3bd4200]
call rax
cmp eax,65535
ja gm_failed
mov [rdi+11],ax
mov rcx,r14
lea rax,[r12+0x3bd42c0]
call rax
cmp eax,65535
ja gm_failed
mov [rdi+13],ax
mov rcx,r14
lea rax,[r12+0x3bd42f0]
call rax
cmp eax,65535
ja gm_failed
mov [rdi+15],ax
cmp byte ptr [r13+27],0
jne gm_crc
mov rcx,r14
mov rax,[rcx]
call qword ptr [rax+0xf0]
mov [rdi+19],ax
mov rcx,r14
mov rax,[rcx]
call qword ptr [rax+0xf8]
mov [rdi+21],ax
gm_crc:
lea rcx,[rsp+0x47]
mov edx,esi
lea rax,[r12+0x4faf960]
call rax
mov [rsp+0x43],eax
lea rcx,[r12+0xa4f6078]
lea rdx,[r12+0xa4f607c]
lea r8,[rsp+0x78]
lea rax,[r12+0x5070c50]
call rax
mov eax,[rsp+0x78]
imul eax,eax,0x41c64e6d
add eax,0x3039
mov edx,eax
shr edx,16
and edx,0x7ff
shl edx,10
imul eax,eax,0x41c64e6d
add eax,0x3039
mov ecx,eax
shr ecx,16
and ecx,0x3ff
xor edx,ecx
shl edx,10
imul eax,eax,0x41c64e6d
add eax,0x3039
shr eax,16
and eax,0x3ff
xor edx,eax
mov ecx,edx
shr ecx,8
and ecx,7
xor r8d,r8d
gm_encode:
mov al,[rsp+r8+0x47]
xor al,dl
ror al,cl
mov [rsp+r8+0x47],al
inc r8d
cmp r8d,esi
jb gm_encode
mov rax,[r15+0x20a038]
mov [rsp+0x80],rax
mov rax,[r15+0x20a040]
mov [rsp+0x88],rax
mov eax,[r15+0x20a048]
mov [rsp+0x90],eax
mov rcx,r15
xor edx,edx
lea r8,[rsp+0x40]
lea r9d,[rsi+7]
lea rax,[r12+0x49395b0]
call rax
mov rax,[rsp+0x80]
mov [r15+0x20a038],rax
mov rax,[rsp+0x88]
mov [r15+0x20a040],rax
mov eax,[rsp+0x90]
mov [r15+0x20a048],eax
mov rcx,rbx
mov edx,0x111
movzx r8d,word ptr [r13+20]
mov r9d,1
lea rax,[r12+0x3e6d9f0]
call rax
test rax,rax
jz gm_failed
mov rdi,rax
# Compact41 is a replication receiver. An allocated AIC is not proof of
# local AI ownership: +6D8/C0A0 and the control slot gate the native +538 tick.
# This bridge owns newly created GM actors; duplicate frames returned above.
mov eax,[rsp+0x98]
mov [rdi+0x580],eax
mov rcx,rdi
xor edx,edx
xor r8d,r8d
mov r9d,1
lea rax,[r12+0x3ce4ea0]
call rax
cmp qword ptr [rdi+0xbb60],0
je gm_failed
mov edx,200
cmp byte ptr [r13+27],1
je gm_set_team
mov edx,100
cmp byte ptr [r13+27],2
je gm_set_team
mov rcx,r14
mov rax,[rcx]
call qword ptr [rax+0x8c0]
mov edx,eax
gm_set_team:
mov rcx,rdi
mov rax,[rcx]
call qword ptr [rax+0x8b8]
jmp gm_done
gm_failed:
lea r8,[rip+gm_failure_text]
mov rcx,[r12+0xa236fe8]
test rcx,rcx
jz gm_done
mov edx,0x503
xor r9d,r9d
lea rax,[r12+0x4979fd0]
call rax
gm_done:
add rsp,0x108
pop r15
pop r14
pop r13
pop r12
pop rbp
pop rdi
pop rsi
pop rbx
gm_ignored:
mov eax,1
ret
gm_feedback:
cmp r9d,18
jb gm_ignored
cmp r9d,530
ja gm_ignored
test r9b,1
jnz gm_ignored
cmp [r8+3],r9d
jne gm_ignored
mov eax,r9d
cmp word ptr [r8+rax-2],0
jne gm_ignored
sub rsp,0x28
mov rax,0x1111111111111111
sub rax,0x3a41c50
mov rcx,[rax+0xa236fe8]
test rcx,rcx
jz gm_feedback_done
add r8,16
mov edx,0x503
xor r9d,r9d
add rax,0x4979fd0
call rax
gm_feedback_done:
add rsp,0x28
mov eax,1
ret
gm_failure_text:
FAILURE_TEXT
gm_passthrough:
""".replace("FAILURE_TEXT", ".byte " + ",".join(str(b) for b in (
    "APC召唤失败：当前房间已变化、对象编号冲突或客户端缺少对应资源。请检查编号后重试。\0"
).encode("utf-16le")))
