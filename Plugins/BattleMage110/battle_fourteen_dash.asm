; Battle mage 112. The first eligible forward input wins. Keep C13 movement
; parameters and its native action transition; no additional attack request.
bits 64
default rel

section initial align=1 vstart=0xde11056
    jmp sample
    times 10-($-$$) nop
section tick align=1 vstart=0x4f8bbd5
    jmp ready
    times 6-($-$$) nop
section clear align=1 vstart=0xde11134
    jmp reset
    times 7-($-$$) nop

section extra align=1 vstart=0xde16000
pending equ $$+(0xca55680-0xde16000) ; actor + controller identity, never dereferenced

; The original C13 branch reached this point only after BM, controller,
; local, ground, and facing checks. Its first key sample is still in EAX.
sample:
    cmp eax, edi
    je .immediate
    mov rax, [r12+0x148]
    mov [pending+8], rax
    mov [pending], r12
    jmp 0xde11072                  ; C13 standing start
.immediate:
    mov qword [pending], 0
    mov qword [pending+8], 0
    mov r8d, 500
    jmp 0xde11060                  ; C13 forward start

; Native state 57 update, substage 0. The motion-completed test at
; 4f8bbd3 and the original local ownership check precede this branch.
; A completed start must continue the existing phase 3 request exactly once.
ready:
    jnz .finished
    cmp [pending], rsi
    jne .return
    cmp dword [rsi+0x41bc], 57
    jne .cancel
    cmp dword [rsi+0x572c], 3
    jne .cancel
    cmp qword [rsi+0x188], 0
    je .cancel
    mov rax, [rsi+0x148]
    test rax, rax
    jz .cancel
    cmp [pending+8], rax
    jne .cancel
    ; Do not replace a different motion applied after the standing start.
    cmp dword [rsi+0x4200], 0
    jne .cancel
    cmp dword [rsi+0x4208], 0
    jne .cancel
    cmp dword [rsi+0x4210], 0
    jne .cancel
    cmp byte [rsi+0x4218], 0
    jne .cancel
    mov rcx, rsi
    call 0x47216f0
    test eax, eax
    jnz .cancel
    mov rcx, rsi
    mov rax, [rcx]
    call [rax+0x2d0]
    cmp eax, 1
    ja .return
    mov edi, eax                    ; saved at 4f8bb74, restored at 4f8c06c
    mov rcx, rsi
    mov rax, [rcx]
    xor edx, edx
    call [rax+0x1df0]
    cmp eax, edi
    jne .return

    ; Consume before movement callbacks. A wall stop or a held key cannot
    ; rearm this cast. The Y channel and multipliers were set by C13 already.
    mov qword [pending], 0
    mov qword [pending+8], 0
    mov rcx, rsi
    mov rax, [rcx]
    xor edx, edx
    mov r8d, 500
    mov r9d, r8d
    mov byte [rsp+0x20], 0
    mov dword [rsp+0x28], -800
    mov byte [rsp+0x30], 1
    mov byte [rsp+0x38], 0
    call [rax+0x15d8]
    mov rcx, rsi
    mov rax, [rcx]
    mov edx, edi
    mov r8d, 4
    xor r9d, r9d
    call [rax+0x1600]
.return:
    jmp 0x4f8c052
.cancel:
    mov qword [pending], 0
    mov qword [pending+8], 0
    jmp .return
.finished:
    cmp [pending], rsi
    jne .native
    mov qword [pending], 0
    mov qword [pending+8], 0
.native:
    jmp 0x4f8bbdb

; Both the hit and state exit call C13's motion cleanup, even if movement
; never started. Preserve the original first comparison for that routine.
reset:
    cmp [pending], rcx
    jne .orig
    mov qword [pending], 0
    mov qword [pending+8], 0
.orig:
    cmp dword [rcx+0x572c], 3
    jmp 0xde1113b
