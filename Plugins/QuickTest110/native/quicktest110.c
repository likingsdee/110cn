#define WIN32_LEAN_AND_MEAN
#include <winsock2.h>
#include <windows.h>
#include <tlhelp32.h>
#include <iphlpapi.h>
#include <stdint.h>
#include <stddef.h>
#include <stdio.h>
#include <stdarg.h>
#include <string.h>
#include <wchar.h>
#include "qt110-logic.h"
#include "qt110-ui-log.h"
#include "qt110-threads.h"
#include "qt110-veh.h"
#include "qt110-ipc.h"

/* 110CN DNF.exe verified static RVAs (ImageBase = 0x140000000, SizeOfImage = 0x0de11000) */
enum {
    RVA_IMAGE_MIN_SIZE      = 0x0de11000u,

    RVA_HOOK_SCENE_UPDATE   = 0x45ce0f0u,
    RVA_FN_SCENE_GETMODE    = 0x45d09c0u,
    RVA_HOOK_KB_UPDATE      = 0x5bca370u,
    RVA_HOOK_KB_SAMPLE      = 0x5bca470u,
    RVA_HOOK_MONSTER_SETHP  = 0x493a440u,
    RVA_HOOK_PLAYER_SETHP   = 0x47fb4f0u,
    RVA_HOOK_DUNGEON_SPEED  = 0x5d4aef0u,
    RVA_HOOK_TOWN_SPEED     = 0x474de70u,

    RVA_GLOBAL_SCENE_MGR    = 0xb47b0f8u,
    RVA_FN_GET_OBJ_LIST     = 0x45d1420u,
    RVA_FN_LIST_GET_COUNT   = 0x49566b0u,
    RVA_FN_LIST_GET_AT      = 0x4956610u,

    RVA_FN_GET_LOCAL_PLAYER = 0x4a3fc70u,

    RVA_GLOBAL_TOWN_CTRL    = 0xbd76840u,
    RVA_GLOBAL_TOWN_PTR     = 0xbd76848u,
    OFF_TOWN_SPEED_SCALAR   = 0x0f24u,

    RVA_GLOBAL_CHAT_MGR     = 0xb498eb8u,
    OFF_CHAT_WINDOW         = 0x0090u,
    OFF_CHAT_PAGES          = 0x0480u,
    RVA_FN_CHAT_ADD_SYS     = 0x4b0d5f0u,

    VSLOT_CHECK_TYPE        = 0x0080u,
    VSLOT_GET_TYPE          = 0x0088u,
    VSLOT_GET_CANONICAL     = 0x0508u,
    VSLOT_GET_TEAM          = 0x09e8u,
    VSLOT_IS_DEAD           = 0x09f0u,
    VSLOT_IS_ENEMY          = 0x0a18u,
    VSLOT_SET_HP            = 0x0b58u,
    VSLOT_GET_HP            = 0x0b60u,
    VSLOT_GET_MAX_HP        = 0x0b68u,
    VSLOT_GET_PARAMETER     = 0x1148u,

    RVA_VT_CHECK_TYPE       = 0x4723310u,
    RVA_VT_GET_TYPE         = 0x20469e0u,
    RVA_VT_GET_CANONICAL    = 0x0154c30u,
    RVA_VT_GET_TEAM         = 0x48e0140u,
    RVA_VT_IS_DEAD          = 0x47aab90u,
    RVA_VT_IS_ENEMY         = 0x48e18f0u,
    RVA_VT_GET_HP           = 0x47a59b0u,
    RVA_VT_GET_MAX_HP       = 0x47a59f0u,

    QT110_WINLOAD_MAGIC     = 0x31315451u, /* "QT11" */
    QT110_WINLOAD_VERSION   = 1u
};

#define READ(T, A) (*(T *)(uintptr_t)(A))
#define FN(T, RVA) ((T)(uintptr_t)(g_base + (RVA)))
#define VFN(T, OBJ, OFF) ((T)(uintptr_t)READ(void *, READ(uintptr_t, OBJ) + (OFF)))

typedef uintptr_t (*SceneUpdateFn)(void *, void *);
typedef uint32_t (*SceneGetModeFn)(void *);
typedef void (*KeyboardUpdateFn)(void *);
typedef HRESULT (*KeyboardSampleFn)(void *, DWORD, void *);
typedef void (*SetHpFn)(void *, int64_t, void *, uint8_t);
typedef int32_t (*DungeonSpeedFn)(void *);
typedef void (*TownSpeedFn)(void *);

typedef void *(*GetObjectListFn)(void *, uint8_t, int32_t);
typedef int32_t (*ListCountFn)(void *);
typedef void *(*ListGetAtFn)(void *, int32_t);
typedef void *(*GetLocalPlayerFn)(void);

typedef uint8_t (*CheckTypeFn)(void *, uint32_t);
typedef uint32_t (*GetTypeFn)(void *);
typedef void *(*GetCanonicalFn)(void *);
typedef int32_t (*GetTeamFn)(void *);
typedef uint8_t (*IsDeadFn)(void *);
typedef uint8_t (*IsEnemyFn)(void *, void *);
typedef int64_t (*GetHpFn)(void *);
typedef void *(*GetParameterFn)(void *, int32_t);

typedef void (*ChatAddSystemFn)(void *, const wchar_t *, uint32_t, uint32_t, void *, uint32_t, uint8_t, uint8_t, void *);

/* Embedded exact byte signatures verified both at install time and statically by Audit-Native110.py */
typedef struct { uint32_t rva; const char *hex; } Signature;
static const Signature signatures[] = {
    {0x45ce0f0,"405556574154"},
    {0x59a371d,"488B0DD479AD05488B01488D542448FF5010"},
    {0x45d09c0,"40534883EC20"},
    {0x5bca370,"40574883EC30"},
    {0x5bca45f,"488B8F40110000488B014C8D87380D0000BA00010000FF5048"},
    {0x493a440,"4053555657"},
    {0x47fb4f0,"48895C2408"},
    {0x5d4aef0,"660F6E8164010000"},
    {0x474de70,"48895C2408"},
    {0x474de93,"F30F108B240F0000"},
    {0x4a3fc70,"488B0DB16B33074533C9488B15AF6B3307"},
    {0x48e0140,"8B81400E0000C3"},
    {0x4723310,"8B813401000023C23BC20F94C0C3"},
    {0x20469e0,"8B8134010000C3"},
    {0x20c9a0,"8B813C010000C3"},
    {0x47aab90,"80B9B8410000010F94C0C3"},
    {0x48e196e,"498D429C4883F863770EB201"},
    {0x47a59b0,"4883EC28488B01FF9098110000488B00"},
    {0x47a59f0,"4883EC28488B01BA03000000FF904811"},
    {0x522f790,"488B8190000000C3"},
    {0x4b0d49b,"488B8F80040000"},
    {0x39abf63,"E8483EE6FF"},
    {0x120ca30,"40534883EC20"},
    {0x380fdb0,"44884C242089542410"},
    {0x39a3670,"40534883EC20488B4128"},
    {0x522f140,"48895C2408574883EC204863"},
    {0x39ab6c4,"488D4C2464E8027F0702"},
    {0x39ab6f1,"BA01000000488D4C246CE880700702BA01000000488D4C246AE8"},
    {0x1214840,"40534883EC20488BD9E8F2FF8903"},
    {0x1213da5,"48898D000600004889BD08060000488D8D00060000"},
    {0x1213e19,"48898D400600004889BD48060000488D8D40060000"},
};

static HMODULE g_module;
static uint8_t *g_base;
static wchar_t g_log_path[MAX_PATH];
static SRWLOCK g_log_lock = SRWLOCK_INIT;

static Qt110UiLogs g_ui_queue;
static SRWLOCK g_ui_lock = SRWLOCK_INIT;
static volatile LONG g_ui_disabled;
static DWORD g_ui_thread;
static uint64_t g_ui_next_tick;

static volatile LONG g_installed;
static volatile LONG g_installing;
static volatile LONG g_permanent_failure;
static volatile LONG g_status;
static volatile LONG g_scene_gate;

static volatile LONG g_kill;          /* Ins 自动秒杀 */
static volatile LONG g_god;           /* F9  锁血无敌 */
static volatile LONG g_dmg100;        /* F10 伤害100倍 */
static volatile LONG g_speed;         /* `   移速倍率 */
static volatile LONG g_pending_toggles;
static volatile LONG g_pending_once;  /* F8  手动点杀脉冲 */
static volatile LONG g_input_failed;

static volatile LONG g_dmg_logged;
static volatile LONG g_speed_logged;
static volatile LONG g_god_logged;

static Qt110InputLatch g_input_latch;
static Qt110InputLatch g_fallback_latch;
static volatile LONGLONG g_di_last_tick;
static volatile LONG g_frame_ready_logged;
static uint32_t g_last_logged_mode = 0xFFFFFFFFu;
static HANDLE g_ipc_map;
static Qt110IpcBlock *g_ipc;
static uint64_t g_last_auto_kill_tick;
static uint64_t g_last_locked_notice_tick;

typedef struct { void *actor; uint64_t until_tick; } LockedActorCooldown;
static LockedActorCooldown g_locked_actors[32];

enum {
    REENTRY_SCENE = 1u << 0,
    REENTRY_SETHP = 1u << 1,
    REENTRY_KILL  = 1u << 2,
    REENTRY_SPEED = 1u << 3,
    REENTRY_TOWN  = 1u << 4
};
static DWORD g_reentry_tls = TLS_OUT_OF_INDEXES;

