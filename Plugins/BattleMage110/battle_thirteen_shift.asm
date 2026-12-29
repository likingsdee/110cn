; C12 -> C13, female mage Phase Shift (3), Battle Mage passive (416).
; Rel32 only. No persistent actor data and no change to the six state arguments.
bits 64
%macro window 2
    section w%1 align=1 vstart=%1
    %assign span %2-%1
%endmacro
%macro finish 0
    times span-($-$$) nop
%endmacro

window 0x4f7e631, 0x4f7e637
    jz stand
finish
window 0x4f9a2e5, 0x4f9a2eb
    jmp spawn
finish
window 0x4f9a564, 0x4f9a56a
    jmp timing
finish
window 0x4f9a5cd, 0x4f9a5d4
    ; Replace C9's unconditional growth-type 3 zero with the original store.
    mov [r14+0x1297c], eax
finish
window 0x4fb0fb4, 0x4fb0fba
    ja stand_cast
finish

section extra align=1 vstart=0xde12000
; RCX actor -> RAX passive skill object, or null. Read the real rank even if
; skill 416 exists in the tree. A missing skill must preserve ordinary Shift.
passive:
    xor eax, eax
    cmp dword [rcx+0x5720], 3
    jne .return
    cmp dword [rcx+0x572c], 3
    jne .return
    sub rsp, 0x38
    mov [rsp+0x20], rcx
    mov rax, [rcx]
    mov edx, 416
    call [rax+0x1e00]
    mov rcx, [rsp+0x20]
    add rsp, 0x38
    test eax, eax
    jle .missing
    mov rax, [rcx]
    mov edx, 416
    mov r8d, 1
    jmp [rax+0x1ec0]
.missing:
    xor eax, eax
.return:
    ret

; The ordinary hurt/down branches fall through at both sites. C9's shortcut
; filtering and the original skill 3 availability/MP/CD check stay in place.
stand:
    cmp dword [r15+0x41bc], 0
    jne 0x4f7e6e3
    mov rcx, r15
    call passive
    test rax, rax
    jnz 0x4f7e637
    jmp 0x4f7e6e3
stand_cast:
    cmp dword [rbx+0x41bc], 0
    jne 0x4fb145f
    mov rcx, rbx
    call passive
    test rax, rax
    jnz 0x4fb0fba
    jmp 0x4fb145f

; Reuse the original caller's local-player check. A remote character must
; never create a second copy of the doll or self-apply a duplicate effect.
spawn:
    jz 0x4f9a35d
    mov rcx, r14
    call passive
    test rax, rax
    jz .ordinary
    ; Retain the native vector length guard for argument 5 (doll rank).
    mov rdx, [r13+0x10]
    sub rdx, [r13+8]
    sar rdx, 2
    cmp rdx, 5
    jbe 0x4f9a856
    mov rcx, rax
    call apply_speed
    jmp 0x4f9a35d
.ordinary:
    lea rcx, [rbp-0x10]
    jmp 0x4f9a2eb

; Avoid both the immediate invulnerability and its delayed clear. Preserve
; the vector guard, teleport and ordinary Shift's exact recovery duration.
timing:
    mov rcx, r14
    call passive
    test rax, rax
    jz .ordinary
    mov rax, [r13+0x10]
    sub rax, [r13+8]
    sar rax, 2
    cmp rax, 4
    jbe 0x4f9a84a
    xor eax, eax
    jmp 0x4f9a5cd
.ordinary:
    mov word [rsp+0x20], r15w
    jmp 0x4f9a56a

; Match 23001's native pickup at 0x4d6a19b..0x4d6a3ae. Only the duration,
; attack speed and move speed columns exist on the one-level passive.
%macro read_column 1
    mov byte [rsp+0x48], 0
    mov qword [rsp+0x40], 0
    mov qword [rsp+0x38], 0
    mov dword [rsp+0x30], 14
    mov dword [rsp+0x28], -1
    mov dword [rsp+0x20], -1
    xor r9d, r9d
    mov r8d, 1
    mov edx, %1
    mov rcx, rdi
    call 0x4a21880
%endmacro
%macro add_speed 2
    read_column %1
    movaps xmm3, xmm0
    xor r8d, r8d
    mov edx, %2
    mov rcx, rbx
    mov rax, [rbx]
    call [rax+0x498]
%endmacro
apply_speed:
    push rbx
    push rdi
    sub rsp, 0x78
    mov rdi, rcx
    mov ecx, 0x62
    call 0x381a6d0
    test rax, rax
    jz .done
    mov rbx, rax
    read_column 0
    cvttss2si edx, xmm0
    mov rcx, rbx
    mov rax, [rbx]
    call [rax+0x148]
    add_speed 1, 0xb
    add_speed 2, 0xa
    xorps xmm0, xmm0
    movdqu [rsp+0x58], xmm0
    lea rcx, [rsp+0x58]
    mov [rsp+0x20], rcx
    mov dword [rsp+0x28], 10
    mov dword [rsp+0x30], -1
    mov qword [rsp+0x38], 0
    mov dword [rsp+0x40], 0
    mov r9d, 1
    mov r8, r14
    mov rdx, r14
    mov rcx, rbx
    mov rax, [rbx]
    call [rax+0x138]
.done:
    add rsp, 0x78
    pop rdi
    pop rbx
    ret
