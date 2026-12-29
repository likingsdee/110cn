; C13 PvE skill 3. At 04a2580b RBX is the skill, R15 is the actor,
; RSI the growth-table byte offset, RDI the zero-based clamped rank,
; R14D the base milliseconds. 04a1c116 consumes this BEFORE modifiers.
bits 64
section select align=1 vstart=0x4a2580b
    jmp phase_shift
    nop

section extra align=1 vstart=0xde15000
phase_shift:
    cmp dword [rbx+0xa8], 3          ; only skill index 3
    jne .native
    cmp dword [rbx+0x1b00], 3        ; female mage skill catalogue
    jne .native
    test r12b, r12b                  ; leave the secondary timer alone
    jnz .native
    cmp dword [r15+0x5720], 3
    jne .native
    cmp dword [r15+0x572c], 3
    jne .native
    cmp byte [r15+0xff0d], 0         ; +990 alternate row
    jne .native

    ; Only accept the ordinary 30000..11000 column. A pre-reduced or
    ; special-mode column must not be charged another 5000 ms.
    mov rax, [rbx+rsi+0xa50]         ; rank already checked by 04a25761
    cmp dword [rax], 30000
    jne .native
    cmp r14d, [rax+rdi*4]
    jne .native
    cmp r14d, 11000
    jl .native
    cmp r14d, 30000
    jg .native

    ; Reuse C13's learned-rank + object check including disabled skills.
    ; This branch owns only the 3/416 pair. Resolve the final base once,
    ; without writing to the table or adding credit to a running timer.
    mov rcx, r15
    call 0xde12000
    test rax, rax
    jz .done
    sub r14d, 5000
.done:
    jmp 0x4a2584e
.native:
    mov edx, [rbx+0xedc]            ; original reference skill selector
    jmp 0x4a25811
