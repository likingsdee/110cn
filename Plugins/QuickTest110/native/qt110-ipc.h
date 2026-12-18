#ifndef QT110_IPC_H
#define QT110_IPC_H
#include <windows.h>
#include <stdint.h>
#include <stdio.h>
#include <string.h>

#define QT110_IPC_MAGIC   0x31315149u /* "IQ11" */
#define QT110_IPC_VERSION 1u

enum {
    QT110_IPC_FLAG_KILL      = 1u << 0,
    QT110_IPC_FLAG_GOD       = 1u << 1,
    QT110_IPC_FLAG_DMG100    = 1u << 2,
    QT110_IPC_FLAG_SPEED     = 1u << 3,
    QT110_IPC_FLAG_DI_ACTIVE = 1u << 4,

    QT110_CMD_NONE           = 0,
    QT110_CMD_SET_KILL       = 1,
    QT110_CMD_SET_GOD        = 2,
    QT110_CMD_SET_DMG100     = 3,
    QT110_CMD_SET_SPEED      = 4,
    QT110_CMD_TRIGGER_ONCE   = 5
};

typedef struct {
    uint32_t magic;
    uint32_t version;
    uint32_t pid;
    uint32_t installed;
    uint32_t scene_mode;
    uint32_t player_ready;
    uint32_t flags;
    uint32_t heartbeat;
    volatile LONG cmd_seq;
    volatile LONG cmd_ack;
    volatile LONG cmd_op;
    volatile LONG cmd_val;
    uint32_t reserved[4];
} Qt110IpcBlock;

typedef char qt110_ipc_size_assert[(sizeof(Qt110IpcBlock) == 64) ? 1 : -1];

static inline int qt110_ipc_format_name(wchar_t out[64], DWORD pid) {
    int n = swprintf(out, 64, L"Local\\DNF110QuickTest.Ctrl.%lu", (unsigned long)pid);
    return n > 0 && n < 64;
}

static inline int qt110_ipc_pop_command(Qt110IpcBlock *blk, LONG *out_op, LONG *out_val) {
    if (!blk || !out_op || !out_val) return 0;
    LONG seq = InterlockedCompareExchange(&blk->cmd_seq, 0, 0);
    LONG ack = InterlockedCompareExchange(&blk->cmd_ack, 0, 0);
    if (seq == ack) return 0;
    MemoryBarrier();
    *out_op  = InterlockedCompareExchange(&blk->cmd_op, 0, 0);
    *out_val = InterlockedCompareExchange(&blk->cmd_val, 0, 0);
    InterlockedExchange(&blk->cmd_ack, seq);
    return 1;
}

#endif
