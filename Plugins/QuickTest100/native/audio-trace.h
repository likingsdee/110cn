#ifndef QUICKTEST_AUDIO_TRACE_H
#define QUICKTEST_AUDIO_TRACE_H
#include <stdint.h>

#define QT_AUDIO_TRACE_INTERVAL_MS 500u
#define QT_AUDIO_MANAGER_RVA 0xa53a650u
#define QT_AUDIO_CONFIG_SFX_RVA 0xa21f240u
#define QT_AUDIO_CONFIG_BGM_RVA 0xa21f242u
#define QT_AUDIO_CONFIG_THIRD_RVA 0xa21f26au

/* Diagnostic values only. Zero is a legitimate volume, and a background
 * active=0 is an observation rather than permission to change native audio. */
typedef struct {
    uintptr_t main_window,foreground_window;
    uint64_t channel_handle;
    uint32_t scene,map,window_thread,timer_deadline;
    uint8_t window_known,foreground,initialized,active,bgm_gate,timer_pending;
    int32_t cached_sfx,cached_third,cached_bgm;
    int32_t baseline_bgm,baseline_sfx,baseline_third,baseline_aux_sfx;
    int16_t config_sfx,config_third,config_bgm;
} QuickTestAudioSnapshot;
typedef struct {
    QuickTestAudioSnapshot last;
    uint64_t sampled_at;
    unsigned sampled,has_last,stopped;
} QuickTestAudioTrace;

static inline int qt_audio_foreground(int known,uintptr_t main_window,uintptr_t foreground_window){
    return known && main_window && main_window==foreground_window;
}
static inline int qt_audio_volume_valid(int32_t volume){return volume>=0 && volume<=100;}
/* Bit order in the file log: SFX=1, third=2, BGM=4. */
static inline unsigned qt_audio_config_valid(const QuickTestAudioSnapshot *s){
    return (qt_audio_volume_valid(s->config_sfx)?1u:0u) |
        (qt_audio_volume_valid(s->config_third)?2u:0u) |
        (qt_audio_volume_valid(s->config_bgm)?4u:0u);
}
static inline int qt_audio_snapshot_equal(const QuickTestAudioSnapshot *a,const QuickTestAudioSnapshot *b){
    /* Field equality deliberately ignores object padding. */
    return a->main_window==b->main_window && a->foreground_window==b->foreground_window &&
        a->channel_handle==b->channel_handle && a->scene==b->scene && a->map==b->map &&
        a->window_thread==b->window_thread && a->timer_deadline==b->timer_deadline &&
        a->window_known==b->window_known && a->foreground==b->foreground &&
        a->initialized==b->initialized && a->active==b->active && a->bgm_gate==b->bgm_gate &&
        a->timer_pending==b->timer_pending && a->cached_sfx==b->cached_sfx &&
        a->cached_third==b->cached_third && a->cached_bgm==b->cached_bgm &&
        a->baseline_bgm==b->baseline_bgm && a->baseline_sfx==b->baseline_sfx &&
        a->baseline_third==b->baseline_third && a->baseline_aux_sfx==b->baseline_aux_sfx &&
        a->config_sfx==b->config_sfx && a->config_third==b->config_third && a->config_bgm==b->config_bgm;
}
/* These calls have one owner: the admitted scene-update gate. Checking due
 * before the adapter limits both native reads and file output to 2 Hz. */
static inline int qt_audio_trace_due(QuickTestAudioTrace *trace,uint64_t now){
    if(trace->stopped || (trace->sampled && now-trace->sampled_at<QT_AUDIO_TRACE_INTERVAL_MS))return 0;
    trace->sampled=1;trace->sampled_at=now;return 1;
}
static inline int qt_audio_trace_changed(QuickTestAudioTrace *trace,const QuickTestAudioSnapshot *sample){
    if(trace->stopped || (trace->has_last && qt_audio_snapshot_equal(&trace->last,sample)))return 0;
    trace->last=*sample;trace->has_last=1;return 1;
}
/* A native fault or profile mismatch stops this diagnostic only. The caller
 * writes one terminal file message when this returns 1. */
static inline int qt_audio_trace_stop(QuickTestAudioTrace *trace){
    if(trace->stopped)return 0;
    trace->stopped=1;return 1;
}
#endif
