#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdio.h>
#include <stdlib.h>
#include <stdint.h>
#include <string.h>
#include <math.h>
#include "qt110-logic.h"
#include "qt110-ui-log.h"
#include "qt110-threads.h"
#include "qt110-veh.h"
#include "qt110-ipc.h"

#define CHECK(expr) do { \
    if (!(expr)) { \
        fprintf(stderr, "FAIL %s:%d: %s\n", __FILE__, __LINE__, #expr); \
        exit(1); \
    } \
} while (0)

static void test_input_filter(void) {
    Qt110InputLatch latch = {0, 0};
    uint8_t buf[QT110_INPUT_BYTES];

    /* 1. Single key rising edge + suppression for all 5 keys */
    const unsigned scancodes[5] = { QT110_DI_INSERT, QT110_DI_F8, QT110_DI_F9, QT110_DI_F10, QT110_DI_GRAVE };
    const unsigned bits[5]      = { QT110_KEY_KILL, QT110_KEY_ONCE, QT110_KEY_GOD, QT110_KEY_DMG100, QT110_KEY_SPEED };
    for (int i = 0; i < 5; i++) {
        memset(buf, 0, sizeof(buf));
        buf[scancodes[i]] = 0x80;
        Qt110InputResult r1 = qt110_sample_input(&latch, buf, 1, 1);
        CHECK(r1.pressed == bits[i]);
        CHECK(r1.suppressed == bits[i]);
        CHECK(buf[scancodes[i]] == 0);

        /* Holding the same key must NOT re-trigger, but still suppresses */
        buf[scancodes[i]] = 0x80;
        Qt110InputResult r2 = qt110_sample_input(&latch, buf, 1, 1);
        CHECK(r2.pressed == 0);
        CHECK(r2.suppressed == bits[i]);
        CHECK(buf[scancodes[i]] == 0);

        /* Release */
        memset(buf, 0, sizeof(buf));
        Qt110InputResult r3 = qt110_sample_input(&latch, buf, 1, 1);
        CHECK(r3.pressed == 0 && r3.suppressed == 0);
    }

    /* 2. Modifier held (e.g. Alt+F8 / Ctrl+F10) must not trigger or suppress */
    memset(buf, 0, sizeof(buf));
    buf[QT110_DI_LALT] = 0x80;
    buf[QT110_DI_F8]   = 0x80;
    Qt110InputResult rm = qt110_sample_input(&latch, buf, 1, 1);
    CHECK(rm.pressed == 0 && rm.suppressed == 0);
    CHECK(buf[QT110_DI_F8] == 0x80);

    /* Release modifier + F8 */
    memset(buf, 0, sizeof(buf));
    qt110_sample_input(&latch, buf, 1, 1);

    /* 3. Background focus lost + returning with key already held must NOT trigger */
    memset(buf, 0, sizeof(buf));
    buf[QT110_DI_F9] = 0x80;
    Qt110InputResult rbg = qt110_sample_input(&latch, buf, 0, 1);
    CHECK(rbg.pressed == 0 && latch.focus_lost == 1);
    Qt110InputResult rret = qt110_sample_input(&latch, buf, 1, 1);
    CHECK(rret.pressed == 0 && latch.focus_lost == 0);
    /* Still held on next frame -> still no press */
    Qt110InputResult rhold = qt110_sample_input(&latch, buf, 1, 1);
    CHECK(rhold.pressed == 0);
    /* Release and press again -> triggers */
    memset(buf, 0, sizeof(buf));
    qt110_sample_input(&latch, buf, 1, 1);
    buf[QT110_DI_F9] = 0x80;
    Qt110InputResult ragain = qt110_sample_input(&latch, buf, 1, 1);
    CHECK(ragain.pressed == QT110_KEY_GOD);
    printf("PASS test_input_filter\n");
}

