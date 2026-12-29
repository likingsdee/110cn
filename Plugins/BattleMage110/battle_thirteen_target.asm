; C13, local PvE battle mage. Use existing input/power/cast/CD and consume paths.
; Actor, room and expiry are remembered only when ordinary launch consumes a hit.
; Pointers in that record are compared, never dereferenced.
bits 64
%define BASE_CODE   0xde13000
%define SPENT       0xca55440
%define TARGET      0x130d8
%define UNTIL       0x130e0
%define GET_TICK    0x5a14830
%define COUNT       0x49566b0
%define ITEM        0x4956610
%define POS_X       0x4721600
%define POS_Y       0x47216c0
%define LIMIT       800

section hit1 align=1 vstart=0x4f807db
    call ordinary
    times 11-($-$$) nop
section hit2 align=1 vstart=0x4f80861
    call ordinary
    times 11-($-$$) nop

section key align=1 vstart=0x4f8185f
    call pick
    test rax, rax
    jz 0x4f818c4
    ; Original authorization. C8.1 consumes its exact return address.
    jmp 0x4f8189c
    times 61-($-$$) nop

section send align=1 vstart=0x4f8192e
    jmp launch
    times 25-($-$$) nop

section search align=1 vstart=BASE_CODE
ordinary:
    ; Flags and live registers must match the original single MOV.
    push rax
    push r10
    lea r10, [rel $$ + (SPENT - BASE_CODE)]
    mov [r10], r15
    mov rax, [r15+0x168]
    mov [r10+8], rax
    mov rax, [r15+0x170]
    mov [r10+16], rax
    mov eax, [r15+UNTIL]
    mov [r10+24], eax
    mov dword [r15+UNTIL], -1
    pop r10
    pop rax
    ret

launch:
    ; Re-evaluate after approval/refills; never publish a fallback as a normal
    ; hit target. The fifth outgoing argument is above pick's shadow space.
    mov [rsp+0x20], eax
    call pick
    test rax, rax
    jz 0x4f818c4
    mov rdx, rax
    mov rcx, r15
    xor r8d, r8d
    mov r9d, edi
    call 0x4f4c9b0
    jmp 0x4f81947

pick:
    push rbx
    push rsi
    push rdi
    push r12
    push r13
    push r14
    push rbp
    sub rsp, 0x40
    ; A live ordinary hit retains precedence over passive fallback.
    cmp dword [r15+UNTIL], -1
    je .fallback
    lea rcx, [r15+0xf0]
    call GET_TICK
    cmp eax, [r15+UNTIL]
    jge .fallback
    mov rbx, [r15+TARGET]
    test rbx, rbx
    jz .fallback
    mov rcx, rbx
    mov rax, [rcx]
    mov r8d, 1
    xor edx, edx
    call [rax+0xd90]
    test al, al
    jz .fallback
    mov rax, rbx
    jmp .done

.fallback:
    mov rcx, r15
    mov rax, [rcx]
    call [rax+0x558]
    test al, al
    jz .none
    mov rcx, r15
    mov rax, [rcx]
    call [rax+0x1160]
    cmp eax, 3
    jne .none
    mov rcx, r15
    mov rax, [rcx]
    mov edx, 395
    call [rax+0x1e00]
    test eax, eax
    jle .none
    mov rcx, r15
    mov rax, [rcx]
    call [rax+0x9e8]
    test eax,eax
    jnz .none

    mov r14, [r15+0x168]
    test r14, r14
    jz .none
    cmp dword [r14+8], 0
    je .none
    mov rsi, [r15+0x170]
    test rsi, rsi
    jz .none
    ; Do not reuse an ordinary hit just spent in the same 1500ms window.
    ; Scope to owner, live control block and room; handle DWORD timer wrap.
    lea r10, [rel $$ + (SPENT - BASE_CODE)]
    cmp [r10], r15
    jne .scan
    cmp [r10+8], r14
    jne .scan
    cmp [r10+16], rsi
    jne .scan
    mov ebx, [r10+24]
    cmp ebx, -1
    je .scan
    lea rcx, [r15+0xf0]
    call GET_TICK
    sub ebx, eax
    dec ebx
    cmp ebx, 1500
    jb .none
.scan:
    mov rcx, rsi
    call COUNT
    test eax, eax
    jle .none
    mov ebp, eax
    mov rcx, r15
    call POS_X
    mov [rsp+0x20], eax
    mov rcx, r15
    call POS_Y
    mov [rsp+0x24], eax
    xor edi, edi
    xor r12d, r12d
    xor r13d, r13d
.loop:
    cmp r14, [r15+0x168]
    jne .none
    cmp dword [r14+8], 0
    je .none
    cmp rsi, [r15+0x170]
    jne .none
    mov rcx, rsi
    mov edx, edi
    call ITEM
    test rax, rax
    jz .next
    cmp rax, r15
    je .next
    mov rbx,rax
    mov rcx,rbx
    mov rax,[rbx]
    mov edx,0x211
    call [rax+0x80]
    test al,al
    jz .next
    mov rcx,rbx
    mov rax,[rbx]
    call [rax+0x9f0]
    test al,al
    jnz .next
    mov rcx,rbx
    mov rax,[rbx]
    call [rax+0x9e8]
    sub eax,100
    cmp eax,100
    jae .next
    mov rcx,r15
    mov rdx,rbx
    mov rax,[rcx]
    call [rax+0xa18]
    test al,al
    jz .next
    mov rcx,rbx
    mov rax,[rbx]
    call [rax+0xb60]
    test rax,rax
    jle .next
    mov rcx,rbx
    mov rax,[rbx]
    mov r8d,1
    xor edx,edx
    call [rax+0xd90]
    test al,al
    jz .next

    ; Bound deltas before squaring. XY positions are signed game coordinates.
    mov rcx,rbx
    call POS_X
    movsxd rax,eax
    movsxd rdx,dword [rsp+0x20]
    sub rax,rdx
    lea rdx,[rax+LIMIT]
    cmp rdx,2*LIMIT
    ja .next
    imul eax,eax
    mov [rsp+0x28],eax
    mov rcx,rbx
    call POS_Y
    movsxd rax,eax
    movsxd rdx,dword [rsp+0x24]
    sub rax,rdx
    lea rdx,[rax+LIMIT]
    cmp rdx,2*LIMIT
    ja .next
    imul eax,eax
    add eax,[rsp+0x28]
    cmp eax,LIMIT*LIMIT
    ja .next
    mov [rsp+0x28],eax
    ; Late text specifies 'strongest nearby'. Max HP, nearer, then scene
    ; order are the port's tie policy, not a claim about the original engine.
    mov rcx,rbx
    mov rax,[rbx]
    call [rax+0xb68]
    test rax,rax
    jle .next
    mov edx,[rsp+0x28]
    cmp rax,r12
    jl .next
    jg .take
    cmp edx,[rsp+0x2c]
    jae .next
.take:
    mov r12,rax
    mov r13,rbx
    mov [rsp+0x2c],edx
.next:
    inc edi
    cmp edi,ebp
    jl .loop
    cmp r14, [r15+0x168]
    jne .none
    cmp dword [r14+8], 0
    je .none
    cmp rsi, [r15+0x170]
    jne .none
    mov rax, r13
    jmp .done
.none:
    xor eax,eax
.done:
    add rsp, 0x40
    pop rbp
    pop r14
    pop r13
    pop r12
    pop rdi
    pop rsi
    pop rbx
    ret
