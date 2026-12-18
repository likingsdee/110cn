#ifndef QUICKTEST_UI_LOG_BRIDGE_H
#define QUICKTEST_UI_LOG_BRIDGE_H
#include <windows.h>
#include "ui-log.h"

enum { QT_UI_BATCH=4, QT_UI_INTERVAL_MS=250 };
typedef void *(*QuickTestUiReady)(void *);
typedef void (*QuickTestUiAppend)(void *,void *,const uint16_t *);
typedef void (*QuickTestUiFailure)(void *,DWORD);
typedef struct {
    QuickTestUiLogs queue;
    SRWLOCK lock;
    volatile LONG disabled;
    DWORD thread;
    ULONGLONG next_tick;
} QuickTestUiBridge;

static inline void qt_ui_bridge_push(QuickTestUiBridge *bridge,const char *text){
    if(InterlockedCompareExchange(&bridge->disabled,0,0))return;
    AcquireSRWLockExclusive(&bridge->lock);
    if(!bridge->disabled)qt_ui_log_push(&bridge->queue,text);
    ReleaseSRWLockExclusive(&bridge->lock);
}
/* Keep native access and SEH in a separate frame from queue state. Never hold
 * our lock across a game callback: it may synchronously produce another log. */
static __declspec(noinline) DWORD qt_ui_guard_ready(QuickTestUiReady ready,void *context,void **target){
    __try{*target=ready(context);return 0;}
    __except(EXCEPTION_EXECUTE_HANDLER){*target=NULL;return GetExceptionCode();}
}
static __declspec(noinline) DWORD qt_ui_guard_append(QuickTestUiAppend append,void *context,void *target,const uint16_t *text){
    __try{append(context,target,text);return 0;}
    __except(EXCEPTION_EXECUTE_HANDLER){return GetExceptionCode();}
}
static inline void qt_ui_bridge_disable(QuickTestUiBridge *bridge,DWORD error,QuickTestUiFailure failure,void *context){
    if(InterlockedExchange(&bridge->disabled,1))return;
    AcquireSRWLockExclusive(&bridge->lock);
    qt_ui_log_clear(&bridge->queue);
    ReleaseSRWLockExclusive(&bridge->lock);
    if(failure)failure(context,error);
}
/* Called only from an admitted native scene Update. The first ready Update
 * owns subsequent drains; producer threads only copy into the bounded queue. */
static __declspec(noinline) unsigned qt_ui_bridge_drain(QuickTestUiBridge *bridge,ULONGLONG now,
    QuickTestUiReady ready,QuickTestUiAppend append,QuickTestUiFailure failure,void *context){
    DWORD thread=GetCurrentThreadId();
    if(InterlockedCompareExchange(&bridge->disabled,0,0) ||
       (bridge->thread && bridge->thread!=thread) || now<bridge->next_tick)return 0;
    AcquireSRWLockShared(&bridge->lock);
    int pending=bridge->queue.count!=0;
    ReleaseSRWLockShared(&bridge->lock);
    if(!pending)return 0;
    void *target=NULL;
    DWORD error=qt_ui_guard_ready(ready,context,&target);
    if(error){qt_ui_bridge_disable(bridge,error,failure,context);return 0;}
    if(!target)return 0;
    bridge->thread=thread;
    bridge->next_tick=now>UINT64_MAX-QT_UI_INTERVAL_MS?UINT64_MAX:now+QT_UI_INTERVAL_MS;
    unsigned sent=0;
    for(unsigned i=0;i<QT_UI_BATCH;i++){
        uint16_t text[QT_UI_TEXT_UNITS];
        AcquireSRWLockExclusive(&bridge->lock);
        int popped=qt_ui_log_pop(&bridge->queue,text);
        ReleaseSRWLockExclusive(&bridge->lock);
        if(!popped)break;
        error=qt_ui_guard_append(append,context,target,text);
        if(error){qt_ui_bridge_disable(bridge,error,failure,context);break;}
        sent++;
    }
    return sent;
}
#endif
