; 34.3.6.2 skill 112 on the Stage controller. Reuse Stage's actor/owner,
; local form, motion, newly-started native timer, pause and cancel checks.
; Only the live option and accounting change. No new global entry points.
bits 64
default rel
section equip align=1 vstart=0xde11300
    jmp inspect
    times 31-($-$$) nop
section commit align=1 vstart=0xde1139f
    jmp debit
    times 12-($-$$) nop
section logic align=1 vstart=0xde11500
stock equ $$+(0xca55730-0xde11500)
%define inactive 0xde11469
%define done 0xde1147d

%macro field 1
    mov rcx, rsi
    mov edx, %1
    mov r8, rdi
    call 0x4a20080              ; current static field after actor modifiers
%endmacro

inspect:
    ; Native switch (472F69), capacity and per-use base (4742D2..474334)
    ; are relocated together. The first 21 static slots remain untouched.
    field 21
    test eax, eax
    jz inactive
    field 22
    cmp eax, 2                  ; the adapter models exactly two slots
    jne inactive
    field 23
    test eax, eax
    jle inactive
    cmp eax, 25000
    ja inactive
    mov [rsp+0x28], eax         ; above native call home space and Stage +20
    jmp 0xde1131f

debit:
    ; Native clock creation at 4a32203. Use the skill stamp itself, so a
    ; late impact or interrupted release never restarts the first charge.
    mov r8d, [rsi+0x1a70]
    mov eax, [rsi+0x1a74]
    sub eax, r8d
    movss xmm1, [rsi+0x1bec]
    ; Apply the game's adjusted full duration once, then the actual recovery
    ; speed. 1a54f87 truncates, 1a54f0e refills only when elapsed > period.
    cvtsi2ss xmm0, r8d
    cvtsi2ss xmm2, dword [rsp+0x28]
    divss xmm2, [full_ms]
    mulss xmm0, xmm2
    divss xmm0, xmm1
    cvttss2si r9d, xmm0
    test r9d, r9d
    jle done
    inc r9d
    xor edx, edx
    cmp [stock], rdi
    jne .save
    cmp [stock+8], rsi
    jne .save
    mov r10, [rsi+0x1a70]
    cmp [stock+24], r10
    je done                     ; repeated callback for one native timer
    mov ecx, eax
    sub ecx, [stock+16]
    js .save                    ; actor clock restarted
    mov ecx, [stock+20]
    sub ecx, eax                ; debt to restore full stock before this cast
    jle .save
    mov r10d, [stock+32]        ; previous period including first eligible tick
    cmp ecx, r10d
    ja done                     ; no charge was ready, grant no new credit
    mov edx, ecx
    cmp r10d, r9d
    je .wait
    ; 1a54f60 preserves elapsed/period if the adjusted rate changes.
    sub r10d, edx
    cvtsi2ss xmm0, r10d
    mov r10d, [stock+32]
    dec r10d
    cvtsi2ss xmm2, r10d
    divss xmm0, xmm2
    lea r10d, [r9-1]
    cvtsi2ss xmm2, r10d
    mulss xmm0, xmm2
    cvttss2si ecx, xmm0
    mov edx, r9d
    sub edx, ecx
.wait:
    ; Translate the strict edge into the native >= primary cooldown gate.
    ; Remaining credit is measured in scaled timer units, not wall time.
    lea ecx, [rdx-1]
    cvtsi2ss xmm0, ecx
    mulss xmm0, xmm1
    cvttss2si ecx, xmm0
    inc ecx
    sub r8d, ecx
    jle done
.save:
    mov [stock+32], r9d
    jmp 0xde1142c               ; Stage stores start/debt and credits timer 0
full_ms: dd 50000.0
