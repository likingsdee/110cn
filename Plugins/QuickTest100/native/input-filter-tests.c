#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include "input-filter.h"
#include "quicktest.h"

static unsigned assertions;
#define CHECK(condition) do{assertions++;if(!(condition)){fprintf(stderr,"FAIL line %d: %s\n",__LINE__,#condition);exit(1);}}while(0)

static void check_other_bytes(const uint8_t before[QT_INPUT_BYTES],
                              const uint8_t after[QT_INPUT_BYTES]){
    for(unsigned i=0;i<QT_INPUT_BYTES;i++){
        if(i!=QT_KILL_DI && i!=QT_SPEED_DI)CHECK(before[i]==after[i]);
    }
}

static void test_single_and_release(unsigned target,unsigned mask){
    QuickTestInputLatch latch={0};
    uint8_t raw[QT_INPUT_BYTES]={0},current[QT_INPUT_BYTES]={0},previous[QT_INPUT_BYTES]={0};
    raw[target]=0x80;memcpy(current,raw,sizeof(current));
    CHECK(qt_filter_input(&latch,current,1)==mask && !current[target]);
    check_other_bytes(raw,current);
    /* Match the game update: copy filtered current to previous, then obtain a
     * fresh physical sample. Holding a bare key produces no game press edge. */
    for(unsigned frame=0;frame<8;frame++){
        memcpy(previous,current,sizeof(previous));memcpy(current,raw,sizeof(current));
        CHECK(qt_filter_input(&latch,current,1)==mask);
        CHECK(!current[target] && !previous[target]);
    }
    /* Adding modifiers and losing focus cannot expose a delayed game key
     * press once the target has been consumed. Physical release rearms it. */
    raw[QT_LCONTROL_DI]=raw[QT_RSHIFT_DI]=raw[QT_RALT_DI]=raw[QT_LWIN_DI]=0x80;
    memcpy(current,raw,sizeof(current));
    CHECK(qt_filter_input(&latch,current,0)==mask && !current[target]);
    check_other_bytes(raw,current);
    raw[target]=0;memcpy(previous,current,sizeof(previous));memcpy(current,raw,sizeof(current));
    CHECK(!qt_filter_input(&latch,current,0) && !latch.kill_consumed && !latch.speed_consumed);
    CHECK(!current[target] && !previous[target]);
    /* Synchronize a fresh foreground release before pressing after focus loss. */
    memset(raw,0,sizeof(raw));memcpy(current,raw,sizeof(current));
    CHECK(!qt_filter_input(&latch,current,1));
    raw[target]=0x80;memcpy(current,raw,sizeof(current));
    CHECK(qt_filter_input(&latch,current,1)==mask && !current[target]);
}

