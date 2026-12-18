#include <stdio.h>
#include <string.h>
#include "actor-profile.h"
#include "enemy-target.h"

#define CHECK(x) do { if(!(x)){ fprintf(stderr,"FAIL line %d: %s\n",__LINE__,#x); return 1; } } while(0)
typedef struct {
    int profile, getters_valid, self_target, effect_result;
    int32_t player_team, actor_team;
    uint8_t native_hostile;
    unsigned probes, native_calls, owner_writes, hp_writes;
    int64_t hp;
    unsigned owner;
} Target;
static uint8_t native_relation(void *context){
    Target *target=context;target->native_calls++;return target->native_hostile;
}
static int probe(void *context){
    Target *target=context;target->probes++;
    if(target->self_target)return QT_TARGET_PROTECTED;
    return qt_target_relation(target->profile!=QT_ACTOR_UNKNOWN && target->getters_valid,
        target->player_team,target->actor_team,native_relation,target);
}
static int effect(void *context){
    Target *target=context;
    if(target->profile==QT_ACTOR_PROXY){target->owner_writes++;target->owner=77;}
    target->hp_writes++;target->hp=0;return target->effect_result;
}
static Target fixture(int profile,int32_t team,uint8_t hostile){
    Target target={0};target.profile=profile;target.getters_valid=1;
    target.actor_team=team;target.native_hostile=hostile;target.hp=1234;
    target.owner=900;target.effect_result=1;return target;
}
int main(void){
    /* Real native object profiles both include allies: family/HP recognition
     * cannot authorize mutation. Same fixtures go through the production guard. */
    int profiles[]={
        qt_actor_profile(0x3bd5a90,0x3bd40d0,0x3c7df40,0x3c762c0,0x3e4d750),
        qt_actor_profile(0x3bd5a90,0x3d5bd40,0x3c7df40,0x3c762c0,0x3ce3fb0)};
    CHECK(profiles[0]==QT_ACTOR_ORDINARY && profiles[1]==QT_ACTOR_PROXY);
    for(unsigned p=0;p<2;p++){
        for(int32_t team=100;team<200;team++){
            Target enemy=fixture(profiles[p],team,1);
            CHECK(qt_guarded_kill(&enemy,probe,effect)==1);
            CHECK(enemy.probes==1 && enemy.native_calls==1 && enemy.hp_writes==1 && enemy.hp==0);
            CHECK(enemy.owner_writes==(profiles[p]==QT_ACTOR_PROXY?1u:0u));
        }
        /* Same-side NPC (Toby), friendly summons/companions and neutral classes.
         * Even an enemy override cannot bypass the conservative team filter. */
        int32_t protected_teams[]={0,12,200,201,202,203,204};
        for(unsigned t=0;t<sizeof(protected_teams)/sizeof(protected_teams[0]);t++){
            Target ally=fixture(profiles[p],protected_teams[t],1);
            CHECK(qt_guarded_kill(&ally,probe,effect)==QT_KILL_PROTECTED);
            CHECK(ally.probes==1 && !ally.native_calls && !ally.owner_writes && !ally.hp_writes);
            CHECK(ally.hp==1234 && ally.owner==900);
        }
        Target charmed=fixture(profiles[p],100,0);
        CHECK(qt_guarded_kill(&charmed,probe,effect)==QT_KILL_PROTECTED);
        CHECK(charmed.native_calls==1 && !charmed.owner_writes && !charmed.hp_writes && charmed.hp==1234);
        int32_t unknown_teams[]={-1,1,11,13,99,205,INT32_MIN,INT32_MAX};
        for(unsigned t=0;t<sizeof(unknown_teams)/sizeof(unknown_teams[0]);t++){
            Target unknown=fixture(profiles[p],unknown_teams[t],1);
            CHECK(qt_guarded_kill(&unknown,probe,effect)==QT_KILL_UNCLASSIFIED);
            CHECK(!unknown.native_calls && !unknown.owner_writes && !unknown.hp_writes && unknown.hp==1234);
        }
        Target signature=fixture(profiles[p],100,1);signature.getters_valid=0;
        CHECK(qt_guarded_kill(&signature,probe,effect)==QT_KILL_UNCLASSIFIED);
        CHECK(!signature.native_calls && !signature.owner_writes && !signature.hp_writes);
        Target self=fixture(profiles[p],100,1);self.self_target=1;
        CHECK(qt_guarded_kill(&self,probe,effect)==QT_KILL_PROTECTED);
        CHECK(!self.native_calls && !self.owner_writes && !self.hp_writes);
        Target non_pve=fixture(profiles[p],100,1);non_pve.player_team=100;
        CHECK(qt_guarded_kill(&non_pve,probe,effect)==QT_KILL_UNCLASSIFIED);
        CHECK(!non_pve.native_calls && !non_pve.owner_writes && !non_pve.hp_writes);
        Target invalid_return=fixture(profiles[p],100,2);
        CHECK(qt_guarded_kill(&invalid_return,probe,effect)==QT_KILL_UNCLASSIFIED);
        CHECK(invalid_return.native_calls==1 && !invalid_return.owner_writes && !invalid_return.hp_writes);
        /* A key cached while hostile becomes friendly before the write: the
         * guard reads the current relation rather than trusting room/bootstrap. */
        Target changed=fixture(profiles[p],100,1);changed.actor_team=0;
        CHECK(qt_guarded_kill(&changed,probe,effect)==QT_KILL_PROTECTED);
        CHECK(!changed.native_calls && !changed.owner_writes && !changed.hp_writes);
        Target failed=fixture(profiles[p],100,1);failed.effect_result=-1;
        CHECK(qt_guarded_kill(&failed,probe,effect)==-1);
        CHECK(failed.hp_writes==1);
    }
    Target unknown=fixture(QT_ACTOR_UNKNOWN,100,1);
    CHECK(qt_guarded_kill(&unknown,probe,effect)==QT_KILL_UNCLASSIFIED);
    CHECK(!unknown.native_calls && !unknown.owner_writes && !unknown.hp_writes);
    Target missing=fixture(QT_ACTOR_ORDINARY,100,1);
    CHECK(qt_guarded_kill(NULL,probe,effect)==QT_KILL_UNCLASSIFIED);
    CHECK(qt_guarded_kill(&missing,NULL,effect)==QT_KILL_UNCLASSIFIED);
    CHECK(qt_guarded_kill(&missing,probe,NULL)==QT_KILL_UNCLASSIFIED);
    CHECK(!missing.probes && !missing.native_calls && !missing.owner_writes && !missing.hp_writes);
    CHECK(qt_target_relation(1,0,100,NULL,&missing)==QT_TARGET_UNKNOWN);
    puts("enemy-target-tests PASS: live hostility required; protected/unknown targets have zero attribution and HP writes");
    return 0;
}
