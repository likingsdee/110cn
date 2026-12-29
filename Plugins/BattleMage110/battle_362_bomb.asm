bits 64
default rel
org 0xde24800
; Entered by jump from the existing object writer, with its stack frame intact.
; R15D still holds the level's duration. The receiver expects time then count.
    mov r8,rdi
    mov rcx,r14
    mov edx,1
    cmp dword [rdi+0x5720],3
    jne .legacy
    cmp dword [rdi+0x572c],3
    jne .legacy
    cmp byte [rdi+0xff0d],0
    jne .legacy
    xor edx,edx
    call 0x4a20080
    test eax,eax
    jle .fallback
    cmp eax,65535
    ja .fallback
    mov ebx,eax
    mov eax,r15d
    cdq
    idiv ebx
    test eax,eax
    jle .fallback
    cmp eax,65535
    ja .fallback
    mov edx,ebx
    mov ebx,eax
    jmp 0x4f71e1a
.fallback:
    mov r8,rdi
    mov rcx,r14
    mov edx,1
.legacy:
    call 0x4a20080
    mov ebx,1
    cmp eax,ebx
    cmovg ebx,eax
    mov eax,r15d
    cdq
    idiv ebx
    movzx edx,ax
    jmp 0x4f71e1a
