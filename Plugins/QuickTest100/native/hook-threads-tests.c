#define WIN32_LEAN_AND_MEAN
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include "hook-threads.h"

static unsigned assertions;
#define CHECK(condition) do{assertions++;if(!(condition)){fprintf(stderr,"FAIL line %d: %s\n",__LINE__,#condition);exit(1);}}while(0)

enum { FIXTURE_THREADS=4, WAIT_SCRIPT=4 };
static const DWORD process_id=1234;
typedef struct {
    DWORD id,owner,open_error,owner_error,wait_error,suspend_error,context_error,resume_error;
    DWORD waits[WAIT_SCRIPT];unsigned wait_count,wait_index;
    uintptr_t rip;DWORD suspend_count,initial_suspend_count;
    unsigned open_calls,owner_calls,wait_calls,suspend_calls,context_calls,resume_calls,close_calls;
    int opened,closed,terminated,our_pause;
} FakeThread;
static FakeThread fake[FIXTURE_THREADS];
static DWORD last_error;

static void reset_fixture(void){
    memset(fake,0,sizeof(fake));last_error=0;
    for(unsigned i=0;i<FIXTURE_THREADS;i++){
        fake[i].id=101+i;fake[i].owner=process_id;fake[i].rip=0x3000;
        fake[i].wait_error=701+i;
    }
}
static unsigned owned_pauses(void){
    unsigned count=0;for(unsigned i=0;i<FIXTURE_THREADS;i++)count+=(unsigned)fake[i].our_pause;return count;
}
static FakeThread *thread_by_id(DWORD id){
    for(unsigned i=0;i<FIXTURE_THREADS;i++)if(fake[i].id==id)return &fake[i];
    CHECK(0);return NULL;
}
static FakeThread *thread_by_handle(HANDLE handle){
    for(unsigned i=0;i<FIXTURE_THREADS;i++)if(handle==(HANDLE)&fake[i]){
        CHECK(fake[i].opened && !fake[i].closed);return &fake[i];
    }
    CHECK(0);return NULL;
}
static HANDLE fake_open(DWORD id){
    /* Opening and owner queries must finish before the first suspension. */
    CHECK(!owned_pauses());FakeThread *thread=thread_by_id(id);thread->open_calls++;
    if(thread->open_error){last_error=thread->open_error;return NULL;}
    CHECK(!thread->opened || thread->closed);thread->opened=1;thread->closed=0;
    last_error=901;return (HANDLE)thread;
}
static DWORD fake_owner(HANDLE handle){
    CHECK(!owned_pauses());FakeThread *thread=thread_by_handle(handle);thread->owner_calls++;
    last_error=thread->owner?902:thread->owner_error;return thread->owner;
}
static DWORD fake_wait(HANDLE handle){
    FakeThread *thread=thread_by_handle(handle);thread->wait_calls++;
    DWORD result=thread->terminated?WAIT_OBJECT_0:WAIT_TIMEOUT;
    if(thread->wait_index<thread->wait_count)result=thread->waits[thread->wait_index++];
    if(result==WAIT_OBJECT_0){thread->terminated=1;thread->our_pause=0;}
    /* Successful waits may overwrite last error too. Failure diagnostics must
     * preserve the earlier SuspendThread/GetThreadContext/ResumeThread error. */
    last_error=result==WAIT_FAILED?thread->wait_error:903;return result;
}
static DWORD fake_suspend(HANDLE handle){
    FakeThread *thread=thread_by_handle(handle);thread->suspend_calls++;
    CHECK(!thread->terminated && !thread->our_pause);
    if(thread->suspend_error){last_error=thread->suspend_error;return (DWORD)-1;}
    DWORD previous=thread->suspend_count++;thread->our_pause=1;last_error=904;return previous;
}
static BOOL fake_context(HANDLE handle,CONTEXT *context){
    FakeThread *thread=thread_by_handle(handle);thread->context_calls++;
    CHECK(thread->our_pause && context->ContextFlags==CONTEXT_CONTROL);
    if(thread->context_error){last_error=thread->context_error;return FALSE;}
    context->Rip=thread->rip;last_error=905;return TRUE;
}
static DWORD fake_resume(HANDLE handle){
    FakeThread *thread=thread_by_handle(handle);thread->resume_calls++;
    if(thread->resume_error || thread->terminated){
        last_error=thread->resume_error?thread->resume_error:ERROR_INVALID_HANDLE;return (DWORD)-1;
    }
    CHECK(thread->our_pause && thread->suspend_count);
    DWORD previous=thread->suspend_count--;thread->our_pause=0;last_error=906;return previous;
}
static void fake_close(HANDLE handle){
    FakeThread *thread=thread_by_handle(handle);thread->close_calls++;thread->closed=1;last_error=907;
}
static DWORD fake_error(void){return last_error;}
static const QtThreadApi api={fake_open,fake_owner,fake_wait,fake_suspend,fake_context,fake_resume,fake_close,fake_error};
static const QtPatchRange ranges[]={{0x1000,6},{0x2000,5}};