static uintptr_t reentry_get(void) {
    if (g_reentry_tls == TLS_OUT_OF_INDEXES) return 0;
    return (uintptr_t)TlsGetValue(g_reentry_tls);
}
static int reentry_has(uintptr_t bit) { return (reentry_get() & bit) != 0; }
static void reentry_set(uintptr_t bit) {
    if (g_reentry_tls != TLS_OUT_OF_INDEXES) TlsSetValue(g_reentry_tls, (LPVOID)(reentry_get() | bit));
}
static void reentry_clear(uintptr_t bit) {
    if (g_reentry_tls != TLS_OUT_OF_INDEXES) TlsSetValue(g_reentry_tls, (LPVOID)(reentry_get() & ~bit));
}

static SceneUpdateFn g_scene_update_orig;
static KeyboardUpdateFn g_kb_update_orig;
static SetHpFn g_monster_sethp_orig;
static SetHpFn g_player_sethp_orig;
static DungeonSpeedFn g_dungeon_speed_orig;
static TownSpeedFn g_town_speed_orig;

static void init_log_path(void) {
    if (g_log_path[0]) return;
    wchar_t path[MAX_PATH];
    DWORD len = GetModuleFileNameW(g_module, path, MAX_PATH);
    if (!len || len >= MAX_PATH) return;
    wchar_t *slash = wcsrchr(path, L'\\');
    if (slash) *slash = 0;
    swprintf(g_log_path, MAX_PATH, L"%ls\\quicktest110-%lu.log", path, (unsigned long)GetCurrentProcessId());
}

static void write_file_line(const char *message) {
    if (!g_log_path[0]) return;
    AcquireSRWLockExclusive(&g_log_lock);
    HANDLE file = CreateFileW(g_log_path, FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE,
                              NULL, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, NULL);
    if (file != INVALID_HANDLE_VALUE) {
        SYSTEMTIME st;
        GetLocalTime(&st);
        char line[768];
        int n = snprintf(line, sizeof(line), "[%02u:%02u:%02u.%03u] %s\r\n",
                         st.wHour, st.wMinute, st.wSecond, st.wMilliseconds, message);
        if (n > 0) {
            DWORD written = 0;
            DWORD bytes = (DWORD)((size_t)n >= sizeof(line) ? sizeof(line) - 1 : (size_t)n);
            WriteFile(file, line, bytes, &written, NULL);
        }
        CloseHandle(file);
    }
    ReleaseSRWLockExclusive(&g_log_lock);
}

static void ui_push_text(const char *text) {
    if (InterlockedCompareExchange(&g_ui_disabled, 0, 0)) return;
    AcquireSRWLockExclusive(&g_ui_lock);
    if (!g_ui_disabled) qt110_ui_log_push(&g_ui_queue, text);
    ReleaseSRWLockExclusive(&g_ui_lock);
}

static void log_line(const char *fmt, ...) {
    char msg[512];
    va_list args;
    va_start(args, fmt);
    int n = vsnprintf(msg, sizeof(msg), fmt, args);
    va_end(args);
    if (n <= 0) return;
    write_file_line(msg);
    ui_push_text(msg);
}

static void log_file_only(const char *fmt, ...) {
    char msg[512];
    va_list args;
    va_start(args, fmt);
    int n = vsnprintf(msg, sizeof(msg), fmt, args);
    va_end(args);
    if (n <= 0) return;
    write_file_line(msg);
}

static int is_canonical_ptr(const void *p) {
    uintptr_t v = (uintptr_t)p;
    return v >= 0x10000u && v < 0x00007FFFFFFFFFFFu;
}

static int vslot_matches(void *obj, uint32_t slot_off, uint32_t expected_rva) {
    if (!is_canonical_ptr(obj)) return 0;
    uintptr_t vt = READ(uintptr_t, obj);
    if (!is_canonical_ptr((const void *)vt)) return 0;
    uintptr_t fn = READ(uintptr_t, vt + slot_off);
    return fn == (uintptr_t)(g_base + expected_rva);
}

static void *get_scene_mgr(void) {
    void *mgr = READ(void *, g_base + RVA_GLOBAL_SCENE_MGR);
    return is_canonical_ptr(mgr) ? mgr : NULL;
}

static uint32_t query_scene_mode(void) {
    void *mgr = get_scene_mgr();
    if (!mgr || !g_base) return 0;
    return FN(SceneGetModeFn, RVA_FN_SCENE_GETMODE)(mgr);
}

static void *get_local_player(void) {
    if (!g_base) return NULL;
    void *player = FN(GetLocalPlayerFn, RVA_FN_GET_LOCAL_PLAYER)();
    return is_canonical_ptr(player) ? player : NULL;
}

static int is_local_town_actor(void *town_actor) {
    if (!is_canonical_ptr(town_actor)) return 0;
    void *ctrl = READ(void *, g_base + RVA_GLOBAL_TOWN_CTRL);
    void *ptr  = READ(void *, g_base + RVA_GLOBAL_TOWN_PTR);
    if (!is_canonical_ptr(ctrl) || !is_canonical_ptr(ptr)) return 0;
    if (READ(int32_t, (uint8_t *)ctrl + 8) <= 0) return 0;
    return ptr == (void *)((uint8_t *)town_actor + 0x30);
}

static int check_actor_hostile(void *player, void *actor) {
    if (!is_canonical_ptr(player) || !is_canonical_ptr(actor) || actor == player) return QT110_TARGET_UNKNOWN;
    if (!vslot_matches(player, VSLOT_GET_TEAM, RVA_VT_GET_TEAM) ||
        !vslot_matches(player, VSLOT_IS_ENEMY, RVA_VT_IS_ENEMY)) {
        return QT110_TARGET_UNKNOWN;
    }
    if (!vslot_matches(actor, VSLOT_GET_TEAM, RVA_VT_GET_TEAM) ||
        !vslot_matches(actor, VSLOT_IS_ENEMY, RVA_VT_IS_ENEMY) ||
        !vslot_matches(actor, VSLOT_GET_HP, RVA_VT_GET_HP)) {
        return QT110_TARGET_UNKNOWN;
    }
    int32_t player_team = VFN(GetTeamFn, player, VSLOT_GET_TEAM)(player);
    int32_t actor_team  = VFN(GetTeamFn, actor, VSLOT_GET_TEAM)(actor);
    uint8_t is_enemy    = VFN(IsEnemyFn, player, VSLOT_IS_ENEMY)(player, actor);
    return qt110_target_relation(player_team, actor_team, is_enemy);
}

static void *resolve_entity_owner(void *entity) {
    if (!is_canonical_ptr(entity)) return NULL;
    if (vslot_matches(entity, VSLOT_GET_CANONICAL, RVA_VT_GET_CANONICAL)) {
        return entity;
    }
    if (!vslot_matches(entity, VSLOT_GET_TEAM, RVA_VT_GET_TEAM)) {
        return NULL;
    }
    uintptr_t vt = READ(uintptr_t, entity);
    if (!is_canonical_ptr((const void *)vt)) return NULL;
    uintptr_t fn = READ(uintptr_t, vt + VSLOT_GET_CANONICAL);
    if (fn < (uintptr_t)g_base || fn >= (uintptr_t)g_base + RVA_IMAGE_MIN_SIZE) {
        return NULL;
    }
    void *owner = ((GetCanonicalFn)(uintptr_t)fn)(entity);
    return is_canonical_ptr(owner) ? owner : NULL;
}

static int check_attacker_friendly(void *player, void *victim, void *attacker) {
    if (!is_canonical_ptr(player) || !is_canonical_ptr(victim) || !is_canonical_ptr(attacker)) return 0;
    if (attacker == victim) return 0;
    if (!vslot_matches(player, VSLOT_GET_TEAM, RVA_VT_GET_TEAM) ||
        !vslot_matches(player, VSLOT_IS_ENEMY, RVA_VT_IS_ENEMY)) {
        return 0;
    }
    int32_t player_team = VFN(GetTeamFn, player, VSLOT_GET_TEAM)(player);
    if (player_team != 0) return 0;

    void *player_canonical = resolve_entity_owner(player);
    if (!player_canonical) player_canonical = player;

    void *attacker_owner = resolve_entity_owner(attacker);
    void *source = attacker_owner ? attacker_owner : attacker;

    if (source == player || source == player_canonical ||
        attacker == player || attacker == player_canonical) {
        return qt110_attacker_is_friendly(
            player, player_canonical, victim, attacker, attacker_owner,
            player_team, player_team, 1, 0
        );
    }

    int32_t source_team = -1;
    int source_team_valid = 0;
    uint8_t source_is_enemy = 1;
    if (source != victim &&
        vslot_matches(source, VSLOT_GET_TEAM, RVA_VT_GET_TEAM) &&
        vslot_matches(source, VSLOT_CHECK_TYPE, RVA_VT_CHECK_TYPE)) {
        source_team = VFN(GetTeamFn, source, VSLOT_GET_TEAM)(source);
        source_team_valid = 1;
        source_is_enemy = VFN(IsEnemyFn, player, VSLOT_IS_ENEMY)(player, source);
    }
    return qt110_attacker_is_friendly(
        player, player_canonical, victim, attacker, attacker_owner,
        player_team, source_team, source_team_valid, source_is_enemy
    );
}

/* ==================== UI Chat Bridge Drain ==================== */

typedef struct {
    void *chat;
    const uint16_t *text;
} UiChatCtx;

