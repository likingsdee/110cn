; 398 on the 110 Stage ABI. Image RVAs. No shared mutable storage.
; Paired state allocation and delete size = 2d0, legacy fields end at 268.
bits 64
default rel
org 0xde22000
%define weak 0x278
%define phase 0x290
%define camera 0x294
%define start_ms 0x298
%define end_ms 0x29c
%define last_ms 0x2a0
%define x0 0x2a8
%define z0 0x2ac
%define angle 0x2b0
%define x1 0x2b4
%define z1 0x2b8
%define scale 0x2bc
%define x2 0x2c0
%define z2 0x2c4
%define started 0x2c8
%define spawn 0xde20000
%define weak_get 0x1e58e0
%define clock 0x56c94f0
%define length_ms 0x56e6150
%define get_x 0x406dcd0
%define get_y 0x406dd10
%define facing 0x406aec0
%define lerp 0x5a23470
%define lerpf 0x5a23510
%define manager 0x5a3ec40

    jmp near init
    jmp near event
    jmp near tick
    jmp near leave
    jmp near dispose

init:
    ; 1660779, original store. Preserve zero in EAX for 1660780.
    mov [rbx+0x258],rax
    pxor xmm0,xmm0
    mov [rbx+0x268],rax
%assign t 0x270
%rep 6
    movdqu [rbx+t],xmm0
%assign t t+16
%endrep
    ret

; The old offset dispatcher has already invoked the base handler. Preserve
; RBX's original string and all references. Let its five dummy branches run.
event:
    push rsi
    push rdi
    push rbx
    sub rsp,0x30
    mov rsi,r13
    mov rax,[rdi+0x18]
    cmp rax,7
    jb .return
    cmp rax,18
    ja .return
    mov r10,rbx
    cmp qword [rdi+0x20],8
    jb .inline
    mov r10,[rbx]
.inline:
    mov r11,rax
    mov rdx,rsi
%macro match 2
    cmp r11d,(%{1}_end-%1)/2
    jne %%next
    mov rsi,r10
    lea rdi,[%1]
    mov ecx,r11d
    repe cmpsw
    mov rsi,rdx
    je %2
%%next:
%endmacro
    match set_name, .set
    match spin_name, .spin
    match down_name, .down
    match reset_name, .reset
    match zoom_name, .zoom
    match remove_name, .remove
.return:
    add rsp,0x30
    pop rbx
    pop rdi
    pop rsi
    lea rcx,[rel $$+(0x787daf0-0xde22000)]
    ret

.set:
    cmp dword [rsi+started],0
    jne .return
    mov rcx,rsi
    call 0x406e4d0
    test al,al
    jz .return
    mov dword [rsi+started],1
    mov rcx,rsi
    call spawn
    test eax,eax
    jz .remove
    mov ebx,6
.static:
    mov rax,[rsi]
    mov rcx,rsi
    mov edx,ebx
    call [rax+0x618]
    mov [rsi+x0-24+rbx*4],eax
    inc ebx
    cmp ebx,14
    jb .static
    cvtsi2ss xmm0,dword [rsi+scale]
    mulss xmm0,[percent]
    movss [rsi+scale],xmm0
    mov ebx,[rsi+x0]
    call world_x
    mov ebx,eax
    mov rcx,rsi
    call get_y
    lea edi,[rax+1]
    lea rcx,[rsi+weak]
    call weak_get
    test rax,rax
    jz .remove
    mov rcx,rax
    mov edx,ebx
    mov r8d,edi
    mov r9d,[rsi+z0]
    neg r9d
    mov rax,[rcx]
    call [rax+0x1b0]
    mov dword [rsi+phase],4
    mov dword [rsi+last_ms],-1
    jmp .return

.reset:
    lea rcx,[rsi+weak]
    call weak_get
    test rax,rax
    jz .return
    mov rcx,rax
    mov rax,[rax]
    xor edx,edx
    mov r8d,1
    call [rax+0x790]
    jmp .return

.spin:
    mov ebx,1
    jmp .run
.down:
    mov ebx,2
    jmp .run
.zoom:
    mov ebx,3
