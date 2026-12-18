#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <tlhelp32.h>
#include <stdint.h>
#include <stdio.h>
#include <stdarg.h>
#include "quicktest.h"
#include "actor-profile.h"
#include "enemy-target.h"
#include "input-filter.h"
#include "room-bootstrap.h"
#include "ui-log-bridge.h"
#include "motion-speed.h"
#include "audio-trace.h"
#include "hook-threads.h"

/* Opt-in, version-pinned local playtest plugin. No protocol command injection,
 * no saved stat mutation. Kill via the engine's HP setter and normal C39 tick. */
typedef intptr_t (*Router)(void *,intptr_t,uint8_t *,uint32_t);
typedef uint32_t (*SceneMode)(void *);
typedef int32_t (*MoveSpeed)(void *);
typedef void *(*ObjectGetter)(void *);
typedef uint8_t (*DeathGetter)(void *);
typedef int64_t (*HpGetter)(void *);
typedef uint32_t (*KeyGetter)(void *);
typedef void (*HpSetter)(void *,int64_t,void *,uint8_t);
typedef void (*KeyboardUpdate)(void *);
typedef HRESULT (*KeyboardSample)(void *,DWORD,void *);
static uint8_t *g_base;
static HMODULE g_module;
static Router g_router[3];
static SceneMode g_scene_original;
static MoveSpeed g_speed_original;
static MoveSpeed g_town_speed_original[2];
static KeyboardUpdate g_keyboard_original;
static __declspec(thread) QuickTestInputLatch g_input_latch;
static volatile LONG g_installed,g_installing,g_gate,g_kill,g_speed,g_epoch,g_lost,g_status,g_permanent_failure,g_input_failed,g_speed_log,g_speed_refresh;
static volatile LONG g_pending_hotkeys;
static QuickTestState g_state;
static QuickTestEvents g_events;
static QuickTestRoomBootstrap g_bootstrap;
static uint64_t g_bootstrap_polled;
static int g_room_wait_reason;
static SRWLOCK g_events_lock=SRWLOCK_INIT;
static DWORD g_room_thread;
static int g_last_scene=-1,g_room_logged;
static wchar_t g_log[MAX_PATH];
static QuickTestUiBridge g_ui_log;
static QuickTestAudioTrace g_audio_trace;
static HWND g_audio_window;
static DWORD g_audio_window_thread;
static __declspec(thread) int g_reentry;
/* Town refresh runs inside scene_hook's g_reentry scope. Its native axis
 * getters must still see the multiplier, without recursively scaling. */
static __declspec(thread) int g_town_speed_reentry;
#define FN(type,rva) ((type)(g_base+(rva)))
#define READ(type,address) (*(type *)(address))
#define VFN(type,object,slot) ((type)READ(void *, (uint8_t *)READ(void *,object)+(slot)))

static void write_log_text(const char *message){
    if(!g_log[0])return;
    char line[1200];
    SYSTEMTIME t;GetLocalTime(&t);
    int n=snprintf(line,sizeof(line),"%02u:%02u:%02u [PID %lu] %s\r\n",t.wHour,t.wMinute,t.wSecond,(unsigned long)GetCurrentProcessId(),message);
    if(n<0)return;if(n>=(int)sizeof(line))n=(int)sizeof(line)-1;
    HANDLE file=CreateFileW(g_log,FILE_APPEND_DATA,FILE_SHARE_READ|FILE_SHARE_WRITE,NULL,OPEN_ALWAYS,FILE_ATTRIBUTE_NORMAL,NULL);
    if(file==INVALID_HANDLE_VALUE)return;
    DWORD written;WriteFile(file,line,(DWORD)n,&written,NULL);
    CloseHandle(file);
}
static void log_line(const char *format,...){
    char message[1024];va_list args;va_start(args,format);
    int result=vsnprintf(message,sizeof(message),format,args);va_end(args);
    if(result<0)return;
    message[sizeof(message)-1]=0;
    write_log_text(message);
    /* Keep per-object addresses and motion-cache diagnostics in the file.
     * User-facing state, scene, room summaries and failures enter the UI. */
    if(strncmp(format,"[窗口加载]",strlen("[窗口加载]")) &&
       strncmp(format,"[秒杀] 跳过未支持的对象",strlen("[秒杀] 跳过未支持的对象")) &&
       strncmp(format,"[秒杀] 保留对象",strlen("[秒杀] 保留对象")) &&
       strncmp(format,"[秒杀] 对象校验失败",strlen("[秒杀] 对象校验失败")) &&
       strncmp(format,"[移速] 已刷新原生运动",strlen("[移速] 已刷新原生运动")) &&
       strncmp(format,"[移速] 原生读取已放大",strlen("[移速] 原生读取已放大")))
        qt_ui_bridge_push(&g_ui_log,message);
}
static void init_log(void){
    wchar_t path[MAX_PATH];if(!GetModuleFileNameW(g_module,path,MAX_PATH))return;
    wchar_t *slash=wcsrchr(path,L'\\');if(!slash)return;*slash=0;
    swprintf(g_log,MAX_PATH,L"%ls\\quicktest100-%lu.log",path,(unsigned long)GetCurrentProcessId());
    HANDLE file=CreateFileW(g_log,GENERIC_WRITE,FILE_SHARE_READ|FILE_SHARE_WRITE,NULL,CREATE_ALWAYS,FILE_ATTRIBUTE_NORMAL,NULL);
    if(file!=INVALID_HANDLE_VALUE){const uint8_t bom[]={0xef,0xbb,0xbf};DWORD written;WriteFile(file,bom,3,&written,NULL);CloseHandle(file);}
}
typedef struct{uint32_t rva;const char *hex;} Signature;
static const Signature signatures[]={
    {0x33795f0,"E97B3B6C00CCCCCCCCCCCCCCCCCCCCCC"},
    {0x3a4bed0,"40534883EC20488BD9488B0D10AD7E06"},
    {0x56ae700,"40555356574154415541564157488BEC"},
    {0x3f7c580,"488B0D89775606488B05327756064885"},
    {0x3d4b200,"48895C2408574883EC208BDA488BF9E8"},
    {0x3a4c000,"40534883EC20488BD9E852DA92FF4885"},
    {0x3f1ae20,"488B8130010000C3CCCCCCCCCCCCCCCC"},
    {0x3b7f430,"488BC4554154415541564157488BEC48"},
    {0x31e01c0,"40534883EC20488BD94885C9741B488B"},
    {0x3ce3fb0,"48895C241048896C2418488974242057"},
    {0x3f04a70,"4889742410574883EC20488BF1488BFA"},
    {0x3ef9de0,"488B81D0060000C3CCCCCCCCCCCCCCCC"},
    {0x3d561d0,"8B817C9E0000C3CCCCCCCCCCCCCCCCCC"},
    {0x3c7df40,"4883EC284881C1284200004C8D442430"},
    {0x3c762c0,"4883EC28488B01FF90D80F00004C8D44"},
    {0x3d5bd40,"E98B83E7FFCCCCCCCCCCCCCCCCCCCCCC"},
    {0x3c7c1d0,"488BC1C3CCCCCCCCCCCCCCCCCCCCCCCC"},
    {0x3d5bb40,"488BC1C3CCCCCCCCCCCCCCCCCCCCCCCC"},
    {0x3e43974,"488B3BE8048C13004C8BC041B10133D2488BCBFF97180A0000"},
    {0x33e9cbf,"E82CF9F8FF"},
    {0x3a487e7,"E8E4360000"}
    ,{0x3bd5a90,"8B810C01000023C23BC20F94C0C3CCCC"}
    ,{0x3bd40d0,"4883EC284881C1140100004C8D442430"}
    ,{0x3e4d750,"40555356574154415541564157488DAC"}
    ,{0x3e4e450,"4889742410574883EC20488B01488BF2"}
    ,{0x4725820,"48895C2418555741564883EC20488B01"}
    ,{0x472594b,"E9007E72FF"}
    ,{0x51fbf20,"40534883EC2080790800488BD90F84BF"}
    ,{0x51fbfc8,"488B8B201300004C8D8315010000BA00010000488B01FF5048"}
    ,{0x3cb8470,"40534883EC20488BD9895424384881C1"}
    ,{0x3cb7e10,"48895C24085556574154415541564157"}
    ,{0x3cb82f0,"4053554155415641574883EC40450FB6"}
    ,{0x3a4c49d,"488B054CA77E064883C4205BC3"}
    ,{0x2fa47a0,"488B81A8000000C3CCCCCCCCCCCCCCCC"}
    ,{0x3f1b3f0,"488B81D0000000C3CCCCCCCCCCCCCCCC"}
    ,{0x3f1b430,"488B8128010000C3CCCCCCCCCCCCCCCC"}
    ,{0x3e70ba0,"488B8198010000C3CCCCCCCCCCCCCCCC"}
    ,{0x3bd3850,"488B8138010000C3CCCCCCCCCCCCCCCC"}
    ,{0x2d78f20,"8B8168190000C3CCCCCCCCCCCCCCCCCC"}
    ,{0x3f29560,"8B81380100008981041000008B813C01"}
    ,{0x3e6e5e0,"488B4118482B411048C1F803C3CCCCCC"}
    ,{0x3e6d9b0,"4883EC284C8B4110488B4118492BC048"}
    ,{0x3bd2d80,"8B8110010000C3CCCCCCCCCCCCCCCCCC"}
    ,{0x3c2e050,"40534883EC20488BD94C8D4424304881C1D40D0000488BC1"}
    ,{0x3c2e600,"40534883EC20488BD94C8D4424304881C1D40D0000488BC1"}
    ,{0x3c0b8c0,"48895C24084889742410574883EC20488BF1E87927020048"}
    ,{0x3c2c0f0,"483B0DD17B8B060F848304350033C0C3"}
    ,{0x3e7fb30,"488B41084885C07504488D4118C3"}
    ,{0x3de6370,"8B81F80C0000C3"}
    ,{0x3de7a20,"48895C240848896C241848897424205741544155415641574883EC50488BF24C8BF9"}
};
/* UI incompatibility disables this optional sink, retaining playtest features
 * and the file log. These signatures are independently checked on the AF image. */
