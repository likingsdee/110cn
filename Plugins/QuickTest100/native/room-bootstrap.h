#ifndef QUICKTEST100_ROOM_BOOTSTRAP_H
#define QUICKTEST100_ROOM_BOOTSTRAP_H
#include "quicktest.h"

/* Only a successful, captured load ACK can authorize the missed first room.
 * Native mode 3 and populated actors alone are not load-complete evidence. */
typedef struct { int ack; uint32_t epoch,thread; } QuickTestRoomBootstrap;
typedef struct {
    uintptr_t scene,wrapper,controller,group,begin,end;
    uint32_t map; int32_t x,y;
} QuickTestRoomIdentity;
typedef struct {
    QuickTestRoomIdentity identity;
    uint16_t keys[QT_MAX_ACTORS]; size_t count;
} QuickTestRoomSnapshot;
enum { QT_BOOTSTRAP_GROUP_LIMIT=2048 };

static inline void qt_bootstrap_ack(QuickTestRoomBootstrap *b,const QuickTestState *s,uint32_t epoch,uint32_t thread){
    if(!s->map && !s->generation && !epoch){b->ack=1;b->epoch=epoch;b->thread=thread;}
}
static inline int qt_bootstrap_allowed(const QuickTestRoomBootstrap *b,const QuickTestState *s,uint32_t epoch,uint32_t thread,int scene,int lost){
    return b->ack && !s->map && !s->generation && !epoch && b->epoch==epoch && b->thread==thread && scene==3 && !lost;
}
static inline int qt_bootstrap_identity_valid(const QuickTestRoomIdentity *i){
    return i->scene && i->wrapper && i->controller && i->group && i->map &&
        i->x>=0 && i->x<=UINT8_MAX && i->y>=0 && i->y<=UINT8_MAX &&
        i->begin && i->end>=i->begin && (i->begin&7)==0 && ((i->end-i->begin)&7)==0 &&
        (i->end-i->begin)/8<=QT_BOOTSTRAP_GROUP_LIMIT;
}
static inline int qt_bootstrap_same(const QuickTestRoomIdentity *a,const QuickTestRoomIdentity *b){
    return a->scene==b->scene && a->wrapper==b->wrapper && a->controller==b->controller &&
        a->group==b->group && a->begin==b->begin && a->end==b->end &&
        a->map==b->map && a->x==b->x && a->y==b->y;
}
static inline int qt_bootstrap_monster(uint32_t family,int owner_matches,int profile){
    /* Player proxies can share the HP/key profile, so family is mandatory. */
    return family==0x211 && owner_matches && profile!=0;
}
static inline int qt_bootstrap_commit(QuickTestRoomBootstrap *b,QuickTestState *s,const QuickTestRoomSnapshot *snapshot,const QuickTestRoomIdentity *after,uint32_t epoch,uint32_t thread,int scene,int lost){
    if(!qt_bootstrap_allowed(b,s,epoch,thread,scene,lost) ||
       !qt_bootstrap_identity_valid(&snapshot->identity) || !qt_bootstrap_same(&snapshot->identity,after) ||
       snapshot->count>QT_MAX_ACTORS)return 0;
    for(size_t i=0;i<snapshot->count;i++){
        if(snapshot->keys[i]<402 || snapshot->keys[i]==UINT16_MAX)return 0;
        for(size_t j=0;j<i;j++)if(snapshot->keys[i]==snapshot->keys[j])return 0;
    }
    qt_clear_room(s);
    s->map=snapshot->identity.map;s->seed=0;s->x=(uint8_t)snapshot->identity.x;s->y=(uint8_t)snapshot->identity.y;
    s->count=snapshot->count;memcpy(s->keys,snapshot->keys,s->count*sizeof(s->keys[0]));s->ready=1;b->ack=0;
    return 1;
}
#endif
