#include "chaser.h"

enum { TARGET_MS = 1500, LAUNCH_MS = 500, SUPER_MS = 8000, PRESS_MS = 17000 };

static int excluded_source(uint32_t skill) {
    switch (skill) {
        case 10: case 39: case 123: case 320: case 396: /* 消耗炫纹及其自身的命中 */
        case 305: case 398: case 406:                 /* 觉醒 */
            return 1;
        default:
            return 0;
    }
}

/* 只从本人的有效对象中选择，先用将要过期的球。同一时间用对象 ID 排序。 */
static int collect(const Bm110View *v, const Bm110Orb **owned) {
    int count = 0;
    for (uint32_t i = 0; i < v->orb_count; ++i) {
        const Bm110Orb *orb = &v->orbs[i];
        if (orb->owner != v->owner || orb->expires_at <= v->now) continue;
        if (!orb->id || count == BM110_LIMIT) return -1;
        for (int j = 0; j < count; ++j)
            if (owned[j]->id == orb->id) return -1;
        int at = count;
        while (at > 0) {
            const Bm110Orb *prev = owned[at - 1];
            if (prev->expires_at < orb->expires_at ||
                (prev->expires_at == orb->expires_at && prev->id < orb->id)) break;
            owned[at] = prev;
            --at;
        }
        owned[at] = orb;
        ++count;
    }
    return count;
}

int bm110_plan(uint32_t abi, const Bm110View *v, const Bm110Input *e, Bm110Plan *out) {
    if (!out) return BM_INVALID;
    *out = (Bm110Plan){0};
    if (abi != BM110_ABI || !v || !e || !v->owner || !v->epoch ||
        v->now > UINT64_MAX - PRESS_MS || (v->orb_count && !v->orbs))
        return BM_INVALID;
    if (e->owner != v->owner || e->epoch != v->epoch || e->revision != v->revision)
        return BM_OLD_EVENT;
    if (!(v->flags & BM_PVE_BATTLE_MAGE) || !(v->flags & BM_HAS_CHASER))
        return BM_UNAVAILABLE;

    Bm110Plan p = { .owner = v->owner, .epoch = v->epoch, .revision = v->revision };
    const Bm110Orb *owned[BM110_LIMIT];
    int count = collect(v, owned);
    if (count < 0) return BM_INVALID;
    switch (e->kind) {
        case BM_LOST_TARGET:
            if (!e->target || e->target != v->hit_target) return BM_NO_TARGET;
            break;
        case BM_HIT:
            if (!e->target) return BM_INVALID;
            if (!excluded_source(e->skill)) {
                p.target = e->target;
                p.target_until = v->now + TARGET_MS;
                if (count < BM110_LIMIT && !(v->flags & BM_ALREADY_GENERATED))
                    p.generated = 1;
            }
            break;
        case BM_GENERATE:
            /* 宿主原有计时器或老 40 的产球通知，只接收一次。 */
            if (e->skill != 40 && e->skill != 320) return BM_UNSUPPORTED;
            if (v->flags & BM_ALREADY_GENERATED) return BM_UNAVAILABLE;
            if (count == BM110_LIMIT) return BM_FULL;
            p.generated = 1;
            break;
        case BM_CAST:
            if (!(v->flags & BM_CAST_ALLOWED)) return BM_UNAVAILABLE;
            if ((v->flags & BM_CAN_TARGET) && v->now < v->target_until)
                p.target = v->hit_target;
            switch (e->skill) {
                case 39: case 320:
                    if (v->now < v->launch_ready) return BM_COOLDOWN;
                    if (!p.target) return BM_NO_TARGET;
                    if (!count) return BM_EMPTY;
                    p.effect = BM_LAUNCH;
                    p.consumed = 1;
                    p.ready_at = v->now + LAUNCH_MS;
                    break;
                case 123:
                    if (v->now < v->super_ready) return BM_COOLDOWN;
                    if (!p.target && (v->flags & BM_HAS_ARMONIA)) p.target = v->strongest;
                    if (!p.target) return BM_NO_TARGET;
                    p.effect = BM_SUPER;
                    p.consumed = (uint32_t)count;
                    p.supplemental = count < 2 ? 2u - p.consumed : 0;
                    p.bonus_count = count > 2 ? p.consumed - 2u : 0;
                    p.ready_at = v->now + SUPER_MS;
                    break;
                case 10:
                    if (v->now < v->press_ready) return BM_COOLDOWN;
                    p.effect = BM_PRESS;
                    p.target = 0;
                    p.consumed = (uint32_t)count;
                    p.supplemental = count == 0;
                    p.ready_at = v->now + PRESS_MS;
                    break;
                default:
                    return BM_UNSUPPORTED;
            }
            for (uint32_t i = 0; i < p.consumed; ++i) p.consume[i] = owned[i]->id;
            break;
        default:
            return BM_INVALID;
    }
    *out = p;
    return BM_OK;
}