static const Signature ui_signatures[]={
    {0x4053400,"48895C2408574881ECA0000000488BF9"},
    {0x4053240,"48895C2408574881ECB0000000488BDA"},
    {0x4053310,"488B8FB0030000"},
    {0x3614d85,"89432048C743241E000000"},
    {0x496ed90,"488B8190000000C3"}
};
/* Optional, readonly audio diagnostics. A mismatch must not prevent feature
 * installation. Getter/field instructions pin an inline object, byte gates,
 * signed-int caches/baselines and the signed-short configuration array. */
static const Signature audio_signatures[]={
    {0x5053412,"488D0537724E05"},
    {0x5056eba,"80B9B831000000"},
    {0x5056ecc,"80B9F032000000"},
    {0x5056ede,"8991D0300000"},
    {0x5056e46,"8991D4300000"},
    {0x5056fab,"8991D8300000"},
    {0x50570d0,"8991DC310000C3"},
    {0x50570e0,"8991D83100008991E0310000C3"},
    {0x50570f0,"8991D4310000C3"},
    {0x5057023,"80BB7009000000"},
    {0x5057005,"488B8B90090000"},
    {0x505f01a,"80790400"},
    {0x505f02d,"C64304018903"},
    {0x50569fb,"C6430400"},
    {0x36c7212,"488D05477FB506"},
    {0x36c7d7e,"488D8ED80000008BD3E874B2B8010FBFC8"},
    {0x5253000,"81FAB900000077084863C20FB70441C3"},
    {0x36c07da,"C7442428640000008D5701897C2420448D4F64488BCB448D4704E847FDFFFF"},
    {0x36c07f9,"8D5701C744242864000000448D4F64897C2420448D4705488BCBE828FDFFFF"},
    {0x36c0818,"8D5701C744242864000000448D4F64897C2420448D4719488BCBE809FDFFFF"}
};
static unsigned hex_digit(char c){return c>='A'?10u+(unsigned)(c-'A'):(unsigned)(c-'0');}
static int matches(const Signature *s){
    for(size_t i=0;s->hex[2*i];i++)if(g_base[s->rva+i]!=(hex_digit(s->hex[2*i])*16+hex_digit(s->hex[2*i+1])))return 0;
    return 1;
}
static int vslot(void *object,size_t slot,uint32_t expected){return object && VFN(void *,object,slot)==g_base+expected;}
static void ui_log_failure(void *context,DWORD error){
    (void)context;char message[160];
    snprintf(message,sizeof(message),"[游戏日志] 原生显示异常 0x%08lX，已停止游戏内输出；功能及文件日志继续保留。",(unsigned long)error);
    write_log_text(message);
}
static __declspec(noinline) void *ui_log_ready(void *context){
    (void)context;
    void *manager=READ(void *,g_base+0xa236fe8);if(!manager)return NULL;
    void *chat=READ(void *,(uint8_t *)manager+0x90);
    if(!chat || READ(void *,chat)!=g_base+0x802a4f0)return NULL;
    void *pages=READ(void *,(uint8_t *)chat+0x3b0);
    if(!pages || READ(void *,pages)!=g_base+0x802a7b8 ||
       !READ(uint8_t,(uint8_t *)pages+0x240) || !READ(void *,(uint8_t *)pages+0x250))return NULL;
    return chat;
}
static __declspec(noinline) void ui_log_append(void *context,void *target,const uint16_t *text){
    (void)context;
    _Static_assert(sizeof(wchar_t)==sizeof(uint16_t),"Native chat requires Windows UTF16");
    FN(void (*)(void *,const wchar_t *),0x4053400)(target,(const wchar_t *)text);
}
static __declspec(noinline) void init_ui_log(void){
    for(size_t i=0;i<sizeof(ui_signatures)/sizeof(ui_signatures[0]);i++){
        if(!matches(&ui_signatures[i])){
            InterlockedExchange(&g_ui_log.disabled,1);
            char message[160];snprintf(message,sizeof(message),"[游戏日志] 入口签名不匹配，RVA=%X；继续保留文件日志。",ui_signatures[i].rva);
            write_log_text(message);return;
        }
    }
}
static void stop_audio_trace(const char *reason,DWORD detail){
    if(!qt_audio_trace_stop(&g_audio_trace))return;
    char message[256];
    snprintf(message,sizeof(message),"[音频] 只读诊断已停止：%s，detail=0x%08lX；其他功能继续保留。",reason,(unsigned long)detail);
    write_log_text(message);
}
static __declspec(noinline) void init_audio_trace(void){
    const IMAGE_DOS_HEADER *dos=(const IMAGE_DOS_HEADER *)g_base;
    const IMAGE_NT_HEADERS64 *nt=(const IMAGE_NT_HEADERS64 *)(g_base+dos->e_lfanew);
    if(nt->OptionalHeader.SizeOfImage<QT_AUDIO_MANAGER_RVA+0x32f1u){stop_audio_trace("对象超出映像范围",0);return;}
    for(size_t i=0;i<sizeof(audio_signatures)/sizeof(audio_signatures[0]);i++){
        if(!matches(&audio_signatures[i])){stop_audio_trace("字段签名不匹配",audio_signatures[i].rva);return;}
    }
}
static void bind_audio_window(HWND window){
    /* The loader posts to the verified main HWND. Bind that exact message
     * target before hooks are installed; another window in this PID is not
     * a replacement. Direct-entry installs retain window_known=0. */
    if(g_installed || g_audio_window || !window)return;
    DWORD owner=0,thread=GetWindowThreadProcessId(window,&owner);
    if(thread!=GetCurrentThreadId() || owner!=GetCurrentProcessId() || !IsWindow(window) ||
       !IsWindowVisible(window) || GetAncestor(window,GA_ROOT)!=window || GetWindow(window,GW_OWNER))return;
    g_audio_window=window;g_audio_window_thread=thread;
}
static __declspec(noinline) void read_audio_snapshot(QuickTestAudioSnapshot *snapshot,uint32_t mode){
    /* Separate frame: the caller's SEH protects every native read even with
     * optimized code. No game function is invoked and no target field is
     * assigned. Volatile reads capture each requested field once. */
    const uint8_t *manager=g_base+QT_AUDIO_MANAGER_RVA;
#define AUDIO_READ(type,address) (*(const volatile type *)(address))
    snapshot->scene=mode;snapshot->map=g_state.map;
    snapshot->main_window=(uintptr_t)g_audio_window;
    snapshot->window_thread=g_audio_window_thread;
    DWORD owner=0,thread=g_audio_window?GetWindowThreadProcessId(g_audio_window,&owner):0;
    snapshot->window_known=(uint8_t)(g_audio_window && thread==g_audio_window_thread &&
        owner==GetCurrentProcessId() && IsWindow(g_audio_window) &&
        GetAncestor(g_audio_window,GA_ROOT)==g_audio_window && !GetWindow(g_audio_window,GW_OWNER));
    snapshot->foreground_window=(uintptr_t)GetForegroundWindow();
    snapshot->foreground=(uint8_t)qt_audio_foreground(snapshot->window_known,snapshot->main_window,snapshot->foreground_window);
    snapshot->initialized=AUDIO_READ(uint8_t,manager+0x31b8);
    snapshot->active=AUDIO_READ(uint8_t,manager+0x32f0);
    snapshot->cached_sfx=AUDIO_READ(int32_t,manager+0x30d0);
    snapshot->cached_third=AUDIO_READ(int32_t,manager+0x30d4);
    snapshot->cached_bgm=AUDIO_READ(int32_t,manager+0x30d8);
    snapshot->baseline_bgm=AUDIO_READ(int32_t,manager+0x31d4);
    snapshot->baseline_sfx=AUDIO_READ(int32_t,manager+0x31d8);
    snapshot->baseline_third=AUDIO_READ(int32_t,manager+0x31dc);
    snapshot->baseline_aux_sfx=AUDIO_READ(int32_t,manager+0x31e0);
    snapshot->bgm_gate=AUDIO_READ(uint8_t,manager+0x970);
    snapshot->channel_handle=AUDIO_READ(uint64_t,manager+0x990); /* opaque; never dereferenced */
    snapshot->timer_deadline=AUDIO_READ(uint32_t,manager);
    snapshot->timer_pending=AUDIO_READ(uint8_t,manager+4);
    snapshot->config_sfx=AUDIO_READ(int16_t,g_base+QT_AUDIO_CONFIG_SFX_RVA);
    snapshot->config_third=AUDIO_READ(int16_t,g_base+QT_AUDIO_CONFIG_THIRD_RVA);
    snapshot->config_bgm=AUDIO_READ(int16_t,g_base+QT_AUDIO_CONFIG_BGM_RVA);
#undef AUDIO_READ
}
static void trace_audio(uint32_t mode){
    uint64_t now=GetTickCount64();if(!qt_audio_trace_due(&g_audio_trace,now))return;
    QuickTestAudioSnapshot sample={0};DWORD error=0;
    __try{read_audio_snapshot(&sample,mode);}
    __except(EXCEPTION_EXECUTE_HANDLER){error=GetExceptionCode();}
    if(error){stop_audio_trace("原生字段读取异常",error);return;}
    if(!qt_audio_trace_changed(&g_audio_trace,&sample))return;
    char message[1000];
    snprintf(message,sizeof(message),
        "[音频] 只读 tick=%llu scene=%lu map=%lu main=%p main_thread=%lu main_known=%u foreground=%u foreground_hwnd=%p initialized=%u active=%u cached(sfx/third/bgm)=%ld/%ld/%ld config(sfx/third/bgm)=%d/%d/%d config_valid_mask=%u baseline(bgm/sfx/third/aux)=%ld/%ld/%ld/%ld bgm_gate=%u channel=0x%016llX timer_pending=%u timer_deadline=%lu",
        (unsigned long long)now,(unsigned long)sample.scene,(unsigned long)sample.map,(void *)sample.main_window,
        (unsigned long)sample.window_thread,(unsigned)sample.window_known,(unsigned)sample.foreground,(void *)sample.foreground_window,
        (unsigned)sample.initialized,(unsigned)sample.active,(long)sample.cached_sfx,(long)sample.cached_third,(long)sample.cached_bgm,
        (int)sample.config_sfx,(int)sample.config_third,(int)sample.config_bgm,qt_audio_config_valid(&sample),
        (long)sample.baseline_bgm,(long)sample.baseline_sfx,(long)sample.baseline_third,(long)sample.baseline_aux_sfx,
        (unsigned)sample.bgm_gate,(unsigned long long)sample.channel_handle,(unsigned)sample.timer_pending,(unsigned long)sample.timer_deadline);
    write_log_text(message); /* Never send diagnostic state to game chat. */
}
static uint32_t slot_rva(void *object,size_t slot){
    uintptr_t address=(uintptr_t)VFN(void *,object,slot),base=(uintptr_t)g_base;
    return address>=base && address-base<=UINT32_MAX?(uint32_t)(address-base):0;
}
static int kill_failure(uint16_t key,const char *stage){log_line("[秒杀] 对象校验失败：actor=%u，阶段=%s",key,stage);return -1;}
static uint32_t scene_mode(void){void *scene=FN(void *(*)(void),0x33795f0)();return scene?g_scene_original(scene):0;}
static void *local_player(void){return FN(void *(*)(void),0x3f7c580)();}
static void *local_town_actor(void){return READ(void *,g_base+0xa4e3cc8);}
static int own_town_actor(void *actor){
    void *current=local_town_actor();
    if(!actor || actor!=current)return 0;
    return qt_town_owner((uintptr_t)actor,(uintptr_t)current,
        (uintptr_t)READ(void *,actor),(uintptr_t)(g_base+0x7fd5370)) &&
        vslot(actor,0x8e8,0x3c2c0f0) && vslot(actor,0x660,0x3c35190);
}
static int local_parameter(void *parameter){
    void *player=local_player();
    if(!player || !vslot(player,0xf88,0x3d4b200))return 0;
    return parameter==VFN(void *(*)(void *,int),player,0xf88)(player,3);
}
typedef struct {
    uint16_t key;
    int profile,getters_valid;
    void *actor,*canonical,*owner;
    int32_t player_team,actor_team;
} QuickTestNativeKill;
static uint8_t native_enemy_relation(void *context){
    QuickTestNativeKill *target=context;
    /* Verified Win64 ABI: RCX=source player, RDX=target, AL=hostility.
     * Keep native relationship overrides and immunity decisions. */
    return VFN(uint8_t (*)(void *,void *),target->canonical,0x8f0)(target->canonical,target->actor);
}
static int probe_native_target(void *context){
    QuickTestNativeKill *target=context;
    if(target->actor==target->canonical)return QT_TARGET_PROTECTED;
    target->getters_valid=vslot(target->canonical,0x8c0,0x3de6370) &&
        vslot(target->canonical,0x8f0,0x3de7a20) &&
        vslot(target->actor,0x8c0,0x3de6370) && vslot(target->actor,0x8f0,0x3de7a20);
    if(!target->getters_valid)return QT_TARGET_UNKNOWN;
    target->player_team=VFN(int32_t (*)(void *),target->canonical,0x8c0)(target->canonical);
    target->actor_team=VFN(int32_t (*)(void *),target->actor,0x8c0)(target->actor);
    return qt_target_relation(target->getters_valid,target->player_team,target->actor_team,native_enemy_relation,target);
}
static int apply_native_kill(void *context){
    QuickTestNativeKill *target=context;
    void *actor=target->actor,*canonical=target->canonical,*owner=target->owner;
    uint16_t key=target->key;
    if(target->profile==QT_ACTOR_PROXY){
        void *controller=READ(void *,(uint8_t *)actor+0xbf50);
        if(!controller || READ(void *,(uint8_t *)controller+0x68)!=actor)return kill_failure(key,"代理怪物控制器");
        /* Run attribution only after the live hostile-target guard. */
        FN(void (*)(void *,void *),0x3f04a70)(controller,canonical);
        void *associated=FN(ObjectGetter,0x3ef9de0)(controller);
        if(associated!=canonical || !vslot(associated,0x780,0x3d5bb40) ||
           VFN(ObjectGetter,associated,0x780)(associated)!=owner)return kill_failure(key,"代理怪物击杀归属");
    }
    /* Ordinary monsters set ownership themselves. Never read player-only
     * BF50/0x22b8 on their shorter objects/vtables. */
    VFN(HpSetter,actor,0xa18)(actor,0,canonical,1);
    return VFN(HpGetter,actor,0xa20)(actor)==0?1:kill_failure(key,"原生生命值更新");
}
static int kill_actor(uint16_t key){
    void *player=local_player();
    if(!player)return 0;
    if(!vslot(player,0x4e8,0x3c7c1d0) || !vslot(player,0x780,0x3d5bb40))return kill_failure(key,"玩家类型");
    void *canonical=VFN(ObjectGetter,player,0x4e8)(player);
    if(canonical!=player)return kill_failure(key,"玩家规范对象");
    void *owner=VFN(ObjectGetter,canonical,0x780)(canonical);
    if(!owner)return kill_failure(key,"玩家归属对象");
    uint32_t owner_key=FN(KeyGetter,0x3d561d0)(owner);
    if(!owner_key || owner_key>=UINT16_MAX)return kill_failure(key,"玩家网络标识");
    void *scene=FN(void *(*)(void),0x33795f0)();if(!scene)return -1;
    void *wrapper=FN(void *(*)(void *),0x3a4c000)(scene);if(!wrapper)return -1;
    void *world=FN(void *(*)(void *),0x3f1ae20)(wrapper);if(!world)return -1;
    void *actor=FN(void *(*)(void *,uint32_t,uint32_t,void **),0x3b7f430)(world,0x211,key,NULL);
    if(!actor)return 0;
    uint32_t type=slot_rva(actor,0x80),key_getter=slot_rva(actor,0xf8),dead=slot_rva(actor,0x8c8),hp=slot_rva(actor,0xa20),setter=slot_rva(actor,0xa18);
    int profile=qt_actor_profile(type,key_getter,dead,hp,setter);
    if(!profile){
        log_line("[秒杀] 跳过未支持的对象：actor=%u，type=%X，key=%X，dead=%X，hp=%X，setter=%X",key,type,key_getter,dead,hp,setter);return 3;
    }
    if(FN(void *(*)(void *),0x31e01c0)(actor)!=actor)return kill_failure(key,"怪物原生类型");
    if(VFN(KeyGetter,actor,0xf8)(actor)!=key)return kill_failure(key,"怪物网络标识");
    if(VFN(DeathGetter,actor,0x8c8)(actor) || VFN(HpGetter,actor,0xa20)(actor)<=0)return 2;
    QuickTestNativeKill target={.key=key,.profile=profile,.actor=actor,.canonical=canonical,.owner=owner,
        .player_team=INT32_MIN,.actor_team=INT32_MIN};
    /* A network room row or bootstrap snapshot is never permission to kill.
     * Resolve and probe the live actor before BOTH attribution and HP writes. */
    int result=qt_guarded_kill(&target,probe_native_target,apply_native_kill);
    if(result==QT_KILL_PROTECTED || result==QT_KILL_UNCLASSIFIED)
        log_line("[秒杀] 保留对象：actor=%u，profile=%d，player_team=%ld，actor_team=%ld，getters=%d，reason=%s",
            key,profile,(long)target.player_team,(long)target.actor_team,target.getters_valid,
            result==QT_KILL_PROTECTED?"非敌对":"阵营或原生关系未确认");
    return result;
}
static void process_hotkeys(uint32_t mode){
    /* Only the verified scene-update consumer owns feature state. The input
     * producer records two toggle parities from the samples it consumes. */
    unsigned pending=(unsigned)InterlockedExchange(&g_pending_hotkeys,0);
    if(g_input_failed){
        g_state.kill_enabled=0;g_state.speed_enabled=0;
        InterlockedExchange(&g_kill,0);InterlockedExchange(&g_speed,0);InterlockedExchange(&g_speed_refresh,0);
        return;
    }
    if(!g_kill)g_state.kill_enabled=0;
    if(!g_speed)g_state.speed_enabled=0;
    unsigned changed=qt_apply_hotkeys(&g_state,pending);
    if(changed&QT_HOTKEY_KILL){
        InterlockedExchange(&g_kill,g_state.kill_enabled);
        log_line(g_state.kill_enabled?"[秒杀] 开启：仅秒杀已确认敌对的怪物，保留友方与未确认对象（加载完成后生效）":"[秒杀] 关闭：停止自动秒杀");
    }
    if(changed&QT_HOTKEY_SPEED){
        InterlockedExchange(&g_speed,g_state.speed_enabled);
        if(g_state.speed_enabled)log_line("[移速] 开启：城镇移速 ×%d，副本移速 ×%d",QT_TOWN_SPEED_MULTIPLIER,QT_DUNGEON_SPEED_MULTIPLIER);
        else log_line("[移速] 关闭：恢复原始移速");
        InterlockedExchange(&g_speed_log,1);
        InterlockedExchange(&g_speed_refresh,1);
        g_last_scene=-1;
    }
    if(g_state.speed_enabled && (int)mode!=g_last_scene){
        log_line("[移速] 当前场景：%s，移速倍率 ×%d",mode==1?"城镇":mode==3?"副本":"其他",qt_scene_speed_multiplier((int)mode));
        g_last_scene=(int)mode;
        InterlockedExchange(&g_speed_log,1);
        InterlockedExchange(&g_speed_refresh,1);
    }
}
static void process_room(uint32_t mode){
    if(g_input_failed || !qt_can_kill(&g_state,(int)mode) || g_lost)return;
    if(g_room_thread!=GetCurrentThreadId()){
        if(!g_room_logged){log_line("[秒杀] 当前房间未处理：网络房间事件与场景更新线程不一致");g_room_logged=1;}return;
    }
    LONG epoch=g_epoch;uint64_t started=GetTickCount64();unsigned triggered=0,skipped=0,protected=0;
    for(size_t i=0;i<g_state.count;i++){
        if(g_input_failed || epoch!=g_epoch || g_lost || !g_kill)break;
        if(g_state.handled[i])continue;
        int result=kill_actor(g_state.keys[i]);
        if(result<0){g_state.kill_enabled=0;InterlockedExchange(&g_kill,0);log_line("[秒杀] 自动关闭：怪物或玩家原生对象校验失败，actor=%u",g_state.keys[i]);break;}
        if(result){g_state.handled[i]=1;if(result==1)triggered++;if(result==3 || result==QT_KILL_UNCLASSIFIED)skipped++;if(result==QT_KILL_PROTECTED)protected++;}
        if(GetTickCount64()-started>=8)break;
    }
    if(triggered)log_line("[秒杀] 房间 map=%u：已触发 %u 只怪物秒杀，死亡上报由原生流程完成",g_state.map,triggered);
    if(protected)log_line("[秒杀] 本房保留 %u 个非敌对对象，不修改生命值与击杀归属。",protected);
    if(skipped)log_line("[秒杀] 本房跳过 %u 个类型或敌我关系未确认对象，详情见文件日志。",skipped);
}
static __declspec(noinline) int read_bootstrap_identity(QuickTestRoomIdentity *identity){
    void *scene=READ(void *,g_base+0xa236bf0);
    if(!scene || READ(void *,scene)!=g_base+0x871fc00 || !vslot(scene,0xd8,0x2fa47a0))return 0;
    void *wrapper=READ(void *,(uint8_t *)scene+0xa8);if(!wrapper)return 0;
    void *controller=READ(void *,(uint8_t *)wrapper+0xd0),*group=READ(void *,(uint8_t *)wrapper+0x128);
    if(!controller || !group || !READ(void *,(uint8_t *)wrapper+0x130))return 0;
    if(READ(void *,(uint8_t *)group+0x198)!=wrapper || READ(void *,(uint8_t *)controller+0x138)!=group)return 0;
    /* This field is a pending C45 move request, not a load-complete flag.
     * A captured successful ACK37 supplies the load-complete evidence. */
    if(READ(uint8_t,(uint8_t *)controller+0x2a70))return 0;
    *identity=(QuickTestRoomIdentity){(uintptr_t)scene,(uintptr_t)wrapper,(uintptr_t)controller,(uintptr_t)group,
        READ(uintptr_t,(uint8_t *)group+0x10),READ(uintptr_t,(uint8_t *)group+0x18),
        READ(uint32_t,(uint8_t *)controller+0x1968),READ(int32_t,(uint8_t *)wrapper+0x138),READ(int32_t,(uint8_t *)wrapper+0x13c)};
    return qt_bootstrap_identity_valid(identity);
}
static __declspec(noinline) int read_bootstrap_room(QuickTestRoomSnapshot *snapshot,QuickTestRoomIdentity *after){
    if(!read_bootstrap_identity(&snapshot->identity))return 0;
    const QuickTestRoomIdentity *identity=&snapshot->identity;
    size_t count=(identity->end-identity->begin)/sizeof(void *);snapshot->count=0;
    void *player=local_player();
    if(!player || !vslot(player,0x4e8,0x3c7c1d0) || VFN(ObjectGetter,player,0x4e8)(player)!=player)return 0;
    /* Enumerate only this room's native owner vector. Other world groups and
     * actors that have not reached this group are outside the bootstrap. */
    for(size_t i=0;i<count;i++){
        void *actor=READ(void *,identity->begin+i*sizeof(void *));if(!actor)continue;
        if(!vslot(actor,0xf0,0x3bd2d80) || !vslot(actor,0x80,0x3bd5a90))continue;
        uint32_t family=READ(uint32_t,(uint8_t *)actor+0x110);if(family!=0x211)continue;
        int profile=qt_actor_profile(slot_rva(actor,0x80),slot_rva(actor,0xf8),slot_rva(actor,0x8c8),slot_rva(actor,0xa20),slot_rva(actor,0xa18));
        if(!qt_bootstrap_monster(family,READ(uintptr_t,(uint8_t *)actor+0x138)==identity->group,profile))continue;
        QuickTestNativeKill target={.profile=profile,.actor=actor,.canonical=player};
        if(probe_native_target(&target)!=QT_TARGET_HOSTILE)continue;
        if(snapshot->count==QT_MAX_ACTORS)return 0;
        uint32_t key=VFN(KeyGetter,actor,0xf8)(actor);
        if(key<402 || key>=UINT16_MAX)return 0;
        snapshot->keys[snapshot->count++]=(uint16_t)key;
    }
    return read_bootstrap_identity(after);
}
static void bootstrap_room(uint32_t mode){
    if(!g_kill || g_input_failed || mode!=3 || g_state.map)return;
    if(!qt_bootstrap_allowed(&g_bootstrap,&g_state,(uint32_t)g_epoch,GetCurrentThreadId(),(int)mode,g_lost)){
        if(g_room_wait_reason!=1){
            log_line("[秒杀] 等待房间数据：尚无可用房间通知和同线程加载完成确认；下次换房会重新获取");g_room_wait_reason=1;
        }
        return;
    }
    uint64_t now=GetTickCount64();if(now-g_bootstrap_polled<250)return;g_bootstrap_polled=now;
    QuickTestRoomSnapshot snapshot={0};QuickTestRoomIdentity after={0};int valid=0;
    /* The adapter is a separate frame so SEH also covers asynchronous native
     * memory faults. A failed snapshot cannot authorize any actor mutation. */
    __try{valid=read_bootstrap_room(&snapshot,&after);}
    __except(EXCEPTION_EXECUTE_HANDLER){InterlockedExchange(&g_lost,1);g_bootstrap.ack=0;log_line("[秒杀] 当前房间补取停止：原生对象读取异常，等待下次房间通知");return;}
    if(valid && qt_bootstrap_commit(&g_bootstrap,&g_state,&snapshot,&after,(uint32_t)g_epoch,GetCurrentThreadId(),(int)mode,g_lost)){
        g_room_thread=GetCurrentThreadId();g_room_logged=0;g_room_wait_reason=0;
        log_line("[秒杀] 已补取当前房间：map=%u，坐标=(%u,%u)，怪物=%u；加载完成确认已接收",g_state.map,g_state.x,g_state.y,(unsigned)g_state.count);
    }else if(g_room_wait_reason!=2){log_line("[秒杀] 等待当前房间对象稳定：加载确认已到，场景/房间归属或快照尚未通过校验");g_room_wait_reason=2;}
}
static __declspec(noinline) void drain_events(void){
    QuickTestEvent event;
    for(unsigned i=0;i<QT_EVENT_CAPACITY;i++){
        AcquireSRWLockExclusive(&g_events_lock);
        int present=qt_event_pop(&g_events,&event);
        ReleaseSRWLockExclusive(&g_events_lock);
        if(!present)break;
        if((LONG)event.epoch!=g_epoch)continue;
        int observed=qt_frame(&g_state,event.bytes,event.length);
        if(observed==29){g_room_thread=event.thread;g_room_logged=0;g_room_wait_reason=0;g_bootstrap.ack=0;InterlockedExchange(&g_lost,0);}
        else if(observed==-29){InterlockedExchange(&g_lost,1);log_line("[秒杀] 房间数据校验失败，不执行秒杀");}
        else if(observed==37){qt_bootstrap_ack(&g_bootstrap,&g_state,event.epoch,event.thread);}
        else if(observed){g_bootstrap.ack=0;g_room_wait_reason=0;}
    }
}
/* Keep guarded memory reads in a separate frame: Clang SEH cannot reliably
 * cover same-frame asynchronous faults. Tests exercise this call boundary. */
