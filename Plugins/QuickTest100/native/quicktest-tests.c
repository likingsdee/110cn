#include <stdio.h>
#include <stdlib.h>
#include "quicktest.h"
#include "actor-profile.h"
#include "motion-speed.h"
static unsigned assertions;
#define CHECK(condition) do{assertions++;if(!(condition)){fprintf(stderr,"FAIL line %d: %s\n",__LINE__,#condition);exit(1);}}while(0)
static void put16(uint8_t *p,uint16_t n){p[0]=(uint8_t)n;p[1]=(uint8_t)(n>>8);}
static void put32(uint8_t *p,uint32_t n){for(size_t i=0;i<4;i++)p[i]=(uint8_t)(n>>(i*8));}
int main(void){
    /* Native town axes have independent signed velocities, and direction 4
     * and stop-state 16 already return zero before the hook. */
    CHECK(qt_town_speed(223,1,1,1)==1115);
    CHECK(qt_town_speed(-223,1,1,1)==-1115);
    CHECK(qt_town_speed(149,1,1,1)==745);
    CHECK(qt_town_speed(-149,1,1,1)==-745);
    CHECK(qt_town_speed(186,1,1,1)==930);
    CHECK(qt_town_speed(-122,1,1,1)==-610);
    CHECK(qt_town_speed(0,1,1,1)==0);
    CHECK(qt_town_speed(-223,0,1,1)==-223);
    CHECK(qt_town_speed(223,1,3,1)==223);
    CHECK(qt_town_speed(-149,1,2,1)==-149);
    CHECK(qt_town_speed(223,1,1,0)==223);
    CHECK(qt_town_speed(INT32_MAX,1,1,1)==INT32_MAX);
    CHECK(qt_town_speed(INT32_MIN,1,1,1)==INT32_MIN);
    CHECK(qt_town_speed(429496729,1,1,1)==2147483645);
    CHECK(qt_town_speed(429496730,1,1,1)==INT32_MAX);
    CHECK(qt_town_speed(-429496729,1,1,1)==-2147483645);
    CHECK(qt_town_speed(-429496730,1,1,1)==INT32_MIN);
    CHECK(qt_town_owner(0x1000,0x1000,0x2000,0x2000));
    CHECK(!qt_town_owner(0,0,0x2000,0x2000));
    CHECK(!qt_town_owner(0x1000,0,0x2000,0x2000));
    CHECK(!qt_town_owner(0x1000,0x3000,0x2000,0x2000));
    CHECK(!qt_town_owner(0x1000,0x1000,0x2008,0x2000));
    /* Independent signed axes over scene/ownership/on-off combinations. */
    const struct {int32_t original,scaled;} native_axes[]={
        {-289,-1445},{-242,-1210},{-193,-965},{-158,-790},{0,0},
        {158,790},{193,965},{242,1210},{289,1445}};
    for(unsigned i=0;i<sizeof(native_axes)/sizeof(native_axes[0]);i++)
        for(int scene=0;scene<=4;scene++)for(int own=0;own<=1;own++)for(int enabled=0;enabled<=1;enabled++){
            int32_t expected=scene==1 && own && enabled?native_axes[i].scaled:native_axes[i].original;
            CHECK(qt_town_speed(native_axes[i].original,enabled,scene,own)==expected);
        }
    /* Independently observed native vtables: ordinary root 7ffaf48,
     * ordinary override 8398570, proxy root 7f78f20. No slot22b8 input. */
    CHECK(qt_actor_profile(0x3bd5a90,0x3bd40d0,0x3c7df40,0x3c762c0,0x3e4d750)==QT_ACTOR_ORDINARY);
    CHECK(qt_actor_profile(0x3bd5a90,0x3bd40d0,0x3c7df40,0x3c762c0,0x4725820)==QT_ACTOR_ORDINARY);
    CHECK(qt_actor_profile(0x3bd5a90,0x3d5bd40,0x3c7df40,0x3c762c0,0x3ce3fb0)==QT_ACTOR_PROXY);
    CHECK(!qt_actor_profile(0x3bd5a90,0x3bd40d0,0x3c7df40,0x3c762c0,0x3ce3fb0));
    CHECK(!qt_actor_profile(0x3bd5a90,0x3d5bd40,0x3c7df40,0x3c762c0,0x3e4d750));
    CHECK(!qt_actor_profile(0,0x3bd40d0,0x3c7df40,0x3c762c0,0x3e4d750));
    CHECK(!qt_actor_profile(0x3bd5a90,0x3bd40d0,0,0x3c762c0,0x3e4d750));
    CHECK(!qt_actor_profile(0x3bd5a90,0x3bd40d0,0x3c7df40,0,0x3e4d750));
    CHECK(!qt_actor_profile(0x3bd5a90,0x3bd40d0,0x3c7df40,0x3c762c0,0x1234567));
    QuickTestState s={0};CHECK(!s.kill_enabled && !s.speed_enabled);
    CHECK(qt_key(&s,1,1) && s.kill_enabled);for(unsigned i=0;i<100;i++)CHECK(!qt_key(&s,1,1) && s.kill_enabled);
    CHECK(!qt_key(&s,1,0));CHECK(qt_key(&s,1,1) && !s.kill_enabled);
    CHECK(qt_key(&s,2,1) && s.speed_enabled);CHECK(!qt_key(&s,2,1));CHECK(!qt_key(&s,2,0));CHECK(qt_key(&s,2,1) && !s.speed_enabled);
    for(int key=1;key<=2;key++){
        QuickTestState bare={0};int *enabled=key==1?&bare.kill_enabled:&bare.speed_enabled;
        CHECK(!qt_single_hotkey(&bare,key,1,1,0) && !*enabled);
        CHECK(!qt_single_hotkey(&bare,key,1,1,1) && !*enabled);
        CHECK(!qt_single_hotkey(&bare,key,1,0,1));
        CHECK(qt_single_hotkey(&bare,key,1,1,1) && *enabled);
        for(unsigned i=0;i<100;i++)CHECK(!qt_single_hotkey(&bare,key,1,1,1) && *enabled);
        /* Modifiers and focus changes do not rearm either held bare key. */
        CHECK(!qt_single_hotkey(&bare,key,0,1,1) && *enabled);
        CHECK(!qt_single_hotkey(&bare,key,1,1,1) && *enabled);
        CHECK(!qt_single_hotkey(&bare,key,1,1,0) && *enabled);
        CHECK(!qt_single_hotkey(&bare,key,1,1,1) && *enabled);
        CHECK(!qt_single_hotkey(&bare,key,1,0,1));
        CHECK(qt_single_hotkey(&bare,key,1,1,1) && !*enabled);
        /* A press blocked by a modifier stays blocked until release. */
        CHECK(!qt_single_hotkey(&bare,key,0,0,1));
        CHECK(!qt_single_hotkey(&bare,key,0,1,1) && !*enabled);
        CHECK(!qt_single_hotkey(&bare,key,1,1,1) && !*enabled);
        CHECK(!qt_single_hotkey(&bare,key,1,0,0));
        CHECK(qt_single_hotkey(&bare,key,1,1,1) && *enabled);
        CHECK(!qt_single_hotkey(&bare,key,1,0,0));
        CHECK(!qt_single_hotkey(&bare,key,1,1,0) && *enabled);
        CHECK(!qt_single_hotkey(&bare,key,1,1,1) && *enabled);
        CHECK(!qt_single_hotkey(&bare,key,1,0,1));
        CHECK(qt_single_hotkey(&bare,key,1,1,1) && !*enabled);
    }
    QuickTestState independent={0};
    CHECK(qt_single_hotkey(&independent,1,1,1,1) && independent.kill_enabled && !independent.speed_enabled);
    CHECK(qt_single_hotkey(&independent,2,1,1,1) && independent.kill_enabled && independent.speed_enabled);
    CHECK(!qt_single_hotkey(&independent,1,1,0,1));
    CHECK(qt_single_hotkey(&independent,1,1,1,1) && !independent.kill_enabled && independent.speed_enabled);
    /* Producer-side physical press edges are bounded to two toggle parities.
     * Only the scene consumer changes the feature states. */
    QuickTestState pending_state={0};unsigned pending=0;
    CHECK(!pending_state.kill_enabled && !pending_state.speed_enabled);
    pending=qt_pending_hotkeys(pending,QT_HOTKEY_SPEED);
    CHECK(pending==QT_HOTKEY_SPEED && !pending_state.speed_enabled);
    CHECK(qt_apply_hotkeys(&pending_state,pending)==QT_HOTKEY_SPEED && pending_state.speed_enabled);
    pending=0;CHECK(!qt_apply_hotkeys(&pending_state,pending) && pending_state.speed_enabled);
    pending=qt_pending_hotkeys(pending,QT_HOTKEY_KILL);
    pending=qt_pending_hotkeys(pending,QT_HOTKEY_SPEED);
    CHECK(pending==QT_HOTKEY_MASK);
    CHECK(qt_apply_hotkeys(&pending_state,pending)==QT_HOTKEY_MASK && pending_state.kill_enabled && !pending_state.speed_enabled);
    pending=qt_pending_hotkeys(0,QT_HOTKEY_KILL);
    pending=qt_pending_hotkeys(pending,QT_HOTKEY_KILL);
    CHECK(!pending && !qt_apply_hotkeys(&pending_state,pending) && pending_state.kill_enabled);
    for(unsigned i=0;i<3;i++)pending=qt_pending_hotkeys(pending,QT_HOTKEY_SPEED);
    CHECK(pending==QT_HOTKEY_SPEED);
    CHECK(qt_apply_hotkeys(&pending_state,pending)==QT_HOTKEY_SPEED && pending_state.kill_enabled && pending_state.speed_enabled);
    /* No overflow or retained unrelated input, including very long bursts. */
    pending=0;
    for(unsigned i=0;i<100000;i++)pending=qt_pending_hotkeys(pending,QT_HOTKEY_MASK|0x80);
    CHECK(!pending && !qt_apply_hotkeys(&pending_state,0x80));
    CHECK(pending_state.kill_enabled && pending_state.speed_enabled);
    CHECK(qt_speed(175,1,1,1)==875);CHECK(qt_speed(175,1,3,1)==525);
    CHECK(qt_speed(175,1,2,1)==175 && qt_speed(175,0,3,1)==175);
    CHECK(qt_speed(175,1,3,0)==175);CHECK(qt_speed(INT32_MAX,1,1,1)==INT32_MAX);
    CHECK(qt_speed(0,1,1,1)==0 && qt_speed(-1,1,1,1)==-1);
    CHECK(qt_speed(429496729,1,1,1)==2147483645);CHECK(qt_speed(429496730,1,1,1)==INT32_MAX);
    CHECK(qt_speed(715827882,1,3,1)==2147483646);CHECK(qt_speed(715827883,1,3,1)==INT32_MAX);
    for(int scene=0;scene<=4;scene++)for(int own=0;own<=1;own++)for(int enabled=0;enabled<=1;enabled++){
        int32_t expected=own && enabled?(scene==1?875:scene==3?525:175):175;
        CHECK(qt_speed(175,enabled,scene,own)==expected);
    }
    /* Literal two-row independent START_MAP fixture, not a production builder. */
    uint8_t frame[81]={0};frame[1]=29;put32(frame+3,sizeof(frame));uint8_t *b=frame+16;
    b[0]=2;b[1]=1;b[7]=2;b[9]=1;b[13]=1;put32(b+3,12345);put32(b+14,76121);b[18]=2;
    put16(b+25,402);put32(b+27,1);b[31]=16;put32(b+42,1);put16(b+46,403);put32(b+48,2);b[52]=17;b[64]=255;
    CHECK(qt_frame(&s,frame,sizeof(frame))==29 && s.count==2 && s.keys[0]==402 && s.keys[1]==403 && !s.ready);
    s.kill_enabled=1;CHECK(!qt_can_kill(&s,3));
    uint8_t ack[17]={1,37,0,17};ack[16]=1;CHECK(qt_frame(&s,ack,sizeof(ack))==37);
    CHECK(qt_can_kill(&s,3) && !qt_can_kill(&s,1));
    uint64_t generation=s.generation;s.handled[0]=1;CHECK(qt_frame(&s,frame,sizeof(frame))==29 && s.generation>generation && !s.handled[0] && !s.ready);
    put16(b+46,402);CHECK(qt_frame(&s,frame,sizeof(frame))==-29 && !s.ready && s.count==0);put16(b+46,403);
    put16(b+25,UINT16_MAX);CHECK(qt_frame(&s,frame,sizeof(frame))==-29);put16(b+25,402);
    for(size_t n=0;n<65;n++)CHECK(!qt_room(&s,b,n) && !s.ready && !s.count);
    for(size_t n=0;n<sizeof(frame);n++)CHECK(qt_frame(&s,frame,n)==0);
    b[18]=255;CHECK(qt_frame(&s,frame,sizeof(frame))==-29);b[18]=2;
    b[64]=0;CHECK(qt_frame(&s,frame,sizeof(frame))==-29);b[64]=255;
    CHECK(qt_frame(&s,frame,sizeof(frame))==29);CHECK(qt_frame(&s,ack,sizeof(ack))==37);s.handled[0]=1;s.handled[1]=1;
    uint8_t town[16]={0,23,0,16};CHECK(qt_frame(&s,town,sizeof(town))==23 && !s.ready && !s.count && s.kill_enabled);
    uint8_t empty[39]={0,29,0,39};empty[23]=2;empty[25]=1;put32(empty+30,76122);empty[38]=255;
    CHECK(qt_frame(&s,empty,sizeof(empty))==29 && s.count==0 && !s.ready);
    /* A busy consumer receives room -> ACK37 -> town -> room in FIFO order. */
    QuickTestEvents events={0};QuickTestEvent event={0};QuickTestState deferred={0};
    CHECK(QT_EVENT_BYTES==5394 && QT_EVENT_CAPACITY==16);
    CHECK(!qt_event_pop(&events,&event));
    uint8_t town_body[24]={0,23,0,24};town_body[16]=0xab;
    CHECK(qt_event_push(&events,frame,sizeof(frame),7,101)==1);
    CHECK(qt_event_push(&events,ack,sizeof(ack),7,101)==1);
    CHECK(qt_event_push(&events,town_body,sizeof(town_body),8,202)==1);
    CHECK(qt_event_push(&events,empty,sizeof(empty),9,303)==1 && events.count==4);
    CHECK(!deferred.ready && !deferred.map);
    CHECK(qt_event_pop(&events,&event) && event.epoch==7 && event.thread==101 && event.length==sizeof(frame));
    CHECK(!memcmp(event.bytes,frame,sizeof(frame)) && qt_frame(&deferred,event.bytes,event.length)==29 && !deferred.ready);
    CHECK(qt_event_pop(&events,&event) && event.epoch==7 && event.thread==101 && event.length==17);
    CHECK(qt_frame(&deferred,event.bytes,event.length)==37 && deferred.ready && deferred.map==76121);
    CHECK(qt_event_pop(&events,&event) && event.epoch==8 && event.thread==202 && event.length==16 && qt_u32(event.bytes+3)==16);
    CHECK(qt_frame(&deferred,event.bytes,event.length)==23 && !deferred.ready && !deferred.map && !deferred.count);
    CHECK(qt_event_pop(&events,&event) && event.epoch==9 && event.thread==303 && event.length==39);
    CHECK(qt_frame(&deferred,event.bytes,event.length)==29 && deferred.map==76122 && !deferred.ready && !deferred.count);
    CHECK(!qt_event_pop(&events,&event));
    /* Capacity rejection preserves every existing event; exercise wraparound. */
    for(unsigned i=0;i<QT_EVENT_CAPACITY;i++)CHECK(qt_event_push(&events,ack,sizeof(ack),100+i,200+i)==1);
    CHECK(qt_event_push(&events,ack,sizeof(ack),999,999)==-1 && events.count==QT_EVENT_CAPACITY);
    for(unsigned i=0;i<8;i++)CHECK(qt_event_pop(&events,&event) && event.epoch==100+i && event.thread==200+i);
    for(unsigned i=16;i<24;i++)CHECK(qt_event_push(&events,ack,sizeof(ack),100+i,200+i)==1);
    for(unsigned i=8;i<24;i++)CHECK(qt_event_pop(&events,&event) && event.epoch==100+i && event.thread==200+i && event.length==17);
    CHECK(!events.count && !qt_event_pop(&events,&event));
    /* Unrelated traffic does not consume capacity; malformed relevant traffic fails. */
    uint8_t unrelated[17]={0,37,0,17};unrelated[16]=1;
    CHECK(qt_event_push(&events,unrelated,sizeof(unrelated),1,1)==0 && !events.count);
    unrelated[1]=25;CHECK(qt_event_push(&events,unrelated,sizeof(unrelated),1,1)==0 && !events.count);
    CHECK(qt_event_push(&events,NULL,0,1,1)==0 && !events.count);
    CHECK(qt_event_push(&events,frame,3,1,1)==-1 && !events.count);
    CHECK(qt_event_push(&events,frame,15,1,1)==-1 && !events.count);
    uint8_t damaged[81];memcpy(damaged,frame,sizeof(damaged));put32(damaged+3,80);
    CHECK(qt_event_push(&events,damaged,sizeof(damaged),1,1)==-1 && !events.count);
    memcpy(damaged,frame,sizeof(damaged));damaged[80]=0;
    CHECK(qt_event_push(&events,damaged,sizeof(damaged),1,1)==-1 && !events.count);
    ack[16]=0;CHECK(qt_event_push(&events,ack,sizeof(ack),1,1)==-1 && !events.count);ack[16]=1;
    put32(ack+3,16);CHECK(qt_event_push(&events,ack,16,1,1)==-1 && !events.count);put32(ack+3,17);
    uint8_t short_room[38]={0,29,0,38};CHECK(qt_event_push(&events,short_room,sizeof(short_room),1,1)==-1 && !events.count);
    uint8_t oversized[QT_EVENT_BYTES+1]={0,29};put32(oversized+3,sizeof(oversized));
    CHECK(qt_event_push(&events,oversized,sizeof(oversized),1,1)==-1 && !events.count);
    /* Largest legal room is retained byte-for-byte without overwriting metadata. */
    uint8_t largest[QT_EVENT_BYTES]={0,29};put32(largest+3,sizeof(largest));
    uint8_t *lb=largest+16;lb[7]=2;lb[9]=1;lb[13]=1;put32(lb+14,76123);lb[18]=255;
    for(unsigned i=0;i<QT_MAX_ACTORS;i++)put16(lb+19+21*i+6,(uint16_t)(402+i));
    largest[sizeof(largest)-1]=255;
    CHECK(qt_event_push(&events,largest,sizeof(largest),UINT32_MAX,UINT32_MAX)==1);
    CHECK(qt_event_pop(&events,&event) && event.length==QT_EVENT_BYTES && event.epoch==UINT32_MAX && event.thread==UINT32_MAX);
    CHECK(!memcmp(event.bytes,largest,sizeof(largest)) && !events.count);
    for(unsigned i=0;i<4;i++){
        static const uint16_t clear_ops[]={23,24,27,28};put16(town_body+1,clear_ops[i]);
        CHECK(qt_event_push(&events,town_body,sizeof(town_body),i,1)==1);
        CHECK(qt_event_pop(&events,&event) && event.length==16 && qt_u16(event.bytes+1)==clear_ops[i] && qt_u32(event.bytes+3)==16);
    }
    puts("PASS bounded room events: FIFO/metadata, deferred ACK37, town ordering, full/wrapped queue, strict rejection and maximum room");
    puts("PASS QuickTest default/off, hotkey edge, town x5/dungeon x3, signed/zero/diagonal axes, scene/ownership speed, saturation, strict rooms, ready and stale-room isolation");
    puts("PASS bounded pending hotkeys: scene-only application, independent targets, double/triple taps, long bursts and unrelated-bit rejection");
    printf("Assertions %u\n",assertions);return 0;
}
