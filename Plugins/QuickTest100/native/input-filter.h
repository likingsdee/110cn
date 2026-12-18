#ifndef QUICKTEST100_INPUT_FILTER_H
#define QUICKTEST100_INPUT_FILTER_H
#include <stdint.h>

enum {
    QT_INPUT_BYTES=256,
    QT_KILL_VK=0x2d, QT_SPEED_VK=0xc0,
    QT_KILL_DI=0xd2, QT_SPEED_DI=0x29,
    QT_LCONTROL_DI=0x1d, QT_RCONTROL_DI=0x9d,
    QT_LALT_DI=0x38, QT_RALT_DI=0xb8,
    QT_LSHIFT_DI=0x2a, QT_RSHIFT_DI=0x36,
    QT_LWIN_DI=0xdb, QT_RWIN_DI=0xdc,
    QT_INPUT_KILL=1, QT_INPUT_SPEED=2
};

typedef struct {
    uint8_t kill_consumed, speed_consumed;
    uint8_t kill_down, speed_down, focus_lost;
} QuickTestInputLatch;

typedef struct {
    unsigned consumed, pressed;
} QuickTestInputResult;

/* Capture the two physical press edges before consuming the same DI sample.
 * Fresh means GetDeviceState succeeded, not just that KeyboardUpdate returned:
 * Acquire/Poll failures leave the game's already-filtered buffer unchanged.
 * Failed samples must neither release nor rearm a held target. Modifiers are
 * inspected only to decide whether these two hotkeys are bare; never recorded.
 * The first fresh sample after observed focus loss only synchronizes physical
 * state, so returning focus with a held key cannot create a delayed toggle. */
static inline QuickTestInputResult qt_sample_input(QuickTestInputLatch *latch,
                                                   uint8_t buffer[QT_INPUT_BYTES],
                                                   int foreground,int fresh){
    QuickTestInputResult result={0};
    if(!foreground)latch->focus_lost=1;
    if(fresh){
        int control=((buffer[QT_LCONTROL_DI]|buffer[QT_RCONTROL_DI])&0x80)!=0;
        int extra=((buffer[QT_LALT_DI]|buffer[QT_RALT_DI]|
                    buffer[QT_LSHIFT_DI]|buffer[QT_RSHIFT_DI]|
                    buffer[QT_LWIN_DI]|buffer[QT_RWIN_DI])&0x80)!=0;
        int single=foreground && !latch->focus_lost && !control && !extra;
        int kill_down=(buffer[QT_KILL_DI]&0x80)!=0;
        int speed_down=(buffer[QT_SPEED_DI]&0x80)!=0;
        if(!kill_down)latch->kill_consumed=0;
        else if(single && !latch->kill_down){latch->kill_consumed=1;result.pressed|=QT_INPUT_KILL;}
        if(!speed_down)latch->speed_consumed=0;
        else if(single && !latch->speed_down){latch->speed_consumed=1;result.pressed|=QT_INPUT_SPEED;}
        latch->kill_down=(uint8_t)kill_down;latch->speed_down=(uint8_t)speed_down;
        if(foreground)latch->focus_lost=0;
    }
    if(latch->kill_consumed){buffer[QT_KILL_DI]=0;result.consumed|=QT_INPUT_KILL;}
    if(latch->speed_consumed){buffer[QT_SPEED_DI]=0;result.consumed|=QT_INPUT_SPEED;}
    return result;
}

/* Compatibility helper for callers/tests that already guarantee fresh DI. */
static inline unsigned qt_filter_input(QuickTestInputLatch *latch,
                                      uint8_t buffer[QT_INPUT_BYTES],
                                      int foreground){
    return qt_sample_input(latch,buffer,foreground,1).consumed;
}
#endif
