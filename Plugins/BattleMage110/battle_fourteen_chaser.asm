; Local battle mage C14. Keep the normal skill's own clock across a
; Super Chaser cast only when the game explicitly copies its long timer.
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
saved equ $$+(0xca55690-0xde17000)
; The stored identity is never dereferenced. Only a fresh +1ec0 result
; may be used to access a skill. Bit 0 indicates that launch completed.
before:
    mov qword [saved], 0
    mov rax, [r15]
    mov rcx, r15
    mov edx, 39
    mov r8d, 1
    call [rax+0x1ec0]
    test rax, rax
    jz .resume
    test al, 1
    jnz .resume
    cmp dword [rax+0xa8], 39
    jne .resume
    ; Do not try to replace permanent or already long skill timers.
    cmp dword [rax+0x1a70], 500
    ja .resume
    lea r10, [saved]
    mov rdx, [rax+0x1a70]           ; duration and absolute expiry
    mov [r10+8], rdx
    mov edx, [rax+0x1a88]           ; earned cooldown credit
    mov [r10+16], edx
    mov edx, [rax+0x1b58]           ; paused clock
    mov [r10+20], edx
    mov rdx, [rax+0x1be4]           ; local clock base and anchor
    mov [r10+24], rdx
    mov [r10], rax
.resume:
    mov edx, 123
    jmp 0x4f818a1

sent:
    ; Only reached after authorization, re-selection and actual dispatch.
    or byte [saved], 1
    or dword [r15+0x130e0], -1
    jmp 0x4f8194f

refresh:
    test rax, rax
    jz 0x4f80637
    lea r10, [saved]
    mov r11, [r10]
    test r11b, 1
    jz .resume
    ; One comparison on the next ordinary refresh. No late writes when
    ; another actor, another skill set or a later regular cast takes over.
    mov qword [r10], 0
    dec r11
    cmp r11, rax
    jne .resume
    cmp dword [rax+0xa8], 39
    jne .resume
    cmp dword [rax+0x1a70], 500
    jle .resume
    ; +1ec0 returns a separate, currently live 123 object. Preserve RAX
    ; across the call and use a private, ABI-aligned home area.
    sub rsp, 0x30
    mov [rsp+0x20], rax
    mov rax, [r15]
    mov rcx, r15
    mov edx, 123
    mov r8d, 1
    call [rax+0x1ec0]
    mov rdx, rax
    mov rax, [rsp+0x20]
    add rsp, 0x30
    test rdx, rdx
    jz .resume
    cmp dword [rdx+0xa8], 123
    jne .resume
    mov ecx, [rdx+0x1a70]
    cmp ecx, [rax+0x1a70]
    jne .resume
    ; Initialization of both deadlines may straddle a clock tick.
    mov ecx, [rdx+0x1a74]
    sub ecx, [rax+0x1a74]
    add ecx, 16
    cmp ecx, 32
    ja .resume
    lea r10, [saved]
    mov rcx, [r10+8]
    mov [rax+0x1a70], rcx
    mov ecx, [r10+16]
    mov [rax+0x1a88], ecx
    mov ecx, [r10+20]
    mov [rax+0x1b58], ecx
    mov rcx, [r10+24]
    mov [rax+0x1be4], rcx
.resume:
    jmp 0x4f805c4
