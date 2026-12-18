#ifndef QT110_LOGIC_H
#define QT110_LOGIC_H
#include <stdint.h>
#include <stddef.h>
#include <limits.h>

enum {
    QT110_INPUT_BYTES = 256,
    QT110_DI_GRAVE    = 0x29, /* `  移速开关（城镇 x5 / 副本 x3） */
    QT110_DI_F8       = 0x42, /* F8 手动点杀当前房敌对怪 */
    QT110_DI_F9       = 0x43, /* F9 角色锁血无敌开关 */
    QT110_DI_F10      = 0x44, /* F10 伤害提升 100 倍开关 */
    QT110_DI_INSERT   = 0xd2, /* Ins 自动秒杀开关 */

    QT110_DI_LCTRL    = 0x1d,
    QT110_DI_RCTRL    = 0x9d,
    QT110_DI_LSHIFT   = 0x2a,
    QT110_DI_RSHIFT   = 0x36,
    QT110_DI_LALT     = 0x38,
    QT110_DI_RALT     = 0xb8,
    QT110_DI_LWIN     = 0xdb,
    QT110_DI_RWIN     = 0xdc,

    QT110_KEY_KILL    = 1u << 0,
    QT110_KEY_ONCE    = 1u << 1,
    QT110_KEY_GOD     = 1u << 2,
    QT110_KEY_DMG100  = 1u << 3,
    QT110_KEY_SPEED   = 1u << 4,

    QT110_TARGET_HOSTILE   = 1,
    QT110_TARGET_PROTECTED = 2,
    QT110_TARGET_UNKNOWN   = 3,

    QT110_DMG_MULTIPLIER     = 100,
    QT110_DUNGEON_SPEED_MULT = 3,
    QT110_TOWN_SPEED_MULT    = 5
};

typedef struct {
    unsigned down;
    int focus_lost;
} Qt110InputLatch;

typedef struct {
    unsigned pressed;
    unsigned suppressed;
} Qt110InputResult;

static inline int qt110_key_down(const uint8_t *buffer, unsigned scancode) {
    return (buffer[scancode] & 0x80u) != 0;
}

static inline int qt110_has_modifier(const uint8_t *buffer) {
    return qt110_key_down(buffer, QT110_DI_LCTRL)  || qt110_key_down(buffer, QT110_DI_RCTRL) ||
           qt110_key_down(buffer, QT110_DI_LSHIFT) || qt110_key_down(buffer, QT110_DI_RSHIFT) ||
           qt110_key_down(buffer, QT110_DI_LALT)   || qt110_key_down(buffer, QT110_DI_RALT) ||
           qt110_key_down(buffer, QT110_DI_LWIN)   || qt110_key_down(buffer, QT110_DI_RWIN);
}

/* Sample 256-byte DirectInput buffer on foreground single-key rising edge.
 * Clears consumed hotkey bytes so the game never sees our test keys. */
static inline Qt110InputResult qt110_sample_input(Qt110InputLatch *latch, uint8_t *buffer, int foreground, int sample_ok) {
    static const struct { unsigned bit; unsigned scancode; } keys[] = {
        { QT110_KEY_KILL,   QT110_DI_INSERT },
        { QT110_KEY_ONCE,   QT110_DI_F8     },
        { QT110_KEY_GOD,    QT110_DI_F9     },
        { QT110_KEY_DMG100, QT110_DI_F10    },
        { QT110_KEY_SPEED,  QT110_DI_GRAVE  },
    };
    Qt110InputResult result = {0, 0};
    if (!foreground) {
        latch->focus_lost = 1;
        return result;
    }
    if (!sample_ok || !buffer) return result;
    unsigned current = 0;
    for (size_t i = 0; i < sizeof(keys) / sizeof(keys[0]); i++) {
        if (qt110_key_down(buffer, keys[i].scancode)) current |= keys[i].bit;
    }
    int modified = qt110_has_modifier(buffer);
    if (latch->focus_lost) {
        /* Returning to foreground with keys already held must not trigger an edge. */
        latch->down = current;
        latch->focus_lost = 0;
        return result;
    }
    unsigned rising = current & ~latch->down;
    latch->down = current;
    if (modified) return result;
    result.pressed = rising;
    for (size_t i = 0; i < sizeof(keys) / sizeof(keys[0]); i++) {
        if (current & keys[i].bit) {
            buffer[keys[i].scancode] = 0;
            result.suppressed |= keys[i].bit;
        }
    }
    return result;
}