static void test_damage_and_faction(void) {
    /* Damage boost 100x */
    CHECK(qt110_boost_hp(1000000, 999000, 100) == 900000); /* delta=1000 -> 100000 */
    CHECK(qt110_boost_hp(10000, 9800, 100) == 0);          /* delta=200 -> 20000 >= 10000 -> 0 */
    CHECK(qt110_boost_hp(10000, 10000, 100) == 10000);     /* 0 dmg (HP lock) unchanged */
    CHECK(qt110_boost_hp(10000, 12000, 100) == 12000);     /* heal unchanged */
    CHECK(qt110_boost_hp(0, 0, 100) == 0);                 /* dead unchanged */
    CHECK(qt110_boost_hp(-5, -10, 100) == -10);            /* negative old_hp unchanged */
    /* Overflow safety on huge 64-bit Bakal/raid HP */
    int64_t huge = INT64_MAX - 10;
    CHECK(qt110_boost_hp(huge, 0, 100) == 0);
    CHECK(qt110_boost_hp(huge, huge - (INT64_MAX / 50), 100) == 0);
    CHECK(qt110_boost_hp(1000000000000LL, 999999999999LL, 100) == 999999999900LL);

    /* Faction guard */
    CHECK(qt110_target_relation(0, 100, 1) == QT110_TARGET_HOSTILE);
    CHECK(qt110_target_relation(0, 199, 1) == QT110_TARGET_HOSTILE);
    CHECK(qt110_target_relation(0, 0, 0)   == QT110_TARGET_PROTECTED);
    CHECK(qt110_target_relation(0, 0, 1)   == QT110_TARGET_PROTECTED);
    CHECK(qt110_target_relation(0, 100, 0) == QT110_TARGET_PROTECTED);
    CHECK(qt110_target_relation(0, 200, 1) == QT110_TARGET_UNKNOWN);
    CHECK(qt110_target_relation(1, 100, 1) == QT110_TARGET_UNKNOWN);

    /* Speed scaling */
    CHECK(qt110_scale_dungeon_speed(1000, 1, 3, 1) == 3000);
    CHECK(qt110_scale_dungeon_speed(1000, 0, 3, 1) == 1000);
    CHECK(qt110_scale_dungeon_speed(1000, 1, 1, 1) == 1000);
    CHECK(qt110_scale_dungeon_speed(1000, 1, 3, 0) == 1000);
    CHECK(qt110_scale_dungeon_speed(INT32_MAX, 1, 3, 1) == INT32_MAX);
    CHECK(fabsf(qt110_scale_town_speed(100.0f, 1, 1, 1) - 500.0f) < 0.01f);
    CHECK(fabsf(qt110_scale_town_speed(100.0f, 1, 3, 1) - 100.0f) < 0.01f);
    CHECK(fabsf(qt110_scale_town_speed(-1.0f, 1, 1, 1) - (-1.0f)) < 0.01f);
    printf("PASS test_damage_and_faction\n");
}

static void test_attacker_ownership(void) {
    int local_player = 0;
    int local_canonical = 0;
    int boss_victim = 0;
    int other_enemy = 0;
    int teammate = 0;
    int my_projectile = 0;
    int my_summon = 0;
    int enemy_projectile = 0;
    int neutral_obj = 0;

    /* 1. Local player direct hit on hostile monster -> boost */
    CHECK(qt110_attacker_is_friendly(&local_player, &local_player, &boss_victim,
                                     &local_player, &local_player, 0, 0, 1, 0) == 1);
    CHECK(qt110_attacker_is_friendly(&local_player, &local_canonical, &boss_victim,
                                     &local_canonical, &local_canonical, 0, 0, 1, 0) == 1);

    /* 2. Local player projectile/skill/owned summon (owner == player) -> boost */
    CHECK(qt110_attacker_is_friendly(&local_player, &local_player, &boss_victim,
                                     &my_projectile, &local_player, 0, 0, 1, 0) == 1);
    CHECK(qt110_attacker_is_friendly(&local_player, &local_canonical, &boss_victim,
                                     &my_projectile, &local_canonical, 0, -1, 0, 1) == 1);

    /* 3. NULL attacker (script/system HP change, e.g. Bakal phase transition) -> do NOT boost */
    CHECK(qt110_attacker_is_friendly(&local_player, &local_player, &boss_victim,
                                     NULL, NULL, 0, 0, 1, 0) == 0);

    /* 4. Direct self-damage (attacker == victim, e.g. Boss self SetHp) -> do NOT boost */
    CHECK(qt110_attacker_is_friendly(&local_player, &local_player, &boss_victim,
                                     &boss_victim, &boss_victim, 0, 100, 1, 1) == 0);
    /* Even if team/is_enemy were spoofed friendly, self-damage must never boost */
    CHECK(qt110_attacker_is_friendly(&local_player, &local_player, &boss_victim,
                                     &boss_victim, &boss_victim, 0, 0, 1, 0) == 0);

    /* 5. Indirect self-damage (boss projectile/child hitting boss itself) -> do NOT boost */
    CHECK(qt110_attacker_is_friendly(&local_player, &local_player, &boss_victim,
                                     &enemy_projectile, &boss_victim, 0, 100, 1, 1) == 0);
    CHECK(qt110_attacker_is_friendly(&local_player, &local_player, &boss_victim,
                                     &enemy_projectile, &boss_victim, 0, 0, 1, 0) == 0);

    /* 6. Enemy hitting enemy (direct or via enemy child object) -> do NOT boost */
    CHECK(qt110_attacker_is_friendly(&local_player, &local_player, &boss_victim,
                                     &other_enemy, &other_enemy, 0, 100, 1, 1) == 0);
    CHECK(qt110_attacker_is_friendly(&local_player, &local_player, &boss_victim,
                                     &enemy_projectile, &other_enemy, 0, 150, 1, 1) == 0);

    /* 7. Friendly teammate / independent summon / same-team orphan projectile -> boost */
    CHECK(qt110_attacker_is_friendly(&local_player, &local_player, &boss_victim,
                                     &teammate, &teammate, 0, 0, 1, 0) == 1);
    CHECK(qt110_attacker_is_friendly(&local_player, &local_player, &boss_victim,
                                     &my_summon, &my_summon, 0, 0, 1, 0) == 1);
    CHECK(qt110_attacker_is_friendly(&local_player, &local_player, &boss_victim,
                                     &my_projectile, NULL, 0, 0, 1, 0) == 1);

    /* 8. Neutral / unverified / hostile-flagged / invalid player team -> do NOT boost */
    CHECK(qt110_attacker_is_friendly(&local_player, &local_player, &boss_victim,
                                     &neutral_obj, &neutral_obj, 0, 200, 1, 0) == 0);
    CHECK(qt110_attacker_is_friendly(&local_player, &local_player, &boss_victim,
                                     &neutral_obj, NULL, 0, 0, 0, 0) == 0);
    CHECK(qt110_attacker_is_friendly(&local_player, &local_player, &boss_victim,
                                     &teammate, &teammate, 0, 0, 1, 1) == 0);
    CHECK(qt110_attacker_is_friendly(&local_player, &local_player, &boss_victim,
                                     &local_player, &local_player, 1, 1, 1, 0) == 0);
    CHECK(qt110_attacker_is_friendly(NULL, NULL, &boss_victim,
                                     &local_player, &local_player, 0, 0, 1, 0) == 0);
    CHECK(qt110_attacker_is_friendly(&local_player, &local_player, NULL,
                                     &local_player, &local_player, 0, 0, 1, 0) == 0);
    printf("PASS test_attacker_ownership\n");
}