static void test_capture_and_pending(void){
    QuickTestInputLatch latch={0};QuickTestState old_poll={0},deferred={0};
    uint8_t raw[QT_INPUT_BYTES]={0},current[QT_INPUT_BYTES]={0};
    QuickTestInputResult sample;unsigned pending=0;
    /* A complete 4..8ms press occurs between old scene polls at 0 and 16ms.
     * DI consumes the press at 4ms and releases at 8ms; the same press remains
     * pending for the scene, even though GetAsyncKeyState is up at both polls. */
    CHECK(!qt_single_hotkey(&old_poll,2,1,0,1));
    sample=qt_sample_input(&latch,current,1,1);
    CHECK(!sample.consumed && !sample.pressed);
    raw[QT_SPEED_DI]=0x80;memcpy(current,raw,sizeof(current));
    sample=qt_sample_input(&latch,current,1,1);
    CHECK(sample.consumed==QT_INPUT_SPEED && sample.pressed==QT_INPUT_SPEED && !current[QT_SPEED_DI]);
    pending=qt_pending_hotkeys(pending,sample.pressed);
    CHECK(!deferred.speed_enabled);
    raw[QT_SPEED_DI]=0;memcpy(current,raw,sizeof(current));
    sample=qt_sample_input(&latch,current,1,1);
    CHECK(!sample.consumed && !sample.pressed);
    pending=qt_pending_hotkeys(pending,sample.pressed);
    CHECK(!qt_single_hotkey(&old_poll,2,1,0,1) && !old_poll.speed_enabled);
    CHECK(qt_apply_hotkeys(&deferred,pending)==QT_HOTKEY_SPEED && deferred.speed_enabled);
    pending=0;CHECK(!qt_apply_hotkeys(&deferred,pending) && deferred.speed_enabled);
    /* Fresh hold samples emit once. The filtered zero left in the game buffer
     * after an unsuccessful acquisition is not a physical release. */
    raw[QT_SPEED_DI]=0x80;memcpy(current,raw,sizeof(current));
    sample=qt_sample_input(&latch,current,1,1);CHECK(sample.pressed==QT_INPUT_SPEED);
    for(unsigned i=0;i<100;i++){
        sample=qt_sample_input(&latch,current,1,0);
        CHECK(sample.consumed==QT_INPUT_SPEED && !sample.pressed && latch.speed_down);
        memcpy(current,raw,sizeof(current));sample=qt_sample_input(&latch,current,1,1);
        CHECK(sample.consumed==QT_INPUT_SPEED && !sample.pressed);
    }
    /* Focus loss with no successful DI sample still blocks a held key when
     * focus returns. Only a subsequent fresh release and press rearm it. */
    sample=qt_sample_input(&latch,current,0,0);
    CHECK(sample.consumed==QT_INPUT_SPEED && !sample.pressed && latch.focus_lost);
    memcpy(current,raw,sizeof(current));sample=qt_sample_input(&latch,current,1,1);
    CHECK(sample.consumed==QT_INPUT_SPEED && !sample.pressed && !latch.focus_lost);
    raw[QT_SPEED_DI]=0;memcpy(current,raw,sizeof(current));
    sample=qt_sample_input(&latch,current,1,1);CHECK(!sample.consumed && !sample.pressed);
    raw[QT_SPEED_DI]=0x80;memcpy(current,raw,sizeof(current));
    sample=qt_sample_input(&latch,current,1,1);CHECK(sample.pressed==QT_INPUT_SPEED);
    /* A background press first sampled on focus restoration is ignored. */
    memset(&latch,0,sizeof(latch));memset(current,0,sizeof(current));
    sample=qt_sample_input(&latch,current,0,0);CHECK(!sample.pressed && latch.focus_lost);
    current[QT_KILL_DI]=0x80;sample=qt_sample_input(&latch,current,1,1);
    CHECK(!sample.pressed && !sample.consumed && latch.kill_down);
    current[QT_KILL_DI]=0x80;sample=qt_sample_input(&latch,current,1,1);CHECK(!sample.pressed);
    current[QT_KILL_DI]=0;sample=qt_sample_input(&latch,current,1,1);CHECK(!sample.pressed);
    current[QT_KILL_DI]=0x80;sample=qt_sample_input(&latch,current,1,1);
    CHECK(sample.pressed==QT_INPUT_KILL && sample.consumed==QT_INPUT_KILL);
    /* A modifier-blocked press cannot turn into a hotkey when it is released. */
    memset(&latch,0,sizeof(latch));memset(raw,0,sizeof(raw));
    raw[QT_KILL_DI]=raw[QT_SPEED_DI]=raw[QT_LCONTROL_DI]=0x80;
    memcpy(current,raw,sizeof(current));sample=qt_sample_input(&latch,current,1,1);
    CHECK(!sample.pressed && !sample.consumed && !memcmp(current,raw,sizeof(current)));
    raw[QT_LCONTROL_DI]=0;memcpy(current,raw,sizeof(current));sample=qt_sample_input(&latch,current,1,1);
    CHECK(!sample.pressed && !sample.consumed && !memcmp(current,raw,sizeof(current)));
    raw[QT_KILL_DI]=raw[QT_SPEED_DI]=0;memcpy(current,raw,sizeof(current));
    sample=qt_sample_input(&latch,current,1,1);CHECK(!sample.pressed && !sample.consumed);
    raw[QT_KILL_DI]=raw[QT_SPEED_DI]=0x80;memcpy(current,raw,sizeof(current));
    sample=qt_sample_input(&latch,current,1,1);
    CHECK(sample.pressed==(QT_INPUT_KILL|QT_INPUT_SPEED) && sample.consumed==sample.pressed);
    check_other_bytes(raw,current);
}