static int pause_ids(const DWORD *ids,size_t count,QtPausedThread *paused,QtThreadFailure *failure){
    return qt_pause_threads(ids,count,process_id,paused,ranges,sizeof(ranges)/sizeof(ranges[0]),&api,failure);
}
static int pause_first(size_t count,QtPausedThread *paused,QtThreadFailure *failure){
    DWORD ids[FIXTURE_THREADS];CHECK(count<=FIXTURE_THREADS);
    for(size_t i=0;i<count;i++)ids[i]=fake[i].id;return pause_ids(ids,count,paused,failure);
}
static void check_released(const QtPausedThread *paused,size_t count){
    for(size_t i=0;i<count;i++)CHECK(!paused[i].handle && !paused[i].paused);
    for(unsigned i=0;i<FIXTURE_THREADS;i++)if(fake[i].opened)CHECK(fake[i].closed && fake[i].close_calls==fake[i].open_calls);
}
static void check_failure(const QtThreadFailure *failure,const char *stage,DWORD id,DWORD error){
    CHECK(!strcmp(failure->stage,stage));CHECK(failure->id==id);CHECK(failure->error==error);
}

static void test_success_and_existing_pause(void){
    reset_fixture();QtPausedThread paused[3]={0};QtThreadFailure failure={0};
    fake[0].suspend_count=fake[0].initial_suspend_count=2;
    CHECK(pause_first(3,paused,&failure)==1);check_failure(&failure,"none",0,0);
    CHECK(!failure.rip && !failure.site);
    for(unsigned i=0;i<3;i++){
        CHECK(paused[i].handle==(HANDLE)&fake[i] && paused[i].id==fake[i].id && paused[i].paused);
        CHECK(fake[i].open_calls==1 && fake[i].owner_calls==1 && fake[i].suspend_calls==1 && fake[i].context_calls==1);
        CHECK(fake[i].suspend_count==fake[i].initial_suspend_count+1);
    }
    CHECK(qt_release_threads(paused,3,&api,&failure));check_released(paused,3);
    for(unsigned i=0;i<3;i++)CHECK(fake[i].resume_calls==1 && fake[i].suspend_count==fake[i].initial_suspend_count);
    CHECK(!owned_pauses());CHECK(qt_release_threads(paused,3,&api,&failure));
    for(unsigned i=0;i<3;i++)CHECK(fake[i].resume_calls==1 && fake[i].close_calls==1);
    memset(&failure,0xff,sizeof(failure));
    CHECK(qt_pause_threads(NULL,0,process_id,NULL,NULL,0,&api,&failure)==1);
    check_failure(&failure,"none",0,0);CHECK(!failure.rip && !failure.site);
}

static void test_confirmed_termination(void){
    for(unsigned stage=0;stage<3;stage++){
        reset_fixture();QtPausedThread paused[2]={0};QtThreadFailure failure={0};
        fake[0].wait_count=stage?2:1;fake[0].waits[0]=stage?WAIT_TIMEOUT:WAIT_OBJECT_0;
        fake[0].waits[1]=WAIT_OBJECT_0;
        if(stage==1)fake[0].suspend_error=ERROR_INVALID_HANDLE;
        if(stage==2)fake[0].context_error=ERROR_GEN_FAILURE;
        CHECK(pause_first(2,paused,&failure)==1);check_failure(&failure,"none",0,0);
        CHECK(fake[0].terminated && fake[0].suspend_calls==(stage?1u:0u));
        CHECK(fake[0].context_calls==(stage==2?1u:0u));
        CHECK(fake[1].our_pause && fake[1].suspend_calls==1 && fake[1].context_calls==1);
        CHECK(qt_release_threads(paused,2,&api,&failure));check_released(paused,2);
        CHECK(fake[0].resume_calls==(stage==2?1u:0u));CHECK(fake[1].resume_calls==1 && !owned_pauses());
    }
}