/* Strict faction & hostility check (same invariant as 100-cap verified engine):
 * local player team must be 0; target team must be in [100, 200) AND IsEnemy==1. */
static inline int qt110_target_relation(int32_t player_team, int32_t target_team, uint8_t is_enemy) {
    if (player_team != 0) return QT110_TARGET_UNKNOWN;
    if (target_team == 0 || is_enemy == 0) return QT110_TARGET_PROTECTED;
    if (target_team >= 100 && target_team < 200 && is_enemy == 1) return QT110_TARGET_HOSTILE;
    return QT110_TARGET_UNKNOWN;
}

/* Attacker ownership & faction filter for F10 damage boost:
 * Rejects NULL attacker (script/system HP adjustments such as Bakal phase transition),
 * direct/indirect self-damage (attacker == victim or attacker_owner == victim),
 * and non-friendly sources (enemy-vs-enemy, neutral/unknown team, or IsEnemy!=0).
 * Accepts local player, player-owned projectiles/summons (owner == player),
 * and verified same-team friendly allies/summons (team == player_team == 0 && IsEnemy == 0). */
static inline int qt110_attacker_is_friendly(
    const void *player,
    const void *player_canonical,
    const void *victim,
    const void *attacker,
    const void *attacker_owner,
    int32_t player_team,
    int32_t source_team,
    int source_team_valid,
    uint8_t source_is_enemy
) {
    if (!player || !victim || !attacker) return 0;
    if (player_team != 0) return 0;
    if (attacker == victim) return 0;
    if (attacker_owner && attacker_owner == victim) return 0;

    const void *source = attacker_owner ? attacker_owner : attacker;
    if (source == player || (player_canonical && source == player_canonical)) return 1;
    if (attacker == player || (player_canonical && attacker == player_canonical)) return 1;

    if (source_team_valid && source_team == player_team && source_is_enemy == 0) return 1;
    return 0;
}

/* Amplify damage delta (old_hp - new_hp) by multiplier with overflow saturation.
 * Healing (new_hp >= old_hp), dead/zero old_hp, or multiplier <= 1 are returned unchanged. */
static inline int64_t qt110_boost_hp(int64_t old_hp, int64_t new_hp, int64_t multiplier) {
    if (multiplier <= 1 || old_hp <= 0 || new_hp >= old_hp) return new_hp;
    int64_t clamped_new = new_hp < 0 ? 0 : new_hp;
    int64_t delta = old_hp - clamped_new;
    if (delta <= 0) return new_hp;
    int64_t boosted_delta = (delta > INT64_MAX / multiplier) ? INT64_MAX : (delta * multiplier);
    if (boosted_delta >= old_hp) return 0;
    return old_hp - boosted_delta;
}

static inline int32_t qt110_scale_dungeon_speed(int32_t original, int enabled, int scene_mode, int is_local) {
    if (!enabled || scene_mode != 3 || !is_local || original <= 0) return original;
    if (original > INT32_MAX / QT110_DUNGEON_SPEED_MULT) return INT32_MAX;
    return original * QT110_DUNGEON_SPEED_MULT;
}

static inline float qt110_scale_town_speed(float original, int enabled, int scene_mode, int is_local) {
    if (!enabled || scene_mode != 1 || !is_local) return original;
    if (!(original > 0.0f) || original > 100000.0f) return original;
    float scaled = original * (float)QT110_TOWN_SPEED_MULT;
    if (!(scaled > 0.0f) || scaled > 500000.0f) return original;
    return scaled;
}

#endif
