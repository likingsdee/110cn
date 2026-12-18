#ifndef QUICKTEST100_UI_LOG_H
#define QUICKTEST100_UI_LOG_H
#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>
#include <string.h>

enum {
    QT_UI_LOG_CAPACITY=32,
    QT_UI_TEXT_UNITS=512,
    QT_UI_PREFIX_UNITS=7
};

typedef struct {
    uint16_t text[QT_UI_LOG_CAPACITY][QT_UI_TEXT_UNITS];
    unsigned head, count;
    uint64_t dropped;
} QuickTestUiLogs;

/* Initialize with {0}, or clear before first use. The caller must synchronize
 * push/pop/clear; this portable queue has no locks or native game calls.
 * Clear resets both the queue and its saturating overflow-drop counter. */
static inline void qt_ui_log_clear(QuickTestUiLogs *logs){
    if(logs){logs->head=0;logs->count=0;logs->dropped=0;}
}

/* Input is NUL-terminated UTF-8, already formatted by the caller. Percent
 * signs and other printable text are copied literally, never interpreted.
 * Reject malformed UTF-8 anywhere, including beyond the visible length limit.
 * A valid multibyte prefix cut short only by the final NUL is discarded: this
 * permits the incomplete trailing character left by bounded vsnprintf. An
 * illegal lead, continuation, overlong sequence, surrogate, or out-of-range
 * scalar is rejected even at the end. No rejected/empty input changes queue
 * state. ASCII controls are removed; CR/LF/TAB become a single ASCII space.
 * Leading/trailing/repeated ASCII spaces are trimmed/collapsed. The fixed
 * UTF-16 prefix is [测试插件] followed by a space. Output truncates at a scalar
 * boundary, contains at most 511 units plus NUL, and never splits a surrogate.
 * Overflow evicts the oldest message, retaining the newest 32; dropped counts
 * these evictions only, and saturates at UINT64_MAX. */
static inline bool qt_ui_log_push(QuickTestUiLogs *logs,const char *utf8){
    uint16_t text[QT_UI_TEXT_UNITS]={
        '[',0x6d4b,0x8bd5,0x63d2,0x4ef6,']',' '
    };
    size_t used=QT_UI_PREFIX_UNITS;
    bool pending_space=false, clipped=false;
    const unsigned char *cursor=(const unsigned char *)utf8;
    if(!logs || !utf8)return false;
    while(*cursor){
        uint32_t scalar=*cursor;
        unsigned bytes=1;
        if(scalar>=0x80){
            if(scalar>=0xc2 && scalar<=0xdf){bytes=2;scalar&=0x1f;}
            else if(scalar>=0xe0 && scalar<=0xef){bytes=3;scalar&=0x0f;}
            else if(scalar>=0xf0 && scalar<=0xf4){bytes=4;scalar&=0x07;}
            else return false;
            for(unsigned i=1;i<bytes;i++){
                unsigned continuation=cursor[i];
                if(!continuation)goto trailing_character;
                if(continuation<0x80 || continuation>0xbf)return false;
                if(i==1 && ((*cursor==0xe0 && continuation<0xa0) ||
                            (*cursor==0xed && continuation>0x9f) ||
                            (*cursor==0xf0 && continuation<0x90) ||
                            (*cursor==0xf4 && continuation>0x8f)))return false;
                scalar=(scalar<<6)|(continuation&0x3f);
            }
        }
        cursor+=bytes;
        if(scalar=='\r' || scalar=='\n' || scalar=='\t')scalar=' ';
        if(scalar<0x20 || scalar==0x7f)continue;
        if(scalar==' '){
            if(used>QT_UI_PREFIX_UNITS)pending_space=true;
            continue;
        }
        if(clipped)continue;
        size_t needed=(scalar>0xffff ? 2u : 1u)+(pending_space ? 1u : 0u);
        if(needed>QT_UI_TEXT_UNITS-1-used){clipped=true;continue;}
        if(pending_space){text[used++]=' ';pending_space=false;}
        if(scalar<=0xffff)text[used++]=(uint16_t)scalar;
        else {
            scalar-=0x10000;
            text[used++]=(uint16_t)(0xd800+(scalar>>10));
            text[used++]=(uint16_t)(0xdc00+(scalar&0x3ff));
        }
    }
trailing_character:
    if(used==QT_UI_PREFIX_UNITS)return false;
    text[used]=0;
    if(logs->count==QT_UI_LOG_CAPACITY){
        logs->head=(logs->head+1)%QT_UI_LOG_CAPACITY;
        logs->count--;
        if(logs->dropped<UINT64_MAX)logs->dropped++;
    }
    unsigned tail=(logs->head+logs->count)%QT_UI_LOG_CAPACITY;
    memcpy(logs->text[tail],text,sizeof(text));
    logs->count++;
    return true;
}

/* out must hold QT_UI_TEXT_UNITS uint16_t values. An empty pop writes an empty
 * string; an invalid NULL argument returns false without consuming a message.
 * Copying out makes the popped text independent of later pushes/clears. */
static inline bool qt_ui_log_pop(QuickTestUiLogs *logs,
                                  uint16_t out[QT_UI_TEXT_UNITS]){
    if(out)out[0]=0;
    if(!logs || !out || !logs->count)return false;
    memcpy(out,logs->text[logs->head],sizeof(logs->text[0]));
    logs->head=(logs->head+1)%QT_UI_LOG_CAPACITY;
    logs->count--;
    return true;
}
#endif
