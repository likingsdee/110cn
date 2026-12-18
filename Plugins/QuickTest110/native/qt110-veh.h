#ifndef QT110_VEH_H
#define QT110_VEH_H
#include <windows.h>
#include <stdint.h>
#include <stddef.h>

/* Thread-local hardware exception guard for MinGW-w64 x86_64 GCC.
 * Restores non-volatile Win64 registers directly in CONTEXT and returns
 * EXCEPTION_CONTINUE_EXECUTION, avoiding RtlUnwindEx/longjmp across
 * KiUserExceptionDispatcher and never swallowing C++ exceptions (0xE06D7363). */

typedef struct __attribute__((aligned(16))) {
    uint64_t rbx;   /* 0x00 */
    uint64_t rbp;   /* 0x08 */
    uint64_t rsi;   /* 0x10 */
    uint64_t rdi;   /* 0x18 */
    uint64_t r12;   /* 0x20 */
    uint64_t r13;   /* 0x28 */
    uint64_t r14;   /* 0x30 */
    uint64_t r15;   /* 0x38 */
    uint64_t rsp;   /* 0x40 */
    uint64_t rip;   /* 0x48 */
    uint32_t mxcsr; /* 0x50 */
    uint32_t pad0;  /* 0x54 */
    uint64_t pad1;  /* 0x58 */
    M128A xmm[10];  /* 0x60..0xFF: Xmm6..Xmm15 */
} Qt110Win64Regs;

typedef struct Qt110GuardFrame {
    Qt110Win64Regs regs;
    struct Qt110GuardFrame *prev;
    volatile DWORD code;
} Qt110GuardFrame;

static DWORD g_qt110_guard_tls = TLS_OUT_OF_INDEXES;
static INIT_ONCE g_qt110_veh_once = INIT_ONCE_STATIC_INIT;
static PVOID g_qt110_veh_handle = NULL;

static inline Qt110GuardFrame *qt110_guard_get_top(void) {
    if (g_qt110_guard_tls == TLS_OUT_OF_INDEXES) return NULL;
    return (Qt110GuardFrame *)TlsGetValue(g_qt110_guard_tls);
}

static inline void qt110_guard_set_top(Qt110GuardFrame *frame) {
    if (g_qt110_guard_tls != TLS_OUT_OF_INDEXES) TlsSetValue(g_qt110_guard_tls, frame);
}

static inline int qt110_is_hardware_fault(DWORD code) {
    switch (code) {
        case EXCEPTION_ACCESS_VIOLATION:
        case EXCEPTION_IN_PAGE_ERROR:
        case EXCEPTION_DATATYPE_MISALIGNMENT:
        case EXCEPTION_ARRAY_BOUNDS_EXCEEDED:
        case EXCEPTION_ILLEGAL_INSTRUCTION:
        case EXCEPTION_PRIV_INSTRUCTION:
        case EXCEPTION_INT_DIVIDE_BY_ZERO:
        case EXCEPTION_INT_OVERFLOW:
        case EXCEPTION_FLT_DIVIDE_BY_ZERO:
        case EXCEPTION_FLT_INVALID_OPERATION:
        case EXCEPTION_STACK_OVERFLOW:
            return 1;
        default:
            return 0;
    }
}

static LONG CALLBACK qt110_veh_handler(EXCEPTION_POINTERS *ep) {
    Qt110GuardFrame *frame = qt110_guard_get_top();
    if (!frame || !ep || !ep->ExceptionRecord || !ep->ContextRecord) {
        return EXCEPTION_CONTINUE_SEARCH;
    }
    DWORD code = ep->ExceptionRecord->ExceptionCode;
    if (!qt110_is_hardware_fault(code)) {
        return EXCEPTION_CONTINUE_SEARCH;
    }
    qt110_guard_set_top(frame->prev);
    frame->code = code;
    CONTEXT *c = ep->ContextRecord;
    c->Rax = 1;
    c->Rbx = frame->regs.rbx;
    c->Rbp = frame->regs.rbp;
    c->Rsi = frame->regs.rsi;
    c->Rdi = frame->regs.rdi;
    c->R12 = frame->regs.r12;
    c->R13 = frame->regs.r13;
    c->R14 = frame->regs.r14;
    c->R15 = frame->regs.r15;
    c->Rsp = frame->regs.rsp;
    c->Rip = frame->regs.rip;
    c->EFlags &= ~0x0400u; /* Clear Direction Flag (DF) per Win64 ABI */
    c->MxCsr = frame->regs.mxcsr;
    c->Xmm6  = frame->regs.xmm[0];
    c->Xmm7  = frame->regs.xmm[1];
    c->Xmm8  = frame->regs.xmm[2];
    c->Xmm9  = frame->regs.xmm[3];
    c->Xmm10 = frame->regs.xmm[4];
    c->Xmm11 = frame->regs.xmm[5];
    c->Xmm12 = frame->regs.xmm[6];
    c->Xmm13 = frame->regs.xmm[7];
    c->Xmm14 = frame->regs.xmm[8];
    c->Xmm15 = frame->regs.xmm[9];
    return EXCEPTION_CONTINUE_EXECUTION;
}

