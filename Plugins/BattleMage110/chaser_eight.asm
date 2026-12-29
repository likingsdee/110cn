; C8 test client, x64. All windows use existing mage instruction ranges.
; build_chaser_eight.py verifies the C7 input and assembles a bounded local delta.
bits 64
%define COUNT_OWNED 0x4f67e10
%define GENERATE 0x4f520f0
%define LAUNCH 0x4f4c9b0
%define POWER 0x4a1ac80
%define INITIALIZE_CAST 0x4ea3a90
%define INPUT 0x4a3aaf0
%define FINISH 0x4f8195c
%define PRESS_NEXT 0x4f810ae
%define PRESS_SKIP 0x4f81122
%define TARGET 0x130d8
%define UNTIL 0x130e0

%macro window 2
    section w%1 align=1 vstart=%1
    %assign span %2-%1
%endmacro
%macro finish 0
    times span-($-$$) nop
%endmacro
%macro authorize 2
    mov edx, %1
    lea rcx, [rbp+%2]
    call INITIALIZE_CAST
    mov rax, [r15]
    lea rdx, [rbp+%2]
    mov rcx, r15
    call [rax+0x2010]
    test al, al
%endmacro

; The original two launch callers explicitly pass zero in argument five.
; A positive fifth argument is the C8 power for a single group of 2..9.
window 0x4f4cc86, 0x4f4cca0
    xor edi, edi
    mov r15d, edi
    cmp dword [rbp+0x7f], edi
    jle .ordinary
    lea ebx, [rdi+1]
.ordinary:
    ; EBX starts at 1 and the preceding CMOVG can only raise it.
    movsxd rax, ebx
    mov [rbp-9], rax
    mov esi, edi
finish

window 0x4f4ce79, 0x4f4ce7e
    jmp identify
finish

; Retain the vector proxy release at 0x4f4d081. The same element-release
; helper is already verified by C6. No object or global state stores a mode.
window 0x4f4d02f, 0x4f4d081
    lea rcx, [rbp-0x29]
    call 0x154fc0
    jmp 0x4f4d081
identify:
    mov edx, 39
    cmp dword [rbp+0x7f], 0
    jle .resume
    mov edx, 123
    mov ecx, [rbp+0x7f]
    mov [rbx+0x1f98], ecx
    mov dword [rbx+0x2a60], 0x3fc00000
.resume:
    jmp 0x4f4ce7e
factor:
    ; Leaves the skill pointer in RCX. Test coefficient (18+n)/20.
    lea eax, [rdi+18]
    cvtsi2ss xmm2, eax
    mov eax, 0x3d4ccccd
    movd xmm1, eax
    mulss xmm2, xmm1
    ret
finish

; The number of balls no longer grays out Press and Super. Keep skill
; prerequisites, action eligibility, cooldown and resource checks.
window 0x4f62294, 0x4f622ba
    mov r8b, 1
    call 0x48a8440
    mov r8b, 1
finish
window 0x4f6287f, 0x4f62883
    mov r8b, 1
finish

; The mage hit callback may also be reached without the old 40 buff.
; Keep its target, hit-kind and local-owner predicates. A valid learned 320
; hit uses one generation path, never both the helper and the old skill tail.
window 0x4f7168e, 0x4f7176d
    movzx ebp, r9b
    mov r14, rdx
    test r14, r14
    jz .end
    test bpl, bpl
    jnz .end
    mov rax, [rsi]
    call [rax+0x558]
    test al, al
    jz .end
    mov rax, [rsi]
    mov rcx, rsi
    call [rax+0x1160]
    cmp eax, 3
    jne .old
    mov rcx, rsi
    mov rdx, r14
    mov rax, [rcx]
    call [rax+0xa18]
    test al, al
    jz .end
    mov eax, [rsi+0x41bc]
    cmp eax, 38
    je .exclude
    cmp eax, 98
    je .exclude
    cmp eax, 60
    je .exclude
    cmp eax, 104
    je .exclude
    cmp eax, 181
    je .exclude
    cmp eax, 183
    je .exclude
    cmp eax, 189
    je .exclude
    mov rcx, rsi
    mov rax, [rcx]
    mov edx, 320
    call [rax+0x1e00]
    test eax, eax
    jg .active
.old:
    jmp 0x4f7176d
.end:
    jmp 0x4f71b0d
