#ifndef QT110_BAKAL_COMPLETION_H
#define QT110_BAKAL_COMPLETION_H

#include <stdint.h>

typedef struct {
    uint32_t raid_id;
    uint32_t raid_type;
    uintptr_t metadata;
    uint64_t connection;
    uint32_t character_id;
} Qt110BakalIdentity;

typedef struct {
    Qt110BakalIdentity raid;
    int armed;
} Qt110BakalCompletion;

static inline int qt110_bakal_same_raid(Qt110BakalIdentity a, Qt110BakalIdentity b)
{
    return a.raid_id == b.raid_id && a.metadata == b.metadata && a.character_id == b.character_id;
}

static inline int qt110_bakal_arm(Qt110BakalCompletion *state, Qt110BakalIdentity raid,
                                  unsigned kind, int decoded_own_row)
{
    if (!raid.metadata || !raid.connection || !raid.character_id || raid.raid_type != 8u
        || raid.raid_id == UINT32_MAX || kind != 0 || !decoded_own_row
        || (state->raid.raid_id == raid.raid_id && state->raid.character_id == raid.character_id
            && state->raid.connection == raid.connection))
        return 0;
    state->raid = raid;
    state->armed = 1;
    return 1;
}

static inline int qt110_bakal_complete(Qt110BakalCompletion *state, Qt110BakalIdentity raid,
                                       int matched_live_reward_window)
{
    if (!state->armed || !matched_live_reward_window || !qt110_bakal_same_raid(state->raid, raid))
        return 0;
    if (raid.connection != state->raid.connection) {
        if (!raid.connection) state->armed = 0;
        return 0;
    }
    state->armed = 0;
    return raid.raid_type == 8u;
}

#endif
