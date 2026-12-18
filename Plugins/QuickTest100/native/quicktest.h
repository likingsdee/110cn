#ifndef QUICKTEST100_H
#define QUICKTEST100_H
#include <stdint.h>
#include <stddef.h>
#include <string.h>
#include <limits.h>
#include "motion-speed.h"
enum { QT_MAX_ACTORS=255, QT_EVENT_BYTES=16+23+21*255, QT_EVENT_CAPACITY=16 };
typedef struct {
    uint32_t epoch,thread; size_t length; uint8_t bytes[QT_EVENT_BYTES];
} QuickTestEvent;
typedef struct {
    QuickTestEvent slots[QT_EVENT_CAPACITY]; size_t head,count;
} QuickTestEvents;
typedef struct {
    int kill_enabled, speed_enabled, kill_down, speed_down;
    int ready; uint64_t generation;
    uint32_t map, seed; uint8_t x,y;
    uint16_t keys[QT_MAX_ACTORS]; uint8_t handled[QT_MAX_ACTORS]; size_t count;
} QuickTestState;
static inline uint16_t qt_u16(const uint8_t *p){return (uint16_t)(p[0]|((uint16_t)p[1]<<8));}
static inline uint32_t qt_u32(const uint8_t *p){return (uint32_t)p[0]|((uint32_t)p[1]<<8)|((uint32_t)p[2]<<16)|((uint32_t)p[3]<<24);}
static inline int qt_key(QuickTestState *s,int key,int down){
    int *old=key==1?&s->kill_down:&s->speed_down;
    int changed=down && !*old; *old=!!down;
    if(changed){if(key==1)s->kill_enabled=!s->kill_enabled;else s->speed_enabled=!s->speed_enabled;}
    return changed;
}
/* A bare key remains latched by its physical state even while modifiers or
 * another window block it. Releasing a modifier or returning focus cannot
 * turn an already-held key into a new toggle. */
static inline int qt_single_hotkey(QuickTestState *s,int key,int allowed,int down,int foreground){
    if(!allowed || !foreground){int *old=key==1?&s->kill_down:&s->speed_down;*old=!!down;return 0;}
    return qt_key(s,key,down);
}
enum { QT_HOTKEY_KILL=1, QT_HOTKEY_SPEED=2, QT_HOTKEY_MASK=3 };
/* Two independent toggle parities give bounded pending storage without a
 * capacity failure. The native producer uses InterlockedXor(mask) and the scene
 * consumer uses InterlockedExchange(0); only the scene consumer mutates state.
 * The pure equivalents below require caller synchronization when shared. Two
 * presses before a scene update cancel, while three have the effect of one. */
static inline unsigned qt_pending_hotkeys(unsigned pending,unsigned pressed){
    return (pending^pressed)&QT_HOTKEY_MASK;
}
static inline unsigned qt_apply_hotkeys(QuickTestState *s,unsigned pending){
    pending&=QT_HOTKEY_MASK;
    if(pending&QT_HOTKEY_KILL)s->kill_enabled=!s->kill_enabled;
    if(pending&QT_HOTKEY_SPEED)s->speed_enabled=!s->speed_enabled;
    return pending;
}
static inline void qt_clear_room(QuickTestState *s){s->ready=0;s->count=0;s->map=0;s->generation++;memset(s->handled,0,sizeof(s->handled));}
/* Independent wire contract: native server header16, START_MAP header19,
 * monster row21 (actor at row+6), tail000000FF. Never construct death reports. */
static inline int qt_room(QuickTestState *s,const uint8_t *body,size_t size){
    qt_clear_room(s);
    if(!body || size<23 || body[2]!=0 || body[7]!=2 || body[8]!=0 || qt_u32(body+9)!=1 || body[13]>1)return 0;
    size_t count=body[18];
    if(size!=23+21*count || memcmp(body+19+21*count,"\0\0\0\xff",4))return 0;
    if(!body[13] && count)return 0;
    for(size_t i=0;i<count;i++){
        const uint8_t *row=body+19+21*i;uint16_t key=qt_u16(row+6);
        if(qt_u16(row)!=0 || key<402 || key==UINT16_MAX || row[14] || row[15] || qt_u32(row+16) || row[20])return 0;
        for(size_t j=0;j<i;j++)if(s->keys[j]==key)return 0;
        s->keys[i]=key;
    }
    s->map=qt_u32(body+14);s->seed=qt_u32(body+3);s->x=body[0];s->y=body[1];s->count=count;return 1;
}
static inline int qt_frame(QuickTestState *s,const uint8_t *frame,size_t size){
    if(!frame || size<16 || qt_u32(frame+3)!=size)return 0;
    uint16_t op=qt_u16(frame+1);const uint8_t *body=frame+16;size_t n=size-16;
    if(frame[0]==0 && op==29)return qt_room(s,body,n)?29:-29;
    if(frame[0]==1 && op==37 && n==1 && body[0]==1){if(s->map)s->ready=1;return 37;}
    if(frame[0]==0 && (op==23 || op==24 || op==27 || op==28)){qt_clear_room(s);return op;}
    return 0;
}
/* Pure bounded queue. The caller owns synchronization. Clear notifications
 * retain only a normalized internal header; these bytes are never sent. */
static inline int qt_event_push(QuickTestEvents *queue,const uint8_t *frame,size_t length,uint32_t epoch,uint32_t thread){
    if(!frame || length<3)return 0;
    uint16_t op=qt_u16(frame+1);
    int room=frame[0]==0 && op==29;
    int ack=frame[0]==1 && op==37;
    int clear=frame[0]==0 && (op==23 || op==24 || op==27 || op==28);
    if(!room && !ack && !clear)return 0;
    if(length<16 || qt_u32(frame+3)!=length)return -1;
    size_t stored=length;
    if(room){
        if(length<16+23 || length>QT_EVENT_BYTES)return -1;
        QuickTestState parsed={0};
        if(!qt_room(&parsed,frame+16,length-16))return -1;
    }else if(ack){
        if(length!=17 || frame[16]!=1)return -1;
    }else stored=16;
    if(!queue || queue->head>=QT_EVENT_CAPACITY || queue->count>=QT_EVENT_CAPACITY)return -1;
    QuickTestEvent *event=&queue->slots[(queue->head+queue->count)%QT_EVENT_CAPACITY];
    event->epoch=epoch;event->thread=thread;event->length=stored;
    memcpy(event->bytes,frame,stored);
    if(clear){event->bytes[3]=16;event->bytes[4]=event->bytes[5]=event->bytes[6]=0;}
    queue->count++;return 1;
}
static inline int qt_event_pop(QuickTestEvents *queue,QuickTestEvent *event){
    if(!queue || !event || !queue->count || queue->count>QT_EVENT_CAPACITY || queue->head>=QT_EVENT_CAPACITY)return 0;
    *event=queue->slots[queue->head];
    queue->head=(queue->head+1)%QT_EVENT_CAPACITY;queue->count--;return 1;
}
static inline int qt_can_kill(const QuickTestState *s,int scene){return s->kill_enabled && s->ready && s->map && scene==3;}
static inline int32_t qt_speed(int32_t original,int enabled,int scene,int own_parameter){
    if(!enabled || !own_parameter || original<=0)return original;
    int multiplier=qt_scene_speed_multiplier(scene);
    return original>INT32_MAX/multiplier?INT32_MAX:original*multiplier;
}
#endif
