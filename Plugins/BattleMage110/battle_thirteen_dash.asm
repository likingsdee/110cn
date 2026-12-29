bits 64
; C13, mage state 57 / skill 112. Enter only on initial motion setup.
; No key polling on later phases. The native controller owns X movement.
org 0xde11000

start:
    cmp dword [r12+0x572c], 3
    jne .still
    cmp qword [r12+0x148], 0
    je .still
    mov rax, [r12]
    mov rcx, r12
    call [rax+0x558]            ; local actor, as in hand strike
    test al, al
    jz .still
    mov rcx, r12
    call 0x47216f0              ; actor Z
    test eax, eax
    jnz .still
    mov rax, [r12]
    mov rcx, r12
    call [rax+0x2d0]            ; facing
    cmp eax, 1
    ja .still
    mov edi, eax                ; saved at 4fa6b96 and restored at exit
    mov rax, [r12]
    mov rcx, r12
    xor edx, edx
    call [rax+0x1df0]           ; horizontal key direction
    cmp eax, edi
    jne .still

    ; Adopt the existing mage hand strike's PVF tuning. These values are
    ; provisional for 112. Mirror 4f9e5e6, including automatic deceleration.
    mov r8d, 500
    mov r9d, r8d
    mov dword [rsp+0x28], -800
    mov byte [rsp+0x30], 1
    jmp .args
.still:
    mov edi, 4
    xor r8d, r8d
    xor r9d, r9d
    mov dword [rsp+0x28], 0
    mov byte [rsp+0x30], 0
.args:
    mov rax, [r12]
    mov byte [rsp+0x38], 0
    mov byte [rsp+0x20], 0
    jmp 0x4fa6c86               ; unchanged V+15d8(X), V+15d8(Y), V+15f0

times 0x100-($-$$) int3
impact:
    mov rcx, r12
    call stop_own_motion
    mov rbx, [r12]
    mov edx, 30                 ; original ECX = 3, EDX = 3 + 1bh
    jmp 0x4fa758c

times 0x120-($-$$) int3
leave:
    ; State 57 cleanup is separately registered at 4f50d4e. This also
    ; handles interruption before the impact phase. Preserve its EH locals.
    call stop_own_motion
    mov rcx, rsi
    cmp dword [rcx+0x129f8], 0
    jmp 0x4f6dc1a

stop_own_motion:
    ; Only reset the exact pending motion profile. A normal landing
    ; already cleared this profile, so cleanup cannot trigger it twice.
    cmp dword [rcx+0x572c], 3
    jne .done
    cmp qword [rcx+0x148], 0
    je .done
    cmp dword [rcx+0x4200], 500
    jne .done
    cmp dword [rcx+0x4208], 500
    jne .done
    cmp dword [rcx+0x4210], -800
    jne .done
    cmp byte [rcx+0x4218], 1
    jne .done
    sub rsp, 0x48
    mov [rsp+0x40], rcx
    mov rax, [rcx]
    xor edx, edx
    xor r8d, r8d
    xor r9d, r9d
    mov byte [rsp+0x20], 0
    mov dword [rsp+0x28], 0
    mov byte [rsp+0x30], 0
    mov byte [rsp+0x38], 0
    call [rax+0x15d8]
    mov rcx, [rsp+0x40]
    mov rax, [rcx]
    mov edx, 4
    mov r8d, edx
    xor r9d, r9d
    call [rax+0x1600]
    add rsp, 0x48
.done:
    ret
