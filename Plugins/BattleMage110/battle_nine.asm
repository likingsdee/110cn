; C8.3 -> C9. File-backed tail of the current .text page. No persistent state.
bits 64
%macro window 2
    section w%1 align=1 vstart=%1
    %assign span %2-%1
%endmacro
%macro finish 0
    times span-($-$$) nop
%endmacro

; 112: phase 0 posts phase 3 on both vector insertion paths.
; 35/36: retain the original equipment tests and the corresponding data columns.
; 3: retain hurt/down input, add only the standing shortcut for growth type 3.
window 0x4f7e631, 0x4f7e637
    jz stand
finish
window 0x4f7e6ac, 0x4f7e6b4
    jmp hotkey
finish
window 0x4f8620d, 0x4f86213
    call rank
finish
window 0x4f86290, 0x4f86295
    call value
finish
window 0x4f862ea, 0x4f862ef
    call value
finish
window 0x4f86331, 0x4f86336
    call value
finish
window 0x4f8648e, 0x4f86495
    call rank
finish
window 0x4f86510, 0x4f86515
    call value
finish
window 0x4f86569, 0x4f8656e
    call value
finish
window 0x4f86ed5, 0x4f86edb
    call rank
finish
window 0x4f87624, 0x4f8762a
    call rank
finish
window 0x4f8b3d7, 0x4f8b3dd
    call rank
finish
window 0x4f8bc06, 0x4f8bc0d
    mov dword [rbp+0x67], 3
finish
window 0x4f8bc17, 0x4f8bc1d
    mov dword [rdx], 3
finish
window 0x4f8e936, 0x4f8e93c
    call rank
finish
window 0x4f9949c, 0x4f994a2
    call rank
finish
window 0x4f99c86, 0x4f99c8c
    call rank
finish
window 0x4f9a5cd, 0x4f9a5d4
    jmp recovery
finish
window 0x4fa0740, 0x4fa0746
    call rank
finish
window 0x4fa932a, 0x4fa9330
    call rank
finish
window 0x4fb0fb4, 0x4fb0fba
    ja stand_cast
finish

window 0x7467e60, 0x7468000
rank:
    mov rax, [rcx]
    cmp dword [rcx+0x572c], 3
    je .shared
    jmp [rax+0x1e00]
.shared:
    sub rsp, 0x38
    mov [rsp+0x20], rcx
    mov edx, 35
    call [rax+0x1e00]
    mov [rsp+0x28], eax
    mov rcx, [rsp+0x20]
    mov rax, [rcx]
    mov edx, 36
    call [rax+0x1e00]
    cmp eax, [rsp+0x28]
    cmovl eax, [rsp+0x28]
    add rsp, 0x38
    ret

value:
    cmp dword [r8+0x572c], 3
    jne 0x4a221c0
    sub rsp, 0x68
    mov [rsp+0x50], rcx
    mov [rsp+0x58], edx
    mov [rsp+0x60], r8
    mov rcx, r8
    call rank
    mov r8d, eax
    mov r9, [rsp+0x60]
    mov edx, [rsp+0x58]
    mov rcx, [rsp+0x50]
    ; Same trailing parameters as the native 4a221c0 -> 4a21880 wrapper.
    xor eax, eax
    mov dword [rsp+0x20], -1
    mov dword [rsp+0x28], -1
    mov dword [rsp+0x30], 14
    mov [rsp+0x38], rax
    mov [rsp+0x40], rax
    mov [rsp+0x48], al
    call 0x4a21880
    add rsp, 0x68
    ret

%define SKIP 0x4f7e6e3
stand:
    cmp dword [r15+0x572c], 3
    jne SKIP
    cmp dword [r15+0x41bc], 0
    je 0x4f7e637
    jmp SKIP

hotkey:
    mov rcx, rax
    cmp dword [r15+0x41bc], 0
    jne .native
    ; Mirror the two seven-key bars of 4a3aaf0 before trying any command.
    ; Do not consume a normal standing Z press as a hurt-only command.
    mov rdx, [rcx+0xb0]
    mov r8, [rcx+0xb8]
    sub r8, rdx
    cmp r8, 8
    jl SKIP
    movzx edx, word [rdx+6]
    cmp edx, 14
    jae SKIP
    cmp edx, 7
    jb .test
    add edx, 7
.test:
    cmp byte [rcx+rdx+0x6f], 0
    je SKIP
.native:
    mov byte [rsp+0x20], 1
    jmp 0x4f7e6b4

stand_cast:
    cmp dword [rbx+0x572c], 3
    jne 0x4fb145f
    cmp dword [rbx+0x41bc], 0
    je 0x4fb0fba
    jmp 0x4fb145f

recovery:
    cmp dword [r14+0x572c], 3
    jne .store
    xor eax, eax
.store:
    mov [r14+0x1297c], eax
    jmp 0x4f9a5d4
finish