.run:
    lea rcx,[rsi+weak]
    call weak_get
    test rax,rax
    jz .return
    mov rdi,[r14]
    test rdi,rdi
    jz .return
    lea rax,[windows]
    mov edx,[rax+rbx*8-8]
    mov r8d,[rax+rbx*8-4]
    mov rcx,rdi
    call length_ms
    test eax,eax
    jle .return
    mov [rsp+0x20],eax
    mov rcx,rdi
    call clock
    mov [rsi+start_ms],eax
    add eax,[rsp+0x20]
    mov [rsi+end_ms],eax
    cmp ebx,3
    je .start_zoom
    mov [rsi+phase],ebx
    cmp ebx,1
    jne .return
    lea rcx,[rsi+weak]
    call weak_get
    test rax,rax
    jz .return
    mov rcx,rax
    mov rax,[rax]
    mov edx,1
    mov r8d,r12d
    xor r9d,r9d
    call [rax+0x460]
    jmp .return
.start_zoom:
    ; The old engine has an independent channel 5. Do not steal another
    ; active zoom or emit a second request while this one is running.
    cmp dword [rsi+camera],0
    jne .return
    mov dword [rsi+phase],3
    call zoom_start
    jmp .return
.remove:
    mov rcx,rsi
    call release
    jmp .return

; EBX local delta, RSI state. 4f01260 returns zero for direction 1.
world_x:
    sub rsp,0x28
    mov rcx,rsi
    call facing
    mov [rsp+0x20],eax
    mov rcx,rsi
    call get_x
    mov edx,ebx
    cmp dword [rsp+0x20],1
    jne .add
    neg edx
.add:
    add eax,edx
    add rsp,0x28
    ret

; Called at the actual is-finished check. RSI is the state, RCX the
; animation whose strong reference is held by the calling old tick.
tick:
    push rbx
    push rdi
    push r12
    push r13
    push r14
    sub rsp,0x30
    mov r14,rcx
    mov eax,[rsi+phase]
    dec eax
    cmp eax,2
    ja .done
    test rcx,rcx
    jz .done
    call clock
    mov r12d,eax
    cmp dword [rsi+phase],3
    jne .move
    cmp eax,[rsi+end_ms]
    jle .done
    jmp .clean
.move:
    cmp eax,[rsi+end_ms]
    jge .done
    mov edx,[rsi+last_ms]
    add edx,50
    cmp edx,eax
    jge .done
    mov [rsi+last_ms],eax
    sub r12d,[rsi+start_ms]
    js .done
    mov r13d,[rsi+end_ms]
    sub r13d,[rsi+start_ms]
    jle .done
    lea rcx,[rsi+weak]
    call weak_get
    test rax,rax
    jz .clean
    mov rdi,rax
    cmp dword [rsi+phase],2
    je .down
    xor ecx,ecx
    mov edx,[rsi+angle]
    mov r8d,r12d
    mov r9d,r13d
    call lerp
    mov ebx,eax
    mov rcx,rsi
    call facing
    mov [rsp+0x20],eax
    mov rcx,rdi
    mov rax,[rdi]
    call [rax+0x2d0]
    cmp eax,[rsp+0x20]
    jne .rotate
    neg ebx
.rotate:
    cvtsi2sd xmm2,ebx
    mulsd xmm2,[radians]
    cvtsd2ss xmm2,xmm2
    mov rax,[rdi]
    mov rcx,rdi
    mov edx,1
    mov r9d,1
    call [rax+0x4d0]
%macro interp 2
    mov ecx,[rsi+%1]
    mov edx,[rsi+%2]
    mov r8d,r12d
    mov r9d,r13d
    call lerp
%endmacro
    interp x0,x1
    mov ebx,eax
    interp z0,z1
    jmp .position
.down:
    interp x1,x2
    mov ebx,eax
    interp z1,z2
.position:
    neg eax
    mov [rsp+0x24],eax
    call world_x
    mov r8d,eax
    mov rax,[rdi]
    mov rcx,rdi
    xor edx,edx
    call [rax+0x1a8]
    mov r8d,[rsp+0x24]
    mov rax,[rdi]
    mov rcx,rdi
    mov edx,2
    call [rax+0x1a8]
    cmp dword [rsi+phase],1
    jne .done
    movss xmm0,[one]
    movss xmm1,[rsi+scale]
    mov r8d,r12d
    mov r9d,r13d
    call lerpf
    movaps xmm1,xmm0
    mov rcx,rdi
    mov rax,[rdi]
    call [rax+0x6e0]
    jmp .done
.clean:
    mov rcx,rsi
    call release
.done:
    mov rcx,r14
    add rsp,0x30
    pop r14
    pop r13
    pop r12
    pop rdi
    pop rbx
    jmp 0x56c95d0

