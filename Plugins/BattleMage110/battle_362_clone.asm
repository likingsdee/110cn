; Win64 EAX = make_copy(RCX = extended stage state). A valid result owns one
; weak reference at +278h. No hit, control or attack functions are called.
; 34.3.6.2: 01e85b19, 049377f0 (mode 0), 01e84f20.
; Stage: 04069f10 (filters), 0053dd60 (animation and world ABI).
bits 64
org 0xDE20000
default rel

%define outref 0x278
%define candidates 0x40
%define src 0x60
%define dest 0x70
%define pass 0x80
%define temp 0x90
%define xyz 0xa0
%define ok 0xb0

%macro vcall 2
    mov rcx, %1
    mov rax, [rcx]
    call qword [rax+%2]
%endmacro

; The two by-value animation arguments are consumed by Stage.
%macro copy_shared 2
    mov rdx, [%1+8]
    test rdx, rdx
    jz %%copy
    lock inc dword [rdx+8]
%%copy:
    movdqu xmm0, [%1]
    movdqa [rsp+%2], xmm0
%endmacro

; Scratch RBX. Called after the candidates vector is gone.
%macro drop 1
    mov rbx, [rsp+%1+8]
    pxor xmm0, xmm0
    movdqa [rsp+%1], xmm0
    test rbx, rbx
    jz %%end
    lock dec dword [rbx+8]
    jnz %%end
    vcall rbx, 0
    lock dec dword [rbx+12]
    jnz %%end
    vcall rbx, 8
%%end:
%endmacro

make_copy:
    push rbx
    push rsi
    push rdi
    push r12
    push r13
    push r14
    push r15
    sub rsp, 0xc0
    mov dword [rsp+ok], 0
    mov r15, rcx
    test rcx, rcx
    jz .exit
    mov rax, [rcx+outref]
    or rax, [rcx+outref+8]
    or rax, [rcx+outref+16]
    jnz .exit
    call 0x406e4d0
    test al, al
    jz .exit
    lea rcx, [r15+0x60]
    call 0x1e58e0
    mov rdi, rax
    test rax, rax
    jz .exit
    mov rcx, r15
    call 0x406b540
    mov r12, rax
    test rax, rax
    jz .exit

    mov edx, 5
    vcall r15, 0x618
    mov r13d, eax
    mov rcx, r15
    call 0x406dd10
    mov r14d, eax
    mov rcx, r15
    call 0x406dcd0
    mov r8d, eax
    mov r9d, r14d
    lea rdx, [rsp+candidates]
    mov rcx, r12
    mov [rsp+0x20], r13d
    mov [rsp+0x28], rdi
    mov qword [rsp+0x30], 0
    mov qword [rsp+0x38], 0
    call 0x4948ce0

    ; The actual 398 vtable maps +7e0h to xor al,al; ret. This disables
    ; Stage's optional tie override, giving 04937a79's mode-0 comparison.
    mov rcx, r15
    lea rdx, [rsp+candidates]
    call 0x4069f10
    mov rsi, rax

    ; Stage vector of raw pointers + iterator proxy (0058bf51).
    mov rcx, [rsp+candidates+8]
    test rcx, rcx
    jz .proxy
    mov rdx, [rsp+candidates+24]
    sub rdx, rcx
    cmp rdx, 0x1000
    jb .small
    add rdx, 0x27
    mov rcx, [rcx-8]
.small:
    call 0x5a4ee40
.proxy:
    mov rcx, [rsp+candidates]
    test rcx, rcx
    jz .ready
    mov edx, 0x10
    call 0x5a4ee40
.ready:
    test rsi, rsi
    jz .exit
    mov rcx, rsi
    call 0x3de36f0
    test rax, rax
    jz .exit
    mov edx, 13
    vcall rsi, 0xb00
    test al, al
    jnz .exit
    xor edx, edx
    mov r8d, 1
    vcall rsi, 0xd90
    test al, al
    jz .exit

    lea rdx, [rsp+src]
    xor r8d, r8d
    vcall rsi, 0x11e0
    cmp qword [rsp+src], 0
    jne .animate
    drop src
    lea rdx, [rsp+src]
    vcall rsi, 0x11d0
    cmp qword [rsp+src], 0
    jne .animate
    drop src
    vcall rsi, 0x378
    test rax, rax
    jz .exit
    copy_shared rax, src
    cmp qword [rsp+src], 0
    je .release_src

.animate:
    lea rcx, [rsp+dest]
    call 0x34a5f20
    cmp qword [rsp+dest], 0
    je .release_dest
    copy_shared rsp+src, pass
    mov rcx, [rsp+dest]
    lea rdx, [rsp+temp]
    lea r8, [rsp+pass]
    mov r9d, 1
    call 0x56c7e80
    drop temp
    mov ecx, 0x768
    call 0x5a4ed80
    test rax, rax
    jz .release_dest
    mov rcx, rax
    copy_shared rsp+dest, pass
    lea rdx, [rsp+pass]
    xor r8d, r8d
    xor r9d, r9d
    call 0x4711d70
    mov r14, rax
    test rax, rax
    jz .release_dest

    vcall r14, 0x78
    mov dword [rax+8], 1
    vcall rsi, 0x2d0
    mov edx, eax
    vcall r14, 0x2c8
    lea rdx, [rsp+xyz]
    mov rcx, rsi
    call 0x4720d70
    mov rdx, rax
    vcall r14, 0x1b8
    ; Lifetime is controlled by the awakening timeline. Do not install
    ; 0053e042's unrelated 1500 ms timeout or its +2f0h container.
    mov rcx, r14
    mov edx, 1
    call 0x472aae0
    mov rcx, r14
    mov edx, 1
    call 0x472a9d0
    mov rcx, r12
    mov rdx, rdi
    mov r8d, 2
    xor r9d, r9d
    mov [rsp+0x20], r14
    mov qword [rsp+0x28], 0
    mov qword [rsp+0x30], 0
    mov qword [rsp+0x38], 1
    call 0x49492b0
    mov rcx, r15
    mov rdx, r14
    mov r8d, 1
    call 0x40734c0
    mov edx, 1
    mov r8d, -1
    xor r9d, r9d
    vcall r14, 0x460
    lea rdx, [r14+0x30]
    lea rcx, [r15+outref]
    call 0x5a14f20
    lea rcx, [r15+outref]
    call 0x1e58e0
    cmp rax, r14
    sete byte [rsp+ok]
.release_dest:
    drop dest
.release_src:
    drop src
.exit:
    mov eax, [rsp+ok]
    add rsp, 0xc0
    pop r15
    pop r14
    pop r13
    pop r12
    pop rdi
    pop rsi
    pop rbx
    ret
