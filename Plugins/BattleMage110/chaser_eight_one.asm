; C8.1 overlay ONLY on the verified C8 image. x64 Windows.
; Incoming flags and frame references below are part of the build contract.
bits 64
%define COUNT_OWNED 0x4f67e10
%define CACHE 0x13170
%define GENERATE 0x4f520f0
%define ACCEPT 0x48bef20
%define REFUSE 0x48bf91e
%define RELEASE_POINTERS 0x155030
%macro window 2
    section w%1 align=1 vstart=%1
    %assign span %2-%1
%endmacro
%macro finish 0
    times span-($-$$) nop
%endmacro

; Preserve the BL test at 0x48bef18. No skill can turn a rejection into approval.
window 0x48bef1a, 0x48bef20
    jmp checked
finish

; +970 publishes the +1f88 template at +9b8 during creation, BEFORE selection.
; Change only the +10 weapon coefficient in each copy. Keep the other modifiers.
; C8's factor routine still starts at 0x4f4d065.
window 0x4f4d03d, 0x4f4d065
    xor edx, edx
    mov dl, 39
    mov ecx, [rbp+0x7f]
    test ecx, ecx
    jle .resume
    mov dl, 123
    mov [rbx+0x1f98], ecx
    mov [rbx+0x9c8], ecx
    mov dword [rbx+0x2a60], 0x3fc00000
.resume:
    jmp 0x4f4ce7e
finish

; Same 8-byte pointer-vector cleanup as the original inlined release.
; The proxy is still released at 0x4f4d0ea.
window 0x4f4d0a4, 0x4f4d0ea
    lea rcx, [rbp-0x49]
    call RELEASE_POINTERS
    jmp short $$+span
refill:
    ; The validator uses +20 through +30 for outgoing args. Preserve all
    ; nonvolatile registers. Only one request at a time, stop on no progress.
    mov [rsp+0x30], eax
    mov rcx, r14
    mov edx, 4
    xor r8d, r8d
    mov r9d, 100
    or dword [rsp+0x20], -1
    or dword [rsp+0x28], -1
    call GENERATE
    call count
    cmp eax, [rsp+0x30]
    jle REFUSE
    jmp measured
finish

; When the last orb disappears the vector is empty. Its length is still valid.
window 0x4f6227b, 0x4f6227d
finish

; C8 padding follows both enable operations.
window 0x4f6229f, 0x4f622ba
    jmp short $$+span
hit:
    mov rcx, rsi
    mov edx, 1000
    call 0x4f525a0
    jmp 0x4f71b06
finish

window 0x4f622c8, 0x4f62312
    lea rcx, [rbp-1]
    call RELEASE_POINTERS
    jmp short $$+span
prepare:
    call count
measured:
    mov [r14+CACHE], eax
    test eax, eax
    js REFUSE
    jz refill
    cmp eax, 2
    jge ACCEPT
    cmp dword [rsp+0x54], 10
    je ACCEPT
    jmp refill
finish

; The skill-list refresh has another independent enable switch for Press.
window 0x4f62aa5, 0x4f62aa9
    mov r8b, 1
finish

; On valid hits re-count instead of trusting the previous launch's inventory.
; Reuse the original local-owner and skill-320 tests from C8.
window 0x4f71751, 0x4f7176d
    xor edx, edx
    mov rcx, rsi
    call COUNT_OWNED
    mov [rsi+CACHE], eax
    jmp hit
finish

; The current cast has already passed the original skill, resource, cooldown
; and actor checks. Match each saved return PC before accessing the next frame.
; Only the two calls to +2010 at the C8 Press/Super sites enter prepare.
window 0x4f81047, 0x4f810ae
    jmp short $$+span
checked:
    jz REFUSE
    lea rax, [rel $$ + (0x4800e46 - 0x4f81047)]
    cmp [rbp+0x5a8], rax
    jne .other
    add rax, (0x4fb0ea7 - 0x4800e46)
    cmp [rbp+0x618], rax
    jne .other
    add rax, (0x4f8103f - 0x4fb0ea7)
    cmp dword [rsp+0x54], 10
    je .match
    cmp dword [rsp+0x54], 123
    jne .other
    add rax, (0x4f818c0 - 0x4f8103f)
.match:
    cmp [rbp+0x658], rax
    je prepare
.other:
    jmp ACCEPT
finish

; Only consume actual ready orbs. Never submit a second cast or recheck a key.
window 0x4f818c9, 0x4f818ea
    xor edx, edx
    mov rcx, r15
    call COUNT_OWNED
    cmp eax, 2
    jl 0x4f818c4
    jmp short $$+span
count:
    xor edx, edx
    mov rcx, r14
    jmp COUNT_OWNED
finish
