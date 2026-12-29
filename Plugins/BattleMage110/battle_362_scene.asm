; Replace only the retired start-effect calls inside 1662450.
; Keep the function's original stack frame, unwind ranges and epilogue.
bits 64
org 0x16627ab
%macro effect 2
    call 0x5a04740
    mov rdx,rax
    mov byte [rsp+0x20],1
    mov r8d,%1
    mov r9d,%2
    mov rcx,rdi
    call 0x1660af0
%endmacro
    test al,al                     ; 406e4d0, local owner
    jz .party
    lea rcx,[rel $$+(0x78f2d30-0x16627ab)]  ; Sin1UnderCover
    effect ebp,r14d
    lea rcx,[rel $$+(0x78f2e18-0x16627ab)]  ; Sin2Bottom
    effect esi,esi
    lea rcx,[rel $$+(0x78f2cc8-0x16627ab)]  ; Sin1Front
    lea r15,[rel $$+(0x78f2d00-0x16627ab)]  ; Sin1Back
    jmp .both
.party:
    lea rcx,[rel $$+(0x78f2f50-0x16627ab)]  ; PartySin3ChaserFront
    lea r15,[rel $$+(0x78f2fb0-0x16627ab)]  ; PartySin3ChaserBack
.both:
    mov ebx,1
    effect ebx,ebx
    mov rcx,r15
    effect ebx,r14d
    jmp 0x166294f
    times (0x166285f-0x16627ab)-($-$$) db 0x90
