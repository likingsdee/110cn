; 34.3.6.2 46C214/46C6FF: skill 320, level column 1, factor 1.0,
; then 5149020(owner, attack, 8, false). Only the integer +10 field
; is consumed by this branch. Use the corresponding old native routine.
bits 64
default rel
section spawn align=1 vstart=0x4f52cd8
    jmp ordinary
section consumed align=1 vstart=0x4f81910
    call per_orb
section extension align=1 vstart=0xde18000

%macro battle_pve 2
    cmp dword [%1+0x5720],3
    jne %2
    cmp dword [%1+0x572c],3
    jne %2
    cmp byte [%1+0xff0d],0
    jne %2
%endmacro

ordinary:
    ; Original call site. RCX = 320, EDX = 1, R9D = -1.
    ; XMM6 is the old orb-size bonus, absent from the new coefficient.
    battle_pve rdi,.legacy
    mov eax,0x3f800000
    movd xmm2,eax
    call 0x4a1ac80
    sub rsp,0x40
    mov [rsp+0x30],eax
    lea rdx,[rsp+0x20]
    mov rcx,rdi
    mov r8d,8
    xor r9d,r9d
    call 0x481c440
    mov eax,[rsp+0x30]
    add rsp,0x40
    ; Preserve the surrounding owner's transforms and transport. 123
    ; overwrites both copies at launch with its own, independent result.
    jmp 0x4f52cdd
.legacy:
    call 0x4a1ac80
    jmp 0x4f52cdd

per_orb:
    ; 4797F7..479855. Caller caps the count at nine and retains the
    ; existing refill, window and cooldown gates. Restore RCX for POWER.
    battle_pve r15,0x4f4d065
    movss xmm2,[one]
    cmp edi,2
    jle .done
    sub rsp,0x38
    mov [rsp+0x20],rcx
    mov edx,1
    mov r8,r15
    call 0x4a20080
    mov rcx,[rsp+0x20]
    add rsp,0x38
    lea edx,[rdi-2]
    imul eax,edx
    cvtsi2ss xmm2,eax
    mulss xmm2,[percent]
    addss xmm2,[one]
.done:
    ret
one: dd 1.0
percent: dd 0.01