static __declspec(noinline) void refresh_town_speed(void){
    void *actor=local_town_actor();
    if(!actor || !own_town_actor(actor))return;
    /* Native town tick requires a world owner. The local-party backlink
     * guards late creation/destruction before actively refreshing physics. */
    void *reference=READ(void *,(uint8_t *)actor+0xc98);
    if(!reference || READ(void *,(uint8_t *)reference+0x6c8)!=actor ||
       !READ(void *,(uint8_t *)actor+0x138) || !READ(void *,(uint8_t *)actor+0x120))return;
    int32_t x=g_town_speed_original[0](actor),y=g_town_speed_original[1](actor);
    FN(void (*)(void *),0x3c0b8c0)(actor);
    InterlockedExchange(&g_speed_refresh,0);
    log_line("[移速] 已刷新原生运动：场景=1，城镇角色横轴=%ld→%ld，纵轴=%ld→%ld",
        (long)x,(long)qt_town_speed(x,g_speed!=0,1,1),(long)y,(long)qt_town_speed(y,g_speed!=0,1,1));
}
static __declspec(noinline) void refresh_speed(uint32_t mode){
    if(g_input_failed || !g_speed_refresh || (mode!=1 && mode!=3))return;
    if(mode==1){refresh_town_speed();return;}
    void *player=local_player();
    if(!player || !READ(void *,(uint8_t *)player+0x120))return;
    if(!vslot(player,0xf88,0x3d4b200) || !vslot(player,0x16c0,0x3cb8470) || !vslot(player,0x1400,0x3cb7e10)){
        InterlockedExchange(&g_speed_refresh,0);g_state.speed_enabled=0;InterlockedExchange(&g_speed,0);
        log_line("[移速] 自动关闭：运动刷新对象类型不支持");return;
    }
    int32_t x=READ(int32_t,(uint8_t *)player+0x4308),y=READ(int32_t,(uint8_t *)player+0x430c);
    if(x<0 || x>4 || y<0 || y>4)return;
    void *parameter=VFN(void *(*)(void *,int),player,0xf88)(player,3);if(!parameter)return;
    int32_t original=g_speed_original(parameter),applied=qt_speed(original,g_speed!=0,(int)mode,1);
    if(original<=0)return;
    /* Use normal engine cache/physics setters, preserving direction. Its
     * usual notification can skip unchanged directions with nonzero velocity,
     * so explicitly recalculate both axes when our multiplier changes. */
    VFN(void (*)(void *,int32_t),player,0x16c0)(player,applied);
    uint8_t diagonal=(uint8_t)(x!=4 && y!=4);
    VFN(void (*)(void *,int32_t,int32_t,uint8_t,uint8_t),player,0x1400)(player,0,x,diagonal,0);
    VFN(void (*)(void *,int32_t,int32_t,uint8_t,uint8_t),player,0x1400)(player,1,y,diagonal,0);
    InterlockedExchange(&g_speed_refresh,0);
    log_line("[移速] 已刷新原生运动：场景=%lu，原值=%ld，应用值=%ld，方向=(%ld,%ld)",(unsigned long)mode,(long)original,(long)applied,(long)x,(long)y);
}
static __declspec(noinline) void process_actions(uint32_t mode){drain_events();process_hotkeys(mode);refresh_speed(mode);bootstrap_room(mode);process_room(mode);}
static uint32_t scene_hook(void *scene){
    uint32_t mode=g_scene_original(scene);
    uintptr_t caller=(uintptr_t)__builtin_return_address(0)-(uintptr_t)g_base;
    /* Verified scene Update callers. Do not mutate actors from arbitrary
     * render/audio/loader calls to the same getter. */
    if(g_reentry || (caller!=0x3a487ec && caller!=0x264745d) || !g_installed)return mode;
    if(InterlockedCompareExchange(&g_gate,1,0))return mode;
    g_reentry=1;
    __try{process_actions(mode);}
    __except(EXCEPTION_EXECUTE_HANDLER){g_state.kill_enabled=0;g_state.speed_enabled=0;InterlockedExchange(&g_pending_hotkeys,0);InterlockedExchange(&g_kill,0);InterlockedExchange(&g_speed,0);InterlockedExchange(&g_speed_refresh,0);log_line("[插件] 功能自动关闭：原生调用异常 0x%08lX",(unsigned long)GetExceptionCode());}
    /* This diagnostic owns its exception handling, outside the feature
     * handler: a bad audio read must not switch off either playtest feature. */
    trace_audio(mode);
    if(mode==1 || mode==3)qt_ui_bridge_drain(&g_ui_log,GetTickCount64(),ui_log_ready,ui_log_append,ui_log_failure,NULL);
    g_reentry=0;InterlockedExchange(&g_gate,0);return mode;
}
static __declspec(noinline) int32_t scaled_speed(void *parameter,int32_t original){
    int own=local_parameter(parameter),mode=(int)scene_mode();
    int32_t scaled=qt_speed(original,1,mode,own);
    if(own && scaled!=original && InterlockedExchange(&g_speed_log,0))log_line("[移速] 原生读取已放大：场景=%d，原值=%ld，应用值=%ld",mode,(long)original,(long)scaled);
    return scaled;
}
static int32_t speed_hook(void *parameter){
    int32_t original=g_speed_original(parameter);
    if(!g_installed || g_input_failed || !g_speed || g_reentry)return original;
    int32_t result=original;g_reentry=1;
    __try{result=scaled_speed(parameter,original);}
    __except(EXCEPTION_EXECUTE_HANDLER){InterlockedExchange(&g_speed,0);log_line("[移速] 自动关闭：原生移速对象校验异常");}
    g_reentry=0;return result;
}
static __declspec(noinline) int32_t scaled_town_speed(void *actor,int32_t original,unsigned axis){
    int own=own_town_actor(actor),mode=(int)scene_mode();
    int32_t result=qt_town_speed(original,1,mode,own);
    if(result!=original && InterlockedExchange(&g_speed_log,0))
        log_line("[移速] 原生读取已放大：场景=1，城镇轴=%u，原值=%ld，应用值=%ld",axis,(long)original,(long)result);
    return result;
}
static int32_t town_speed_hook(unsigned axis,void *actor){
    int32_t original=g_town_speed_original[axis](actor);
    if(!g_installed || g_input_failed || !g_speed || g_town_speed_reentry)return original;
    int32_t result=original;g_town_speed_reentry=1;
    __try{result=scaled_town_speed(actor,original,axis);}
    __except(EXCEPTION_EXECUTE_HANDLER){InterlockedExchange(&g_speed,0);log_line("[移速] 自动关闭：城镇运动对象校验异常");}
    g_town_speed_reentry=0;return result;
}
static int32_t town_speed_x_hook(void *actor){return town_speed_hook(0,actor);}
static int32_t town_speed_y_hook(void *actor){return town_speed_hook(1,actor);}
static __declspec(noinline) void capture_keyboard_sample(uint8_t *buffer){
    DWORD foreground=0;GetWindowThreadProcessId(GetForegroundWindow(),&foreground);
    QuickTestInputResult sample=qt_sample_input(&g_input_latch,buffer,foreground==GetCurrentProcessId(),1);
    if(sample.pressed)InterlockedXor(&g_pending_hotkeys,(LONG)sample.pressed);
}
static HRESULT keyboard_sample_hook(void *device,DWORD bytes,void *buffer){
    /* Preserve the COM method and its HRESULT. The native update can fail in
     * Acquire/Poll before this call, or GetDeviceState itself can fail; neither
     * leaves a fresh buffer. Do not treat filtered zeroes as a key release. */
    HRESULT result=VFN(KeyboardSample,device,0x48)(device,bytes,buffer);
    if(result<0 || bytes!=QT_INPUT_BYTES || !g_installed || g_input_failed)return result;
    __try{capture_keyboard_sample(buffer);}
    __except(EXCEPTION_EXECUTE_HANDLER){InterlockedExchange(&g_input_failed,1);InterlockedExchange(&g_pending_hotkeys,0);InterlockedExchange(&g_kill,0);InterlockedExchange(&g_speed,0);InterlockedExchange(&g_speed_refresh,0);log_line("[插件] 功能关闭：快捷键样本异常 0x%08lX",(unsigned long)GetExceptionCode());}
    return result;
}
static void keyboard_hook(void *keyboard){
    /* Observe focus even when native acquisition fails and the sample hook is
     * never reached. Returning with a held key must not become a new press. */
    if(g_installed && !g_input_failed){
        DWORD foreground=0;GetWindowThreadProcessId(GetForegroundWindow(),&foreground);
        if(foreground!=GetCurrentProcessId())g_input_latch.focus_lost=1;
    }
    g_keyboard_original(keyboard);
}
static __declspec(noinline) void queue_event(const uint8_t *packet,uint32_t length,LONG epoch){
    if(!packet || length<16)return;
    uint16_t op=qt_u16(packet+1);
    int relevant=(packet[0]==0 && (op==29 || op==23 || op==24 || op==27 || op==28)) || (packet[0]==1 && op==37);
    if(!relevant)return;
    /* Copy from the native buffer before taking our lock; no potentially
     * faulting native memory access is allowed while holding it. */
    uint8_t frame[QT_EVENT_BYTES];
    int result=-1;
    int clear=packet[0]==0 && (op==23 || op==24 || op==27 || op==28);
    if(clear && qt_u32(packet+3)==length){
        memcpy(frame,packet,16);frame[3]=16;frame[4]=frame[5]=frame[6]=0;length=16;
    }else if(length<=QT_EVENT_BYTES){
        memcpy(frame,packet,length);
    }else{
        InterlockedExchange(&g_lost,1);log_line("[秒杀] 房间事件过长，本房停止秒杀");return;
    }
        AcquireSRWLockExclusive(&g_events_lock);
        result=qt_event_push(&g_events,frame,length,(uint32_t)epoch,GetCurrentThreadId());
        ReleaseSRWLockExclusive(&g_events_lock);
    if(result<0){InterlockedExchange(&g_lost,1);log_line("[秒杀] 房间事件未接收：数据无效或待处理队列已满，本房停止秒杀");}
}
static intptr_t route(unsigned index,void *self,intptr_t source,uint8_t *packet,uint32_t length){
    int scope=packet && length>=3 && packet[0]==0 && (qt_u16(packet+1)==29 || (qt_u16(packet+1)>=23 && qt_u16(packet+1)<=28));
    LONG epoch=g_epoch;
    if(scope){epoch=InterlockedIncrement(&g_epoch);InterlockedExchange(&g_lost,1);}
    intptr_t result=g_router[index](self,source,packet,length);
    if(!g_installed)return result;
    __try{queue_event(packet,length,epoch);}
    __except(EXCEPTION_EXECUTE_HANDLER){InterlockedExchange(&g_lost,1);log_line("[秒杀] 房间事件读取异常，本房停止秒杀");}
    return result;
}
static intptr_t route0(void *a,intptr_t b,uint8_t *c,uint32_t d){return route(0,a,b,c,d);}
static intptr_t route1(void *a,intptr_t b,uint8_t *c,uint32_t d){return route(1,a,b,c,d);}
static intptr_t route2(void *a,intptr_t b,uint8_t *c,uint32_t d){return route(2,a,b,c,d);}
typedef struct{uint32_t rva;uint8_t opcode,size;void *target;uint8_t before[6];} Hook;
static void jump_absolute(uint8_t *code,void *target){code[0]=0x48;code[1]=0xb8;READ(uintptr_t,code+2)=(uintptr_t)target;code[10]=0xff;code[11]=0xe0;}
static uint8_t *near_page(uint8_t *origin){
    SYSTEM_INFO info;GetSystemInfo(&info);uintptr_t step=info.dwAllocationGranularity,base=(uintptr_t)origin&~(step-1);
    for(uintptr_t distance=step;distance<0x60000000;distance+=step){
        for(unsigned direction=0;direction<2;direction++){
            uintptr_t address=direction?base-distance:base+distance;
            if(address<step || address>(uintptr_t)info.lpMaximumApplicationAddress-step)continue;
            uint8_t *page=VirtualAlloc((void *)address,4096,MEM_COMMIT|MEM_RESERVE,PAGE_READWRITE);if(page)return page;
        }
    }
    return NULL;
}
static HANDLE patch_thread_open(DWORD id){return OpenThread(THREAD_SUSPEND_RESUME|THREAD_GET_CONTEXT|THREAD_QUERY_LIMITED_INFORMATION|SYNCHRONIZE,FALSE,id);}
static DWORD patch_thread_wait(HANDLE thread){return WaitForSingleObject(thread,0);}
static void patch_thread_close(HANDLE thread){CloseHandle(thread);}
static const QtThreadApi patch_thread_api={patch_thread_open,GetProcessIdOfThread,patch_thread_wait,SuspendThread,GetThreadContext,ResumeThread,patch_thread_close,GetLastError};
static int suspend_threads(QtPausedThread **held,size_t *held_count,const Hook *hooks,size_t hook_count,QtThreadFailure *failure){
    *held=NULL;*held_count=0;memset(failure,0,sizeof(*failure));
    HANDLE snapshot=CreateToolhelp32Snapshot(TH32CS_SNAPTHREAD,0);
    if(snapshot==INVALID_HANDLE_VALUE){failure->stage="CreateToolhelp32Snapshot";failure->error=GetLastError();return 0;}
    size_t capacity=1024,count=0;DWORD *ids=VirtualAlloc(NULL,capacity*sizeof(*ids),MEM_COMMIT|MEM_RESERVE,PAGE_READWRITE);
    if(!ids){failure->stage="AllocateThreadIds";failure->error=GetLastError();CloseHandle(snapshot);return 0;}
    THREADENTRY32 entry={0};entry.dwSize=sizeof(entry);BOOL next=Thread32First(snapshot,&entry);
    DWORD error=next?0:GetLastError();
    while(next){
        if(entry.th32OwnerProcessID==GetCurrentProcessId() && entry.th32ThreadID!=GetCurrentThreadId()){
            if(count==capacity){
                if(capacity>SIZE_MAX/(2*sizeof(*ids))){error=ERROR_NOT_ENOUGH_MEMORY;break;}
                DWORD *larger=VirtualAlloc(NULL,capacity*2*sizeof(*ids),MEM_COMMIT|MEM_RESERVE,PAGE_READWRITE);
                if(!larger){error=GetLastError();break;}
                memcpy(larger,ids,count*sizeof(*ids));VirtualFree(ids,0,MEM_RELEASE);ids=larger;capacity*=2;
            }
            ids[count++]=entry.th32ThreadID;
        }
        next=Thread32Next(snapshot,&entry);error=next?0:GetLastError();
    }
    CloseHandle(snapshot);
    if(error!=ERROR_NO_MORE_FILES){failure->stage="EnumerateThreads";failure->error=error;VirtualFree(ids,0,MEM_RELEASE);return 0;}
    QtPausedThread *threads=VirtualAlloc(NULL,(count?count:1)*sizeof(*threads),MEM_COMMIT|MEM_RESERVE,PAGE_READWRITE);
    if(!threads){failure->stage="AllocateThreadHandles";failure->error=GetLastError();VirtualFree(ids,0,MEM_RELEASE);return 0;}
    QtPatchRange ranges[9];
    if(hook_count>sizeof(ranges)/sizeof(ranges[0])){failure->stage="InvalidPatchRanges";VirtualFree(threads,0,MEM_RELEASE);VirtualFree(ids,0,MEM_RELEASE);return 0;}
    for(size_t i=0;i<hook_count;i++){ranges[i].begin=(uintptr_t)g_base+hooks[i].rva;ranges[i].size=hooks[i].size;}
    int result=qt_pause_threads(ids,count,GetCurrentProcessId(),threads,ranges,hook_count,&patch_thread_api,failure);
    VirtualFree(ids,0,MEM_RELEASE);
    if(result==1){*held=threads;*held_count=count;}else VirtualFree(threads,0,MEM_RELEASE);
    return result;
}
static __declspec(noinline) DWORD validate_image(void *base){
        const IMAGE_DOS_HEADER *dos=base;if(dos->e_magic!=IMAGE_DOS_SIGNATURE || dos->e_lfanew<64 || dos->e_lfanew>1048576)return 0x102;
        const IMAGE_NT_HEADERS64 *nt=(const IMAGE_NT_HEADERS64 *)((uint8_t *)base+dos->e_lfanew);
        if(nt->Signature!=IMAGE_NT_SIGNATURE || nt->FileHeader.Machine!=IMAGE_FILE_MACHINE_AMD64 || nt->OptionalHeader.Magic!=IMAGE_NT_OPTIONAL_HDR64_MAGIC || nt->OptionalHeader.SizeOfImage<0xa4e3d18)return 0x102;
        g_base=base;
        for(size_t i=0;i<sizeof(signatures)/sizeof(signatures[0]);i++)if(!matches(&signatures[i])){log_line("[插件] 安装拒绝：版本/解包签名不匹配，RVA=%X",signatures[i].rva);return 0x109;}
    return 1;
}
static DWORD install(void *base){
    if(!base || base!=(void *)GetModuleHandleW(NULL))return 0x102;
    DWORD validation=0x109;
    __try{validation=validate_image(base);}
    __except(EXCEPTION_EXECUTE_HANDLER){return 0x109;}
    if(validation!=1)return validation;
    __try{init_ui_log();}
    __except(EXCEPTION_EXECUTE_HANDLER){qt_ui_bridge_disable(&g_ui_log,GetExceptionCode(),ui_log_failure,NULL);}
    __try{init_audio_trace();}
    __except(EXCEPTION_EXECUTE_HANDLER){stop_audio_trace("签名读取异常",GetExceptionCode());}
    Hook hooks[]={{0x4fb0d44,0xe8,5,route0,{0}},{0x4fb0e28,0xe8,5,route1,{0}},{0x4fb0f94,0xe8,5,route2,{0}},
        {0x3a4bed0,0xe9,6,scene_hook,{0}},{0x56ae700,0xe9,5,speed_hook,{0}},{0x51fbf20,0xe9,6,keyboard_hook,{0}},
        {0x51fbfdb,0xe8,6,keyboard_sample_hook,{0}},
        {0x3c2e050,0xe9,6,town_speed_x_hook,{0}},{0x3c2e600,0xe9,6,town_speed_y_hook,{0}}};
    const size_t hook_count=sizeof(hooks)/sizeof(hooks[0]);
    Router candidates[3];
    for(size_t i=0;i<hook_count;i++){
        uint8_t *site=g_base+hooks[i].rva;memcpy(hooks[i].before,site,hooks[i].size);
        if(i<3){if(site[0]!=0xe8)return 0x103;candidates[i]=(Router)(site+5+READ(int32_t,site+1));}
    }
    if(candidates[0]!=candidates[1] || candidates[0]!=candidates[2])return 0x105;
    memcpy(g_router,candidates,sizeof(candidates));
    uint8_t *page=near_page(g_base+0x4000000);if(!page)return 0x106;
    for(size_t i=0;i<hook_count;i++)jump_absolute(page+i*16,hooks[i].target);
    memcpy(page+160,hooks[3].before,6);jump_absolute(page+166,g_base+0x3a4bed6);g_scene_original=(SceneMode)(page+160);
    memcpy(page+224,hooks[4].before,5);jump_absolute(page+229,g_base+0x56ae705);g_speed_original=(MoveSpeed)(page+224);
    memcpy(page+288,hooks[5].before,6);jump_absolute(page+294,g_base+0x51fbf26);g_keyboard_original=(KeyboardUpdate)(page+288);
    memcpy(page+352,hooks[7].before,6);jump_absolute(page+358,g_base+0x3c2e056);g_town_speed_original[0]=(MoveSpeed)(page+352);
    memcpy(page+416,hooks[8].before,6);jump_absolute(page+422,g_base+0x3c2e606);g_town_speed_original[1]=(MoveSpeed)(page+416);
    DWORD old; if(!VirtualProtect(page,4096,PAGE_EXECUTE_READ,&old)){VirtualFree(page,0,MEM_RELEASE);return 0x106;}
    FlushInstructionCache(GetCurrentProcess(),page,448);
    QtPausedThread *threads=NULL;size_t suspended=0,patched=0;QtThreadFailure failure={0};int ready=0;
    for(unsigned attempt=1;attempt<=3;attempt++){
        ready=suspend_threads(&threads,&suspended,hooks,hook_count,&failure);
        if(ready==1)break;
        /* Every refusal has resumed all of our suspensions before logging or
         * waiting. No hook byte has been modified at this retry boundary. */
        log_line("[插件] 线程检查拒绝：attempt=%u/3 stage=%s thread=%lu Win32=%lu RIP=0x%llX site=0x%llX，尚未写入钩子。",attempt,failure.stage,(unsigned long)failure.id,(unsigned long)failure.error,(unsigned long long)failure.rip,(unsigned long long)failure.site);
        if(ready<0){InterlockedExchange(&g_permanent_failure,1);VirtualFree(page,0,MEM_RELEASE);return 0x10a;}
        if(attempt<3)Sleep(10);
    }
    if(ready!=1){VirtualFree(page,0,MEM_RELEASE);return 0x107;}
    for(size_t i=0;i<hook_count;i++){
        uint8_t *site=g_base+hooks[i].rva;intptr_t delta=page+i*16-(site+5);DWORD protection;
        if(delta<INT32_MIN || delta>INT32_MAX || memcmp(site,hooks[i].before,hooks[i].size) || !VirtualProtect(site,hooks[i].size,PAGE_EXECUTE_READWRITE,&protection))break;
        site[0]=hooks[i].opcode;READ(int32_t,site+1)=(int32_t)delta;if(hooks[i].size==6)site[5]=0x90;
        FlushInstructionCache(GetCurrentProcess(),site,hooks[i].size);DWORD ignored;VirtualProtect(site,hooks[i].size,protection,&ignored);patched++;
    }
    int restored=1;
    if(patched!=hook_count)for(size_t i=0;i<patched;i++){
        uint8_t *site=g_base+hooks[i].rva;DWORD protection;
        if(VirtualProtect(site,hooks[i].size,PAGE_EXECUTE_READWRITE,&protection)){
            memcpy(site,hooks[i].before,hooks[i].size);FlushInstructionCache(GetCurrentProcess(),site,hooks[i].size);DWORD ignored;VirtualProtect(site,hooks[i].size,protection,&ignored);
        }else restored=0;
    }
    if(patched==hook_count)InterlockedExchange(&g_installed,1);
    int resumed=qt_release_threads(threads,suspended,&patch_thread_api,&failure);VirtualFree(threads,0,MEM_RELEASE);
    if(!resumed){InterlockedExchange(&g_permanent_failure,1);log_line("[插件] 线程恢复失败：thread=%lu Win32=%lu；停止再次安装，请退出游戏。",(unsigned long)failure.id,(unsigned long)failure.error);if(!patched)VirtualFree(page,0,MEM_RELEASE);return 0x10a;}
    if(patched!=hook_count){if(restored)VirtualFree(page,0,MEM_RELEASE);else InterlockedExchange(&g_permanent_failure,1);return restored?0x108:0x10a;}
    log_line("[插件] 加载成功。单独 Ins 自动秒杀：关闭；反引号 ` 移速倍率：关闭。");
    log_line("[插件] 在游戏窗口按单独 Ins 或反引号 ` 切换；提示同步到右侧系统消息，完整日志仍保存到文件。");return 1;
}
__declspec(dllexport) DWORD WINAPI InstallCompanion100(void *base){
    if(g_installed)return 1;if(g_permanent_failure)return 0x10a;if(InterlockedCompareExchange(&g_installing,1,0))return 0x10b;
    init_log();DWORD result=install(base);InterlockedExchange(&g_status,(LONG)result);InterlockedExchange(&g_installing,0);return result;
}
__declspec(dllexport) DWORD WINAPI CompanionStatus100(void *unused){(void)unused;return g_installed?1:(DWORD)g_status;}
__declspec(dllexport) DWORD WINAPI QuickTestStatus100(void *unused){(void)unused;return (g_installed?1u:0u)|(g_kill?2u:0u)|(g_speed?4u:0u);}
__declspec(dllexport) LRESULT CALLBACK QuickTestMessageHook100(int code,WPARAM action,LPARAM pointer);
static INIT_ONCE g_window_message_once=INIT_ONCE_STATIC_INIT;
static UINT g_window_message;
static volatile LONG g_window_pointer_warning;
static BOOL CALLBACK register_window_message(PINIT_ONCE once,PVOID parameter,PVOID *context){
    (void)once;(void)parameter;(void)context;
    g_window_message=RegisterWindowMessageW(L"DNF100QuickTest.Install.v2");
    return TRUE; /* Registration failure is final for this module instance. */
}
static __declspec(noinline) int window_request(LPARAM pointer,MSG *message){
    *message=*(const MSG *)(uintptr_t)pointer;
    return message->message==g_window_message && message->wParam==GetCurrentProcessId() &&
        message->lParam>0 && (uint64_t)message->lParam<=UINT32_MAX;
}
static __declspec(noinline) void consume_window_request(LPARAM pointer,DWORD nonce){
    MSG *message=(MSG *)(uintptr_t)pointer;
    if(message->message==g_window_message && message->wParam==GetCurrentProcessId() &&
       message->lParam==(LPARAM)nonce){message->message=WM_NULL;message->wParam=0;message->lParam=0;}
}
static __declspec(noinline) DWORD window_install(void){return InstallCompanion100(GetModuleHandleW(NULL));}
static void result_u32(uint8_t *bytes,uint32_t value){for(unsigned i=0;i<4;i++)bytes[i]=(uint8_t)(value>>(8*i));}
static DWORD result_path(wchar_t path[MAX_PATH],DWORD nonce){
    DWORD length=GetModuleFileNameW(g_module,path,MAX_PATH);
    if(!length)return GetLastError()?GetLastError():ERROR_PATH_NOT_FOUND;
    if(length>=MAX_PATH)return ERROR_INSUFFICIENT_BUFFER;
    wchar_t *slash=wcsrchr(path,L'\\');if(!slash)return ERROR_PATH_NOT_FOUND;*slash=0;
    size_t directory=wcslen(path);
    if(directory+80>=MAX_PATH)return ERROR_INSUFFICIENT_BUFFER;
    int written=swprintf(path+directory,MAX_PATH-directory,L"\\quicktest-windowload-%lu-%lu.bin",
        (unsigned long)GetCurrentProcessId(),(unsigned long)nonce);
    return written<0?ERROR_INSUFFICIENT_BUFFER:0;
}
__declspec(dllexport) LRESULT CALLBACK QuickTestMessageHook100(int code,WPARAM action,LPARAM pointer){
    if(code<0 || action!=PM_REMOVE || !pointer)return CallNextHookEx(NULL,code,action,pointer);
    InitOnceExecuteOnce(&g_window_message_once,register_window_message,NULL,NULL);
    if(!g_window_message)return CallNextHookEx(NULL,code,action,pointer);
    MSG message;int valid=0;
    __try{valid=window_request(pointer,&message);}
    __except(EXCEPTION_EXECUTE_HANDLER){
        if(!InterlockedExchange(&g_window_pointer_warning,1))log_line("[窗口加载] 已忽略无效消息指针。");
    }
    if(!valid)return CallNextHookEx(NULL,code,action,pointer);
    DWORD nonce=(DWORD)message.lParam,error=0,installed=0;
    HMODULE pinned=NULL;
    if(!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_PIN|GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS,
        (LPCWSTR)(uintptr_t)QuickTestMessageHook100,&pinned)){
        error=GetLastError();if(!error)error=ERROR_GEN_FAILURE;
        if(!g_log[0])init_log();
        log_line("[窗口加载] 安装失败：DLL 固定失败，Win32=%lu。",(unsigned long)error);
    }
    wchar_t path[MAX_PATH];DWORD path_error=result_path(path,nonce);
    HANDLE file=path_error?INVALID_HANDLE_VALUE:CreateFileW(path,GENERIC_WRITE,FILE_SHARE_READ,NULL,CREATE_NEW,FILE_ATTRIBUTE_NORMAL,NULL);
    if(file==INVALID_HANDLE_VALUE){
        DWORD write_error=path_error?path_error:GetLastError();
        if(!g_log[0])init_log();
        log_line("[窗口加载] 未安装：一次性结果文件创建失败，Win32=%lu；不自动重试。",(unsigned long)write_error);
    }else{
        if(!error){
            bind_audio_window(message.hwnd);
            __try{installed=window_install();}
            __except(EXCEPTION_EXECUTE_HANDLER){
                installed=0x10c;InterlockedExchange(&g_permanent_failure,1);InterlockedExchange(&g_status,(LONG)installed);InterlockedExchange(&g_installing,0);
                log_line("[窗口加载] 安装失败：原生入口异常 0x%08lX，请退出游戏后重试。",(unsigned long)GetExceptionCode());
            }
            if(installed==1)log_line("[窗口加载] 安装成功：通过正常窗口线程接入，nonce=%lu。",(unsigned long)nonce);
            else log_line("[窗口加载] 安装失败：原生返回 0x%08lX，nonce=%lu。",(unsigned long)installed,(unsigned long)nonce);
        }
        uint8_t result[40]={0};
        result_u32(result,0x32544851);result_u32(result+4,2);result_u32(result+8,GetCurrentProcessId());result_u32(result+12,nonce);
        result_u32(result+16,installed);result_u32(result+20,CompanionStatus100(NULL));result_u32(result+24,QuickTestStatus100(NULL));result_u32(result+28,error);
        uint64_t module=(uint64_t)(uintptr_t)g_module;for(unsigned i=0;i<8;i++)result[32+i]=(uint8_t)(module>>(8*i));
        DWORD written=0;
        BOOL wrote=WriteFile(file,result,sizeof(result),&written,NULL);
        if(!wrote || written!=sizeof(result)){
            DWORD write_error=wrote?ERROR_WRITE_FAULT:GetLastError();if(!write_error)write_error=ERROR_WRITE_FAULT;
            result_u32(result+28,write_error);
            /* One bounded attempt to preserve a coherent failure result. */
            LARGE_INTEGER start;start.QuadPart=0;
            if(SetFilePointerEx(file,start,NULL,FILE_BEGIN))WriteFile(file,result,sizeof(result),&written,NULL);
            log_line("[窗口加载] 结果写入失败：Win32=%lu；不自动重试。",(unsigned long)write_error);
        }
        CloseHandle(file);
    }
    __try{consume_window_request(pointer,nonce);}
    __except(EXCEPTION_EXECUTE_HANDLER){
        if(!InterlockedExchange(&g_window_pointer_warning,1))log_line("[窗口加载] 安装消息消费失败：消息指针无效。");
    }
    return CallNextHookEx(NULL,code,action,pointer);
}
BOOL WINAPI DllMain(HINSTANCE module,DWORD reason,void *reserved){(void)reserved;if(reason==DLL_PROCESS_ATTACH){g_module=module;DisableThreadLibraryCalls(module);}return TRUE;}
