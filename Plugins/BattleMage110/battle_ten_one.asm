bits 64
; C10.1 extends only the female mage's effective-rank query. Learned SP and
; individual skill objects remain owned by the original client.
section first align=1 vstart=0x7467e80
%define NATIVE 0x48589e0

    call NATIVE
    nop
section second align=1 vstart=0x7467e97
    call NATIVE
    nop
section level align=1 vstart=0x7467fc0
    lea eax, [rdx-35]
    cmp eax, 1
    ja .original
    cmp dword [rcx+0x5720], 3
    jne .original
    cmp dword [rcx+0x572c], 3
    jne .original
    ; Keep C10's existing higher-rank helper, calling the unredirected
    ; implementation for each component. Neither call may re-enter this slot.
    jmp 0x7467e72
.original:
    jmp NATIVE
    times 64-($-$$) nop
section dispatch align=1 vstart=0x8a15f10
    dq 0x140000000 + 0x7467fc0