static void test_ui_log(void) {
    Qt110UiLogs q;
    qt110_ui_log_clear(&q);
    CHECK(qt110_ui_log_push(&q, "  [伤害]\t100倍\r\n生效  "));
    CHECK(q.count == 1);
    uint16_t out[QT110_UI_TEXT_UNITS];
    CHECK(qt110_ui_log_pop(&q, out));
    CHECK(out[0] == '[' && out[1] == 0x6d4b && out[6] == ' ' && out[7] == '[');
    /* Reject invalid UTF-8 and empty/whitespace */
    CHECK(!qt110_ui_log_push(&q, "\xFF\xFE"));
    CHECK(!qt110_ui_log_push(&q, "   \r\n\t  "));
    CHECK(q.count == 0);
    /* Overflow eviction */
    for (int i = 0; i < 40; i++) {
        char msg[32];
        snprintf(msg, sizeof(msg), "msg-%d", i);
        CHECK(qt110_ui_log_push(&q, msg));
    }
    CHECK(q.count == QT110_UI_LOG_CAPACITY);
    CHECK(q.dropped == 8);
    printf("PASS test_ui_log\n");
}

/* Mock thread pause tests */
static int g_mock_busy;
static int g_mock_resumed;
static int g_mock_closed;
static HANDLE mock_open(DWORD id) { return (HANDLE)(uintptr_t)(0x1000u + id); }
static DWORD mock_owner(HANDLE h) { return ((uintptr_t)h == 0x1002u) ? 9999u : 100u; }
static DWORD mock_wait(HANDLE h) { (void)h; return WAIT_TIMEOUT; }
static DWORD mock_suspend(HANDLE h) { (void)h; return 0; }
static BOOL mock_context(HANDLE h, CONTEXT *c) {
    c->Rip = (g_mock_busy && (uintptr_t)h == 0x1003u) ? 0x140001002ULL : 0x140009000ULL;
    return TRUE;
}
static DWORD mock_resume(HANDLE h) { (void)h; g_mock_resumed++; return 0; }
static void mock_close(HANDLE h) { (void)h; g_mock_closed++; }
static DWORD mock_err(void) { return 5; }

static void test_hook_threads(void) {
    const Qt110ThreadApi api = { mock_open, mock_owner, mock_wait, mock_suspend, mock_context, mock_resume, mock_close, mock_err };
    DWORD ids[3] = { 1, 2, 3 };
    Qt110PausedThread threads[3];
    Qt110PatchRange range = { 0x140001000ULL, 6 };
    Qt110ThreadFailure fail;

    /* 1. Thread 2 belongs to another process -> closed immediately; threads 1 & 3 paused */
    g_mock_busy = 0; g_mock_resumed = 0; g_mock_closed = 0;
    CHECK(qt110_pause_threads(ids, 3, 100u, threads, &range, 1, &api, &fail) == 1);
    CHECK(threads[0].paused == 1 && threads[1].handle == NULL && threads[2].paused == 1);
    CHECK(qt110_release_threads(threads, 3, &api, &fail) == 1);
    CHECK(g_mock_resumed == 2 && g_mock_closed == 3);

    /* 2. Thread 3 RIP inside patch range -> refused and thread 1 & 3 both resumed */
    g_mock_busy = 1; g_mock_resumed = 0; g_mock_closed = 0;
    CHECK(qt110_pause_threads(ids, 3, 100u, threads, &range, 1, &api, &fail) == 0);
    CHECK(strcmp(fail.stage, "PatchRangeBusy") == 0 && fail.id == 3);
    CHECK(g_mock_resumed == 2 && g_mock_closed == 3);
    printf("PASS test_hook_threads\n");
}

