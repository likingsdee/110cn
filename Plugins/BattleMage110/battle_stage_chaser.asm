; The pending set owns only 32 identities, never a reference or a combat value.
; An ordinary launch, object reset or display of an impact retires this marker.
bits 64
default rel
section flight align=1 vstart=0x4d672ae
    jmp flying
    nop
    nop
section impact align=1 vstart=0x4d61347
    jmp burst
    nop
    nop
section born align=1 vstart=0x4d5e5b8
    jmp fresh
    nop
    nop
section fired align=1 vstart=0x4f4ce91
    jmp mark
    times 4 nop
section addon align=1 vstart=0x4d67302
    jmp secondary
    times 3 nop
section stage align=1 vstart=0xde17a00
slots equ $$+(0xca55760-0xde17a00)
cursor equ slots+256
%macro locate 2
    lea r10,[slots]
    mov r11d,32
%%again:
    cmp [r10],%1
    je %2
    add r10,8
    dec r11d
    jnz %%again
%endmacro

mark:
    locate rbx,.found
    cmp dword [rbp+0x7f],0
    jle .resume
    mov r11d,[cursor]
    inc dword [cursor]
    and r11d,31
    lea r10,[slots]
    lea r10,[r10+r11*8]
.found:
    mov qword [r10],0
    cmp dword [rbp+0x7f],0
    jle .resume
    mov [r10],rbx
.resume:
    jmp 0xde1402e                 ; C13 native launch/accounting continuation
fresh:
    locate rdi,.found
    jmp 0xde14000
.found:
    mov qword [r10],0
    jmp 0xde14000

; The [etc motion] list stores 16-byte pairs. Use its last two appended
; slots by adjusting only the local read cursor. The original bounds check,
; shared ownership and setter still run. No writes to the object or vector.
%macro choose 2
    mov rcx,[r14+0x1f0]
    push r10
    push r11
    locate r14,%%found
    jmp %%resume
%%found:
%if %2
    mov qword [r10],0
%endif
    test rcx,rcx
    jz %%resume
    mov r11,[r14+0x1f8]
    sub r11,rcx
    cmp r11,8*16
    je %%known
    cmp r11,12*16
    je %%known
    cmp r11,16*16
    jne %%resume
%%known:
    cmp qword [rcx+r11-32],0
    je %%resume
    cmp qword [rcx+r11-16],0
    je %%resume
    lea rcx,[rcx+r11-64]
%%resume:
    pop r11
    pop r10
    jmp %1
%endmacro
flying:
    choose 0x4d672b5,0
burst:
    choose 0x4d6134e,1

secondary:
    ; Old primitive lists had six entries. Their new eighth entry must
    ; not be mistaken for the optional dark/avatar loop by the old client.
    mov rax,[r14+0x1f8]
    sub rax,[r14+0x1f0]
    cmp rax,8*16
    je 0x4d6736d
    cmp dword [r14+0x29c8],2
    jmp 0x4d6730a