; Stage's channel 5 uses a 58h argument object with vector<int> payload.
; First word is a transition mode, the two other words hold normalized XY.
zoom_start:
    sub rsp,0xb8
    cmp qword [rel $$+(0xb2d8e58-0xde22000)],0
    je .end
    cmp dword [rel $$+(0xb00b51c-0xde22000)],0
    jle .end
    cmp dword [rel $$+(0xb00b520-0xde22000)],0
    jle .end
    call manager
    mov rcx,rax
    mov edx,5
    call 0x5a3f190
    test al,al
    jnz .end
    mov rcx,rsi
    call get_x
    mov rcx,[rel $$+(0xb2d8e58-0xde22000)]
    mov edx,eax
    mov r8d,1
    mov r9d,1
    mov qword [rsp+0x20],0
    call 0x5551a0
    cvtsi2ss xmm0,eax
    cvtsi2ss xmm1,dword [rel $$+(0xb00b51c-0xde22000)]
    divss xmm0,xmm1
    movss [rsp+0x3c],xmm0
    mov rcx,rsi
    call get_y
    mov rcx,[rel $$+(0xb2d8e58-0xde22000)]
    mov edx,eax
    xor r8d,r8d
    mov r9d,1
    mov dword [rsp+0x20],0x3f800000
    mov dword [rsp+0x28],1
    mov qword [rsp+0x30],0
    call 0x5554f0
    cvtsi2ss xmm0,eax
    cvtsi2ss xmm1,dword [rel $$+(0xb00b520-0xde22000)]
    divss xmm0,xmm1
    movss [rsp+0x40],xmm0
    lea rcx,[rsp+0x50]
    call 0x5a77d40
    mov dword [rsp+0x58],5
    mov dword [rsp+0x38],0
%macro emit_word 2
    mov rdx,[rsp+0x70]
    cmp rdx,[rsp+0x78]
    je %%emplace
    mov eax,[rsp+%1]
    mov [rdx],eax
    add qword [rsp+0x70],4
    jmp %%done
%%emplace:
    lea rcx,[rsp+0x60]
    lea r8,[rsp+%1]
    call %2
%%done:
%endmacro
    emit_word 0x38,0x149550
    emit_word 0x3c,0x1497b0
    emit_word 0x40,0x1497b0
    mov eax,[rsi+end_ms]
    sub eax,[rsi+start_ms]
    mov [rsp+0x5c],eax
    add eax,60
    mov [rsp+0x50],eax
    call manager
    mov rcx,rax
    lea rdx,[rsp+0x50]
    call 0x5a3db20
    mov dword [rsi+camera],1
    lea rcx,[rsp+0x50]
    call 0x2ed710
.end:
    add rsp,0xb8
    ret

release:
    push rsi
    sub rsp,0x20
    mov rsi,rcx
    mov dword [rsi+phase],0
    xor eax,eax
    xchg [rsi+camera],eax
    test eax,eax
    jz .copy
    call manager
    mov rcx,rax
    mov edx,5
    call 0x5a3e0e0
.copy:
    lea rcx,[rsi+weak]
    call weak_get
    test rax,rax
    jz .drop
    mov rcx,rax
    mov rax,[rcx]
    xor edx,edx
    xorps xmm2,xmm2
    mov r9d,1
    call [rax+0x4d0]
    lea rcx,[rsi+weak]
    call weak_get
    test rax,rax
    jz .drop
    mov rcx,rax
    mov rax,[rcx]
    xor edx,edx
    call [rax+0x140]
.drop:
    mov rcx,[rsi+weak+8]
    xor eax,eax
    mov [rsi+weak],rax
    mov [rsi+weak+8],rax
    mov [rsi+weak+16],rax
    test rcx,rcx
    jz .end
    lock dec dword [rcx+12]
    jnz .end
    mov rax,[rcx]
    call [rax+8]
.end:
    add rsp,0x20
    pop rsi
    ret

leave:
    sub rsp,0x38
    mov [rsp+0x20],rdx
    mov [rsp+0x28],r8
    call release
    mov dword [rbx+started],0
    mov rcx,rbx
    mov rdx,[rsp+0x20]
    mov r8,[rsp+0x28]
    add rsp,0x38
    jmp 0x16622b0
dispose:
    sub rsp,0x28
    call release
    mov rcx,rbx
    add rsp,0x28
    jmp 0x4062f70

align 8
radians: dq 0.017453292519943295
one: dd 1.0
percent: dd 0.01
windows: dd 12,22,33,36,70,73
%macro tag 2
%1: db __utf16le__(%2)
%{1}_end:
%endmacro
    tag set_name, 'set copy object'
    tag spin_name, 'rotate start'
    tag down_name, 'move down'
    tag reset_name, 'rotate recovery'
    tag zoom_name, 'zoom in'
    tag remove_name, 'remove copy object'
