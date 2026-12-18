#ifndef DNF100_DIRECT_TRANSPORT_H
#define DNF100_DIRECT_TRANSPORT_H
#define WIN32_LEAN_AND_MEAN
#include <winsock2.h>
#include <windows.h>
#include <stdint.h>

#pragma pack(push, 1)
typedef struct DT_CONFIG {
    uint32_t size;
    uint32_t version;
    char ipv4[16];
    uint8_t certificate_sha256[32];
    int64_t expires_unix_seconds;
    uint32_t ticket_bytes;
    char ticket[256];
    uint32_t expected_native_town_profile140;
} DT_CONFIG;
typedef struct DT_GATED_CONFIG {
    DT_CONFIG configuration;
    uint64_t connect_gate;
    uint64_t async_gate;
} DT_GATED_CONFIG;
typedef struct DT_CALLSITE_CONFIG {
    DT_CONFIG configuration;
    uint64_t gate_page;
    uint64_t dispatch_page;
} DT_CALLSITE_CONFIG;
#pragma pack(pop)
_Static_assert(sizeof(DT_CONFIG) == 328, "Direct transport configuration ABI");
_Static_assert(sizeof(DT_GATED_CONFIG) == 344, "Gated direct transport configuration ABI");
_Static_assert(sizeof(DT_CALLSITE_CONFIG) == 344, "Callsite direct transport configuration ABI");

#define DT_RING_CAP (256u * 1024u)
#define DT_CIPHER_CAP (256u * 1024u)
#define DT_MAX_CONNECTIONS 32
#define DT_CALLSITE_GATE_STRIDE 128u
#define DT_CALLSITE_GATE_BYTES 76u

/* Zero is success; failures are Win32 error codes, never secret-bearing text. */
__declspec(dllexport) DWORD WINAPI DirectTransportInitialize(void *configuration);
__declspec(dllexport) DWORD WINAPI DirectTransportInitializeGated(void *configuration);
__declspec(dllexport) DWORD WINAPI DirectTransportInitializeCallsites(void *configuration);
#endif
