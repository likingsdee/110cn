#ifndef BM110_CHASER_H
#define BM110_CHASER_H

#include <stdint.h>

#if defined(_WIN32) && defined(BM110_BUILD)
#define BM110_API __declspec(dllexport)
#else
#define BM110_API
#endif
#ifdef __cplusplus
extern "C" {
#endif

/* 本模块自己的离线接口。所有时间单位为毫秒，所有 ID 来自宿主的同一场景快照。 */
enum { BM110_LIMIT = 9, BM110_ABI = 1 };
enum Bm110Event { BM_HIT = 1, BM_GENERATE, BM_CAST, BM_LOST_TARGET };
enum Bm110Result {
    BM_OK, BM_INVALID, BM_OLD_EVENT, BM_UNAVAILABLE, BM_COOLDOWN,
    BM_NO_TARGET, BM_EMPTY, BM_FULL, BM_UNSUPPORTED
};
enum Bm110Effect { BM_NONE, BM_LAUNCH, BM_SUPER, BM_PRESS };
enum Bm110Flag {
    BM_PVE_BATTLE_MAGE = 1, BM_HAS_CHASER = 2, BM_CAST_ALLOWED = 4,
    BM_HAS_ARMONIA = 8, BM_CAN_TARGET = 16, BM_ALREADY_GENERATED = 32
};

typedef struct {
    uint64_t id, owner, expires_at;
} Bm110Orb;

typedef struct {
    uint64_t owner, epoch, revision, now;
    uint64_t hit_target, target_until, strongest;
    uint64_t launch_ready, super_ready, press_ready;
    uint32_t flags, orb_count;
    const Bm110Orb *orbs;
} Bm110View;

typedef struct {
    uint64_t owner, epoch, revision, target;
    uint32_t kind, skill;
} Bm110Input;

typedef struct {
    uint64_t owner, epoch, revision, target, target_until, ready_at;
    uint64_t consume[BM110_LIMIT];
    uint32_t effect, consumed, generated, supplemental, bonus_count;
} Bm110Plan;

/* 纯计算。拒绝时 plan 清零。成功时也必须由原 owner 复核后一次应用。 */
BM110_API int bm110_plan(uint32_t abi, const Bm110View *view,
                        const Bm110Input *input, Bm110Plan *plan);

#ifdef __cplusplus
}
#endif
#endif