static BOOL CALLBACK qt110_veh_init_cb(PINIT_ONCE once, PVOID param, PVOID *ctx) {
    (void)once; (void)param; (void)ctx;
    DWORD tls = TlsAlloc();
    if (tls == TLS_OUT_OF_INDEXES) return TRUE;
    g_qt110_guard_tls = tls;
    g_qt110_veh_handle = AddVectoredExceptionHandler(1, qt110_veh_handler);
    return TRUE;
}

static inline int qt110_veh_ensure_installed(void) {
    InitOnceExecuteOnce(&g_qt110_veh_once, qt110_veh_init_cb, NULL, NULL);
    return g_qt110_guard_tls != TLS_OUT_OF_INDEXES && g_qt110_veh_handle != NULL;
}

/* Win64 ABI capture routine: saves all callee-saved registers, caller RSP/RIP,
 * MXCSR and XMM6..XMM15 into [rcx], returns 0 initially, or 1 when resumed by VEH. */
extern int qt110_capture_win64(Qt110Win64Regs *regs) __attribute__((returns_twice));
__asm__(
    ".text\n"
    ".p2align 4\n"
    "qt110_capture_win64:\n"
    "  movq %rbx, 0x00(%rcx)\n"
    "  movq %rbp, 0x08(%rcx)\n"
    "  movq %rsi, 0x10(%rcx)\n"
    "  movq %rdi, 0x18(%rcx)\n"
    "  movq %r12, 0x20(%rcx)\n"
    "  movq %r13, 0x28(%rcx)\n"
    "  movq %r14, 0x30(%rcx)\n"
    "  movq %r15, 0x38(%rcx)\n"
    "  leaq 8(%rsp), %rax\n"
    "  movq %rax, 0x40(%rcx)\n"
    "  movq (%rsp), %rax\n"
    "  movq %rax, 0x48(%rcx)\n"
    "  stmxcsr 0x50(%rcx)\n"
    "  movdqu %xmm6,  0x60(%rcx)\n"
    "  movdqu %xmm7,  0x70(%rcx)\n"
    "  movdqu %xmm8,  0x80(%rcx)\n"
    "  movdqu %xmm9,  0x90(%rcx)\n"
    "  movdqu %xmm10, 0xA0(%rcx)\n"
    "  movdqu %xmm11, 0xB0(%rcx)\n"
    "  movdqu %xmm12, 0xC0(%rcx)\n"
    "  movdqu %xmm13, 0xD0(%rcx)\n"
    "  movdqu %xmm14, 0xE0(%rcx)\n"
    "  movdqu %xmm15, 0xF0(%rcx)\n"
    "  xorl %eax, %eax\n"
    "  ret\n"
);

/* Execute fn(ctx) under thread-local VEH protection.
 * Returns 1 if fn completed without hardware faults, 0 if a hardware fault was caught. */
static __attribute__((noinline)) int qt110_guard(void (*fn)(void *), void *ctx, DWORD *out_code) {
    void (*volatile saved_fn)(void *) = fn;
    void *volatile saved_ctx = ctx;
    DWORD *volatile saved_out = out_code;
    if (saved_out) *saved_out = 0;
    if (!qt110_veh_ensure_installed()) {
        if (saved_out) *saved_out = ERROR_NOT_ENOUGH_MEMORY;
        return 0;
    }
    Qt110GuardFrame frame;
    frame.prev = qt110_guard_get_top();
    frame.code = 0;
    if (qt110_capture_win64(&frame.regs) == 0) {
        qt110_guard_set_top(&frame);
        saved_fn(saved_ctx);
        qt110_guard_set_top(frame.prev);
        return 1;
    }
    if (saved_out) *saved_out = frame.code;
    return 0;
}

#endif