static void ui_chat_find_fn(void *raw) {
    UiChatCtx *c = (UiChatCtx *)raw;
    c->chat = NULL;
    void *mgr = READ(void *, g_base + RVA_GLOBAL_CHAT_MGR);
    if (!is_canonical_ptr(mgr)) return;
    void *chat = READ(void *, (uint8_t *)mgr + OFF_CHAT_WINDOW);
    if (!is_canonical_ptr(chat)) return;
    void *pages = READ(void *, (uint8_t *)chat + OFF_CHAT_PAGES);
    if (!is_canonical_ptr(pages)) return;
    c->chat = chat;
}

static void ui_chat_append_fn(void *raw) {
    UiChatCtx *c = (UiChatCtx *)raw;
    FN(ChatAddSystemFn, RVA_FN_CHAT_ADD_SYS)(c->chat, (const wchar_t *)c->text, 0xff9bc8e6u, 30u, NULL, 0u, 0u, 0u, NULL);
}

static void disable_ui_bridge(DWORD code) {
    if (InterlockedExchange(&g_ui_disabled, 1)) return;
    AcquireSRWLockExclusive(&g_ui_lock);
    qt110_ui_log_clear(&g_ui_queue);
    ReleaseSRWLockExclusive(&g_ui_lock);
    log_file_only("[UI日志] 已停用游戏内右侧提示（异常 0x%08lX），文件日志继续记录。", (unsigned long)code);
}

static void drain_ui_logs(uint32_t mode) {
    if (mode != 1 && mode != 3) return;
    if (InterlockedCompareExchange(&g_ui_disabled, 0, 0)) return;
    DWORD tid = GetCurrentThreadId();
    uint64_t now = GetTickCount64();
    if ((g_ui_thread && g_ui_thread != tid) || now < g_ui_next_tick) return;

    AcquireSRWLockShared(&g_ui_lock);
    int pending = g_ui_queue.count != 0;
    ReleaseSRWLockShared(&g_ui_lock);
    if (!pending) return;

    UiChatCtx ctx = { NULL, NULL };
    DWORD fault = 0;
    if (!qt110_guard(ui_chat_find_fn, &ctx, &fault)) { disable_ui_bridge(fault); return; }
    if (!ctx.chat) return;

    g_ui_thread = tid;
    g_ui_next_tick = now + QT110_UI_INTERVAL_MS;
    for (unsigned i = 0; i < QT110_UI_BATCH; i++) {
        uint16_t text[QT110_UI_TEXT_UNITS];
        AcquireSRWLockExclusive(&g_ui_lock);
        int ok = qt110_ui_log_pop(&g_ui_queue, text);
        ReleaseSRWLockExclusive(&g_ui_lock);
        if (!ok) break;
        ctx.text = text;
        if (!qt110_guard(ui_chat_append_fn, &ctx, &fault)) { disable_ui_bridge(fault); break; }
    }
}

/* ==================== Room Kill / Manual Kill ==================== */

static int is_actor_in_cooldown(void *actor, uint64_t now) {
    for (size_t i = 0; i < 32; i++) {
        if (g_locked_actors[i].actor == actor && now < g_locked_actors[i].until_tick) return 1;
    }
    return 0;
}

static void mark_actor_cooldown(void *actor, uint64_t until) {
    size_t empty = 32, oldest = 0;
    uint64_t oldest_t = UINT64_MAX;
    for (size_t i = 0; i < 32; i++) {
        if (g_locked_actors[i].actor == actor) { g_locked_actors[i].until_tick = until; return; }
        if (!g_locked_actors[i].actor && empty == 32) empty = i;
        if (g_locked_actors[i].until_tick < oldest_t) { oldest_t = g_locked_actors[i].until_tick; oldest = i; }
    }
    size_t idx = (empty < 32) ? empty : oldest;
    g_locked_actors[idx].actor = actor;
    g_locked_actors[idx].until_tick = until;
}

static void heal_local_player_full(void) {
    void *player = get_local_player();
    if (!player) return;
    if (!vslot_matches(player, VSLOT_GET_HP, RVA_VT_GET_HP) ||
        !vslot_matches(player, VSLOT_GET_MAX_HP, RVA_VT_GET_MAX_HP)) return;
    int64_t cur = VFN(GetHpFn, player, VSLOT_GET_HP)(player);
    int64_t max = VFN(GetHpFn, player, VSLOT_GET_MAX_HP)(player);
    if (max > 0 && cur < max) {
        reentry_set(REENTRY_SETHP);
        VFN(SetHpFn, player, VSLOT_SET_HP)(player, max, NULL, 0);
        reentry_clear(REENTRY_SETHP);
        log_line("[无敌] 已自动补满血量：%lld -> %lld", (long long)cur, (long long)max);
    }
}

static void scan_and_kill_room(int is_manual) {
    void *mgr = get_scene_mgr();
    void *player = get_local_player();
    if (!mgr || !player) {
        if (is_manual) log_line("[点杀] 未找到当前副本角色，稍后重试。");
        return;
    }
    if (!vslot_matches(player, VSLOT_GET_TEAM, RVA_VT_GET_TEAM) ||
        !vslot_matches(player, VSLOT_IS_ENEMY, RVA_VT_IS_ENEMY)) {
        if (is_manual) log_line("[点杀] 角色虚表校验未通过，取消操作。");
        return;
    }
    void *canonical = player;
    if (vslot_matches(player, VSLOT_GET_CANONICAL, RVA_VT_GET_CANONICAL)) {
        void *c = VFN(GetCanonicalFn, player, VSLOT_GET_CANONICAL)(player);
        if (is_canonical_ptr(c)) canonical = c;
    }

    void *list = FN(GetObjectListFn, RVA_FN_GET_OBJ_LIST)(mgr, 0, -1);
    if (!is_canonical_ptr(list)) {
        if (is_manual) log_line("[点杀] 当前房间对象列表尚未就绪。");
        return;
    }
    int32_t count = FN(ListCountFn, RVA_FN_LIST_GET_COUNT)(list);
    if (count <= 0) {
        if (is_manual) log_line("[点杀] 当前房无活动对象。");
        return;
    }
    if (count > 512) count = 512;

    uint64_t start_tick = GetTickCount64();
    unsigned killed = 0, locked = 0, protected_cnt = 0;

    for (int32_t i = 0; i < count; i++) {
        if (!is_manual && (GetTickCount64() - start_tick) >= 8) break;
        void *actor = FN(ListGetAtFn, RVA_FN_LIST_GET_AT)(list, i);
        if (!is_canonical_ptr(actor) || actor == player || actor == canonical) continue;
        if (!vslot_matches(actor, VSLOT_CHECK_TYPE, RVA_VT_CHECK_TYPE) ||
            !vslot_matches(actor, VSLOT_GET_TYPE, RVA_VT_GET_TYPE) ||
            !vslot_matches(actor, VSLOT_IS_DEAD, RVA_VT_IS_DEAD) ||
            !vslot_matches(actor, VSLOT_GET_HP, RVA_VT_GET_HP)) {
            continue;
        }
        if (!VFN(CheckTypeFn, actor, VSLOT_CHECK_TYPE)(actor, 0x211u)) continue;
        if (VFN(IsDeadFn, actor, VSLOT_IS_DEAD)(actor)) continue;
        int64_t hp = VFN(GetHpFn, actor, VSLOT_GET_HP)(actor);
        if (hp <= 0) continue;

        int rel = check_actor_hostile(player, actor);
        if (rel == QT110_TARGET_PROTECTED) { protected_cnt++; continue; }
        if (rel != QT110_TARGET_HOSTILE) continue;

        uint64_t now = GetTickCount64();
        if (!is_manual && is_actor_in_cooldown(actor, now)) continue;

        reentry_set(REENTRY_KILL);
        VFN(SetHpFn, actor, VSLOT_SET_HP)(actor, 0, canonical, 1);
        reentry_clear(REENTRY_KILL);

        uint8_t dead_now = VFN(IsDeadFn, actor, VSLOT_IS_DEAD)(actor);
        int64_t hp_now = VFN(GetHpFn, actor, VSLOT_GET_HP)(actor);
        if (dead_now || hp_now <= 0) {
            killed++;
        } else {
            locked++;
            mark_actor_cooldown(actor, now + 500);
        }
    }

    if (is_manual) {
        if (killed > 0) {
            log_line("[点杀] 本次击杀 %u 只敌对怪（锁血/无敌 %u，保护非敌对 %u）。", killed, locked, protected_cnt);
        } else {
            log_line("[点杀] 未发现可击杀敌怪（锁血/无敌 %u，保护非敌对 %u）。", locked, protected_cnt);
        }
    } else {
        if (killed > 0) {
            log_line("[秒杀] 自动清理 %u 只敌对怪（保护非敌对 %u）。", killed, protected_cnt);
        } else if (locked > 0) {
            uint64_t now = GetTickCount64();
            if (now - g_last_locked_notice_tick >= 5000) {
                g_last_locked_notice_tick = now;
                log_line("[秒杀] 检测到 %u 只目标处于无敌或阶段锁血，保持等待。", locked);
            }
        }
    }
}

typedef struct { uint32_t mode; } SceneWorkCtx;

