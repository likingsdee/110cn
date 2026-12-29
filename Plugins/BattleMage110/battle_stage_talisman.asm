; Battle Mage 112 PvE, i.e. the existing local state-57 controller.
; A cast can enter this queue only after the caller has performed the
; normal checks. No input, damage, MP, item or attack handling is replaced.
bits 64
default rel
section arm align=1 vstart=0xde11033
    jmp remember
    times 7-($-$$) nop
section impact align=1 vstart=0xde11100
    jmp settle
    times 8-($-$$) nop
section leave align=1 vstart=0xde11120
    jmp interrupted

section extra align=1 vstart=0xde11200
armed equ $$+(0xca55720-0xde11200) ; actor, movement owner
stock equ armed+16                ; actor, skill, last start, full at, observed primary timer
; C13 has just checked grow type 3, controller, local actor and ground.
remember:
    cmp dword [r12+0x5720], 3
    jne .resume
    mov qword [armed], 0
    cmp byte [r12+0xff0d], 0
    jne .resume
    mov rax, [r12+0x148]
    mov [armed+8], rax
    mov [armed], r12
.resume:
    mov rax, [r12]
    mov rcx, r12
    jmp 0xde1103a

settle:
    mov rcx, r12
    call consume
    mov rcx, r12
    call 0xde11134               ; C14 movement cleanup
    jmp 0xde11108
interrupted:
    call consume                 ; a cancel may also have started a cooldown
    mov rcx, rsi
    call 0xde11134
    jmp 0xde11125

consume:
    cmp dword [rcx+0x5720], 3
    jne .return
    cmp [armed], rcx
    jne .return
    mov qword [armed], 0         ; impact and exit cannot consume the same cast twice
    mov rax, [rcx+0x148]
    cmp [armed+8], rax
    jne .return
    cmp byte [rcx+0xff0d], 0
    jne .return
    cmp dword [rcx+0x572c], 3
    jne .return
    push rsi
    push rdi
    sub rsp, 0x38
    mov rdi, rcx
    mov rax, [rcx]
    mov edx, 112
    mov r8d, 1
    call [rax+0x1ec0]
    test rax, rax
    jz .done
    mov rsi, rax
    cmp dword [rax+0xa8], 112
    jne .done
    cmp dword [rax+0x1b00], 3
    jne .done

    ; Live, equipment-adjusted level column. All 70 original PvE ranks
    ; have zero here. Exactly the two unique stones grant a value of two.
    mov rcx, rsi
    mov edx, 2
    mov r8, rdi
    call 0x4a221c0
    movd eax, xmm0
    cmp eax, 0x40000000
    jne .unequipped

    ; Reuse the primary timer only if the current action really started it.
    ; Refuse foreign adjustments, special timers, stale and paused instances.
    cmp dword [rsi+0x1a70], 1000
    jl .done
    cmp dword [rsi+0x1a70], 180000
    jg .done
    cmp dword [rsi+0x1a88], 0
    jne .done
    cmp dword [rsi+0x1b58], 0
    jg .done
    mov eax, [rsi+0x1bec]
    cmp eax, 0x3e800000          ; real, positive rate 0.25 .. 8
    jb .done
    cmp eax, 0x41000000
    ja .done
    mov rcx, rsi
    xor edx, edx
    call 0x4a1c790
    test eax, eax
    jle .done
    mov edx, [rsi+0x1a70]
    sub edx, eax
    cmp edx, 5000
    ja .done
    mov [rsp+0x20], edx
    lea rcx, [rdi+0xf0]
    call 0x5a14830
    ; Actor time of cast, not impact. Carry the first partial recharge
    ; over the second release. Native 50 s / 2 yields 25 s per charge
    ; (22.5 s with the extra 10% option before other modifiers).
    movss xmm1, [rsi+0x1bec]
    cvtsi2ss xmm0, dword [rsp+0x20]
    divss xmm0, xmm1
    cvtss2si edx, xmm0
    sub eax, edx
    mov r8d, [rsi+0x1a70]
    cvtsi2ss xmm0, r8d
    divss xmm0, xmm1
    cvtss2si r9d, xmm0
    inc r9d
    shr r9d, 1
    xor edx, edx                 ; both charges initially available
    cmp [stock], rdi
    jne .reserve
    cmp [stock+8], rsi
    jne .reserve
    mov r10, [rsi+0x1a70]
    cmp [stock+24], r10
    je .done
    mov r10d, eax
    sub r10d, [stock+16]
    js .reserve                  ; restarted actor clock
    mov edx, [stock+20]
    sub edx, eax
    jg .reserve
    xor edx, edx
.reserve:
    ; Keep the game's duration and actual countdown. Credit only the
    ; portion before the next stored use, without writing a secondary clock.
    cvtsi2ss xmm0, edx
    mulss xmm0, xmm1
    cvtss2si r10d, xmm0
    sub r8d, r10d
    jle .done
    mov [stock], rdi
    mov [stock+8], rsi
    mov [stock+16], eax
    add eax, edx
    add eax, r9d
    mov [stock+20], eax
    mov rax, [rsi+0x1a70]
    mov [stock+24], rax
    mov rcx, rsi
    mov edx, r8d
    xor r8d, r8d
    call 0x4a32190
    jmp .done
.unequipped:
    cmp [stock], rdi
    jne .done
    mov qword [stock], 0
.done:
    add rsp, 0x38
    pop rdi
    pop rsi
.return:
    ret
