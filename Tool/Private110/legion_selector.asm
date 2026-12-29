; 110CN 47.0.16.0 频道选择 -> 军团。调用原生文本控件，只读 N2262。
bits 64
default rel
org MODULE_RVA

%define SET_TEXT 0x210
%define MANAGER 0x0b498e78
%define FRAME 0xb8
; Win64 shadow space [00..1f], 数字表 [20..2f]，文本 [50..b7]
%define DIGITS 0x20
%define VALUE 0x30
%define CAPTION 0x38
%define DETAIL 0x40
%define BUFFER 0x50

card:
    ; 原生列表循环的 r13 已是序号 * 0xc8，序号与副本 ID 不对应。
    mov r8d, [rdi+r13+0x138]
    mov r9d, esi
    xor r11d, r11d
    jmp render
times 0x20-($-$$) db 0x90
selection:
    mov r11, [rsi+0x480]                ; playCount
    test r11, r11
    jz fallback
    mov r8d, [rsi+0x4a8]
    cmp r8d, 4
    ja fallback
    imul r8, r8, 0xc8
    mov r8d, [rsi+r8+0x138]
    mov r9d, edi
render:
    sub r8d, 101
    cmp r8d, 2
    ja fallback
    cmp r9d, 6
    ja fallback
    mov r10, [rel card + (MANAGER - MODULE_RVA)]
    test r10, r10
    jz fallback
    imul r8, r8, 20
    lea r10, [r10+r8+0x20]             ; 当前副本的 WeeklyEntryUsed
    movzx eax, word [r10]
    add eax, r9d
    cmp eax, 6                          ; 与本次原生读数不一致时不要混用
    jne fallback

    sub rsp, FRAME
    mov [rsp+VALUE], rcx
    mov [rsp+CAPTION], r11
    add r9d, '0'
    mov [rsp+DIGITS+2], r9w
    lea rdx, [rel stages]
    mov ecx, 3
    test r8d, r8d
    jne .rewards
    lea rdx, [rel dragons]
    inc ecx
.rewards:
    mov [rsp+DETAIL], rdx
    mov r8d, '2'                        ; 最少剩余
    mov r9d, '0'                        ; 最多剩余
.loop:
    movzx edx, word [r10+rcx*2]
    mov eax, '2'
    sub eax, edx
    mov edx, '0'
    cmp eax, edx
    cmovl eax, edx
    mov [rsp+DIGITS+6+rcx*2], ax
    cmp eax, r8d
    cmovb r8d, eax
    cmp eax, r9d
    cmova r9d, eax
    dec ecx
    jnz .loop
    mov [rsp+DIGITS+4], r8w
    mov [rsp+DIGITS+6], r9w
    lea r10, [rel equal]
    lea rdx, [rel spread]
    cmp r8d, r9d
    cmovne r10, rdx
    lea rdx, [rel entry]
    test r11, r11
    cmovnz r10, rdx
    lea r8, [rsp+DIGITS]
    lea rdx, [rsp+BUFFER]
    call format
    mov rcx, [rsp+VALUE]
    mov rax, [rcx]
    call [rax+SET_TEXT]
    mov rcx, [rsp+CAPTION]
    test rcx, rcx
    jz done
    mov r10, [rsp+DETAIL]
    lea r8, [rsp+DIGITS]
    lea rdx, [rsp+BUFFER]
    call format
    mov rax, [rcx]
    call [rax+SET_TEXT]
done:
    add rsp, FRAME
    ret

fallback:
    ; 未知编号或数据缺失沿用客户端原文，切换卡片时清除上一次的明细。
    mov rax, [rcx]
    test r11, r11
    jz .original
    sub rsp, 0x28
    mov [rsp+0x20], r11
    call [rax+SET_TEXT]
    mov rcx, [rsp+0x20]
    add rsp, 0x28
    mov rax, [rcx]
    lea rdx, [rel empty]
.original:
    jmp [rax+SET_TEXT]

; 只展开静态 UTF-16 模板，1=剩余入场，2/3=最少/最多，4..7=各奖励剩余。
format:
    mov r11, rdx
.next:
    movzx eax, word [r10]
    add r10, 2
    test eax, eax
    jz .write
    cmp eax, 7
    ja .write
    mov ax, [r8+rax*2]
.write:
    mov [r11], ax
    add r11, 2
    test ax, ax
    jnz .next
    ret

align 2
%macro label_text 1+
    %%start:
    dw %1, 0
    times (0 - (($ - %%start) > (FRAME - BUFFER))) db 0
%endmacro

%define entry_text __utf16__('入场剩余  '), 1, __utf16__('/6')
%define reward_text __utf16__('奖励剩余  '), 2
%define cap __utf16__('/2')
entry:   label_text entry_text
equal:   label_text entry_text, 10, reward_text, cap
spread:  label_text entry_text, 10, reward_text, __utf16__('～'), 3, cap
dragons: label_text __utf16__('奖励剩余  火龙 '), 4, __utf16__('/2   真龙 '), 5, __utf16__('/2   金龙 '), 6, __utf16__('/2   黑龙 '), 7, cap
stages:  label_text __utf16__('奖励剩余  一阶段 '), 4, __utf16__('/2    二阶段 '), 5, __utf16__('/2    三阶段 '), 6, cap
empty:   dw 0
