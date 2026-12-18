#ifndef QUICKTEST_ACTOR_PROFILE_H
#define QUICKTEST_ACTOR_PROFILE_H
#include <stdint.h>
enum { QT_ACTOR_UNKNOWN=0, QT_ACTOR_ORDINARY=1, QT_ACTOR_PROXY=2 };
/* Short slots shared by the pinned engine. Ordinary monster tables end
 * before 0x22b8; never read player-only tail slots to identify monsters. */
static inline int qt_actor_profile(uint32_t type,uint32_t key,uint32_t dead,
                                   uint32_t hp,uint32_t setter){
    if(type!=0x3bd5a90 || dead!=0x3c7df40 || hp!=0x3c762c0)return QT_ACTOR_UNKNOWN;
    if(key==0x3bd40d0 && (setter==0x3e4d750 || setter==0x4725820))return QT_ACTOR_ORDINARY;
    if(key==0x3d5bd40 && setter==0x3ce3fb0)return QT_ACTOR_PROXY;
    return QT_ACTOR_UNKNOWN;
}
#endif