int main(void){
    CHECK(QT_INPUT_BYTES==256 && QT_KILL_VK==0x2d && QT_SPEED_VK==0xc0);
    CHECK(QT_KILL_DI==0xd2 && QT_SPEED_DI==0x29);
    CHECK(QT_INPUT_KILL==QT_HOTKEY_KILL && QT_INPUT_SPEED==QT_HOTKEY_SPEED);
    test_capture_and_pending();
    QuickTestInputLatch latch={0};uint8_t raw[QT_INPUT_BYTES]={0},current[QT_INPUT_BYTES]={0};
    CHECK(!qt_filter_input(&latch,current,1) && !latch.kill_consumed && !latch.speed_consumed);
    /* Home and the old Ctrl+Home combination retain their original bytes. */
    raw[0xc7]=0x80;memcpy(current,raw,sizeof(current));
    CHECK(!qt_filter_input(&latch,current,1) && !memcmp(current,raw,sizeof(current)));
    raw[QT_LCONTROL_DI]=0x80;memcpy(current,raw,sizeof(current));
    CHECK(!qt_filter_input(&latch,current,1) && !memcmp(current,raw,sizeof(current)));
    /* Both targets require no modifier. Either Ctrl, including both together,
     * excludes Ctrl+Insert and Ctrl+grave without changing modifier bytes. */
    const unsigned modifiers[]={QT_LCONTROL_DI,QT_RCONTROL_DI,QT_LALT_DI,QT_RALT_DI,QT_LSHIFT_DI,QT_RSHIFT_DI,QT_LWIN_DI,QT_RWIN_DI};
    for(unsigned i=0;i<sizeof(modifiers)/sizeof(modifiers[0]);i++){
        memset(&latch,0,sizeof(latch));memset(raw,0,sizeof(raw));
        raw[QT_KILL_DI]=raw[QT_SPEED_DI]=raw[modifiers[i]]=0x80;memcpy(current,raw,sizeof(current));
        CHECK(!qt_filter_input(&latch,current,1) && !memcmp(current,raw,sizeof(current)));
        CHECK(!latch.kill_consumed && !latch.speed_consumed);check_other_bytes(raw,current);
    }
    memset(raw,0,sizeof(raw));raw[QT_KILL_DI]=raw[QT_SPEED_DI]=0x80;
    raw[QT_LCONTROL_DI]=raw[QT_RCONTROL_DI]=0x80;memcpy(current,raw,sizeof(current));
    CHECK(!qt_filter_input(&latch,current,1) && !memcmp(current,raw,sizeof(current)));
    /* Bare targets and all-modifier targets cannot start consumption behind
     * another window. */
    for(unsigned modified=0;modified<2;modified++){
        memset(&latch,0,sizeof(latch));memset(raw,0,sizeof(raw));
        raw[QT_KILL_DI]=raw[QT_SPEED_DI]=0x80;
        if(modified)for(unsigned i=0;i<sizeof(modifiers)/sizeof(modifiers[0]);i++)raw[modifiers[i]]=0x80;
        for(unsigned frame=0;frame<8;frame++){
            memcpy(current,raw,sizeof(current));
            CHECK(!qt_filter_input(&latch,current,0) && !memcmp(current,raw,sizeof(current)));
            CHECK(!latch.kill_consumed && !latch.speed_consumed);
        }
    }
    /* DirectInput uses only bit 7. Low modifier bits do not block either key,
     * and low target bits do not extend a physical hold. */
    memset(&latch,0,sizeof(latch));memset(raw,0,sizeof(raw));
    for(unsigned i=0;i<sizeof(modifiers)/sizeof(modifiers[0]);i++)raw[modifiers[i]]=1;
    raw[QT_KILL_DI]=raw[QT_SPEED_DI]=0x81;memcpy(current,raw,sizeof(current));
    CHECK(qt_filter_input(&latch,current,1)==(QT_INPUT_KILL|QT_INPUT_SPEED));
    CHECK(!current[QT_KILL_DI] && !current[QT_SPEED_DI]);check_other_bytes(raw,current);
    raw[QT_KILL_DI]=1;memcpy(current,raw,sizeof(current));
    CHECK(qt_filter_input(&latch,current,1)==QT_INPUT_SPEED && current[QT_KILL_DI]==1);
    CHECK(!latch.kill_consumed && latch.speed_consumed);
    raw[QT_SPEED_DI]=1;memcpy(current,raw,sizeof(current));
    CHECK(!qt_filter_input(&latch,current,1) && !memcmp(current,raw,sizeof(current)));
    CHECK(!latch.kill_consumed && !latch.speed_consumed);
    test_single_and_release(QT_KILL_DI,QT_INPUT_KILL);
    test_single_and_release(QT_SPEED_DI,QT_INPUT_SPEED);
    /* Simultaneous bare keys are consumed independently. Releasing one key
     * rearms only that key, and a fresh press can be consumed while the other
     * remains held. */
    memset(&latch,0,sizeof(latch));memset(raw,0,sizeof(raw));
    raw[QT_KILL_DI]=raw[QT_SPEED_DI]=0x80;memcpy(current,raw,sizeof(current));
    CHECK(qt_filter_input(&latch,current,1)==(QT_INPUT_KILL|QT_INPUT_SPEED));
    CHECK(!current[QT_KILL_DI] && !current[QT_SPEED_DI]);check_other_bytes(raw,current);
    raw[QT_KILL_DI]=0;memcpy(current,raw,sizeof(current));
    CHECK(qt_filter_input(&latch,current,1)==QT_INPUT_SPEED);
    CHECK(!latch.kill_consumed && latch.speed_consumed);
    raw[QT_KILL_DI]=0x80;memcpy(current,raw,sizeof(current));
    CHECK(qt_filter_input(&latch,current,1)==(QT_INPUT_KILL|QT_INPUT_SPEED));
    raw[QT_SPEED_DI]=0;memcpy(current,raw,sizeof(current));
    CHECK(qt_filter_input(&latch,current,1)==QT_INPUT_KILL);
    CHECK(latch.kill_consumed && !latch.speed_consumed);
    raw[QT_KILL_DI]=0;memcpy(current,raw,sizeof(current));
    CHECK(!qt_filter_input(&latch,current,1) && !memcmp(current,raw,sizeof(current)));
    /* Background input cannot start consuming a second target while the first
     * remains latched. */
    memset(&latch,0,sizeof(latch));memset(raw,0,sizeof(raw));
    raw[QT_KILL_DI]=0x80;memcpy(current,raw,sizeof(current));
    CHECK(qt_filter_input(&latch,current,1)==QT_INPUT_KILL);
    raw[QT_SPEED_DI]=0x80;memcpy(current,raw,sizeof(current));
    CHECK(qt_filter_input(&latch,current,0)==QT_INPUT_KILL);
    CHECK(!current[QT_KILL_DI] && current[QT_SPEED_DI]==0x80);
    CHECK(latch.kill_consumed && !latch.speed_consumed);
    raw[QT_KILL_DI]=0;memcpy(current,raw,sizeof(current));
    CHECK(!qt_filter_input(&latch,current,0) && !memcmp(current,raw,sizeof(current)));
    /* Exercise live unrelated keys and arbitrary low bits, not only zeroes. */
    memset(&latch,0,sizeof(latch));
    for(unsigned i=0;i<QT_INPUT_BYTES;i++)raw[i]=(uint8_t)(i*37u+13u);
    for(unsigned i=0;i<sizeof(modifiers)/sizeof(modifiers[0]);i++)raw[modifiers[i]]&=0x7f;
    raw[QT_KILL_DI]=raw[QT_SPEED_DI]=0x81;memcpy(current,raw,sizeof(current));
    CHECK(qt_filter_input(&latch,current,1)==(QT_INPUT_KILL|QT_INPUT_SPEED));
    CHECK(!current[QT_KILL_DI] && !current[QT_SPEED_DI]);check_other_bytes(raw,current);
    puts("PASS input consumption: bare Insert/grave, old chords and Home untouched, hold/release order, current/previous frames, background, modifier exclusion and independent targets");
    puts("PASS same-sample hotkeys: complete short tap retained, no repeated hold, failed acquisition cannot rearm, focus restoration and modifier-held exclusion");
    printf("Assertions %u\n",assertions);return 0;
}
