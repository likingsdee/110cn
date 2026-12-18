#ifndef QT110_BAKAL_FLIP_H
#define QT110_BAKAL_FLIP_H

#include "qt110-bakal-completion.h"

#ifdef QT110_BAKAL_CLOUD_ONLY
#ifndef QT110_BAKAL_CLOUD_PORT
#error A verified Bakal channel TCP port is required
#endif
#define BAKAL_IPV4 0xfa5cec67u /* 103.236.92.250 */
#define BAKAL_PORT_NETWORK_ORDER (((QT110_BAKAL_CLOUD_PORT & 255u) << 8) | (QT110_BAKAL_CLOUD_PORT >> 8))
#else
#define BAKAL_IPV4 0x0200007fu
#define BAKAL_PORT_NETWORK_ORDER 0x426fu
#endif

typedef void (*BakalRewardStoreFn)(void *, uint32_t, void *, uint8_t);
typedef void (*BakalRewardTerminalFn)(void *);
typedef void *(*BakalFindRaidFn)(void *);
typedef void *(*BakalFindWindowFn)(void *, uint32_t, uint32_t);
typedef void *(*BakalPacketBuilderFn)(void);
typedef void (*BakalPacketBeginFn)(void *, uint16_t);
typedef void (*BakalPacketByteFn)(void *, uint8_t);
typedef void (*BakalPacketSendFn)(void);
typedef DWORD (WINAPI *BakalTcpTableFn)(PVOID, PDWORD, BOOL, ULONG, TCP_TABLE_CLASS, ULONG);

static BakalRewardTerminalFn g_bakal_terminal_orig;
static SRWLOCK g_bakal_lock = SRWLOCK_INIT;
static Qt110BakalCompletion g_bakal_completion;

static int bakal_flip_isolation_requested(void) {
    wchar_t setting[2] = {0};
#ifdef QT110_BAKAL_CLOUD_ONLY
    const wchar_t *flag = L"QT110_BAKAL_CLOUD";
#else
    const wchar_t *flag = L"QT110_BAKAL_FLIP_TEST";
#endif
    return GetEnvironmentVariableW(flag, setting, 2) == 1
        && setting[0] == L'1';
}

static int bakal_flip_isolated_image(void) {
    wchar_t image[MAX_PATH];
#ifdef QT110_BAKAL_CLOUD_ONLY
    const wchar_t suffix[] = L"\\DNF.exe";
#else
    const wchar_t suffix[] = L"\\dnf110-bakal-flip-test-client\\DNF.exe";
#endif
    DWORD length = GetModuleFileNameW(NULL, image, MAX_PATH);
    size_t suffix_length = wcslen(suffix);
    return length < MAX_PATH && length > suffix_length
        && _wcsicmp(image + length - suffix_length, suffix) == 0;
}