static void poll_fallback_keys_if_needed(uint64_t now) {
    LONGLONG last_di = InterlockedCompareExchange64(&g_di_last_tick, 0, 0);
    if (last_di > 0 && now >= (uint64_t)last_di && (now - (uint64_t)last_di) < 500u) {
        g_fallback_latch.focus_lost = 1;
        return;
    }
    DWORD fg = 0;
    GetWindowThreadProcessId(GetForegroundWindow(), &fg);
    uint8_t buf[QT110_INPUT_BYTES];
    memset(buf, 0, sizeof(buf));
    if (fg == GetCurrentProcessId()) {
        static const struct { int vk; unsigned di; } map[] = {
            { VK_INSERT,   QT110_DI_INSERT },
            { VK_F8,       QT110_DI_F8     },
            { VK_F9,       QT110_DI_F9     },
            { VK_F10,      QT110_DI_F10    },
            { VK_OEM_3,    QT110_DI_GRAVE  },
            { VK_LCONTROL, QT110_DI_LCTRL  },
            { VK_RCONTROL, QT110_DI_RCTRL  },
            { VK_LSHIFT,   QT110_DI_LSHIFT },
            { VK_RSHIFT,   QT110_DI_RSHIFT },
            { VK_LMENU,    QT110_DI_LALT   },
            { VK_RMENU,    QT110_DI_RALT   },
            { VK_LWIN,     QT110_DI_LWIN   },
            { VK_RWIN,     QT110_DI_RWIN   }
        };
        for (size_t i = 0; i < sizeof(map) / sizeof(map[0]); i++) {
            if ((GetAsyncKeyState(map[i].vk) & 0x8000) != 0) buf[map[i].di] = 0x80u;
        }
    }
    Qt110InputResult sample = qt110_sample_input(&g_fallback_latch, buf, fg == GetCurrentProcessId(), 1);
    unsigned toggles = sample.pressed & (QT110_KEY_KILL | QT110_KEY_GOD | QT110_KEY_DMG100 | QT110_KEY_SPEED);
    if (toggles) InterlockedXor(&g_pending_toggles, (LONG)toggles);
    if (sample.pressed & QT110_KEY_ONCE) InterlockedOr(&g_pending_once, 1);
}

static void init_ipc_block(void) {
    if (g_ipc) return;
    wchar_t name[64];
    if (!qt110_ipc_format_name(name, GetCurrentProcessId())) return;
    HANDLE h = CreateFileMappingW(INVALID_HANDLE_VALUE, NULL, PAGE_READWRITE, 0, sizeof(Qt110IpcBlock), name);
    if (!h) return;
    Qt110IpcBlock *blk = (Qt110IpcBlock *)MapViewOfFile(h, FILE_MAP_ALL_ACCESS, 0, 0, sizeof(Qt110IpcBlock));
    if (!blk) {
        CloseHandle(h);
        return;
    }
    memset(blk, 0, sizeof(*blk));
    blk->magic = QT110_IPC_MAGIC;
    blk->version = QT110_IPC_VERSION;
    blk->pid = GetCurrentProcessId();
    blk->installed = 1;
    g_ipc_map = h;
    g_ipc = blk;
}

static void apply_kill_state(LONG next, const char *via) {
    next = next ? 1 : 0;
    InterlockedExchange(&g_kill, next);
    memset(g_locked_actors, 0, sizeof(g_locked_actors));
    g_last_auto_kill_tick = 0;
    log_line("[秒杀] 自动秒杀：%s（%s）", next ? "已开启" : "已关闭", via);
}

static void apply_god_state(LONG next, uint32_t mode, const char *via) {
    next = next ? 1 : 0;
    InterlockedExchange(&g_god, next);
    InterlockedExchange(&g_god_logged, 0);
    log_line("[无敌] 角色锁血无敌：%s（%s）", next ? "已开启" : "已关闭", via);
    if (next && mode == 3) heal_local_player_full();
}

static void apply_dmg100_state(LONG next, const char *via) {
    next = next ? 1 : 0;
    InterlockedExchange(&g_dmg100, next);
    InterlockedExchange(&g_dmg_logged, 0);
    log_line("[伤害] 伤害提升100倍：%s（%s）", next ? "已开启" : "已关闭", via);
}

static void apply_speed_state(LONG next, const char *via) {
    next = next ? 1 : 0;
    InterlockedExchange(&g_speed, next);
    InterlockedExchange(&g_speed_logged, 0);
    log_line("[移速] 移速倍率：%s（城镇x5 / 副本x3，%s）", next ? "已开启" : "已关闭", via);
}

static void scene_work_fn(void *raw) {
    SceneWorkCtx *ctx = (SceneWorkCtx *)raw;
    uint32_t mode = query_scene_mode();
    ctx->mode = mode;
    if (g_input_failed) return;

    uint64_t now = GetTickCount64();
    int player_ready = get_local_player() != NULL;
    LONGLONG di_tick = InterlockedCompareExchange64(&g_di_last_tick, 0, 0);
    int di_active = (di_tick > 0 && now >= (uint64_t)di_tick && (now - (uint64_t)di_tick) < 500u);

    if (!InterlockedExchange(&g_frame_ready_logged, 1)) {
        g_last_logged_mode = mode;
        log_file_only("[诊断] 主循环已就绪（mode=%u，DI输入=%s，本地实体=%s）。",
                      (unsigned)mode, di_tick > 0 ? "活跃" : "待机/兜底",
                      player_ready ? "已就绪" : "无");
    } else if (mode != g_last_logged_mode) {
        uint32_t prev = g_last_logged_mode;
        g_last_logged_mode = mode;
        log_file_only("[诊断] 场景切换：mode=%u -> %u，本地实体=%s。",
                      (unsigned)prev, (unsigned)mode,
                      player_ready ? "已就绪" : "无");
    }
    poll_fallback_keys_if_needed(now);

    LONG ipc_op = 0, ipc_val = 0;
    if (g_ipc && qt110_ipc_pop_command(g_ipc, &ipc_op, &ipc_val)) {
        switch (ipc_op) {
            case QT110_CMD_SET_KILL:     apply_kill_state(ipc_val, "助手界面"); break;
            case QT110_CMD_SET_GOD:      apply_god_state(ipc_val, mode, "助手界面"); break;
            case QT110_CMD_SET_DMG100:   apply_dmg100_state(ipc_val, "助手界面"); break;
            case QT110_CMD_SET_SPEED:    apply_speed_state(ipc_val, "助手界面"); break;
            case QT110_CMD_TRIGGER_ONCE: InterlockedOr(&g_pending_once, 1); break;
            default: break;
        }
    }

    LONG toggles = InterlockedExchange(&g_pending_toggles, 0);
    if (toggles & QT110_KEY_KILL)   apply_kill_state(!InterlockedCompareExchange(&g_kill, 0, 0), "Ins 切换");
    if (toggles & QT110_KEY_GOD)    apply_god_state(!InterlockedCompareExchange(&g_god, 0, 0), mode, "F9 切换");
    if (toggles & QT110_KEY_DMG100) apply_dmg100_state(!InterlockedCompareExchange(&g_dmg100, 0, 0), "F10 切换");
    if (toggles & QT110_KEY_SPEED)  apply_speed_state(!InterlockedCompareExchange(&g_speed, 0, 0), "反引号 ` 切换");

    if (InterlockedExchange(&g_pending_once, 0)) {
        if (mode == 3) {
            scan_and_kill_room(1);
        } else {
            log_line("[点杀] 当前不在副本中，进图后按 F8 点杀当前房敌怪。");
        }
    }

    if (mode == 3 && InterlockedCompareExchange(&g_kill, 0, 0)) {
        if (now - g_last_auto_kill_tick >= 100) {
            g_last_auto_kill_tick = now;
            scan_and_kill_room(0);
        }
    }

    if (g_ipc) {
        uint32_t flags = (InterlockedCompareExchange(&g_kill, 0, 0)   ? QT110_IPC_FLAG_KILL   : 0u) |
                         (InterlockedCompareExchange(&g_god, 0, 0)    ? QT110_IPC_FLAG_GOD    : 0u) |
                         (InterlockedCompareExchange(&g_dmg100, 0, 0) ? QT110_IPC_FLAG_DMG100 : 0u) |
                         (InterlockedCompareExchange(&g_speed, 0, 0)  ? QT110_IPC_FLAG_SPEED  : 0u) |
                         (di_active ? QT110_IPC_FLAG_DI_ACTIVE : 0u);
        g_ipc->installed = g_installed ? 1u : 0u;
        g_ipc->scene_mode = mode;
        g_ipc->player_ready = player_ready ? 1u : 0u;
        g_ipc->flags = flags;
        g_ipc->heartbeat++;
    }
}

/* ==================== 7 Hook Implementations ==================== */

static uintptr_t scene_update_hook(void *scene_mgr, void *delta) {
    uintptr_t ret = g_scene_update_orig(scene_mgr, delta);
    if (reentry_has(REENTRY_SCENE) || !g_installed) return ret;
    if (InterlockedCompareExchange(&g_scene_gate, 1, 0)) return ret;
    reentry_set(REENTRY_SCENE);

    SceneWorkCtx ctx = { 0 };
    DWORD fault = 0;
    if (!qt110_guard(scene_work_fn, &ctx, &fault)) {
        reentry_clear(REENTRY_KILL | REENTRY_SETHP);
        InterlockedExchange(&g_kill, 0);
        InterlockedExchange(&g_god, 0);
        InterlockedExchange(&g_dmg100, 0);
        InterlockedExchange(&g_speed, 0);
        InterlockedExchange(&g_pending_toggles, 0);
        InterlockedExchange(&g_pending_once, 0);
        log_line("[插件] 保护熔断：主循环异常 0x%08lX，全部功能已自动关闭。", (unsigned long)fault);
    }
    drain_ui_logs(ctx.mode);

    reentry_clear(REENTRY_SCENE);
    InterlockedExchange(&g_scene_gate, 0);
    return ret;
}

