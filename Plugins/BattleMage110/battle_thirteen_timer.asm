; C13 offline PvE. Track only the ordinary / Super Chaser launch path.
; The list contains identities, never retained references to dereference.
bits 64
default rel
section launch align=1 vstart=0x4f4ce91
    jmp mark
    times 9-($-$$) nop
section hit align=1 vstart=0x4d5ffb6
    jmp contact
    times 8-($-$$) nop
section reset align=1 vstart=0x4a321f7
    jmp started
    times 7-($-$$) nop
section fresh align=1 vstart=0x4d5e5b8
    jmp reused
    times 7-($-$$) nop

section extra align=1 vstart=0xde14000
state equ $$+(0xca55460-0xde14000)    ; owner, skill, elapsed credit, cursor
pending equ state+32                 ; 32 pairs (projectile, actor)
reused:
    ; A despawned projectile may never deliver a collision callback.
    mov [rdi+0x29e0], r15
    lea r10, [pending]
    mov r11d, 32
.scan:
    cmp [r10], rdi
    jne .next
    mov [r10], r15
    mov [r10+8], r15
.next:
    add r10, 16
    dec r11d
    jnz .scan
    jmp 0x4d5e5bf
mark:
    ; Preserve all native arguments including EDX (skill source).
    lea r10, [pending]
    mov r11d, 32
.scan:
    cmp [r10], rbx
    je .save
    add r10, 16
    dec r11d
    jnz .scan
    mov r11d, [state+20]
    inc dword [state+20]
    and r11d, 31
    shl r11d, 4
    lea r10, [pending]
    add r10, r11
.save:
    mov [r10], rbx
    mov [r10+8], r12
    mov rcx, rbx
    call [rdi+0x5c0]
    jmp 0x4f4ce9a

started:
    ; Primary timer initialization only. Engine adjustments can change
    ; expiry and clear +1a88 mid-cycle, neither replenishes the 40s budget.
    mov [rbx+0x1a70], r14d
    cmp [state+8], rbx
    jne .done
    mov dword [state+16], 0
.done:
    jmp 0x4a321fe

contact:
    ; After the native state, target, R9B and local ownership checks.
    test rdi, rdi
    jz .resume
    mov rax, [rbx+0x2a70]
    test rax, rax
    jz .resume
    cmp dword [rax+8], 0
    je .resume
    mov rcx, [rbx+0x2a78]
    test rcx, rcx
    jz .resume
    sub rcx, 0x30                   ; same base adjustment as 04d5ff49
    lea r10, [pending]
    mov r11d, 32
.scan:
    cmp [r10], rbx
    je .found
    add r10, 16
    dec r11d
    jnz .scan
    jmp .resume
.found:
    cmp [r10+8], rcx
    jne .resume
    mov qword [r10], 0              ; consume before any reentrant calls
    mov qword [r10+8], 0
    cmp dword [rcx+0x5720], 3
    jne .resume
    cmp dword [rcx+0x572c], 3
    jne .resume
    call credit
.resume:
    xorps xmm0, xmm0
    movdqu [rbp-0x28], xmm0
    jmp 0x4d5ffbe

credit:
    push rsi
    push rdi
    sub rsp, 0x28
    mov rsi, rcx
    mov rax, [rcx]
    mov edx, 397
    call [rax+0x1e00]
    test eax, eax
    jle .done
    mov rcx, rsi
    mov rax, [rcx]
    mov edx, 397
    mov r8d, 1
    call [rax+0x1ec0]
    test rax, rax
    jz .done
    mov rdi, rax
    mov rcx, rax
    xor edx, edx
    call 0x4a1c790
    test eax, eax
    jle .done
    cmp [state], rsi
    jne .first
    cmp [state+8], rdi
    je .apply
.first:
    mov [state], rsi
    mov [state+8], rdi
    mov dword [state+16], 0
.apply:
    mov edx, 40000
    sub edx, [state+16]
    jle .done
    cmp eax, edx
    cmovb edx, eax
    mov eax, 1000
    cmp edx, eax
    cmova edx, eax
    mov eax, [rdi+0x1a88]
    add eax, edx
    jo .done
    add [state+16], edx
    mov edx, eax
    mov rcx, rdi
    xor r8d, r8d
    call 0x4a32190
.done:
    add rsp, 0x28
    pop rdi
    pop rsi
    ret