/* Real hardware exception recovery tests under -O2 */
static void fault_null_read(void *ctx) {
    volatile int *p = (volatile int *)ctx;
    int v = *p;
    (void)v;
}

static void fault_nested_outer(void *ctx) {
    int *reached_after_inner = (int *)ctx;
    DWORD inner_code = 0;
    int ok = qt110_guard(fault_null_read, NULL, &inner_code);
    CHECK(ok == 0);
    CHECK(inner_code == EXCEPTION_ACCESS_VIOLATION);
    *reached_after_inner = 1;
}

static void normal_fn(void *ctx) {
    *(int *)ctx = 42;
}

static void test_veh_guard(void) {
    DWORD code = 0;
    int val = 0;
    /* Normal execution */
    CHECK(qt110_guard(normal_fn, &val, &code) == 1);
    CHECK(val == 42 && code == 0);

    /* Real NULL dereference fault recovery */
    CHECK(qt110_guard(fault_null_read, NULL, &code) == 0);
    CHECK(code == EXCEPTION_ACCESS_VIOLATION);

    /* Nested fault recovery */
    int outer_survived = 0;
    code = 0;
    CHECK(qt110_guard(fault_nested_outer, &outer_survived, &code) == 1);
    CHECK(outer_survived == 1 && code == 0);
    CHECK(qt110_guard_get_top() == NULL);
    printf("PASS test_veh_guard (real ACCESS_VIOLATION caught & recovered under -O2)\n");
}

static void test_dll_exports(const char *dll_path) {
    HMODULE mod = LoadLibraryA(dll_path);
    CHECK(mod != NULL);
    typedef DWORD (WINAPI *Fn1)(void *);
    Fn1 install_fn = (Fn1)(uintptr_t)GetProcAddress(mod, "InstallCompanion110");
    Fn1 comp_fn    = (Fn1)(uintptr_t)GetProcAddress(mod, "CompanionStatus110");
    Fn1 quick_fn   = (Fn1)(uintptr_t)GetProcAddress(mod, "QuickTestStatus110");
    FARPROC hook_fn = GetProcAddress(mod, "QuickTestMessageHook110");
    CHECK(install_fn && comp_fn && quick_fn && hook_fn);

    /* Calling InstallCompanion110 inside this test executable must reject as foreign image (0x102) */
    DWORD res = install_fn(GetModuleHandleW(NULL));
    CHECK(res == 0x102u);
    CHECK(comp_fn(NULL) == 0x102u);
    CHECK(quick_fn(NULL) == 0u);
    FreeLibrary(mod);
    printf("PASS test_dll_exports (4 exports verified, foreign image cleanly rejected with 0x102)\n");
}

static void test_ipc_block(void) {
    CHECK(sizeof(Qt110IpcBlock) == 64);
    wchar_t name[64];
    CHECK(qt110_ipc_format_name(name, 12345u));
    CHECK(wcscmp(name, L"Local\\DNF110QuickTest.Ctrl.12345") == 0);

    Qt110IpcBlock blk;
    memset(&blk, 0, sizeof(blk));
    LONG op = 99, val = 99;
    CHECK(!qt110_ipc_pop_command(&blk, &op, &val));
    blk.cmd_op = QT110_CMD_SET_DMG100;
    blk.cmd_val = 1;
    InterlockedIncrement(&blk.cmd_seq);
    CHECK(qt110_ipc_pop_command(&blk, &op, &val));
    CHECK(op == QT110_CMD_SET_DMG100 && val == 1 && blk.cmd_ack == blk.cmd_seq);
    CHECK(!qt110_ipc_pop_command(&blk, &op, &val));
    printf("PASS test_ipc_block\n");
}

int main(int argc, char **argv) {
    test_input_filter();
    test_damage_and_faction();
    test_attacker_ownership();
    test_ui_log();
    test_hook_threads();
    test_veh_guard();
    test_ipc_block();
    if (argc >= 2 && argv[1][0]) {
        test_dll_exports(argv[1]);
    }
    printf("ALL QT110 NATIVE TESTS PASSED\n");
    return 0;
}