static void kb_update_hook(void *keyboard) {
    if (g_installed && !g_input_failed) {
        DWORD fg = 0;
        GetWindowThreadProcessId(GetForegroundWindow(), &fg);
        if (fg != GetCurrentProcessId()) g_input_latch.focus_lost = 1;
    }
    g_kb_update_orig(keyboard);
}

typedef struct { uint8_t *buffer; } KbSampleCtx;

static void kb_sample_work_fn(void *raw) {
    uint8_t *buffer = ((KbSampleCtx *)raw)->buffer;
    InterlockedExchange64(&g_di_last_tick, (LONGLONG)GetTickCount64());
    DWORD fg = 0;
    GetWindowThreadProcessId(GetForegroundWindow(), &fg);
    Qt110InputResult sample = qt110_sample_input(&g_input_latch, buffer, fg == GetCurrentProcessId(), 1);
    unsigned toggles = sample.pressed & (QT110_KEY_KILL | QT110_KEY_GOD | QT110_KEY_DMG100 | QT110_KEY_SPEED);
    if (toggles) InterlockedXor(&g_pending_toggles, (LONG)toggles);
    if (sample.pressed & QT110_KEY_ONCE) InterlockedOr(&g_pending_once, 1);
}

static HRESULT kb_sample_hook(void *device, DWORD ignored_edx, void *buffer) {
    (void)ignored_edx;
    /* Patch replaced "mov edx, 0x100; call [rax+0x48]", so pass explicit 256 bytes here. */
    HRESULT hr = VFN(KeyboardSampleFn, device, 0x48)(device, QT110_INPUT_BYTES, buffer);
    if (hr < 0 || !buffer || !g_installed || g_input_failed) return hr;
    KbSampleCtx ctx = { (uint8_t *)buffer };
    DWORD fault = 0;
    if (!qt110_guard(kb_sample_work_fn, &ctx, &fault)) {
        InterlockedExchange(&g_input_failed, 1);
        InterlockedExchange(&g_kill, 0);
        InterlockedExchange(&g_god, 0);
        InterlockedExchange(&g_dmg100, 0);
        InterlockedExchange(&g_speed, 0);
        log_line("[插件] 保护熔断：键盘采样异常 0x%08lX，功能已关闭。", (unsigned long)fault);
    }
    return hr;
}

typedef struct {
    void *actor;
    void *attacker;
    int64_t new_hp;
    int64_t old_hp;
    int64_t out_hp;
    int modified;
} DmgBoostCtx;

static void dmg_boost_work_fn(void *raw) {
    DmgBoostCtx *c = (DmgBoostCtx *)raw;
    c->out_hp = c->new_hp;
    c->modified = 0;
    void *player = get_local_player();
    if (!player || c->actor == player) return;
    if (check_actor_hostile(player, c->actor) != QT110_TARGET_HOSTILE) return;
    if (!check_attacker_friendly(player, c->actor, c->attacker)) return;
    int64_t old_hp = VFN(GetHpFn, c->actor, VSLOT_GET_HP)(c->actor);
    if (old_hp <= 0 || c->new_hp >= old_hp) return;
    int64_t boosted = qt110_boost_hp(old_hp, c->new_hp, QT110_DMG_MULTIPLIER);
    if (boosted != c->new_hp) {
        c->old_hp = old_hp;
        c->out_hp = boosted;
        c->modified = 1;
    }
}

static void monster_sethp_hook(void *actor, int64_t new_hp, void *attacker, uint8_t flag) {
    int64_t applied_hp = new_hp;
    if (g_installed && !g_input_failed && !reentry_has(REENTRY_SETHP | REENTRY_KILL) &&
        attacker && attacker != actor &&
        InterlockedCompareExchange(&g_dmg100, 0, 0)) {
        DmgBoostCtx ctx = { actor, attacker, new_hp, 0, new_hp, 0 };
        DWORD fault = 0;
        reentry_set(REENTRY_SETHP);
        if (qt110_guard(dmg_boost_work_fn, &ctx, &fault)) {
            if (ctx.modified) {
                applied_hp = ctx.out_hp;
                if (!InterlockedExchange(&g_dmg_logged, 1)) {
                    log_line("[伤害] 100倍已生效：单次扣血 %lld -> %lld",
                             (long long)(ctx.old_hp - new_hp), (long long)(ctx.old_hp - applied_hp));
                }
            }
        } else {
            InterlockedExchange(&g_dmg100, 0);
            log_line("[伤害] 自动关闭：伤害倍率校验异常 0x%08lX", (unsigned long)fault);
        }
        g_monster_sethp_orig(actor, applied_hp, attacker, flag);
        reentry_clear(REENTRY_SETHP);
        return;
    }
    g_monster_sethp_orig(actor, applied_hp, attacker, flag);
}

typedef struct {
    void *actor;
    void *attacker;
    int64_t new_hp;
    int64_t out_hp;
    int skip_call;
    int is_local;
    int dmg_modified;
    int64_t old_hp;
} PlayerSetHpCtx;

static void player_sethp_work_fn(void *raw) {
    PlayerSetHpCtx *c = (PlayerSetHpCtx *)raw;
    c->out_hp = c->new_hp;
    c->skip_call = 0;
    c->is_local = 0;
    c->dmg_modified = 0;

    void *player = get_local_player();
    if (!player) return;

    if (c->actor == player) {
        c->is_local = 1;
        if (!InterlockedCompareExchange(&g_god, 0, 0)) return;
        if (!vslot_matches(player, VSLOT_GET_HP, RVA_VT_GET_HP) ||
            !vslot_matches(player, VSLOT_GET_MAX_HP, RVA_VT_GET_MAX_HP)) return;
        int64_t cur = VFN(GetHpFn, player, VSLOT_GET_HP)(player);
        int64_t max = VFN(GetHpFn, player, VSLOT_GET_MAX_HP)(player);
        if (c->new_hp < cur || c->new_hp <= 0) {
            if (max > 0 && cur < max) {
                c->out_hp = max;
            } else {
                c->skip_call = 1;
            }
        }
        return;
    }

    /* Non-local actor using Player::SetHp (e.g., hostile APC/proxy monsters): apply F10 damage boost */
    if (!reentry_has(REENTRY_KILL) && c->attacker && c->attacker != c->actor &&
        InterlockedCompareExchange(&g_dmg100, 0, 0)) {
        if (check_actor_hostile(player, c->actor) != QT110_TARGET_HOSTILE) return;
        if (!check_attacker_friendly(player, c->actor, c->attacker)) return;
        int64_t old_hp = VFN(GetHpFn, c->actor, VSLOT_GET_HP)(c->actor);
        if (old_hp <= 0 || c->new_hp >= old_hp) return;
        int64_t boosted = qt110_boost_hp(old_hp, c->new_hp, QT110_DMG_MULTIPLIER);
        if (boosted != c->new_hp) {
            c->old_hp = old_hp;
            c->out_hp = boosted;
            c->dmg_modified = 1;
        }
    }
}

static void player_sethp_hook(void *actor, int64_t new_hp, void *attacker, uint8_t flag) {
    if (g_installed && !g_input_failed && !reentry_has(REENTRY_SETHP) &&
        (InterlockedCompareExchange(&g_god, 0, 0) || InterlockedCompareExchange(&g_dmg100, 0, 0))) {
        PlayerSetHpCtx ctx = { actor, attacker, new_hp, new_hp, 0, 0, 0, 0 };
        DWORD fault = 0;
        reentry_set(REENTRY_SETHP);
        if (qt110_guard(player_sethp_work_fn, &ctx, &fault)) {
            if (ctx.is_local && (ctx.skip_call || ctx.out_hp != new_hp)) {
                if (!InterlockedExchange(&g_god_logged, 1)) {
                    log_line("[无敌] 锁血已拦截本次扣血，角色保持满血。");
                }
                if (ctx.skip_call) {
                    reentry_clear(REENTRY_SETHP);
                    return;
                }
                g_player_sethp_orig(actor, ctx.out_hp, attacker, flag);
                reentry_clear(REENTRY_SETHP);
                return;
            }
            if (ctx.dmg_modified) {
                if (!InterlockedExchange(&g_dmg_logged, 1)) {
                    log_line("[伤害] 100倍已生效（APC目标）：单次扣血 %lld -> %lld",
                             (long long)(ctx.old_hp - new_hp), (long long)(ctx.old_hp - ctx.out_hp));
                }
                g_player_sethp_orig(actor, ctx.out_hp, attacker, flag);
                reentry_clear(REENTRY_SETHP);
                return;
            }
        } else {
            InterlockedExchange(&g_god, 0);
            InterlockedExchange(&g_dmg100, 0);
            log_line("[无敌/伤害] 自动关闭：玩家血量钩子校验异常 0x%08lX", (unsigned long)fault);
        }
        g_player_sethp_orig(actor, new_hp, attacker, flag);
        reentry_clear(REENTRY_SETHP);
        return;
    }
    g_player_sethp_orig(actor, new_hp, attacker, flag);
}

typedef struct {
    void *parameter;
    int32_t original;
    int32_t result;
} DungeonSpeedCtx;

static void dungeon_speed_work_fn(void *raw) {
    DungeonSpeedCtx *c = (DungeonSpeedCtx *)raw;
    c->result = c->original;
    uint32_t mode = query_scene_mode();
    if (mode != 3) return;
    void *player = get_local_player();
    if (!player) return;
    uintptr_t vt = READ(uintptr_t, player);
    if (!is_canonical_ptr((const void *)vt)) return;
    void *own_param = VFN(GetParameterFn, player, VSLOT_GET_PARAMETER)(player, 3);
    int is_local = (own_param == c->parameter);
    c->result = qt110_scale_dungeon_speed(c->original, 1, (int)mode, is_local);
}

