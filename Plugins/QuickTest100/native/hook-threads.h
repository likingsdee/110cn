#ifndef QT_HOOK_THREADS_H
#define QT_HOOK_THREADS_H
#include <windows.h>
#include <stdint.h>
#include <stddef.h>

typedef struct {uintptr_t begin;size_t size;} QtPatchRange;
typedef struct {HANDLE handle;DWORD id;int paused;} QtPausedThread;
typedef struct {const char *stage;DWORD id,error;uintptr_t rip,site;} QtThreadFailure;
typedef struct {
    HANDLE (*open)(DWORD);
    DWORD (*owner)(HANDLE);
    DWORD (*wait)(HANDLE);
    DWORD (*suspend)(HANDLE);
    BOOL (*context)(HANDLE,CONTEXT *);
    DWORD (*resume)(HANDLE);
    void (*close)(HANDLE);
    DWORD (*error)(void);
} QtThreadApi;

/* Allocate and open every handle before suspending anything: OpenThread and
 * allocation must not run while a paused thread may own a user-mode lock. */
static int qt_release_threads(QtPausedThread *threads,size_t count,const QtThreadApi *api,QtThreadFailure *failure){
    int complete=1;
    for(size_t i=0;i<count;i++)if(threads[i].handle && threads[i].paused){
        if(api->resume(threads[i].handle)==(DWORD)-1){
            DWORD error=api->error();
            if(api->wait(threads[i].handle)!=WAIT_OBJECT_0){
                if(complete){failure->stage="ResumeThread";failure->id=threads[i].id;failure->error=error;}
                complete=0;
            }
        }
        threads[i].paused=0;
    }
    for(size_t i=0;i<count;i++)if(threads[i].handle){api->close(threads[i].handle);threads[i].handle=NULL;}
    return complete;
}
static int qt_pause_threads(const DWORD *ids,size_t count,DWORD process,QtPausedThread *threads,
    const QtPatchRange *ranges,size_t range_count,const QtThreadApi *api,QtThreadFailure *failure){
    failure->stage="none";failure->id=0;failure->error=0;failure->rip=0;failure->site=0;
    for(size_t i=0;i<count;i++){threads[i].handle=NULL;threads[i].id=ids[i];threads[i].paused=0;}
    for(size_t i=0;i<count;i++){
        threads[i].handle=api->open(ids[i]);
        if(!threads[i].handle){failure->stage="OpenThread";failure->id=ids[i];failure->error=api->error();goto refused;}
        DWORD owner=api->owner(threads[i].handle);
        if(owner!=process){
            if(owner==0){failure->stage="GetProcessIdOfThread";failure->id=ids[i];failure->error=api->error();goto refused;}
            /* A recycled snapshot ID is never permission to pause another process. */
            api->close(threads[i].handle);threads[i].handle=NULL;
        }
    }
    for(size_t i=0;i<count;i++)if(threads[i].handle){
        DWORD alive=api->wait(threads[i].handle);
        if(alive==WAIT_OBJECT_0)continue;
        if(alive!=WAIT_TIMEOUT){failure->stage="WaitForSingleObject";failure->id=ids[i];failure->error=api->error();goto refused;}
        if(api->suspend(threads[i].handle)==(DWORD)-1){
            DWORD error=api->error();
            if(api->wait(threads[i].handle)==WAIT_OBJECT_0)continue;
            failure->stage="SuspendThread";failure->id=ids[i];failure->error=error;goto refused;
        }
        threads[i].paused=1;
        CONTEXT context={0};context.ContextFlags=CONTEXT_CONTROL;
        if(!api->context(threads[i].handle,&context)){
            DWORD error=api->error();
            if(api->wait(threads[i].handle)==WAIT_OBJECT_0)continue;
            failure->stage="GetThreadContext";failure->id=ids[i];failure->error=error;goto refused;
        }
        for(size_t n=0;n<range_count;n++)if(context.Rip>=ranges[n].begin && context.Rip-ranges[n].begin<ranges[n].size){
            failure->stage="PatchRangeBusy";failure->id=ids[i];failure->rip=context.Rip;failure->site=ranges[n].begin;goto refused;
        }
    }
    return 1;
refused:
    return qt_release_threads(threads,count,api,failure)?0:-1;
}
#endif