static uint64_t bakal_flip_connection(void) {
    HMODULE library = LoadLibraryExW(L"iphlpapi.dll", NULL, LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (!library) return 0;
    union {
        FARPROC proc;
        BakalTcpTableFn read;
    } api;
    api.proc = GetProcAddress(library, "GetExtendedTcpTable");

    DWORD size = 0;
    MIB_TCPTABLE_OWNER_PID *table = NULL;
    uint64_t found = 0;
    if (api.proc && api.read(NULL, &size, FALSE, AF_INET, TCP_TABLE_OWNER_PID_CONNECTIONS, 0)
            == ERROR_INSUFFICIENT_BUFFER) {
        table = HeapAlloc(GetProcessHeap(), 0, size);
        if (table && api.read(table, &size, FALSE, AF_INET, TCP_TABLE_OWNER_PID_CONNECTIONS, 0) == NO_ERROR) {
            DWORD pid = GetCurrentProcessId();
            int foreign = 0;
            for (DWORD i = 0; i < table->dwNumEntries; i++) {
                const MIB_TCPROW_OWNER_PID *connection = &table->table[i];
                if (connection->dwOwningPid != pid || connection->dwState != MIB_TCP_STATE_ESTAB)
                    continue;
#ifndef QT110_BAKAL_CLOUD_ONLY
                if ((connection->dwRemoteAddr & 0xffu) != 127u) foreign = 1;
                if ((connection->dwLocalAddr & 0xffu) != 127u) continue;
#endif
                if (connection->dwRemoteAddr == BAKAL_IPV4
                    && connection->dwRemotePort == BAKAL_PORT_NETWORK_ORDER) {
                    uint64_t identity = ((uint64_t)connection->dwLocalAddr << 32) | connection->dwLocalPort;
                    if (found && found != identity) foreign = 1;
                    found = identity;
                }
            }
            if (foreign) found = 0;
        }
    }
    if (table) HeapFree(GetProcessHeap(), 0, table);
    FreeLibrary(library);
    return found;
}

/* The native raid getter resolves metadata when the manager cache is empty. */
static Qt110BakalIdentity bakal_live_raid(void)
{
    Qt110BakalIdentity identity = {0};
    void *manager = READ(void *, g_base + 0xb498e68u);
    if (!is_canonical_ptr(manager)) return identity;
    identity.raid_id = READ(uint32_t, (uintptr_t)manager + 0x20u);
    if (identity.raid_id == UINT32_MAX) return identity;
    void *raid = FN(BakalFindRaidFn, 0x39a3670u)(manager);
    if (!is_canonical_ptr(raid) || READ(uint32_t, raid) != identity.raid_id) return identity;
    uint32_t state = READ(uint32_t, (uintptr_t)raid + 0x34u);
    if (state != 4u && state != 5u) return identity;
    identity.metadata = (uintptr_t)raid;
    identity.raid_type = READ(uint32_t, (uintptr_t)raid + 0x30u);
    identity.character_id = READ(uint32_t, g_base + 0xb002570u);
    if (identity.raid_type == 8u)
        identity.connection = bakal_flip_connection();
    return identity;
}

static void bakal_arm_decoded_row(void *raw)
{
    uint32_t row = *(const uint32_t *)raw;
    unsigned character_id = row & 0xffffu;
    unsigned kind = row >> 24;
    if (kind != 0 || character_id == 0) return;
    Qt110BakalIdentity identity = bakal_live_raid();
    if (identity.character_id != character_id) return;
    AcquireSRWLockExclusive(&g_bakal_lock);
    int armed = qt110_bakal_arm(&g_bakal_completion, identity, kind, 1);
    ReleaseSRWLockExclusive(&g_bakal_lock);
    if (armed) log_file_only("[BakalFlipTest] native N587 committed own Bakal reward row");
}

/* 39abf63 is the only patched N587 call to the native row store. Decode and
   store complete first, then consider the original parser's own row metadata. */
static __attribute__((noinline, used)) void bakal_reward_store_hook(void *container, uint32_t group,
    void *cards, uint8_t flags, uint32_t row)
{
    FN(BakalRewardStoreFn, 0x380fdb0u)(container, group, cards, flags);
    if (group == 0)
        qt110_guard(bakal_arm_decoded_row, &row, NULL);
}

static __attribute__((naked)) void bakal_reward_store_callsite(void)
{
    __asm__(
        "movzwl 0x6c(%rsp), %eax\n"
        "movzbl 0x68(%rsp), %r10d\n"
        "shll $24, %r10d\n"
        "orl %r10d, %eax\n"
        "sub $0x38, %rsp\n"
        "mov %eax, 0x20(%rsp)\n"
        "call bakal_reward_store_hook\n"
        "add $0x38, %rsp\n"
        "ret\n");
}

static void bakal_flip_emit(void) {
    BakalPacketBuilderFn builder = FN(BakalPacketBuilderFn, 0x591d3c0u);
    BakalPacketBeginFn begin = FN(BakalPacketBeginFn, 0x591da00u);
    BakalPacketByteFn write_byte = FN(BakalPacketByteFn, 0x591e860u);
    BakalPacketSendFn send = FN(BakalPacketSendFn, 0x591e6f0u);
    begin(builder(), 652u);
    write_byte(builder(), 0xfeu);
    write_byte(builder(), 0u);
    send();
    log_file_only("[BakalFlipTest] sent C652 FE 00 after the native 0x290 timeline finished");
}

typedef struct {
    void *closure;
    Qt110BakalIdentity raid;
    int live_window;
} BakalTerminalContext;

static void bakal_identify_terminal(void *raw)
{
    BakalTerminalContext *event = raw;
    void *window = READ(void *, (uintptr_t)event->closure + 8u);
    void *ui = READ(void *, g_base + 0xb498eb8u);
    if (!is_canonical_ptr(window) || !is_canonical_ptr(ui)
        || READ(uintptr_t, window) != (uintptr_t)(g_base + 0x77c1d88u)
        || FN(BakalFindWindowFn, 0x522f140u)(ui, 0x290u, 0u) != window)
        return;
    event->raid = bakal_live_raid();
    event->live_window = 1;
}

static void bakal_refresh_live_raid(void *out)
{
    *(Qt110BakalIdentity *)out = bakal_live_raid();
}

static void bakal_reward_terminal_hook(void *closure)
{
    BakalTerminalContext event = { .closure = closure };
    if (closure) qt110_guard(bakal_identify_terminal, &event, NULL);
    g_bakal_terminal_orig(closure);
    if (!event.live_window) return;

    /* Re-check after the native final callback, since teardown can leave the
       raid or retire the transport before this extension sends its receipt. */
    AcquireSRWLockShared(&g_bakal_lock);
    int armed = g_bakal_completion.armed;
    ReleaseSRWLockShared(&g_bakal_lock);
    if (!armed) return;
    Qt110BakalIdentity live = {0};
    if (!qt110_guard(bakal_refresh_live_raid, &live, NULL)
        || !qt110_bakal_same_raid(event.raid, live))
        event.raid.connection = 0;
    else if (live.connection != event.raid.connection)
        event.raid.connection = 0;

    AcquireSRWLockExclusive(&g_bakal_lock);
    int complete = qt110_bakal_complete(&g_bakal_completion, event.raid, 1);
    ReleaseSRWLockExclusive(&g_bakal_lock);
    if (complete) bakal_flip_emit();
}

static void bakal_flip_initialize_trampoline(uint8_t *page, const HookSpec *hook)
{
    uint8_t *entry = page + 160;
    memcpy(entry, hook->before, hook->size);
    jump_absolute(entry + hook->size, g_base + hook->rva + hook->size);
    g_bakal_terminal_orig = (BakalRewardTerminalFn)(uintptr_t)entry;
}

#endif