static int32_t dungeon_speed_hook(void *parameter) {
    int32_t original = g_dungeon_speed_orig(parameter);
    if (!g_installed || g_input_failed || reentry_has(REENTRY_SPEED) || !InterlockedCompareExchange(&g_speed, 0, 0)) {
        return original;
    }
    DungeonSpeedCtx ctx = { parameter, original, original };
    DWORD fault = 0;
    reentry_set(REENTRY_SPEED);
    if (qt110_guard(dungeon_speed_work_fn, &ctx, &fault)) {
        if (ctx.result != original && !InterlockedExchange(&g_speed_logged, 1)) {
            log_line("[移速] 副本移速 x3 已生效：%ld -> %ld", (long)original, (long)ctx.result);
        }
    } else {
        InterlockedExchange(&g_speed, 0);
        log_line("[移速] 自动关闭：副本移速校验异常 0x%08lX", (unsigned long)fault);
        ctx.result = original;
    }
    reentry_clear(REENTRY_SPEED);
    return ctx.result;
}

typedef struct {
    void *town_actor;
    float orig_scalar;
    float scaled_scalar;
    int apply;
} TownSpeedCtx;

static void town_speed_prepare_fn(void *raw) {
    TownSpeedCtx *c = (TownSpeedCtx *)raw;
    c->apply = 0;
    if (query_scene_mode() != 1) return;
    if (!is_local_town_actor(c->town_actor)) return;
    float cur = READ(float, (uint8_t *)c->town_actor + OFF_TOWN_SPEED_SCALAR);
    float scaled = qt110_scale_town_speed(cur, 1, 1, 1);
    if (scaled != cur) {
        c->orig_scalar = cur;
        c->scaled_scalar = scaled;
        c->apply = 1;
    }
}

static void town_speed_call_fn(void *raw) {
    TownSpeedCtx *c = (TownSpeedCtx *)raw;
    float *slot = (float *)((uint8_t *)c->town_actor + OFF_TOWN_SPEED_SCALAR);
    *slot = c->scaled_scalar;
    g_town_speed_orig(c->town_actor);
    *slot = c->orig_scalar;
}

static void town_speed_restore_fn(void *raw) {
    TownSpeedCtx *c = (TownSpeedCtx *)raw;
    *(float *)((uint8_t *)c->town_actor + OFF_TOWN_SPEED_SCALAR) = c->orig_scalar;
}

static void town_speed_hook(void *town_actor) {
    if (!g_installed || g_input_failed || reentry_has(REENTRY_TOWN) || !InterlockedCompareExchange(&g_speed, 0, 0)) {
        g_town_speed_orig(town_actor);
        return;
    }
    TownSpeedCtx ctx = { town_actor, 0.0f, 0.0f, 0 };
    DWORD fault = 0;
    reentry_set(REENTRY_TOWN);
    if (!qt110_guard(town_speed_prepare_fn, &ctx, &fault)) {
        InterlockedExchange(&g_speed, 0);
        log_line("[移速] 自动关闭：城镇移速校验异常 0x%08lX", (unsigned long)fault);
        g_town_speed_orig(town_actor);
        reentry_clear(REENTRY_TOWN);
        return;
    }
    if (ctx.apply) {
        if (!qt110_guard(town_speed_call_fn, &ctx, &fault)) {
            DWORD restore_fault = 0;
            qt110_guard(town_speed_restore_fn, &ctx, &restore_fault);
            InterlockedExchange(&g_speed, 0);
            log_line("[移速] 自动关闭：城镇移速调用异常 0x%08lX", (unsigned long)fault);
        } else if (!InterlockedExchange(&g_speed_logged, 1)) {
            log_line("[移速] 城镇移速 x5 已生效。");
        }
    } else {
        g_town_speed_orig(town_actor);
    }
    reentry_clear(REENTRY_TOWN);
}

/* ==================== Signature Check & Atomic Hook Install ==================== */

static int hex_nibble(char c) {
    if (c >= '0' && c <= '9') return c - '0';
    if (c >= 'a' && c <= 'f') return c - 'a' + 10;
    if (c >= 'A' && c <= 'F') return c - 'A' + 10;
    return -1;
}

static int signature_matches(const Signature *sig) {
    const uint8_t *ptr = g_base + sig->rva;
    size_t len = strlen(sig->hex);
    if ((len & 1u) != 0) return 0;
    for (size_t i = 0; i < len; i += 2) {
        int hi = hex_nibble(sig->hex[i]), lo = hex_nibble(sig->hex[i + 1]);
        if (hi < 0 || lo < 0) return 0;
        if (ptr[i / 2] != (uint8_t)((hi << 4) | lo)) return 0;
    }
    return 1;
}

typedef struct {
    uint32_t rva;
    uint8_t opcode;
    uint8_t size;
    void *target;
    uint8_t before[8];
} HookSpec;

static void jump_absolute(uint8_t *code, void *target) {
    code[0] = 0x48; code[1] = 0xb8;
    READ(uintptr_t, code + 2) = (uintptr_t)target;
    code[10] = 0xff; code[11] = 0xe0;
}

#include "qt110-bakal-flip.h"

