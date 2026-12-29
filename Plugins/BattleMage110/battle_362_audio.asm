; Exticion animation offsets use an MSVC wstring at +8 on this client.
; 34.3.6.2 1e8642f..1e86537 chooses one of two effects at each offset.
; Reuse the old dereference/get-direction helper and the existing sound tail.
bits 64
default rel
section redirect align=1 vstart=0x1661289
    jmp dispatch
    nop
    nop
section audio align=1 vstart=0xde1f000
dispatch:
    cmp qword [rdi+0x18],17
    jne .other
    cmp qword [rdi+0x20],17
    jb .other
    mov r8,[rdi+8]
    test r8,r8
    jz .other
    lea rcx,[prefix]
    xor eax,eax
.check:
    movzx edx,word [rcx+rax*2]
    cmp [r8+rax*2],dx
    jne .other
    inc eax
    cmp eax,16
    jb .check
    movzx eax,word [r8+32]
    cmp eax,'1'
    je .first
    cmp eax,'2'
    jne .other
    mov rcx,r13
    call 0x406aec0
    cmp eax,1
    lea rax,[right2]
    lea rcx,[left2]
    cmovne rax,rcx
    jmp 0x16613df
.first:
    mov rcx,r13
    call 0x406aec0
    cmp eax,1
    lea rax,[right1]
    lea rcx,[left1]
    cmovne rax,rcx
    jmp 0x16613df
.other:
    lea rcx,[rel $$+(0x78f3260-0xde1f000)]
    jmp 0x1661290
times (-($-$$)) & 1 db 0
prefix: dw __utf16__('direction sound ')
right1: dw __utf16__('PRECENCIA_EXTICION_1_RIGHT'),0
left1:  dw __utf16__('PRECENCIA_EXTICION_1_LEFT'),0
right2: dw __utf16__('PRECENCIA_EXTICION_2_RIGHT'),0
left2:  dw __utf16__('PRECENCIA_EXTICION_2_LEFT'),0
