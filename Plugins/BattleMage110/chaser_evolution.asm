; 110CN live.2. Enter from the shared 39/123 launch loop, after orb
; selection and before type attribution. R12=owner, RBX=orb, RDI=*orb.
; Reuse the launch frame's outgoing shadow space, as at 4f4ce81.
bits 64
default rel
section launch align=1 vstart=0x4f4ce79
    jmp check_evolution
section split align=1 vstart=0xde18100
check_evolution:
    lea r10, [rel $$ + (0x88a1148 - 0xde18100)]
    cmp rdi, r10                       ; 25223 only
    jne legacy
    cmp dword [r12+0x5720],3
    jne legacy
    cmp dword [r12+0x572c],3
    jne legacy
    cmp byte [r12+0xff0d],0
    jne legacy

    ; Match the runtime lookup in 4d696a1..4d696c8, including modifiers.
    mov rcx, r12
    mov edx, 128
    mov r8d, 1
    call [rax+0x1ec0]
    test rax, rax
    jz restore
    mov rcx, rax
    mov edx, 7
    mov r8, r12
    call 0x4a20080
    cmp eax, 1
    jle restore

    ; Divide after mastery (39) or consumed-orb bonus (123). The weapon
    ; field stores percent minus 100. Round to nearest in unsigned space.
    mov r9d, eax
    mov ecx, [rbp+0x7f]
    test ecx, ecx
    cmovle ecx, [rbx+0x9c8]
    test ecx, ecx
    jle restore
    shr eax, 1
    lea eax, [rax+rcx+100]
    xor edx, edx
    div r9d
    sub eax, 100
    mov [rbx+0x1f98], eax
    mov [rbx+0x9c8], eax
    mov edx, 39
    cmp dword [rbp+0x7f], 0
    jle resume
    mov edx, 123
    mov dword [rbx+0x2a60], 0x3fc00000
resume:
    mov rax, [r12]
    mov r8d, 1
    jmp 0x4f4ce7e
restore:
    mov rax, [r12]
    mov r8d, 1
legacy:
    jmp 0x4f4d03d
