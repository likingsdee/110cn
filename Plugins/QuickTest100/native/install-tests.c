#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdint.h>
#include <stdio.h>
typedef DWORD (WINAPI *Export)(void *);
typedef LRESULT (CALLBACK *MessageHook)(int,WPARAM,LPARAM);
typedef UINT (WINAPI *RegisterMessage)(LPCWSTR);
static __declspec(noinline) void fault_probe(volatile uint8_t *pointer){volatile uint8_t value=*pointer;(void)value;}
int main(int argc,char **argv){
    if(argc!=2)return 2;
    int caught=0;
    __try{fault_probe((volatile uint8_t *)(uintptr_t)1);}
    __except(EXCEPTION_EXECUTE_HANDLER){caught=1;}
    if(!caught)return 6;
    HMODULE module=LoadLibraryA(argv[1]);if(!module)return 3;
    Export install=(Export)(void *)GetProcAddress(module,"InstallCompanion100");
    Export status=(Export)(void *)GetProcAddress(module,"QuickTestStatus100");
    Export companion=(Export)(void *)GetProcAddress(module,"CompanionStatus100");
    MessageHook message_hook=(MessageHook)(void *)GetProcAddress(module,"QuickTestMessageHook100");
    if(!install || !status || !companion || !message_hook)return 4;
    if(status(NULL)!=0 || install(NULL)!=0x102 || install((void *)1)!=0x102 ||
       install(GetModuleHandleW(NULL))!=0x102 || status(NULL)!=0 || companion(NULL)!=0x102)return 5;
    /* Own test thread only: no windows hook is registered and no game is found. */
    message_hook(-1,PM_REMOVE,0);
    message_hook(0,PM_REMOVE,0);
    MSG unrelated={0};unrelated.message=WM_APP+19;unrelated.wParam=17;unrelated.lParam=23;
    message_hook(0,PM_REMOVE,(LPARAM)&unrelated);
    if(unrelated.message!=WM_APP+19 || unrelated.wParam!=17 || unrelated.lParam!=23 || status(NULL)!=0 || companion(NULL)!=0x102)return 7;
    RegisterMessage register_message=(RegisterMessage)(void *)GetProcAddress(GetModuleHandleW(L"user32.dll"),"RegisterWindowMessageW");
    if(!register_message)return 9;
    MSG untouched={0};untouched.message=register_message(L"DNF100QuickTest.Install.v2");
    untouched.wParam=GetCurrentProcessId();untouched.lParam=1;
    message_hook(0,PM_NOREMOVE,(LPARAM)&untouched);
    if(!untouched.message || untouched.wParam!=GetCurrentProcessId() || untouched.lParam!=1 || status(NULL)!=0)return 8;
    FreeLibrary(module);puts("PASS Win64 SEH, four exports, default off, foreign image rejected, safe unrelated/negative/null/NOREMOVE message chain; no UI/game hook");return 0;
}
