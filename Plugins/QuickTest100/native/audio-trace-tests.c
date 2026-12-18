#include <stddef.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include "audio-trace.h"
static unsigned assertions;
#define CHECK(c) do{assertions++;if(!(c)){fprintf(stderr,"FAIL line %d: %s\n",__LINE__,#c);exit(1);}}while(0)
static int observe(QuickTestAudioTrace *trace,uint64_t now,const QuickTestAudioSnapshot *sample,unsigned *reads){
    if(!qt_audio_trace_due(trace,now))return 0;
    (*reads)++;return qt_audio_trace_changed(trace,sample);
}
int main(void){
    QuickTestAudioTrace trace={0};unsigned reads=0;
    QuickTestAudioSnapshot s={0};
    s.main_window=0x101;s.foreground_window=0x101;s.window_thread=123;s.window_known=1;
    s.foreground=(uint8_t)qt_audio_foreground(s.window_known,s.main_window,s.foreground_window);
    s.scene=1;s.initialized=1;s.active=1;s.cached_sfx=70;s.cached_third=70;s.cached_bgm=25;
    s.config_sfx=70;s.config_third=70;s.config_bgm=25;
    s.baseline_sfx=70;s.baseline_third=70;s.baseline_aux_sfx=70;s.baseline_bgm=25;
    CHECK(observe(&trace,0,&s,&reads) && reads==1); /* first sample at tick zero */
    for(uint64_t time=1;time<500;time++)CHECK(!observe(&trace,time,&s,&reads));
    CHECK(reads==1 && !observe(&trace,500,&s,&reads) && reads==2);
    s.scene=3;s.map=76121;
    CHECK(!observe(&trace,999,&s,&reads) && reads==2);
    CHECK(observe(&trace,1000,&s,&reads) && reads==3);
    CHECK(!observe(&trace,1500,&s,&reads) && reads==4);

    /* A different HWND on the same process must still be background. There
     * is no process-id substitute in the helper's foreground contract. */
    s.foreground_window=0x102;s.foreground=(uint8_t)qt_audio_foreground(1,s.main_window,s.foreground_window);
    s.active=0;s.cached_sfx=0;s.cached_third=0;s.cached_bgm=0;
    CHECK(!s.foreground && observe(&trace,2000,&s,&reads));
    CHECK(trace.last.config_bgm==25 && trace.last.baseline_bgm==25);
    s.foreground_window=s.main_window;s.foreground=(uint8_t)qt_audio_foreground(1,s.main_window,s.foreground_window);
    s.active=1;s.cached_sfx=70;s.cached_third=70;s.cached_bgm=25;
    CHECK(s.foreground && observe(&trace,2500,&s,&reads));
    CHECK(!qt_audio_foreground(0,0x101,0x101) && !qt_audio_foreground(1,0,0));
    s.window_known=0;s.foreground=0;
    CHECK(observe(&trace,3000,&s,&reads));

    /* Explicit mute settings remain diagnostic data and do not stop trace. */
    s.config_sfx=0;s.config_third=100;s.config_bgm=0;
    CHECK(qt_audio_config_valid(&s)==7 && observe(&trace,3500,&s,&reads) && !trace.stopped);
    s.config_sfx=-1;s.config_third=101;
    CHECK(qt_audio_config_valid(&s)==4 && observe(&trace,4000,&s,&reads) && !trace.stopped);
    s.config_sfx=0;s.config_third=0;
    CHECK(qt_audio_config_valid(&s)==7 && observe(&trace,4500,&s,&reads));
    s.baseline_bgm=0;s.bgm_gate=1;s.channel_handle=0xabcdef;
    CHECK(observe(&trace,5000,&s,&reads));
    s.timer_pending=1;s.timer_deadline=5500;
    CHECK(observe(&trace,5500,&s,&reads));

    /* Native structs may have unrelated padding bytes. Such bytes must not
     * turn an unchanged state into a stream of 500ms log entries. */
    QuickTestAudioSnapshot padding=s;
    size_t pad_start=offsetof(QuickTestAudioSnapshot,timer_pending)+sizeof(s.timer_pending);
    size_t pad_end=offsetof(QuickTestAudioSnapshot,cached_sfx);
    for(size_t i=pad_start;i<pad_end;i++)((unsigned char *)&padding)[i]^=0xff;
    CHECK(qt_audio_snapshot_equal(&s,&padding));
    CHECK(!observe(&trace,6000,&padding,&reads));

    /* Once a failed native read has stopped this diagnostic, no later scene
     * or focus change can retry reads or generate a second failure message. */
    CHECK(qt_audio_trace_due(&trace,6500));
    CHECK(qt_audio_trace_stop(&trace) && !qt_audio_trace_stop(&trace));
    unsigned before=reads;s.foreground=1;s.active=0;
    CHECK(!observe(&trace,7000,&s,&reads) && !observe(&trace,100000,&s,&reads) && reads==before);
    CHECK(!qt_audio_trace_changed(&trace,&s));
    CHECK(trace.last.active==1); /* no partial failed sample was committed */
    printf("PASS: %u readonly audio trace assertions\n",assertions);return 0;
}
