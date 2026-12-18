#define DIRECT_TRANSPORT_TESTING 1
#include "direct_transport.c"
#include <stdio.h>
#include <stdlib.h>
#include <io.h>
#include <fcntl.h>
#include <wchar.h>

static int failures;
#define CHECK(v) do { if (!(v)) { fprintf(stderr,"FAIL line %d: %s\n",__LINE__,#v); failures++; } } while (0)

static DT_CONFIG valid_config_at(int64_t expiry) {
    DT_CONFIG c={0}; c.size=sizeof(c);c.version=1;strcpy(c.ipv4,"203.0.113.20");
    memset(c.certificate_sha256,0xA5,32);c.expires_unix_seconds=expiry;
    c.ticket_bytes=(uint32_t)sprintf(c.ticket,"S9A1-DIRECT/1 cloud:42|%lld|0123456789ABCDEF0123456789ABCDEF|AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\n",(long long)c.expires_unix_seconds);
    return c;
}
static DT_CONFIG valid_config(void) {return valid_config_at(dt_now()+3600);}
static void config_tests(void) {
    CHECK(dt_allowed_port(10067));
    CHECK(dt_allowed_port(10068));
    CHECK(dt_allowed_port(10076));
    CHECK(dt_allowed_port(10078));
    CHECK(!dt_allowed_port(10077));
    CHECK(!dt_allowed_port(10070));
    DT_CONFIG c=valid_config();CHECK(dt_validate_config(&c,dt_now(),0));
    const int64_t now=1800000000;
    DT_CONFIG edge=valid_config_at(now+43210);CHECK(dt_validate_config(&edge,now,0));
    edge=valid_config_at(now+43500);CHECK(dt_validate_config(&edge,now,0));
    edge=valid_config_at(now+43501);CHECK(!dt_validate_config(&edge,now,0));
    edge=valid_config_at(now);CHECK(!dt_validate_config(&edge,now,0));
    DT_CONFIG bad=c;bad.size--;CHECK(!dt_validate_config(&bad,dt_now(),0));
    bad=c;bad.version=2;CHECK(!dt_validate_config(&bad,dt_now(),0));
    bad=c;bad.expected_native_town_profile140=2;CHECK(!dt_validate_config(&bad,dt_now(),0));
    bad=c;memset(bad.certificate_sha256,0,32);CHECK(!dt_validate_config(&bad,dt_now(),0));
    bad=c;bad.ticket[12]='X';CHECK(!dt_validate_config(&bad,dt_now(),0));
    bad=c;bad.ticket[bad.ticket_bytes-1]='X';CHECK(!dt_validate_config(&bad,dt_now(),0));
    bad=c;bad.ticket_bytes=257;CHECK(!dt_validate_config(&bad,dt_now(),0));
    bad=c;bad.ticket[bad.ticket_bytes]=1;CHECK(!dt_validate_config(&bad,dt_now(),0));
    bad=c;strcpy(bad.ipv4,"127.0.0.1");CHECK(!dt_validate_config(&bad,dt_now(),0));
    CHECK(dt_validate_config(&bad,dt_now(),1));
    for (unsigned i=0;i<4;i++) {
        static const char *ips[]={"0.0.0.0","224.1.2.3","01.2.3.4","1.2.3.256"};
        bad=c;strcpy(bad.ipv4,ips[i]);CHECK(!dt_validate_config(&bad,dt_now(),0));
    }
    for(unsigned i=0;i<4;i++){static const char *ips[]={"10.1.2.3","192.168.1.1","169.254.1.1","100.64.1.1"};bad=c;strcpy(bad.ipv4,ips[i]);CHECK(dt_validate_config(&bad,dt_now(),0));}
    puts(failures?"FAIL native configuration contract":"PASS native configuration contract");
}
static void import_pointer_tests(void) {
    HMODULE winsock=GetModuleHandleW(L"WS2_32.dll");CHECK(winsock!=NULL);
    CHECK((void*)dt_real_connect==(void*)GetProcAddress(winsock,"connect"));
    CHECK((void*)dt_real_send==(void*)GetProcAddress(winsock,"send"));
    CHECK((void*)dt_real_recv==(void*)GetProcAddress(winsock,"recv"));
    CHECK((void*)dt_real_close==(void*)GetProcAddress(winsock,"closesocket"));
    CHECK((void*)dt_real_async==(void*)GetProcAddress(winsock,"WSAAsyncSelect"));
    puts(failures?"FAIL actual Winsock export addresses":"PASS actual Winsock export addresses");
}
static void startup_gate_tests(void) {
    static const char hex[]="4C8B142449BB00000000000000004D39DA0F843200000049BB00000000000000004D39DA0F841F00000049BB00000000000000004D39DA0F840C00000048B80000000000000000FFE049BB0000000000000000498B0349BA00000000000000004C39D00F8507000000F390E9E3FFFFFFFFE0";
    unsigned char *gate=VirtualAlloc(NULL,4096,MEM_RESERVE|MEM_COMMIT,PAGE_READWRITE);CHECK(gate!=NULL);if(!gate)return;
    const uintptr_t image=0x140000000ULL,original=(uintptr_t)dt_real_connect;
    for(unsigned i=0;i<114;i++){char pair[3]={hex[2*i],hex[2*i+1],0};gate[i]=(unsigned char)strtoul(pair,NULL,16);}
    uint64_t values[6]={image+0x331FB45,image+0x51AB243,0,original,image+0x7156178,(uintptr_t)gate};
    const unsigned offsets[6]={6,25,44,63,75,88};for(unsigned i=0;i<6;i++)memcpy(gate+offsets[i],&values[i],8);
    CHECK(!dt_validate_startup_gate((uintptr_t)gate,image,original,0)); /* Writable input cannot authorize an IAT replacement. */
    DWORD old;CHECK(VirtualProtect(gate,4096,PAGE_EXECUTE_READ,&old));
    CHECK(dt_validate_startup_gate((uintptr_t)gate,image,original,0));
    CHECK(!dt_validate_startup_gate((uintptr_t)gate,image+1,original,0));
    CHECK(!dt_validate_startup_gate((uintptr_t)gate,image,original+1,0));
    CHECK(!dt_validate_startup_gate((uintptr_t)gate,image,original,1));
    CHECK(!dt_validate_startup_gate((uintptr_t)gate+1,image,original,0));
    CHECK(VirtualProtect(gate,4096,PAGE_EXECUTE_READWRITE,&old));CHECK(!dt_validate_startup_gate((uintptr_t)gate,image,original,0));
    gate[110]^=1;CHECK(VirtualProtect(gate,4096,PAGE_EXECUTE_READ,&old));CHECK(!dt_validate_startup_gate((uintptr_t)gate,image,original,0));
    CHECK(VirtualFree(gate,0,MEM_RELEASE));
    puts(failures?"FAIL immutable startup gate identity":"PASS immutable startup gate identity");
}
typedef uint64_t (WINAPI *DT_GATE_ECHO)(uint64_t,uint64_t,uint64_t,uint64_t,uint64_t);
static uintptr_t dt_test_gate_return;
static __attribute__((noinline)) uint64_t WINAPI dt_gate_echo(uint64_t a,uint64_t b,uint64_t c,uint64_t d,uint64_t e) {
    dt_test_gate_return=(uintptr_t)__builtin_return_address(0);return a^(b<<1)^(c<<2)^(d<<3)^(e<<4);
}
typedef struct DT_GATE_EXECUTION {DT_GATE_ECHO call;HANDLE started,done;uint64_t result;} DT_GATE_EXECUTION;
static DWORD WINAPI dt_gate_execution(void *context) {
    DT_GATE_EXECUTION *test=context;SetEvent(test->started);
    test->result=test->call(0x1122334455667788ULL,0x2233445566778899ULL,0x33445566778899aaULL,0x445566778899aabbULL,0x5566778899aabbccULL);
    SetEvent(test->done);return 0;
}
static void execute_callsite_gate(uintptr_t gates,uintptr_t dispatch) {
    /* This isolated native caller allocates Windows shadow space and forwards
       a fifth stack argument; the gate must retain its exact CALL return site. */
    unsigned char bytes[]={0x48,0x83,0xec,0x28,0x48,0x8b,0x44,0x24,0x50,0x48,0x89,0x44,0x24,0x20,
        0x48,0xb8,0,0,0,0,0,0,0,0,0xff,0xd0,0x48,0x83,0xc4,0x28,0xc3};
    unsigned char *caller=VirtualAlloc(NULL,4096,MEM_RESERVE|MEM_COMMIT,PAGE_READWRITE);CHECK(caller!=NULL);if(!caller)return;
    memcpy(bytes+16,&gates,8);memcpy(caller,bytes,sizeof(bytes));DWORD old;
    CHECK(VirtualProtect(caller,4096,PAGE_EXECUTE_READ,&old));CHECK(FlushInstructionCache(GetCurrentProcess(),caller,sizeof(bytes)));
    ((void**)dispatch)[0]=(void*)gates;
    DT_GATE_EXECUTION test={(DT_GATE_ECHO)caller,CreateEventW(NULL,TRUE,FALSE,NULL),CreateEventW(NULL,TRUE,FALSE,NULL),0};
    CHECK(test.started&&test.done);HANDLE thread=CreateThread(NULL,0,dt_gate_execution,&test,0,NULL);CHECK(thread!=NULL);
    if(!thread)ExitProcess(2);
    CHECK(WaitForSingleObject(test.started,5000)==WAIT_OBJECT_0);CHECK(WaitForSingleObject(test.done,0)==WAIT_TIMEOUT);
    CHECK(InterlockedCompareExchangePointer((void*volatile*)dispatch,(void*)dt_gate_echo,(void*)gates)==(void*)gates);
    DWORD completed=WaitForSingleObject(test.done,5000);CHECK(completed==WAIT_OBJECT_0);if(completed!=WAIT_OBJECT_0)ExitProcess(2);
    CHECK(WaitForSingleObject(thread,5000)==WAIT_OBJECT_0);CHECK(dt_test_gate_return==(uintptr_t)caller+26);
    CHECK(*(uint64_t*)(dispatch+64)==1); /* Prefix called bootstrap with its exact context. */
    CHECK(test.result==(0x1122334455667788ULL^(0x2233445566778899ULL<<1)^(0x33445566778899aaULL<<2)
        ^(0x445566778899aabbULL<<3)^(0x5566778899aabbccULL<<4)));
    CloseHandle(thread);CloseHandle(test.started);CloseHandle(test.done);CHECK(VirtualFree(caller,0,MEM_RELEASE));
}
static void publication_process_tests(void) {
    dt_config=valid_config();dt_initialized=1;dt_image=1;dt_address=1;
    CHECK(dt_finish_callsite_publication((DT_DISPATCH_RESULT){ERROR_WRITE_FAULT,0})==ERROR_WRITE_FAULT);
    DT_CONFIG zero={0};CHECK(!memcmp(&dt_config,&zero,sizeof(zero))&&!dt_initialized&&!dt_image&&!dt_address);
    wchar_t path[32768],command[32768];CHECK(GetModuleFileNameW(NULL,path,32768)>0);
    CHECK(swprintf(command,32768,L"\"%ls\" --callsite-release-fail",path)>0);
    STARTUPINFOW startup={0};startup.cb=sizeof(startup);PROCESS_INFORMATION process={0};
    BOOL created=CreateProcessW(NULL,command,NULL,NULL,FALSE,CREATE_NO_WINDOW,NULL,NULL,&startup,&process);CHECK(created);
    if(created){DWORD waited=WaitForSingleObject(process.hProcess,5000);CHECK(waited==WAIT_OBJECT_0);
        if(waited!=WAIT_OBJECT_0){TerminateProcess(process.hProcess,2);WaitForSingleObject(process.hProcess,5000);}
        DWORD status=0;CHECK(GetExitCodeProcess(process.hProcess,&status)&&status==ERROR_WRITE_FAULT);CloseHandle(process.hThread);CloseHandle(process.hProcess);}
}
static void callsite_gate_tests(void) {
    static const char hex[]="5152415041514883EC2848B9000000000000000048B80000000000000000FFD04883C428415941585A5949BB000000000000000049BA0000000000000000498B034C39D07504F390EBF4FFE0";
    static const unsigned order[5]={1,2,3,4,0};
    unsigned char *image=VirtualAlloc(NULL,0x7160000,MEM_RESERVE,PAGE_NOACCESS);
    unsigned char *pages=VirtualAlloc(NULL,8192,MEM_RESERVE|MEM_COMMIT,PAGE_READWRITE);
    CHECK(image&&pages);if(!image||!pages)return;
    uintptr_t gates=(uintptr_t)pages,dispatch=gates+4096;DWORD old;
    /* Captured protector proxy values remain inert and inaccessible. Neither
       the validator nor publisher may read or write the original IAT page. */
    uint64_t proxy_values[5]={0x69ff382,0x69fe382,0x69fe5e2,0x69fe732,0x69fbc72};
    static const uintptr_t iat_rvas[5]={0x7156178,0x7156138,0x7156140,0x7156148,0x7156090};
    CHECK(VirtualAlloc(image+0x7156000,4096,MEM_COMMIT,PAGE_READWRITE)!=NULL);
    for(unsigned i=0;i<5;i++)memcpy(image+iat_rvas[i],&proxy_values[i],8);
    CHECK(VirtualProtect(image+0x7156000,4096,PAGE_NOACCESS,&old));
    for(unsigned i=0;i<5;i++) {
        unsigned char *gate=pages+i*DT_CALLSITE_GATE_STRIDE;for(unsigned n=0;n<DT_CALLSITE_GATE_BYTES;n++){char pair[3]={hex[n*2],hex[n*2+1],0};gate[n]=(unsigned char)strtoul(pair,NULL,16);}
        uint64_t slot=dispatch+i*8,self=gates+i*DT_CALLSITE_GATE_STRIDE,context=dispatch+64,bootstrap=gates+1024;
        memcpy(gate+12,&context,8);memcpy(gate+22,&bootstrap,8);memcpy(gate+44,&slot,8);memcpy(gate+54,&self,8);memcpy((void*)slot,&self,8);
    }
    /* Isolated bootstrap marks its context and returns; root separately tests
       the real shared loader state machine. No remote thread or DNF exists. */
    memcpy(pages+1024,"\x48\xc7\x01\x01\x00\x00\x00\xc3",8);
    for(unsigned n=0;n<17;n++) {
        uintptr_t address=(uintptr_t)image+dt_callsites[n].rva;
        CHECK(VirtualAlloc((void*)(address&~(uintptr_t)4095),4096,MEM_COMMIT,PAGE_READWRITE)!=NULL);
        int64_t delta=(int64_t)(dispatch+dt_callsites[n].api*8)-(int64_t)(address+6);
        CHECK(delta>=INT32_MIN&&delta<=INT32_MAX);int32_t displacement=(int32_t)delta;
        unsigned char *code=(unsigned char*)address;code[0]=0xff;code[1]=0x15;memcpy(code+2,&displacement,4);
    }
    CHECK(!dt_validate_callsite_gates((uintptr_t)image,gates,dispatch));
    CHECK(VirtualProtect(pages,4096,PAGE_EXECUTE_READ,&old));
    CHECK(dt_validate_callsite_gates((uintptr_t)image,gates,dispatch));
    CHECK(!dt_validate_callsite_gates((uintptr_t)image,gates+64,dispatch));
    CHECK(!dt_validate_callsite_gates((uintptr_t)image,gates,dispatch+8));
    for(unsigned n=0;n<17;n++) {
        unsigned char *code=image+dt_callsites[n].rva;code[2]^=8;
        CHECK(!dt_validate_callsite_gates((uintptr_t)image,gates,dispatch));code[2]^=8;
    }
    for(unsigned i=0;i<5;i++) {
        void **slot=(void**)(dispatch+i*8);*slot=(void*)(gates+i*DT_CALLSITE_GATE_STRIDE+1);
        CHECK(!dt_validate_callsite_gates((uintptr_t)image,gates,dispatch));*slot=(void*)(gates+i*DT_CALLSITE_GATE_STRIDE);
    }
    CHECK(VirtualProtect(pages,4096,PAGE_EXECUTE_READWRITE,&old));
    CHECK(!dt_validate_callsite_gates((uintptr_t)image,gates,dispatch));
    pages[33]^=1;CHECK(VirtualProtect(pages,4096,PAGE_EXECUTE_READ,&old));
    CHECK(!dt_validate_callsite_gates((uintptr_t)image,gates,dispatch));
    CHECK(VirtualProtect(pages,4096,PAGE_READWRITE,&old));pages[33]^=1;
    pages[75]^=1;CHECK(VirtualProtect(pages,4096,PAGE_EXECUTE_READ,&old));
    CHECK(!dt_validate_callsite_gates((uintptr_t)image,gates,dispatch));
    CHECK(VirtualProtect(pages,4096,PAGE_READWRITE,&old));pages[75]^=1;
    pages[12]^=1;CHECK(VirtualProtect(pages,4096,PAGE_EXECUTE_READ,&old));
    CHECK(!dt_validate_callsite_gates((uintptr_t)image,gates,dispatch));
    CHECK(VirtualProtect(pages,4096,PAGE_READWRITE,&old));pages[12]^=1;
    pages[22]^=1;CHECK(VirtualProtect(pages,4096,PAGE_EXECUTE_READ,&old));
    CHECK(!dt_validate_callsite_gates((uintptr_t)image,gates,dispatch));
    CHECK(VirtualProtect(pages,4096,PAGE_READWRITE,&old));pages[22]^=1;
    CHECK(VirtualProtect(pages,4096,PAGE_EXECUTE_READ,&old));
    CHECK(VirtualProtect((void*)dispatch,4096,PAGE_READONLY,&old));
    CHECK(!dt_validate_callsite_gates((uintptr_t)image,gates,dispatch));
    CHECK(VirtualProtect((void*)dispatch,4096,PAGE_READWRITE,&old));
    CHECK(dt_validate_callsite_gates((uintptr_t)image,gates,dispatch));
    void *hooks[5]={(void*)dt_hook_connect,(void*)dt_hook_send,(void*)dt_hook_recv,(void*)dt_hook_close,(void*)dt_hook_async};
    for(unsigned fail=0;fail<5;fail++) {
        for(unsigned i=0;i<5;i++)((void**)dispatch)[i]=(void*)(gates+i*DT_CALLSITE_GATE_STRIDE);
        unsigned wrong=order[fail];((void**)dispatch)[wrong]=(void*)(gates+1);
        DT_DISPATCH_RESULT result=dt_publish_callsite_dispatch(gates,dispatch);
        CHECK(result.error==ERROR_WRITE_FAULT&&result.released==fail);
        for(unsigned n=0;n<fail;n++)CHECK(((void**)dispatch)[order[n]]==hooks[order[n]]);
        CHECK(((void**)dispatch)[wrong]==(void*)(gates+1));
        if(fail<4)CHECK(((void**)dispatch)[0]==(void*)gates);
    }
    for(unsigned i=0;i<5;i++)((void**)dispatch)[i]=(void*)(gates+i*DT_CALLSITE_GATE_STRIDE);
    DT_DISPATCH_RESULT success=dt_publish_callsite_dispatch(gates,dispatch);CHECK(success.error==0&&success.released==5);
    for(unsigned i=0;i<5;i++)CHECK(((void**)dispatch)[i]==hooks[i]);
    execute_callsite_gate(gates,dispatch);publication_process_tests();
    CHECK(VirtualProtect(image+0x7156000,4096,PAGE_READONLY,&old));
    for(unsigned i=0;i<5;i++)CHECK(!memcmp(image+iat_rvas[i],&proxy_values[i],8));
    CHECK(VirtualFree(pages,0,MEM_RELEASE));CHECK(VirtualFree(image,0,MEM_RELEASE));
    puts(failures?"FAIL exact callsite gates and publication boundaries":"PASS exact callsite gates and publication boundaries");
}
static long dt_events;
static int dt_event_error;
static int wait_events(SOCKET socket,long wanted,ULONGLONG deadline) {
    for(;;) {
        MSG message;
        while(PeekMessageW(&message,NULL,0,0,PM_REMOVE)) {
            if(message.message==0x464&&(SOCKET)message.wParam==socket) {
                dt_events|=WSAGETSELECTEVENT(message.lParam);
                if(WSAGETSELECTERROR(message.lParam))dt_event_error=WSAGETSELECTERROR(message.lParam);
            }else{TranslateMessage(&message);DispatchMessageW(&message);}
        }
        if(dt_events&wanted){dt_events&=~wanted;return 1;}
        ULONGLONG now=GetTickCount64();if(now>=deadline)return 0;
        DWORD wait=(DWORD)(deadline-now);MsgWaitForMultipleObjects(0,NULL,FALSE,wait,QS_ALLINPUT);
    }
}
static unsigned char value_at(size_t i) { return (unsigned char)((i*37+i/251+19)&255); }
static SOCKET dt_open_test_socket(void) {return socket(AF_INET,SOCK_STREAM,IPPROTO_TCP);}
static int connection_test(const char *mode,unsigned port) {
    DT_CONFIG c;_setmode(_fileno(stdin),_O_BINARY);if(fread(&c,1,sizeof(c),stdin)!=sizeof(c))return 2;
    CHECK(DirectTransportInitialize(&c)==0);SecureZeroMemory(&c,sizeof(c));if(failures)return 1;
    if(strcmp(mode,"channel")!=0)dt_test_port=(unsigned short)port;
    dt_test_io_limit=37;
    int asynchronous=!strcmp(mode,"async")||!strcmp(mode,"cancel");int negative=!strcmp(mode,"reject");
    int passthrough=!strcmp(mode,"passthrough");if(passthrough)dt_test_scope=0;
    SOCKET socket=dt_open_test_socket();CHECK(socket!=INVALID_SOCKET);
    struct sockaddr_in remote={0};remote.sin_family=AF_INET;remote.sin_port=htons((unsigned short)port);remote.sin_addr.s_addr=dt_address;
    HWND hwnd=NULL;
    if(asynchronous) {
        WNDCLASSW wc={0};wc.lpfnWndProc=DefWindowProcW;wc.hInstance=GetModuleHandleW(NULL);wc.lpszClassName=L"DTIsolatedFixture";RegisterClassW(&wc);
        hwnd=CreateWindowW(wc.lpszClassName,L"",0,0,0,0,0,HWND_MESSAGE,NULL,wc.hInstance,NULL);CHECK(hwnd!=NULL);
        CHECK(dt_hook_async(socket,hwnd,0x464,FD_CONNECT)==0);
        dt_test_pause=CreateEventW(NULL,TRUE,FALSE,NULL);CHECK(dt_test_pause!=NULL);
    }
    ULONGLONG deadline=GetTickCount64()+45000;
    int result=dt_hook_connect(socket,(const struct sockaddr*)&remote,sizeof(remote));
    if(!strcmp(mode,"cancel")) {
        CHECK(result==SOCKET_ERROR&&WSAGetLastError()==WSAEWOULDBLOCK);ULONGLONG closing=GetTickCount64();CHECK(dt_hook_close(socket)==0);CHECK(GetTickCount64()-closing<5000);goto cleanup;
    }
    if(negative) {
        CHECK(result==SOCKET_ERROR);char byte;CHECK(dt_hook_recv(socket,&byte,1,0)==SOCKET_ERROR);CHECK(dt_hook_close(socket)==0);goto cleanup;
    }
    if(asynchronous) {
        CHECK(result==SOCKET_ERROR&&WSAGetLastError()==WSAEWOULDBLOCK);
        CHECK(wait_events(socket,FD_CONNECT,deadline));CHECK(dt_event_error==0);
        CHECK(dt_hook_async(socket,hwnd,0x464,FD_READ|FD_WRITE|FD_CLOSE)==0);
        CHECK(wait_events(socket,FD_WRITE,deadline));
    }else CHECK(result==0);
    if(failures){dt_hook_close(socket);goto cleanup;}
    size_t total=asynchronous?DT_RING_CAP*3u+517u:4097u,sent=0,received=0;
    unsigned char *payload=malloc(total),*echo=malloc(total);CHECK(payload&&echo);if(!payload||!echo)return 2;
    for(size_t i=0;i<total;i++)payload[i]=value_at(i);
    if(asynchronous) {
        CHECK(dt_hook_send(socket,(const char*)payload,(int)total,0)==(int)DT_RING_CAP);sent=DT_RING_CAP;
        CHECK(dt_hook_send(socket,(const char*)payload,1,0)==SOCKET_ERROR);CHECK(WSAGetLastError()==WSAEWOULDBLOCK);
        SetEvent(dt_test_pause);
    }
    while(received<total&&GetTickCount64()<deadline&&!failures) {
        int progress=0;
        if(sent<total) {
            int n=dt_hook_send(socket,(const char*)payload+sent,(int)(total-sent),0);
            if(n>0){sent+=(size_t)n;progress=1;}else CHECK(asynchronous&&n==SOCKET_ERROR&&WSAGetLastError()==WSAEWOULDBLOCK);
        }
        if(!asynchronous&&received==0) {
            char a=0,b=0;CHECK(dt_hook_recv(socket,&a,1,MSG_PEEK)==1);CHECK(dt_hook_recv(socket,&b,1,MSG_PEEK)==1);CHECK(a==b&&(unsigned char)a==payload[0]);
        }
        int wanted=(int)(total-received);if(wanted>4093)wanted=4093;
        int n=dt_hook_recv(socket,(char*)echo+received,wanted,0);
        if(n>0){CHECK(!memcmp(echo+received,payload+received,(size_t)n));received+=(size_t)n;progress=1;}
        else CHECK(asynchronous&&n==SOCKET_ERROR&&WSAGetLastError()==WSAEWOULDBLOCK);
        if(!progress&&asynchronous){CHECK(wait_events(socket,FD_READ|FD_WRITE|FD_CLOSE,deadline));CHECK(dt_event_error==0);}
    }
    CHECK(sent==total&&received==total);CHECK(!memcmp(payload,echo,total));free(payload);free(echo);
    if(asynchronous){CHECK(wait_events(socket,FD_CLOSE,deadline));CHECK(dt_event_error==0);}
    {char byte;CHECK(dt_hook_recv(socket,&byte,1,0)==0);}
    CHECK(dt_hook_close(socket)==0);
cleanup:
    if(dt_test_pause){CloseHandle(dt_test_pause);dt_test_pause=NULL;}if(hwnd)DestroyWindow(hwnd);
    for(unsigned i=0;i<DT_MAX_CONNECTIONS;i++)CHECK(dt_connections[i]==NULL);
    printf("%s native %s TLS fixture\n",failures?"FAIL":"PASS",mode);return failures?1:0;
}
int main(int argc,char **argv) {
    if(argc==2&&!strcmp(argv[1],"--callsite-release-fail"))return (int)dt_finish_callsite_publication((DT_DISPATCH_RESULT){ERROR_WRITE_FAULT,1});
    if(argc==1){config_tests();import_pointer_tests();startup_gate_tests();callsite_gate_tests();return failures?1:0;}
    if(argc!=3)return 2;
    if(!strcmp(argv[1],"--dll")) {
        HMODULE library=LoadLibraryA(argv[2]);CHECK(library!=NULL);
        if(library){DWORD (WINAPI *initialize)(void*)=(DWORD(WINAPI*)(void*))GetProcAddress(library,"DirectTransportInitialize");CHECK(initialize!=NULL);
            if(initialize){DT_CONFIG invalid={0};CHECK(initialize(&invalid)==ERROR_INVALID_DATA);DT_CONFIG valid=valid_config();CHECK(initialize(&valid)==ERROR_BAD_EXE_FORMAT);SecureZeroMemory(&valid,sizeof(valid));}
            DWORD (WINAPI *gated)(void*)=(DWORD(WINAPI*)(void*))GetProcAddress(library,"DirectTransportInitializeGated");CHECK(gated!=NULL);
            if(gated){DT_GATED_CONFIG invalid={0};CHECK(gated(&invalid)==ERROR_INVALID_DATA);DT_GATED_CONFIG valid={0};valid.configuration=valid_config();valid.connect_gate=1;valid.async_gate=2;CHECK(gated(&valid)==ERROR_BAD_EXE_FORMAT);SecureZeroMemory(&valid,sizeof(valid));}
            DWORD (WINAPI *callsites)(void*)=(DWORD(WINAPI*)(void*))GetProcAddress(library,"DirectTransportInitializeCallsites");CHECK(callsites!=NULL);
            if(callsites){CHECK(callsites(NULL)==ERROR_INVALID_PARAMETER);DT_CALLSITE_CONFIG invalid={0};CHECK(callsites(&invalid)==ERROR_INVALID_DATA);
                DT_CALLSITE_CONFIG valid={0};valid.configuration=valid_config();valid.gate_page=1;valid.dispatch_page=2;
                CHECK(callsites(&valid)==ERROR_BAD_EXE_FORMAT);SecureZeroMemory(&valid,sizeof(valid));}
            CHECK(FreeLibrary(library));}
        puts(failures?"FAIL production DLL export and wrong-image rejection":"PASS production DLL export and wrong-image rejection");return failures?1:0;
    }
    WSADATA ws;if(WSAStartup(MAKEWORD(2,2),&ws))return 2;
    int result=connection_test(argv[1],(unsigned)atoi(argv[2]));WSACleanup();return result;
}
