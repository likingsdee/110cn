#ifndef QUICKTEST_ENEMY_TARGET_H
#define QUICKTEST_ENEMY_TARGET_H
#include <stdint.h>

enum { QT_TARGET_UNKNOWN=0, QT_TARGET_PROTECTED=1, QT_TARGET_HOSTILE=2 };
enum { QT_KILL_PROTECTED=4, QT_KILL_UNCLASSIFIED=5 };
typedef uint8_t (*QuickTestEnemyRelation)(void *context);
typedef int (*QuickTestTargetProbe)(void *context);
typedef int (*QuickTestKillEffect)(void *context);

/* The AF client's team getter/Lua consumer and native relation predicate pin
 * these values. This plugin supports the ordinary local PvE team (0), and
 * only the native enemy range [100,200). A different team alone is insufficient
 * permission to kill: the live native relation must also explicitly return 1.
 * Unsupported teams/getters fail closed. No template/NPC-ID exceptions. */
static inline int qt_target_relation(int getters_valid, int32_t player_team,
        int32_t actor_team, QuickTestEnemyRelation relation, void *context){
    if(!getters_valid || player_team!=0)return QT_TARGET_UNKNOWN;
    if(actor_team==0 || actor_team==12 || (actor_team>=200 && actor_team<=204))
        return QT_TARGET_PROTECTED;
    if(actor_team<100 || actor_team>=200 || !relation)return QT_TARGET_UNKNOWN;
    uint8_t hostile=relation(context);
    return hostile==1?QT_TARGET_HOSTILE:hostile==0?QT_TARGET_PROTECTED:QT_TARGET_UNKNOWN;
}

/* Both attribution and HP mutation belong to effect. Always probe the current
 * object immediately before entering it, including normal room events and
 * keys collected by late-install bootstrap. Denied targets do not call effect. */
static inline int qt_guarded_kill(void *context, QuickTestTargetProbe probe,
        QuickTestKillEffect effect){
    if(!context || !probe || !effect)return QT_KILL_UNCLASSIFIED;
    int target=probe(context);
    if(target==QT_TARGET_PROTECTED)return QT_KILL_PROTECTED;
    if(target!=QT_TARGET_HOSTILE)return QT_KILL_UNCLASSIFIED;
    return effect(context);
}
#endif
