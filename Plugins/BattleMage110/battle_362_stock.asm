; FC955186 independent test client. Extend our existing primary timer callback.
; Native full reset (4a31890) zeroes duration and expiry without reaching
; the queue. Check the old duration before the next timer overwrites it.
bits 64
default rel
section entry align=1 vstart=0xde1407d
    jmp next_timer
    times 7-($-$$) nop
section extra align=1 vstart=0xde14200
stock equ $$+(0xca55730-0xde14200)
next_timer:
    cmp [stock+8], rbx
    jne .resume
    cmp dword [rbx+0xa8], 112
    jne .resume
    cmp dword [rbx+0x1b00], 3
    jne .resume
    ; A spent or credited timer keeps its positive duration. A room change,
    ; form change, rate update or second use must not refill the queue.
    cmp dword [rbx+0x1a70], 0
    jne .resume
    ; Never clear the armed action at stock-16. It may be the new cast.
    mov qword [stock], 0
    mov qword [stock+8], 0
    mov qword [stock+16], 0
    mov qword [stock+24], 0
    mov dword [stock+32], 0
.resume:
    mov [rbx+0x1a70], r14d
    jmp 0xde14084               ; original 397 callback, including its flags