static void test_live_thread_failures(void){
    const char *stages[]={"GetProcessIdOfThread","WaitForSingleObject","SuspendThread","GetThreadContext"};
    const DWORD errors[]={711,712,713,714};
    for(unsigned stage=0;stage<4;stage++){
        reset_fixture();QtPausedThread paused[3]={0};QtThreadFailure failure={0};
        fake[0].suspend_count=fake[0].initial_suspend_count=2;
        if(stage==0){fake[1].owner=0;fake[1].owner_error=errors[stage];}
        if(stage==1){fake[1].wait_count=1;fake[1].waits[0]=WAIT_FAILED;fake[1].wait_error=errors[stage];}
        if(stage==2)fake[1].suspend_error=errors[stage];
        if(stage==3)fake[1].context_error=errors[stage];
        CHECK(pause_first(3,paused,&failure)==0);check_failure(&failure,stages[stage],fake[1].id,errors[stage]);
        check_released(paused,3);CHECK(!owned_pauses() && !failure.rip && !failure.site);
        CHECK(fake[0].resume_calls==(stage?1u:0u));
        CHECK(fake[0].suspend_count==fake[0].initial_suspend_count);
        CHECK(fake[1].resume_calls==(stage==3?1u:0u));
        CHECK(!fake[2].suspend_calls && !fake[2].resume_calls);
    }
}

static void test_open_failure_and_stale_outputs(void){
    const DWORD errors[]={ERROR_INVALID_PARAMETER,ERROR_ACCESS_DENIED};
    for(unsigned error_index=0;error_index<2;error_index++)for(unsigned failed_index=0;failed_index<3;failed_index++){
        reset_fixture();QtPausedThread paused[3];QtThreadFailure failure={0};
        /* Refusal during the open phase must never release stale output from a
         * prior attempt, including slots that this attempt has not reached. */
        for(unsigned i=0;i<3;i++){paused[i].handle=(HANDLE)(uintptr_t)1;paused[i].id=999;paused[i].paused=1;}
        fake[failed_index].open_error=errors[error_index];
        CHECK(pause_first(3,paused,&failure)==0);
        check_failure(&failure,"OpenThread",fake[failed_index].id,errors[error_index]);
        check_released(paused,3);CHECK(!owned_pauses());
        for(unsigned i=0;i<3;i++){
            CHECK(!fake[i].suspend_calls && !fake[i].resume_calls);
            CHECK(fake[i].open_calls==(i<=failed_index?1u:0u));
        }
    }
    /* OpenThread's vanished ID rejects this snapshot once. Only the caller's
     * next, refreshed ID list can remove that entry and try again. */
    reset_fixture();QtPausedThread paused[3]={0};QtThreadFailure failure={0};
    fake[1].open_error=ERROR_INVALID_PARAMETER;
    CHECK(pause_first(3,paused,&failure)==0);CHECK(fake[1].open_calls==1 && !fake[2].open_calls);
    const DWORD refreshed[]={101,103};
    CHECK(pause_ids(refreshed,2,paused,&failure)==1);
    CHECK(fake[1].open_calls==1 && !fake[1].suspend_calls);
    CHECK(qt_release_threads(paused,2,&api,&failure));check_released(paused,2);CHECK(!owned_pauses());
}

static void test_recycled_foreign_owner(void){
    reset_fixture();QtPausedThread paused[3]={0};QtThreadFailure failure={0};fake[1].owner=process_id+1;
    CHECK(pause_first(3,paused,&failure)==1);check_failure(&failure,"none",0,0);
    CHECK(!paused[1].handle && !paused[1].paused && fake[1].close_calls==1);
    CHECK(!fake[1].wait_calls && !fake[1].suspend_calls && !fake[1].context_calls && !fake[1].resume_calls);
    CHECK(fake[0].our_pause && fake[2].our_pause);
    CHECK(qt_release_threads(paused,3,&api,&failure));check_released(paused,3);CHECK(!owned_pauses());
}

