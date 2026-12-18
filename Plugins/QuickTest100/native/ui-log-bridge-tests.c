#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdio.h>
#include <stdlib.h>
#include "ui-log-bridge.h"
static unsigned assertions;
#define CHECK(x) do{assertions++;if(!(x)){fprintf(stderr,"FAIL line %d: %s\n",__LINE__,#x);exit(1);}}while(0)
typedef struct {
    QuickTestUiBridge bridge;
    unsigned ready_calls,append_calls,failures;
    DWORD error;
    int ready,fault_ready,fault_append,reentrant;
    uint16_t received[8][QT_UI_TEXT_UNITS];
    int kill_enabled,speed_enabled;
} Fixture;
static void *ready(void *context){
    Fixture *f=context;f->ready_calls++;
    if(f->fault_ready)RaiseException(0xE1234501,0,0,NULL);
    return f->ready?f:NULL;
}
static void append(void *context,void *target,const uint16_t *text){
    Fixture *f=context;CHECK(target==f);
    if(f->fault_append)RaiseException(0xE1234502,0,0,NULL);
    CHECK(f->append_calls<8);
    memcpy(f->received[f->append_calls++],text,QT_UI_TEXT_UNITS*sizeof(uint16_t));
    if(f->reentrant){f->reentrant=0;qt_ui_bridge_push(&f->bridge,"recursive");}
}
static void failure(void *context,DWORD error){Fixture *f=context;f->failures++;f->error=error;}
static unsigned drain(Fixture *f,ULONGLONG now){return qt_ui_bridge_drain(&f->bridge,now,ready,append,failure,f);}
static DWORD WINAPI foreign_drain(void *context){return drain(context,1000);}
int main(void){
    Fixture f={0};
    CHECK(drain(&f,0)==0);CHECK(f.ready_calls==0);
    qt_ui_bridge_push(&f.bridge,"first");
    CHECK(drain(&f,10)==0);CHECK(f.bridge.queue.count==1);CHECK(f.bridge.thread==0);
    f.ready=1;
    for(unsigned i=0;i<5;i++)qt_ui_bridge_push(&f.bridge,"next");
    CHECK(drain(&f,20)==4);CHECK(f.bridge.queue.count==2);
    CHECK(f.received[0][7]=='f');CHECK(f.received[1][7]=='n');
    CHECK(drain(&f,269)==0);CHECK(f.append_calls==4);
    HANDLE thread=CreateThread(NULL,0,foreign_drain,&f,0,NULL);CHECK(thread!=NULL);
    CHECK(WaitForSingleObject(thread,5000)==WAIT_OBJECT_0);
    DWORD result=1;CHECK(GetExitCodeThread(thread,&result));CloseHandle(thread);
    CHECK(result==0);CHECK(f.bridge.queue.count==2);
    CHECK(drain(&f,270)==2);CHECK(f.append_calls==6);
    CHECK(f.bridge.queue.count==0);CHECK(f.failures==0);
    Fixture nested={0};nested.ready=1;nested.reentrant=1;
    qt_ui_bridge_push(&nested.bridge,"outer");
    CHECK(drain(&nested,0)==2);CHECK(nested.received[1][7]=='r');
    CHECK(nested.bridge.queue.count==0);
    Fixture reading={0};reading.ready=1;reading.fault_ready=1;
    reading.kill_enabled=reading.speed_enabled=1;
    qt_ui_bridge_push(&reading.bridge,"pending");
    CHECK(drain(&reading,0)==0);CHECK(reading.bridge.disabled==1);
    CHECK(reading.error==0xE1234501);CHECK(reading.failures==1);
    CHECK(reading.append_calls==0);CHECK(reading.bridge.queue.count==0);
    CHECK(reading.kill_enabled==1&&reading.speed_enabled==1);
    qt_ui_bridge_push(&reading.bridge,"ignored");
    CHECK(drain(&reading,1000)==0);CHECK(reading.failures==1);CHECK(reading.bridge.queue.count==0);
    Fixture writing={0};writing.ready=1;writing.fault_append=1;
    writing.kill_enabled=writing.speed_enabled=1;
    qt_ui_bridge_push(&writing.bridge,"one");qt_ui_bridge_push(&writing.bridge,"two");
    CHECK(drain(&writing,0)==0);CHECK(writing.bridge.disabled==1);
    CHECK(writing.error==0xE1234502);CHECK(writing.failures==1);
    CHECK(writing.bridge.queue.count==0);CHECK(writing.kill_enabled==1&&writing.speed_enabled==1);
    CHECK(drain(&writing,1000)==0);CHECK(writing.failures==1);
    printf("PASS UI bridge: %u assertions; deferred ready, ordered bounded batches, rate/thread ownership, lock-free native callbacks and isolated SEH failures; no game process\n",assertions);
    return 0;
}
