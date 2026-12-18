#ifndef QUICKTEST_MOTION_SPEED_H
#define QUICKTEST_MOTION_SPEED_H
#include <stdint.h>
#include <limits.h>

enum { QT_TOWN_SPEED_MULTIPLIER=5, QT_DUNGEON_SPEED_MULTIPLIER=3 };
static inline int qt_scene_speed_multiplier(int scene){
    return scene==1?QT_TOWN_SPEED_MULTIPLIER:scene==3?QT_DUNGEON_SPEED_MULTIPLIER:1;
}

/* Town axis getters return signed velocity, including zero for idle/stopped.
 * Re-read the current local actor each time; never retain it across scenes. */
static inline int qt_town_owner(uintptr_t actor,uintptr_t local_actor,uintptr_t table,uintptr_t expected_table){
    return actor && local_actor && actor==local_actor && table==expected_table;
}
static inline int32_t qt_town_speed(int32_t original,int enabled,int scene,int own_actor){
    if(!enabled || scene!=1 || !own_actor)return original;
    int64_t scaled=(int64_t)original*QT_TOWN_SPEED_MULTIPLIER;
    return scaled>INT32_MAX?INT32_MAX:scaled<INT32_MIN?INT32_MIN:(int32_t)scaled;
}
#endif