static void test_patch_range_boundaries(void){
    for(unsigned range=0;range<2;range++)for(unsigned position=0;position<4;position++){
        reset_fixture();QtPausedThread paused[3]={0};QtThreadFailure failure={0};
        const uintptr_t rips[]={ranges[range].begin-1,ranges[range].begin,
            ranges[range].begin+ranges[range].size-1,ranges[range].begin+ranges[range].size};
        int busy=position==1 || position==2;fake[1].rip=rips[position];
        CHECK(pause_first(3,paused,&failure)==(busy?0:1));
        if(busy){
            check_failure(&failure,"PatchRangeBusy",fake[1].id,0);
            CHECK(failure.rip==fake[1].rip && failure.site==ranges[range].begin);
            CHECK(fake[0].resume_calls==1 && fake[1].resume_calls==1 && !fake[2].suspend_calls);
        }else{
            check_failure(&failure,"none",0,0);CHECK(!failure.rip && !failure.site);
            CHECK(qt_release_threads(paused,3,&api,&failure));
        }
        check_released(paused,3);CHECK(!owned_pauses());
    }
    /* Retry is external to the helper and starts only after complete rollback. */
    reset_fixture();QtPausedThread paused[2]={0};QtThreadFailure failure={0};fake[1].rip=ranges[0].begin;
    CHECK(pause_first(2,paused,&failure)==0);CHECK(!owned_pauses());
    fake[1].rip=ranges[0].begin+ranges[0].size;
    CHECK(pause_first(2,paused,&failure)==1);CHECK(qt_release_threads(paused,2,&api,&failure));
    check_released(paused,2);
    for(unsigned i=0;i<2;i++)CHECK(fake[i].open_calls==2 && fake[i].suspend_calls==2 && fake[i].resume_calls==2 && !fake[i].our_pause);
}

static void test_release_failure_continues_cleanup(void){
    reset_fixture();QtPausedThread paused[3]={0};QtThreadFailure failure={0};
    CHECK(pause_first(3,paused,&failure)==1);fake[0].resume_error=811;fake[1].resume_error=812;
    CHECK(!qt_release_threads(paused,3,&api,&failure));check_failure(&failure,"ResumeThread",fake[0].id,811);
    check_released(paused,3);
    for(unsigned i=0;i<3;i++)CHECK(fake[i].resume_calls==1 && fake[i].close_calls==1);
    CHECK(fake[2].suspend_count==0 && !fake[2].our_pause);
    CHECK(fake[0].our_pause && fake[1].our_pause); /* must be surfaced as incomplete, not retried */

    reset_fixture();memset(paused,0,sizeof(paused));fake[1].context_error=714;fake[0].resume_error=811;
    CHECK(pause_first(3,paused,&failure)==-1);check_failure(&failure,"ResumeThread",fake[0].id,811);
    check_released(paused,3);CHECK(fake[0].resume_calls==1 && fake[1].resume_calls==1 && !fake[2].resume_calls);
    CHECK(!fake[1].our_pause && fake[0].our_pause);

    /* A failed resume is harmless only after the same handle proves exit. */
    reset_fixture();memset(paused,0,sizeof(paused));fake[1].context_error=714;fake[0].resume_error=811;
    fake[0].wait_count=2;fake[0].waits[0]=WAIT_TIMEOUT;fake[0].waits[1]=WAIT_OBJECT_0;
    CHECK(pause_first(3,paused,&failure)==0);check_failure(&failure,"GetThreadContext",fake[1].id,714);
    check_released(paused,3);CHECK(fake[0].terminated && !owned_pauses());
    CHECK(fake[0].resume_calls==1 && fake[1].resume_calls==1 && !fake[2].resume_calls);
}

int main(void){
    test_success_and_existing_pause();test_confirmed_termination();test_live_thread_failures();
    test_open_failure_and_stale_outputs();test_recycled_foreign_owner();test_patch_range_boundaries();
    test_release_failure_continues_cleanup();
    printf("PASS: %u hook thread assertions; fake Win32 only, no client attach\n",assertions);return 0;
}
