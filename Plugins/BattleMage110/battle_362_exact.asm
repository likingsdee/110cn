; Only two instructions change outside this page, both in the test executable.
bits 64
default rel
section rank align=1 vstart=0x4a219e4
    jmp adjust
    nop
section timer align=1 vstart=0x4f7b24f
    jmp interval
    times 3 nop
section extension align=1 vstart=0xde19000

%macro battle_pve 2
    cmp dword [%1+0x5720],3
    jne %2
    cmp dword [%1+0x572c],3
    jne %2
    cmp byte [%1+0xff0d],0
    jne %2
%endmacro

adjust:
    ; Raw PvE rank float, before native skill, equipment and TP processing.
    ; R15 is the zero-based rank. RDI is the normal table at skill+1170.
    movss xmm6,[rdx+r15*4]
    cmp rbx,rdi
    jne .done
    mov eax,[rsi+0xa8]
    cmp eax,25
    ja .done
    mov ecx,[rbp+0x3f]
    cmp ecx,31
    ja .done
    cmp r15,70
    jae .done
    shl eax,5
    add eax,ecx
    lea r10,[columns]
    movzx eax,byte [r10+rax]
    test eax,eax
    jz .done
    mov rcx,r14
    test rcx,rcx
    jnz .actor
    ; Same weak-owner fallback and subobject offset as 04A219EA.
    mov rcx,[rsi+0x98]
    test rcx,rcx
    jz .done
    cmp dword [rcx+8],0
    je .done
    mov rcx,[rsi+0xa0]
    sub rcx,0x30
    jbe .done
.actor:
    battle_pve rcx,.done
    ; Index zero is reserved. Each mapped column has 70 exact per-rank
    ; differences, leaving all other classes, old storage and PvP unchanged.
    imul eax,eax,70
    add eax,r15d
    addss xmm6,[r10+rax*4+26*32-70*4]
.done:
    jmp 0x4a219ea

interval:
    ; EAX is the live 320 level, fetched by the original 04F7B249 call.
    ; The old 04F635AF setter runs only after the timer has started.
    ; Set its interval before the 04F7B349 poll, including the first tick.
    ; Keep the caller's level, activation, time origin, count and cap.
    test eax,eax
    jle 0x4f7b4ee
    cmp eax,11
    ja .continue
    mov rcx,[rsp+0x58]
    cmp qword [rcx+0x12788],0
    je .continue
    battle_pve rcx,.continue
    lea r10,[periods]
    mov r11d,eax
    mov r11d,[r10+r11*4-4]
    mov [rcx+0x1279c],r11d
.continue:
    jmp 0x4f7b257

times 0x3c0-($-$$) db 0
periods: incbin "periods.bin"
times 0x400-($-$$) db 0
columns: incbin "columns.bin"
