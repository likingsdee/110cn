#ifndef QT110_THREADS_H
#define QT110_THREADS_H
#include <windows.h>
#include <stdint.h>
#include <stddef.h>

typedef struct { uintptr_t begin; size_t size; } Qt110PatchRange;
typedef struct { HANDLE handle; DWORD id; int paused; } Qt110PausedThread;
typedef struct { const char *stage; DWORD id, error; uintptr_t rip, site; } Qt110ThreadFailure;
typedef struct {
    HANDLE (*open)(DWORD);
    DWORD (*owner)(HANDLE);
    DWORD (*wait)(HANDLE);
    DWORD (*suspend)(HANDLE);
    BOOL (*context)(HANDLE, CONTEXT *);
    DWORD (*resume)(HANDLE);
    void (*close)(HANDLE);
    DWORD (*error)(void);
} Qt110ThreadApi;

static inline int qt110_release_threads(Qt110PausedThread *threads, size_t count, const Qt110ThreadApi *api, Qt110ThreadFailure *failure) {
    int complete = 1;
    for (size_t i = 0; i < count; i++) if (threads[i].handle && threads[i].paused) {
        if (api->resume(threads[i].handle) == (DWORD)-1) {
            DWORD error = api->error();
            if (api->wait(threads[i].handle) != WAIT_OBJECT_0) {
                if (complete) {
                    failure->stage = "ResumeThread";
                    failure->id = threads[i].id;
                    failure->error = error;
                }
                complete = 0;
            }
        }
        threads[i].paused = 0;
    }
    for (size_t i = 0; i < count; i++) if (threads[i].handle) {
        api->close(threads[i].handle);
        threads[i].handle = NULL;
    }
    return complete;
}

static inline int qt110_pause_threads(const DWORD *ids, size_t count, DWORD process, Qt110PausedThread *threads,
    const Qt110PatchRange *ranges, size_t range_count, const Qt110ThreadApi *api, Qt110ThreadFailure *failure) {
    failure->stage = "none"; failure->id = 0; failure->error = 0; failure->rip = 0; failure->site = 0;
    for (size_t i = 0; i < count; i++) { threads[i].handle = NULL; threads[i].id = ids[i]; threads[i].paused = 0; }
    for (size_t i = 0; i < count; i++) {
        threads[i].handle = api->open(ids[i]);
        if (!threads[i].handle) {
            DWORD err = api->error();
            if (err == ERROR_INVALID_PARAMETER) continue; /* Thread exited between snapshot and OpenThread. */
            failure->stage = "OpenThread"; failure->id = ids[i]; failure->error = err; goto refused;
        }
        DWORD owner = api->owner(threads[i].handle);
        if (owner != process) {
            if (owner == 0) { failure->stage = "GetProcessIdOfThread"; failure->id = ids[i]; failure->error = api->error(); goto refused; }
            api->close(threads[i].handle); threads[i].handle = NULL;
        }
    }
    for (size_t i = 0; i < count; i++) if (threads[i].handle) {
        DWORD alive = api->wait(threads[i].handle);
        if (alive == WAIT_OBJECT_0) continue;
        if (alive != WAIT_TIMEOUT) { failure->stage = "WaitForSingleObject"; failure->id = ids[i]; failure->error = api->error(); goto refused; }
        if (api->suspend(threads[i].handle) == (DWORD)-1) {
            DWORD error = api->error();
            if (api->wait(threads[i].handle) == WAIT_OBJECT_0) continue;
            failure->stage = "SuspendThread"; failure->id = ids[i]; failure->error = error; goto refused;
        }
        threads[i].paused = 1;
        CONTEXT context;
        memset(&context, 0, sizeof(context));
        context.ContextFlags = CONTEXT_CONTROL;
        if (!api->context(threads[i].handle, &context)) {
            DWORD error = api->error();
            if (api->wait(threads[i].handle) == WAIT_OBJECT_0) continue;
            failure->stage = "GetThreadContext"; failure->id = ids[i]; failure->error = error; goto refused;
        }
        for (size_t n = 0; n < range_count; n++) {
            if (context.Rip >= ranges[n].begin && context.Rip - ranges[n].begin < ranges[n].size) {
                failure->stage = "PatchRangeBusy"; failure->id = ids[i]; failure->rip = context.Rip; failure->site = ranges[n].begin; goto refused;
            }
        }
    }
    return 1;
refused:
    return qt110_release_threads(threads, count, api, failure) ? 0 : -1;
}

#endif
