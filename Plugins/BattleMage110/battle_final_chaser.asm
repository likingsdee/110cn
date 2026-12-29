; Final lab build. Keep the C14 guard alive across a few asynchronous
; updates, and invalidate it if the owner, room, skill or timer changes.
; No change to authorization, target, orb count, costs, or hit consumption.
bits 64
default rel

section ordinary align=1 vstart=0x4f805bf
    jmp refresh
section super align=1 vstart=0x4f8189c
    jmp before
section launched align=1 vstart=0x4f81947
    jmp sent
    times 8-($-$$) nop

section extra align=1 vstart=0xde17000
%define CLOCK 0x5a14830
saved  equ $$+(0xca55690-0xde17000)
stage  equ saved+80
spent  equ $$+(0xca55440-0xde17000)    ; C13 successful ordinary shot
; +0: 39 identity (bits 0 and 1 mark dispatch and observed super timer)
; +8 .. +31: 39's six original fields
; +32: actor  +40: 123 identity  +48: pre-cast or observed 123 timer
; +56: cast tick  +60: last consumed ordinary window
; +64 and +72 (saved only): actor's two room identities on dispatch
; Pointers are identities only. Current live references come from the game.

before:
    ; A denied second request cannot erase an in-flight observation.
    mov qword [stage], 0
    mov rax, [r15]
    mov rcx, r15
    mov edx, 39
    mov r8d, 1
    call [rax+0x1ec0]
    test rax, rax
    jz .resume
    test al, 3
    jnz .resume
    cmp dword [rax+0xa8], 39
    jne .resume
    cmp dword [rax+0x1a70], 500
    ja .resume
    lea r10, [stage]
    mov rdx, [rax+0x1a70]
    mov [r10+8], rdx
    mov edx, [rax+0x1a88]
    mov [r10+16], edx
    mov edx, [rax+0x1b58]
    mov [r10+20], edx
    mov rdx, [rax+0x1be4]
    mov [r10+24], rdx
    mov [r10], rax
    mov [r10+32], r15
    mov rax, [r15]
    mov rcx, r15
    mov edx, 123
    mov r8d, 1
    call [rax+0x1ec0]
    test rax, rax
    jz .cancel
    cmp dword [rax+0xa8], 123
    jne .cancel
    mov [stage+40], rax
    mov rdx, [rax+0x1a70]
    mov [stage+48], rdx
    lea rcx, [r15+0xf0]
    call CLOCK
    mov [stage+56], eax
    mov eax, [spent+24]
    mov [stage+60], eax
.resume:
    mov edx, 123
    jmp 0x4f818a1
.cancel:
    mov qword [stage], 0
    jmp .resume

sent:
    ; This point is reached only after approval and actual dispatch.
    push rax
    push r10
    push r11
    lea r10, [saved]
    lea r11, [stage]
    mov qword [r10], 0
    cmp qword [r11], 0
    je .done
    cmp [r11+32], r15
    jne .done
    mov rax, [r15+0x168]
    test rax, rax
    jz .done
    mov [r10+64], rax
    mov rax, [r15+0x170]
    test rax, rax
    jz .done
    mov [r10+72], rax
%assign k 8
%rep 7
    mov rax, [r11+k]
    mov [r10+k], rax
%assign k k+8
%endrep
    mov rax, [r11]
    or al, 1
    mov [r10], rax
.done:
    mov qword [r11], 0
    pop r11
    pop r10
    pop rax
    or dword [r15+0x130e0], -1
    jmp 0x4f8194f

refresh:
    test rax, rax
    jz .missing
    lea r10, [saved]
    mov r11, [r10]
    test r11b, 1
    jz .resume
    and r11, -4
    cmp r11, rax
    jne .clear
    cmp [r10+32], r15
    jne .clear
    mov r11, [r15+0x168]
    cmp r11, [r10+64]
    jne .clear
    mov r11, [r15+0x170]
    cmp r11, [r10+72]
    jne .clear
    mov r11d, [spent+24]
    cmp r11d, [r10+60]
    jne .clear
    cmp dword [rax+0xa8], 39
    jne .clear

    ; Keep the 39 pointer across calls. Bound the check to one 1500 ms
    ; hit window on the actor's own (pausable) clock.
    sub rsp, 0x30
    mov [rsp+0x20], rax
    lea rcx, [r15+0xf0]
    call CLOCK
    sub eax, [saved+56]
    cmp eax, 1500
    jae .expired
    mov rax, [r15]
    mov rcx, r15
    mov edx, 123
    mov r8d, 1
    call [rax+0x1ec0]
    mov rdx, rax
    mov rax, [rsp+0x20]
    add rsp, 0x30
    lea r10, [saved]
    test rdx, rdx
    jz .clear
    cmp rdx, [r10+40]
    jne .clear
    cmp dword [rdx+0xa8], 123
    jne .clear
    mov rcx, [rdx+0x1a70]
    test byte [r10], 2
    jnz .anchored
    ; At most one post-launch timer generation. Do not mistake the
    ; previous, already expired super timer for the new launch.
    cmp rcx, [r10+48]
    je .unchanged
    cmp ecx, 500
    jle .clear
    mov [r10+48], rcx
    or byte [r10], 2
.anchored:
    cmp rcx, [r10+48]
    jne .clear
    cmp dword [rax+0x1a70], 500
    jle .unchanged
    cmp ecx, [rax+0x1a70]
    jne .clear
    ; A delayed copy must have the *original* deadline, allowing only
    ; the same one-tick tolerance as C14. Never erase an unrelated lock.
    mov ecx, [rdx+0x1a74]
    sub ecx, [rax+0x1a74]
    add ecx, 16
    cmp ecx, 32
    ja .clear
    mov qword [r10], 0
    mov rcx, [r10+8]
    mov [rax+0x1a70], rcx
    mov ecx, [r10+16]
    mov [rax+0x1a88], ecx
    mov ecx, [r10+20]
    mov [rax+0x1b58], ecx
    mov rcx, [r10+24]
    mov [rax+0x1be4], rcx
    jmp .resume
.unchanged:
    ; Only a byte-identical normal timer may stay pending. A real cast,
    ; adjustment, credit or pause abandons the old observation.
    mov rcx, [rax+0x1a70]
    cmp rcx, [r10+8]
    jne .clear
    mov ecx, [rax+0x1a88]
    cmp ecx, [r10+16]
    jne .clear
    mov ecx, [rax+0x1b58]
    cmp ecx, [r10+20]
    jne .clear
    mov rcx, [rax+0x1be4]
    cmp rcx, [r10+24]
    je .resume
.clear:
    mov qword [saved], 0
.resume:
    jmp 0x4f805c4
.expired:
    mov rax, [rsp+0x20]
    add rsp, 0x30
    jmp .clear
.missing:
    mov qword [saved], 0
    jmp 0x4f80637
