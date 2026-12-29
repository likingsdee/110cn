; C8.2 -> C8.3, x64. One short-lived local Press request after a posted orb.
; The extra code has no calls or frame of its own. Calls run inside the native
; skill update frame. All addresses are image relative, including the slot.
bits 64
%define REFUSE 0x48bf91e
%define FILL 0x4f4d0af
%define CAST 0x4f8101b
%define SKIP 0x4f81122
%define FIRST 0x38335031
%define AGAIN 0x38335032
%define SLOT 0xca55400
%define EXTRA 0x7467c20
%macro window 2
    section w%1 align=1 vstart=%1
    %assign span %2-%1
%endmacro
%macro finish 0
    times span-($-$$) nop
%endmacro
%macro slot 0
    lea r11, [rel $$ + (SLOT - EXTRA)]
%endmacro

; The C8.1 authenticated stack check has already matched all three return PCs.
window 0x4f4d0dc, 0x4f4d0e2
    jle stalled
finish
window 0x4f622e7, 0x4f622ed
    jz empty
finish

; Preserve eligibility (+2268), key query, +2010 and its exact return PC.
window 0x4f80fe9, 0x4f80fef
    jz inhibited
finish
window 0x4f81012, 0x4f8101b
    jmp poll
finish
window 0x4f8109a, 0x4f810ae
clock:
    call 0x5a14830
    jmp timed
query:
    call rax
    jmp result
finish

window 0x7467c20, 0x7467e60
; +658 is the caller's return PC. +660 is its RSP before the call.
; +40/+44 are outgoing argument scratch above the two-argument call's home area.
empty:
    cmp dword [rsp+0x54], 10
    jne FILL
    cmp dword [rbp+0x6a4], AGAIN
    je REFUSE                      ; lost orb between the two ownership checks
    jmp FILL
stalled:
    cmp dword [rsp+0x54], 10
    jne REFUSE
    test eax, eax
    jnz REFUSE
    cmp dword [rbp+0x6a4], FIRST
    jne REFUSE
    cmp dword [r14+0x13170], 0      ; 4f52e17 increments only after posting
    jle REFUSE
    slot
    mov rax, [r14+0x170]
    test rax, rax
    jz REFUSE
    mov [r11+8], rax
    mov rax, [r14+0x168]
    mov [r11+16], rax
    mov eax, [r14+0x41bc]
    mov [r11+24], eax
    mov eax, [rbp+0x6a0]
    mov [r11+28], eax
    mov dword [r11+32], 32
    mov [r11], r14                 ; compare only, never dereference a saved pointer
    jmp REFUSE                     ; no payment for the pending input

inhibited:
    slot
    cmp [r11], r15
    jne SKIP
discard:
    mov qword [r11], 0
    jmp SKIP

poll:
    slot
    cmp [r11], r15
    je .check
    cmp eax, -1
    je SKIP
.check:
    mov [rsp+0x38], eax
    lea rcx, [r15+0xf0]
    jmp clock
timed:
    mov [rsp+0x40], eax
    slot
    cmp [r11], r15
    jne fresh
    sub eax, [r11+28]              ; unsigned elapsed time, including tick wrap
    cmp eax, 250
    jae expired
    sub dword [r11+32], 1          ; bounded even with a paused clock
    js expired
    mov rax, [r15+0x170]
    cmp [r11+8], rax
    jne expired
    mov rax, [r15+0x168]
    cmp [r11+16], rax
    jne expired
    mov eax, [r15+0x41bc]
    cmp [r11+24], eax
    jne expired
    mov dword [rsp+0x38], 0
    mov rcx, r15
    mov rax, [r15]
    mov rax, [rax+0x558]
    jmp query
result:
    slot
    cmp [r11], r15
    jne SKIP
    cmp dword [rsp+0x38], 0
    jne counted
    test al, al
    jz discard
    mov dword [rsp+0x38], 1
    mov rcx, r15
    xor edx, edx
    lea rax, [rel $$ + (0x4f67e10 - EXTRA)]
    jmp query
counted:
    test eax, eax
    js discard
    jz SKIP                       ; coalesce repeated keys without a second spawn
    mov qword [r11], 0            ; consume before +2010, even if it rejects
    mov dword [rsp+0x44], AGAIN
    jmp CAST
expired:
    mov qword [r11], 0
fresh:
    cmp dword [rsp+0x38], -1
    je SKIP
    mov dword [rsp+0x44], FIRST
    jmp CAST
finish