.exclude:
    or dword [rsi+UNTIL], -1
    mov [rsi+TARGET], r15
    jmp 0x4f71b06
.active:
    mov rcx, rsi
    mov rax, [rcx]
    mov edx, 39
    call [rax+0x1e00]
    test eax, eax
    jle .generate
    mov rcx, rsi
    mov rdx, r14
    call 0x4f91260
.generate:
    mov rcx, rsi
    mov edx, 1000
    call 0x4f525a0
    jmp 0x4f71b06
finish

; The held-launch test reads one snapshot of the action. Both hotkeys
; enter the same validation for 39 and share a single cooldown.
window 0x4f80687, 0x4f806f3
    mov rax, [r15]
    mov rcx, r15
    call [rax+0x218]
    cmp eax, 39
    je .yes
    cmp eax, 57
    je .yes
    cmp eax, 37
    je .yes
    cmp eax, 97
    je .yes
    cmp eax, 102
    je .yes
    cmp eax, 100
    sete al
    jmp held_done
.yes:
    mov al, 1
    jmp held_done
alias320:
    mov rax, [r15]
    mov rcx, r15
    call [rax+0x2188]
    mov rcx, rax
    mov byte [rsp+0x20], 1
    xor r9d, r9d
    lea r8, [r15+0x14040]
    mov edx, 320
    call INPUT
    cmp eax, -1
    jne 0x4f8077a
    jmp 0x4f807fe
held_done:
finish
window 0x4f80771, 0x4f8077a
    test dil, dil
    jz alias320
finish

; Press uses the original 38/98 action path, with one refill on empty.
window 0x4f8101b, 0x4f810ae
    authorize 10, 0x8e0
    jz PRESS_SKIP
    call owned
    test eax, eax
    jg PRESS_NEXT
    call supply
    call owned
    test eax, eax
    jle PRESS_SKIP
    jmp PRESS_NEXT
owned:
    xor edx, edx
    mov rcx, r15
    jmp COUNT_OWNED
supply:
    ; Tail call from the input frame. The return address shifts stack args by 8.
    mov rcx, r15
    mov edx, 4
    xor r8d, r8d
    mov r9d, 100
    mov dword [rsp+0x28], -1
    mov dword [rsp+0x30], -1
    jmp GENERATE
finish

; Use the existing 123 key without replacing the current held command.
; R15=actor. The original input permission check precedes this window.
window 0x4f81849, 0x4f8195c
    xor r8d, r8d
    mov edx, 123
    call INPUT
    cmp eax, -1
    je 0x4f81961
    ; Require a live enemy inside the original hit window.
    cmp dword [r15+UNTIL], -1
    je .stop
    lea rcx, [r15+0xf0]
    call 0x5a14830
    cmp eax, [r15+UNTIL]
    jge .stop
    mov rcx, [r15+TARGET]
    test rcx, rcx
    jz .stop
    mov rax, [rcx]
    mov r8b, 1
    xor edx, edx
    call [rax+0xd90]
    test al, al
    jz .stop
    authorize 123, 0x810
    jnz .approved
.stop:
    jmp FINISH
.approved:
    call owned
    mov edi, 2
    sub edi, eax
    jle .ready
.fill:
    call supply
    dec edi
    jnz .fill
    call owned
    cmp eax, 2
    jl .stop
.ready:
    mov edi, 9
    cmp eax, edi
    cmovl edi, eax
    mov rax, [r15]
    mov rcx, r15
    mov edx, 123
    mov r8b, 1
    call [rax+0x1ec0]
    test rax, rax
    jz .stop
    mov rcx, rax
    ; Read original 123 level column 0 with the current player as the owner.
    call factor
    xor edx, edx
    or r9d, -1
    mov [rsp+0x20], r15
    mov [rsp+0x28], r9d
    call POWER
    test eax, eax
    jle .stop
    mov [rsp+0x20], eax
    mov rcx, r15
    mov rdx, [r15+TARGET]
    xor r8d, r8d
    mov r9d, edi
    call LAUNCH
    or dword [r15+UNTIL], -1
    xor eax, eax
    mov [r15+TARGET], rax
finish

window 0x4f91636, 0x4f9163a
    mov r8d, esi
finish
window 0x4f9175c, 0x4f9175e
    ; Preserve the existing mode-dependent DIL at 0x4f91765.
finish