static uint8_t *alloc_near_page(uint8_t *origin) {
    SYSTEM_INFO info;
    GetSystemInfo(&info);
    uintptr_t step = info.dwAllocationGranularity;
    uintptr_t base = (uintptr_t)origin & ~(step - 1);
    for (uintptr_t dist = step; dist < 0x60000000u; dist += step) {
        for (unsigned dir = 0; dir < 2; dir++) {
            uintptr_t addr = dir ? (base > dist ? base - dist : 0) : (base + dist);
            if (addr < step || addr > (uintptr_t)info.lpMaximumApplicationAddress - step) continue;
            uint8_t *page = (uint8_t *)VirtualAlloc((void *)addr, 4096, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
            if (page) return page;
        }
    }
    return NULL;
}

static HANDLE patch_thread_open(DWORD id) {
    return OpenThread(THREAD_SUSPEND_RESUME | THREAD_GET_CONTEXT | THREAD_QUERY_LIMITED_INFORMATION | SYNCHRONIZE, FALSE, id);
}
static DWORD patch_thread_wait(HANDLE h) { return WaitForSingleObject(h, 0); }
static void patch_thread_close(HANDLE h) { CloseHandle(h); }
static const Qt110ThreadApi g_thread_api = {
    patch_thread_open, GetProcessIdOfThread, patch_thread_wait,
    SuspendThread, GetThreadContext, ResumeThread, patch_thread_close, GetLastError
};

static int suspend_other_threads(Qt110PausedThread **held, size_t *held_count, const HookSpec *hooks, size_t hook_count, Qt110ThreadFailure *failure) {
    *held = NULL; *held_count = 0; memset(failure, 0, sizeof(*failure));
    HANDLE snap = CreateToolhelp32Snapshot(TH32CS_SNAPTHREAD, 0);
    if (snap == INVALID_HANDLE_VALUE) { failure->stage = "CreateToolhelp32Snapshot"; failure->error = GetLastError(); return 0; }
    size_t cap = 1024, count = 0;
    DWORD *ids = (DWORD *)VirtualAlloc(NULL, cap * sizeof(*ids), MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
    if (!ids) { failure->stage = "AllocateThreadIds"; failure->error = GetLastError(); CloseHandle(snap); return 0; }
    THREADENTRY32 te;
    memset(&te, 0, sizeof(te));
    te.dwSize = sizeof(te);
    BOOL next = Thread32First(snap, &te);
    DWORD err = next ? 0 : GetLastError();
    DWORD self_pid = GetCurrentProcessId(), self_tid = GetCurrentThreadId();
    while (next) {
        if (te.th32OwnerProcessID == self_pid && te.th32ThreadID != self_tid) {
            if (count == cap) {
                DWORD *larger = (DWORD *)VirtualAlloc(NULL, cap * 2 * sizeof(*ids), MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
                if (!larger) { err = GetLastError(); break; }
                memcpy(larger, ids, count * sizeof(*ids));
                VirtualFree(ids, 0, MEM_RELEASE);
                ids = larger; cap *= 2;
            }
            ids[count++] = te.th32ThreadID;
        }
        next = Thread32Next(snap, &te);
        err = next ? 0 : GetLastError();
    }
    CloseHandle(snap);
    if (err != ERROR_NO_MORE_FILES) {
        failure->stage = "EnumerateThreads"; failure->error = err;
        VirtualFree(ids, 0, MEM_RELEASE); return 0;
    }
    Qt110PausedThread *threads = (Qt110PausedThread *)VirtualAlloc(NULL, (count ? count : 1) * sizeof(*threads), MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
    if (!threads) { failure->stage = "AllocateThreadHandles"; failure->error = GetLastError(); VirtualFree(ids, 0, MEM_RELEASE); return 0; }
    Qt110PatchRange ranges[8];
    if (hook_count > 8) { failure->stage = "InvalidPatchRanges"; VirtualFree(threads, 0, MEM_RELEASE); VirtualFree(ids, 0, MEM_RELEASE); return 0; }
    for (size_t i = 0; i < hook_count; i++) {
        ranges[i].begin = (uintptr_t)g_base + hooks[i].rva;
        ranges[i].size = hooks[i].size;
    }
    int res = qt110_pause_threads(ids, count, self_pid, threads, ranges, hook_count, &g_thread_api, failure);
    VirtualFree(ids, 0, MEM_RELEASE);
    if (res == 1) { *held = threads; *held_count = count; }
    else VirtualFree(threads, 0, MEM_RELEASE);
    return res;
}

typedef struct {
    void *base;
    DWORD result;
} ValidateCtx;

static void validate_image_fn(void *raw) {
    ValidateCtx *c = (ValidateCtx *)raw;
    const IMAGE_DOS_HEADER *dos = (const IMAGE_DOS_HEADER *)c->base;
    if (dos->e_magic != IMAGE_DOS_SIGNATURE || dos->e_lfanew < 64 || dos->e_lfanew > 1048576) { c->result = 0x102; return; }
    const IMAGE_NT_HEADERS64 *nt = (const IMAGE_NT_HEADERS64 *)((const uint8_t *)c->base + dos->e_lfanew);
    if (nt->Signature != IMAGE_NT_SIGNATURE ||
        nt->FileHeader.Machine != IMAGE_FILE_MACHINE_AMD64 ||
        nt->OptionalHeader.Magic != IMAGE_NT_OPTIONAL_HDR64_MAGIC ||
        nt->OptionalHeader.SizeOfImage < RVA_IMAGE_MIN_SIZE) {
        c->result = 0x102;
        return;
    }
    g_base = (uint8_t *)c->base;
    for (size_t i = 0; i < sizeof(signatures) / sizeof(signatures[0]); i++) {
        if (!signature_matches(&signatures[i])) {
            log_line("[插件] 安装拒绝：110CN 客户端版本或代码签名不匹配，RVA=0x%X", signatures[i].rva);
            c->result = 0x109;
            return;
        }
    }
    c->result = 1;
}

static DWORD install_internal(void *base) {
    if (!base || base != (void *)GetModuleHandleW(NULL)) return 0x102;
    if (g_reentry_tls == TLS_OUT_OF_INDEXES) return 0x106;
    if (!qt110_veh_ensure_installed()) return 0x106;

    ValidateCtx vctx = { base, 0x109 };
    DWORD fault = 0;
    if (!qt110_guard(validate_image_fn, &vctx, &fault)) return 0x109;
    if (vctx.result != 1) return vctx.result;

    HookSpec ordinary_hooks[] = {
        { RVA_HOOK_SCENE_UPDATE,  0xe9, 6, (void *)(uintptr_t)scene_update_hook,  {0} },
        { RVA_HOOK_KB_UPDATE,     0xe9, 6, (void *)(uintptr_t)kb_update_hook,     {0} },
        { RVA_HOOK_KB_SAMPLE,     0xe8, 8, (void *)(uintptr_t)kb_sample_hook,     {0} },
        { RVA_HOOK_MONSTER_SETHP, 0xe9, 5, (void *)(uintptr_t)monster_sethp_hook, {0} },
        { RVA_HOOK_PLAYER_SETHP,  0xe9, 5, (void *)(uintptr_t)player_sethp_hook,  {0} },
        { RVA_HOOK_DUNGEON_SPEED, 0xe9, 8, (void *)(uintptr_t)dungeon_speed_hook, {0} },
        { RVA_HOOK_TOWN_SPEED,    0xe9, 5, (void *)(uintptr_t)town_speed_hook,    {0} }
    };
    HookSpec isolated_hooks[] = {
        { 0x39abf63u, 0xe8, 5, (void *)(uintptr_t)bakal_reward_store_callsite, {0} },
        { 0x120ca30u, 0xe9, 6, (void *)(uintptr_t)bakal_reward_terminal_hook, {0} }
    };
    const int requested_isolation = bakal_flip_isolation_requested();
#ifdef QT110_BAKAL_CLOUD_ONLY
    if (!requested_isolation || !bakal_flip_isolated_image()) return 0x109;
    const int flip_test = 1;
#else
    const int flip_test = requested_isolation && bakal_flip_isolated_image();
    if (requested_isolation && (!flip_test || !bakal_flip_connection())) return 0x109;
#endif
#ifdef QT110_BAKAL_FLIP_ONLY
    if (!flip_test) return 0x109;
#endif
    HookSpec *hooks = flip_test ? isolated_hooks : ordinary_hooks;
    const size_t hook_count = flip_test
        ? sizeof(isolated_hooks) / sizeof(isolated_hooks[0])
        : sizeof(ordinary_hooks) / sizeof(ordinary_hooks[0]);
    for (size_t i = 0; i < hook_count; i++) {
        memcpy(hooks[i].before, g_base + hooks[i].rva, hooks[i].size);
    }

    uint8_t *page = alloc_near_page(g_base + 0x5180000u);
    if (!page) return 0x106;

    /* Each slot is a jump to its selected hook handler. */
    for (size_t i = 0; i < hook_count; i++) {
        jump_absolute(page + i * 16, hooks[i].target);
    }
    /* Original trampolines (each 32 bytes, starting at page + 160) */
    if (flip_test) {
        bakal_flip_initialize_trampoline(page, &hooks[1]);
    } else {
        memcpy(page + 160, hooks[0].before, 6); jump_absolute(page + 166, g_base + RVA_HOOK_SCENE_UPDATE + 6);  g_scene_update_orig = (SceneUpdateFn)(uintptr_t)(page + 160);
        memcpy(page + 192, hooks[1].before, 6); jump_absolute(page + 198, g_base + RVA_HOOK_KB_UPDATE + 6);     g_kb_update_orig = (KeyboardUpdateFn)(uintptr_t)(page + 192);
        memcpy(page + 224, hooks[3].before, 5); jump_absolute(page + 229, g_base + RVA_HOOK_MONSTER_SETHP + 5); g_monster_sethp_orig = (SetHpFn)(uintptr_t)(page + 224);
        memcpy(page + 256, hooks[4].before, 5); jump_absolute(page + 261, g_base + RVA_HOOK_PLAYER_SETHP + 5);  g_player_sethp_orig = (SetHpFn)(uintptr_t)(page + 256);
        memcpy(page + 288, hooks[5].before, 8); jump_absolute(page + 296, g_base + RVA_HOOK_DUNGEON_SPEED + 8); g_dungeon_speed_orig = (DungeonSpeedFn)(uintptr_t)(page + 288);
        memcpy(page + 320, hooks[6].before, 5); jump_absolute(page + 325, g_base + RVA_HOOK_TOWN_SPEED + 5);    g_town_speed_orig = (TownSpeedFn)(uintptr_t)(page + 320);
    }

    DWORD old_prot = 0;
    if (!VirtualProtect(page, 4096, PAGE_EXECUTE_READ, &old_prot)) {
        VirtualFree(page, 0, MEM_RELEASE);
        return 0x106;
    }
    FlushInstructionCache(GetCurrentProcess(), page, 384);

    Qt110PausedThread *threads = NULL;
    size_t suspended = 0, patched = 0;
    Qt110ThreadFailure failure;
    memset(&failure, 0, sizeof(failure));
    int ready = 0;
    for (unsigned attempt = 1; attempt <= 3; attempt++) {
        ready = suspend_other_threads(&threads, &suspended, hooks, hook_count, &failure);
        if (ready == 1) break;
        log_line("[插件] 线程暂停检查拒绝：attempt=%u/3 stage=%s tid=%lu Win32=%lu RIP=0x%llX",
                 attempt, failure.stage, (unsigned long)failure.id, (unsigned long)failure.error, (unsigned long long)failure.rip);
        if (ready < 0) { InterlockedExchange(&g_permanent_failure, 1); VirtualFree(page, 0, MEM_RELEASE); return 0x10a; }
        if (attempt < 3) Sleep(10);
    }
    if (ready != 1) { VirtualFree(page, 0, MEM_RELEASE); return 0x107; }

    for (size_t i = 0; i < hook_count; i++) {
        uint8_t *site = g_base + hooks[i].rva;
        intptr_t delta = (page + i * 16) - (site + 5);
        DWORD prot = 0;
        if (delta < INT32_MIN || delta > INT32_MAX ||
            memcmp(site, hooks[i].before, hooks[i].size) != 0 ||
            !VirtualProtect(site, hooks[i].size, PAGE_EXECUTE_READWRITE, &prot)) {
            break;
        }
        site[0] = hooks[i].opcode;
        READ(int32_t, site + 1) = (int32_t)delta;
        for (uint8_t k = 5; k < hooks[i].size; k++) site[k] = 0x90;
        FlushInstructionCache(GetCurrentProcess(), site, hooks[i].size);
        DWORD ignored = 0;
        VirtualProtect(site, hooks[i].size, prot, &ignored);
        patched++;
    }

    int restored = 1;
    if (patched != hook_count) {
        for (size_t i = 0; i < patched; i++) {
            uint8_t *site = g_base + hooks[i].rva;
            DWORD prot = 0;
            if (VirtualProtect(site, hooks[i].size, PAGE_EXECUTE_READWRITE, &prot)) {
                memcpy(site, hooks[i].before, hooks[i].size);
                FlushInstructionCache(GetCurrentProcess(), site, hooks[i].size);
                DWORD ignored = 0;
                VirtualProtect(site, hooks[i].size, prot, &ignored);
            } else {
                restored = 0;
            }
        }
    }
    if (patched == hook_count) InterlockedExchange(&g_installed, 1);

    int resumed = qt110_release_threads(threads, suspended, &g_thread_api, &failure);
    VirtualFree(threads, 0, MEM_RELEASE);
    if (!resumed) {
        InterlockedExchange(&g_permanent_failure, 1);
        log_line("[插件] 线程恢复失败：tid=%lu Win32=%lu，请重启游戏。", (unsigned long)failure.id, (unsigned long)failure.error);
        if (!patched) VirtualFree(page, 0, MEM_RELEASE);
        return 0x10a;
    }
    if (patched != hook_count) {
        if (restored) VirtualFree(page, 0, MEM_RELEASE);
        else InterlockedExchange(&g_permanent_failure, 1);
        return restored ? 0x108 : 0x10a;
    }

    if (flip_test) {
#ifdef QT110_BAKAL_CLOUD_ONLY
        log_file_only("[BakalCompletion] reward window hooks ready");
#else
        log_file_only("[BakalFlipTest] isolated hook armed; test endpoint=127.0.0.2:28482");
#endif
        return 1;
    }
    init_ipc_block();
    log_line("[插件] 110CN 测试插件加载成功，全部开关默认关闭。");
    log_line("[按键] Ins=自动秒杀 | F8=单次点杀 | F9=锁血无敌 | F10=100倍伤害 | `=移速(镇x5/图x3)");
    return 1;
}

/* ==================== Exported Entry Points & WH_GETMESSAGE Callback ==================== */

__declspec(dllexport) DWORD WINAPI InstallCompanion110(void *base) {
    if (g_installed) return 1;
    if (g_permanent_failure) return 0x10a;
    if (InterlockedCompareExchange(&g_installing, 1, 0)) return 0x10b;
    init_log_path();
    DWORD result = install_internal(base);
    InterlockedExchange(&g_status, (LONG)result);
    InterlockedExchange(&g_installing, 0);
    return result;
}

__declspec(dllexport) DWORD WINAPI CompanionStatus110(void *unused) {
    (void)unused;
    return g_installed ? 1u : (DWORD)g_status;
}

__declspec(dllexport) DWORD WINAPI QuickTestStatus110(void *unused) {
    (void)unused;
    return (g_installed ? 1u : 0u) |
           (g_kill      ? 2u : 0u) |
           (g_speed     ? 4u : 0u) |
           (g_god       ? 8u : 0u) |
           (g_dmg100    ? 16u : 0u);
}

static INIT_ONCE g_win_msg_once = INIT_ONCE_STATIC_INIT;
static UINT g_win_msg;
static volatile LONG g_win_ptr_warned;

static BOOL CALLBACK register_win_msg_cb(PINIT_ONCE once, PVOID param, PVOID *ctx) {
    (void)once; (void)param; (void)ctx;
    g_win_msg = RegisterWindowMessageW(L"DNF110QuickTest.Install.v1");
    return TRUE;
}

typedef struct { LPARAM ptr; MSG msg; int valid; } ReadMsgCtx;
static void read_msg_fn(void *raw) {
    ReadMsgCtx *c = (ReadMsgCtx *)raw;
    c->msg = *(const MSG *)(uintptr_t)c->ptr;
    c->valid = (c->msg.message == g_win_msg &&
                c->msg.wParam == GetCurrentProcessId() &&
                c->msg.lParam > 0 &&
                (uint64_t)c->msg.lParam <= UINT32_MAX);
}

typedef struct { LPARAM ptr; DWORD nonce; } ConsumeMsgCtx;
static void consume_msg_fn(void *raw) {
    ConsumeMsgCtx *c = (ConsumeMsgCtx *)raw;
    MSG *m = (MSG *)(uintptr_t)c->ptr;
    if (m->message == g_win_msg && m->wParam == GetCurrentProcessId() && m->lParam == (LPARAM)c->nonce) {
        m->message = WM_NULL; m->wParam = 0; m->lParam = 0;
    }
}

typedef struct { DWORD result; } WinInstallCtx;
static void win_install_fn(void *raw) {
    ((WinInstallCtx *)raw)->result = InstallCompanion110(GetModuleHandleW(NULL));
}

static void put_u32(uint8_t *dst, uint32_t v) {
    dst[0] = (uint8_t)(v & 0xffu);
    dst[1] = (uint8_t)((v >> 8) & 0xffu);
    dst[2] = (uint8_t)((v >> 16) & 0xffu);
    dst[3] = (uint8_t)((v >> 24) & 0xffu);
}

static DWORD build_result_path(wchar_t path[MAX_PATH], DWORD nonce) {
    DWORD len = GetModuleFileNameW(g_module, path, MAX_PATH);
    if (!len) return GetLastError() ? GetLastError() : ERROR_PATH_NOT_FOUND;
    if (len >= MAX_PATH) return ERROR_INSUFFICIENT_BUFFER;
    wchar_t *slash = wcsrchr(path, L'\\');
    if (!slash) return ERROR_PATH_NOT_FOUND;
    *slash = 0;
    size_t dir_len = wcslen(path);
    if (dir_len + 80 >= MAX_PATH) return ERROR_INSUFFICIENT_BUFFER;
    int written = swprintf(path + dir_len, MAX_PATH - dir_len,
                           L"\\quicktest110-windowload-%lu-%lu.bin",
                           (unsigned long)GetCurrentProcessId(), (unsigned long)nonce);
    return written < 0 ? ERROR_INSUFFICIENT_BUFFER : 0;
}

__declspec(dllexport) LRESULT CALLBACK QuickTestMessageHook110(int code, WPARAM action, LPARAM pointer) {
    if (code < 0 || action != PM_REMOVE || !pointer) return CallNextHookEx(NULL, code, action, pointer);
    InitOnceExecuteOnce(&g_win_msg_once, register_win_msg_cb, NULL, NULL);
    if (!g_win_msg) return CallNextHookEx(NULL, code, action, pointer);

    ReadMsgCtx rctx = { pointer, {0}, 0 };
    DWORD fault = 0;
    if (!qt110_guard(read_msg_fn, &rctx, &fault)) {
        if (!InterlockedExchange(&g_win_ptr_warned, 1)) {
            init_log_path();
            log_file_only("[窗口加载] 已忽略无效消息指针。");
        }
        return CallNextHookEx(NULL, code, action, pointer);
    }
    if (!rctx.valid) return CallNextHookEx(NULL, code, action, pointer);

    DWORD nonce = (DWORD)rctx.msg.lParam, error = 0, installed = 0;
    HMODULE pinned = NULL;
    if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_PIN | GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS,
                            (LPCWSTR)(uintptr_t)QuickTestMessageHook110, &pinned)) {
        error = GetLastError();
        if (!error) error = ERROR_GEN_FAILURE;
        init_log_path();
        log_file_only("[窗口加载] DLL 固定失败，Win32=%lu。", (unsigned long)error);
    }

    wchar_t rpath[MAX_PATH];
    DWORD path_err = build_result_path(rpath, nonce);
    HANDLE file = path_err ? INVALID_HANDLE_VALUE :
        CreateFileW(rpath, GENERIC_WRITE, FILE_SHARE_READ, NULL, CREATE_NEW, FILE_ATTRIBUTE_NORMAL, NULL);
    if (file == INVALID_HANDLE_VALUE) {
        init_log_path();
        log_file_only("[窗口加载] 结果文件创建失败，Win32=%lu。", (unsigned long)(path_err ? path_err : GetLastError()));
    } else {
        if (!error) {
            WinInstallCtx ictx = { 0 };
            DWORD ifault = 0;
            if (qt110_guard(win_install_fn, &ictx, &ifault)) {
                installed = ictx.result;
            } else {
                installed = 0x10c;
                InterlockedExchange(&g_permanent_failure, 1);
                InterlockedExchange(&g_status, (LONG)installed);
                InterlockedExchange(&g_installing, 0);
                log_file_only("[窗口加载] 安装入口异常 0x%08lX。", (unsigned long)ifault);
            }
            if (installed == 1) log_file_only("[窗口加载] 安装成功，nonce=%lu。", (unsigned long)nonce);
            else log_file_only("[窗口加载] 安装返回 0x%08lX，nonce=%lu。", (unsigned long)installed, (unsigned long)nonce);
        }
        uint8_t buf[40] = {0};
        put_u32(buf + 0,  QT110_WINLOAD_MAGIC);
        put_u32(buf + 4,  QT110_WINLOAD_VERSION);
        put_u32(buf + 8,  GetCurrentProcessId());
        put_u32(buf + 12, nonce);
        put_u32(buf + 16, installed);
        put_u32(buf + 20, CompanionStatus110(NULL));
        put_u32(buf + 24, QuickTestStatus110(NULL));
        put_u32(buf + 28, error);
        uint64_t mod = (uint64_t)(uintptr_t)g_module;
        for (unsigned i = 0; i < 8; i++) buf[32 + i] = (uint8_t)(mod >> (8 * i));
        DWORD written = 0;
        if (!WriteFile(file, buf, sizeof(buf), &written, NULL) || written != sizeof(buf)) {
            DWORD werr = GetLastError();
            if (!werr) werr = ERROR_WRITE_FAULT;
            put_u32(buf + 28, werr);
            LARGE_INTEGER z = { .QuadPart = 0 };
            if (SetFilePointerEx(file, z, NULL, FILE_BEGIN)) WriteFile(file, buf, sizeof(buf), &written, NULL);
        }
        CloseHandle(file);
    }

    ConsumeMsgCtx cctx = { pointer, nonce };
    DWORD cfault = 0;
    qt110_guard(consume_msg_fn, &cctx, &cfault);
    return CallNextHookEx(NULL, code, action, pointer);
}

BOOL WINAPI DllMain(HINSTANCE module, DWORD reason, void *reserved) {
    (void)reserved;
    if (reason == DLL_PROCESS_ATTACH) {
        g_module = module;
        g_reentry_tls = TlsAlloc();
        DisableThreadLibraryCalls(module);
    }
    return TRUE;
}
