#include "direct_transport.h"
#include <string.h>
#include <stdlib.h>
#include <stddef.h>
#define SECURITY_WIN32
#include <security.h>
#include <schannel.h>
#include <wincrypt.h>
#include <wininet.h>
#include <ws2tcpip.h>

static int64_t dt_now(void) { FILETIME f;GetSystemTimeAsFileTime(&f);ULARGE_INTEGER t;t.LowPart=f.dwLowDateTime;t.HighPart=f.dwHighDateTime;return (int64_t)(t.QuadPart/10000000ULL)-11644473600LL; }
static int dt_hex(unsigned char c) { return (c>='0'&&c<='9')||(c>='A'&&c<='F')||(c>='a'&&c<='f'); }
static int dt_ipv4(const char text[16],uint32_t *address,int test_loopback) {
    unsigned parts[4]={0};size_t at=0;
    if(!memchr(text,0,16))return 0;
    for(unsigned i=0;i<4;i++) {
        size_t start=at;
        while(at<15&&text[at]>='0'&&text[at]<='9') {parts[i]=parts[i]*10+(unsigned)(text[at++]-'0');if(parts[i]>255)return 0;}
        if(at==start||(at-start>1&&text[start]=='0'))return 0;
        if(i<3) {if(text[at++]!='.')return 0;} else if(text[at])return 0;
    }
    if(!test_loopback&&parts[0]==127)return 0;
    if(parts[0]==0||parts[0]>=224)return 0;
    *address=parts[0]|(parts[1]<<8)|(parts[2]<<16)|(parts[3]<<24);return 1;
}
static int dt_validate_config(const DT_CONFIG *c,int64_t now,int test_loopback) {
    uint32_t ip;unsigned pin=0;const char prefix[]="S9A1-DIRECT/1 cloud:";
    if(!c||c->size!=sizeof(*c)||c->version!=1||c->expected_native_town_profile140>1
       ||c->expires_unix_seconds<=now||c->expires_unix_seconds-now>(43200+300)
       ||!dt_ipv4(c->ipv4,&ip,test_loopback)||c->ticket_bytes<sizeof(prefix)||c->ticket_bytes>256)return 0;
    for(unsigned i=0;i<32;i++)pin|=c->certificate_sha256[i];if(!pin)return 0;
    size_t size=c->ticket_bytes,at=sizeof(prefix)-1;
    if(memcmp(c->ticket,prefix,at))return 0;
    for(size_t i=size;i<256;i++)if(c->ticket[i])return 0;
    uint64_t mid=0,expiry=0;size_t start=at;
    while(at<size&&c->ticket[at]>='0'&&c->ticket[at]<='9') {mid=mid*10+(unsigned)(c->ticket[at++]-'0');if(mid>0xffffffffULL)return 0;}
    if(at==start||!mid||(at-start>1&&c->ticket[start]=='0')||at>=size||c->ticket[at++]!='|')return 0;
    start=at;
    while(at<size&&c->ticket[at]>='0'&&c->ticket[at]<='9') {if(expiry>UINT64_MAX/10-10)return 0;expiry=expiry*10+(unsigned)(c->ticket[at++]-'0');}
    if(at==start||c->ticket[start]=='0'||expiry!=(uint64_t)c->expires_unix_seconds||at>=size||c->ticket[at++]!='|')return 0;
    if(size-at!=32+1+64+1)return 0;
    for(unsigned i=0;i<32;i++)if(!dt_hex((unsigned char)c->ticket[at++]))return 0;
    if(c->ticket[at++]!='|')return 0;
    for(unsigned i=0;i<64;i++)if(!dt_hex((unsigned char)c->ticket[at++]))return 0;
    return c->ticket[at]=='\n';
}

typedef int (WSAAPI *DT_CONNECT_FN)(SOCKET,const struct sockaddr*,int);
typedef int (WSAAPI *DT_SEND_FN)(SOCKET,const char*,int,int);
typedef int (WSAAPI *DT_RECV_FN)(SOCKET,char*,int,int);
typedef int (WSAAPI *DT_CLOSE_FN)(SOCKET);
typedef int (WSAAPI *DT_ASYNC_FN)(SOCKET,HWND,unsigned int,long);
static DT_CONNECT_FN dt_real_connect=connect;
static DT_SEND_FN dt_real_send=send;
static DT_RECV_FN dt_real_recv=recv;
static DT_CLOSE_FN dt_real_close=closesocket;
static DT_ASYNC_FN dt_real_async=WSAAsyncSelect;

typedef struct DT_RING { unsigned char bytes[DT_RING_CAP];size_t start,count; } DT_RING;
static size_t dt_ring_put(DT_RING *r,const unsigned char *data,size_t bytes) {
    if(bytes>DT_RING_CAP-r->count)bytes=DT_RING_CAP-r->count;
    size_t end=(r->start+r->count)%DT_RING_CAP,first=DT_RING_CAP-end;if(first>bytes)first=bytes;
    memcpy(r->bytes+end,data,first);memcpy(r->bytes,data+first,bytes-first);r->count+=bytes;return bytes;
}
static size_t dt_ring_get(DT_RING *r,unsigned char *data,size_t bytes,int peek) {
    if(bytes>r->count)bytes=r->count;size_t first=DT_RING_CAP-r->start;if(first>bytes)first=bytes;
    memcpy(data,r->bytes+r->start,first);memcpy(data+first,r->bytes,bytes-first);
    if(!peek){r->start=(r->start+bytes)%DT_RING_CAP;r->count-=bytes;}return bytes;
}
typedef struct DT_CONNECTION {
    LONG refs,close_owner;
    SOCKET socket;
    CRITICAL_SECTION gate;
    CONDITION_VARIABLE changed;
    HANDLE wake,stop,thread;
    WSAEVENT network;
    HWND hwnd;UINT message;long mask;
    int nonblocking,connecting,connected,done,error,read_posted,write_blocked,close_posted;
    struct sockaddr_in remote;
    DT_RING sending,received;
} DT_CONNECTION;
static SRWLOCK dt_table_lock=SRWLOCK_INIT;
static DT_CONNECTION *dt_connections[DT_MAX_CONNECTIONS];
static DT_CONFIG dt_config;
static uint32_t dt_address;
static uintptr_t dt_image;
static LONG dt_initialized;
#ifdef DIRECT_TRANSPORT_TESTING
static unsigned short dt_test_port;
static HANDLE dt_test_pause;
static int dt_test_scope=1;
static int dt_test_io_limit;
#endif
static int dt_network_send(SOCKET s,const char *p,int n) {
#ifdef DIRECT_TRANSPORT_TESTING
    if(dt_test_io_limit&&n>dt_test_io_limit)n=dt_test_io_limit;
#endif
    return dt_real_send(s,p,n,0);
}
static int dt_network_recv(SOCKET s,char *p,int n) {
#ifdef DIRECT_TRANSPORT_TESTING
    if(dt_test_io_limit&&n>dt_test_io_limit)n=dt_test_io_limit;
#endif
    return dt_real_recv(s,p,n,0);
}

static void dt_release(DT_CONNECTION *c) {
    if(InterlockedDecrement(&c->refs))return;
    if(c->thread)CloseHandle(c->thread);if(c->wake)CloseHandle(c->wake);if(c->stop)CloseHandle(c->stop);
    if(c->network!=WSA_INVALID_EVENT)WSACloseEvent(c->network);
    DeleteCriticalSection(&c->gate);SecureZeroMemory(c,sizeof(*c));free(c);
}
static DT_CONNECTION *dt_find(SOCKET socket) {
    DT_CONNECTION *c=NULL;AcquireSRWLockShared(&dt_table_lock);
    for(unsigned i=0;i<DT_MAX_CONNECTIONS;i++)if(dt_connections[i]&&dt_connections[i]->socket==socket){c=dt_connections[i];InterlockedIncrement(&c->refs);break;}
    ReleaseSRWLockShared(&dt_table_lock);return c;
}
static DT_CONNECTION *dt_new(SOCKET socket) {
    DT_CONNECTION *c=calloc(1,sizeof(*c));if(!c)return NULL;
    c->socket=socket;c->refs=2;c->network=WSA_INVALID_EVENT;InitializeCriticalSection(&c->gate);InitializeConditionVariable(&c->changed);
    c->wake=CreateEventW(NULL,FALSE,FALSE,NULL);c->stop=CreateEventW(NULL,TRUE,FALSE,NULL);c->network=WSACreateEvent();
    if(!c->wake||!c->stop||c->network==WSA_INVALID_EVENT){c->refs=1;dt_release(c);return NULL;}
    AcquireSRWLockExclusive(&dt_table_lock);int inserted=0;
    for(unsigned i=0;i<DT_MAX_CONNECTIONS;i++)if(!dt_connections[i]){dt_connections[i]=c;inserted=1;break;}
    ReleaseSRWLockExclusive(&dt_table_lock);if(!inserted){c->refs=1;dt_release(c);return NULL;}return c;
}
/* Called with gate held; native windows never see ciphertext readiness. */
static void dt_notify(DT_CONNECTION *c,long event,int error) {
    if(c->hwnd&&(c->mask&event)&&!c->close_owner)
        PostMessageW(c->hwnd,c->message,(WPARAM)c->socket,WSAMAKESELECTREPLY(event,error));
}
static void dt_read_notice(DT_CONNECTION *c) {
    if(c->received.count&&!c->read_posted&&(c->mask&FD_READ)){c->read_posted=1;dt_notify(c,FD_READ,0);}
    if(c->done&&!c->received.count&&!c->close_posted&&(c->mask&FD_CLOSE)){c->close_posted=1;dt_notify(c,FD_CLOSE,c->error);}
}
static int dt_stopping(DT_CONNECTION *c) { return WaitForSingleObject(c->stop,0)==WAIT_OBJECT_0; }
static int dt_wait(DT_CONNECTION *c,ULONGLONG deadline,int include_wake) {
    HANDLE h[3]={c->stop,c->network,c->wake};DWORD milliseconds=INFINITE;
    if(deadline) {ULONGLONG now=GetTickCount64();if(now>=deadline){WSASetLastError(WSAETIMEDOUT);return 0;}ULONGLONG left=deadline-now;milliseconds=left>MAXDWORD-1?MAXDWORD-1:(DWORD)left;}
    DWORD result=WaitForMultipleObjects(include_wake?3:2,h,FALSE,milliseconds);
    if(result==WAIT_OBJECT_0){WSASetLastError(WSA_OPERATION_ABORTED);return 0;}
    if(result==WAIT_OBJECT_0+1){WSANETWORKEVENTS events;if(WSAEnumNetworkEvents(c->socket,c->network,&events)){return 0;}return 1;}
    if(include_wake&&result==WAIT_OBJECT_0+2)return 1;
    WSASetLastError(result==WAIT_TIMEOUT?WSAETIMEDOUT:WSAECONNABORTED);return 0;
}
static int dt_raw_write(DT_CONNECTION *c,const void *data,size_t bytes,ULONGLONG deadline) {
    const char *p=data;
    while(bytes&&!dt_stopping(c)) {
        int count=dt_network_send(c->socket,p,(int)bytes);
        if(count>0){p+=count;bytes-=(size_t)count;continue;}
        if(count==SOCKET_ERROR&&WSAGetLastError()==WSAEWOULDBLOCK){if(dt_wait(c,deadline,0))continue;}
        return 0;
    }
    return bytes==0;
}
typedef struct DT_TLS {
    CredHandle credential;CtxtHandle context;int has_credential,has_context;
    SecPkgContext_StreamSizes sizes;
    unsigned char encrypted[DT_CIPHER_CAP],plaintext[65536],output[65536];
    size_t encrypted_bytes,plaintext_bytes,plaintext_at;
} DT_TLS;
static void dt_tls_free(DT_TLS *t) {
    if(t->has_context)DeleteSecurityContext(&t->context);if(t->has_credential)FreeCredentialsHandle(&t->credential);
    SecureZeroMemory(t,sizeof(*t));free(t);
}
static int dt_raw_read(DT_CONNECTION *c,DT_TLS *t,ULONGLONG deadline) {
    if(t->encrypted_bytes==sizeof(t->encrypted)){WSASetLastError(WSAEMSGSIZE);return 0;}
    for(;;) {
        int count=dt_network_recv(c->socket,(char*)t->encrypted+t->encrypted_bytes,(int)(sizeof(t->encrypted)-t->encrypted_bytes));
        if(count>0){t->encrypted_bytes+=(size_t)count;return 1;}
        if(count==SOCKET_ERROR&&WSAGetLastError()==WSAEWOULDBLOCK){if(dt_wait(c,deadline,0))continue;return 0;}
        if(count==0)WSASetLastError(WSAECONNRESET);return 0; /* TLS truncation is not EOF. */
    }
}
static int dt_certificate(DT_TLS *t) {
    PCCERT_CONTEXT cert=NULL;DWORD bytes=32;unsigned char actual[32];int accepted=0;
    if(QueryContextAttributesA(&t->context,SECPKG_ATTR_REMOTE_CERT_CONTEXT,&cert)!=SEC_E_OK)return 0;
    if(CertVerifyTimeValidity(NULL,cert->pCertInfo)!=0)goto done;
    if(!CryptHashCertificate2(BCRYPT_SHA256_ALGORITHM,0,NULL,cert->pbCertEncoded,cert->cbCertEncoded,actual,&bytes)||bytes!=32)goto done;
    unsigned difference=0;for(unsigned i=0;i<32;i++)difference|=actual[i]^dt_config.certificate_sha256[i];if(difference)goto done;
    /* The authenticated launch metadata pins the trust anchor. SSL policy still
       checks endpoint name, server EKU and all validity/chain constraints. No AIA
       or revocation network fetch may outlive cancellation. */
    CERT_CHAIN_PARA para={0};PCCERT_CHAIN_CONTEXT chain=NULL;para.cbSize=sizeof(para);
    if(!CertGetCertificateChain(NULL,cert,NULL,cert->hCertStore,&para,CERT_CHAIN_CACHE_ONLY_URL_RETRIEVAL|CERT_CHAIN_REVOCATION_CHECK_CACHE_ONLY,NULL,&chain))goto done;
    wchar_t name[16];for(unsigned i=0;i<16;i++)name[i]=(wchar_t)(unsigned char)dt_config.ipv4[i];
    SSL_EXTRA_CERT_CHAIN_POLICY_PARA ssl={0};ssl.cbSize=sizeof(ssl);ssl.dwAuthType=AUTHTYPE_SERVER;ssl.pwszServerName=name;
    ssl.fdwChecks=SECURITY_FLAG_IGNORE_UNKNOWN_CA|SECURITY_FLAG_IGNORE_REVOCATION;
    CERT_CHAIN_POLICY_PARA policy={0};CERT_CHAIN_POLICY_STATUS status={0};policy.cbSize=sizeof(policy);policy.pvExtraPolicyPara=&ssl;status.cbSize=sizeof(status);
    accepted=CertVerifyCertificateChainPolicy(CERT_CHAIN_POLICY_SSL,chain,&policy,&status)&&status.dwError==0;
    CertFreeCertificateChain(chain);
done:SecureZeroMemory(actual,sizeof(actual));CertFreeCertificateContext(cert);return accepted;
}
static int dt_tls_handshake(DT_CONNECTION *c,DT_TLS *t,ULONGLONG deadline) {
    SCHANNEL_CRED config={0};TimeStamp expiry;config.dwVersion=SCHANNEL_CRED_VERSION;
    config.grbitEnabledProtocols=SP_PROT_TLS1_2_CLIENT;
    config.dwFlags=SCH_CRED_MANUAL_CRED_VALIDATION|SCH_CRED_NO_DEFAULT_CREDS|SCH_USE_STRONG_CRYPTO;
    SECURITY_STATUS status=AcquireCredentialsHandleA(NULL,UNISP_NAME_A,SECPKG_CRED_OUTBOUND,NULL,&config,NULL,NULL,&t->credential,&expiry);
    if(status!=SEC_E_OK)return 0;t->has_credential=1;
    const ULONG flags=ISC_REQ_SEQUENCE_DETECT|ISC_REQ_REPLAY_DETECT|ISC_REQ_CONFIDENTIALITY|ISC_REQ_EXTENDED_ERROR|ISC_REQ_ALLOCATE_MEMORY|ISC_REQ_STREAM;
    int first=1;
    for(;;) {
        SecBuffer in[2]={{(unsigned long)t->encrypted_bytes,SECBUFFER_TOKEN,t->encrypted},{0,SECBUFFER_EMPTY,NULL}};
        SecBuffer out={0,SECBUFFER_TOKEN,NULL};SecBufferDesc id={SECBUFFER_VERSION,2,in},od={SECBUFFER_VERSION,1,&out};ULONG attributes=0;
        status=InitializeSecurityContextA(&t->credential,first?NULL:&t->context,dt_config.ipv4,flags,0,SECURITY_NATIVE_DREP,
            first?NULL:&id,0,&t->context,&od,&attributes,&expiry);
        if(status==SEC_E_OK||status==SEC_I_CONTINUE_NEEDED||status==SEC_E_INCOMPLETE_MESSAGE)t->has_context=1;
        if(out.pvBuffer){int sent=out.cbBuffer==0||dt_raw_write(c,out.pvBuffer,out.cbBuffer,deadline);FreeContextBuffer(out.pvBuffer);if(!sent)return 0;}
        if(status==SEC_E_INCOMPLETE_MESSAGE){if(!dt_raw_read(c,t,deadline))return 0;first=0;continue;}
        if(status!=SEC_E_OK&&status!=SEC_I_CONTINUE_NEEDED)return 0;
        if(!first){size_t extra=in[1].BufferType==SECBUFFER_EXTRA?in[1].cbBuffer:0;if(extra>t->encrypted_bytes)return 0;
            memmove(t->encrypted,t->encrypted+t->encrypted_bytes-extra,extra);t->encrypted_bytes=extra;}
        first=0;
        if(status==SEC_E_OK)break;
        if(!t->encrypted_bytes&&!dt_raw_read(c,t,deadline))return 0;
    }
    if(!dt_certificate(t)||QueryContextAttributesA(&t->context,SECPKG_ATTR_STREAM_SIZES,&t->sizes)!=SEC_E_OK)return 0;
    return t->sizes.cbMaximumMessage>0&&t->sizes.cbHeader+t->sizes.cbMaximumMessage+t->sizes.cbTrailer<=sizeof(t->output);
}
static int dt_tls_write(DT_CONNECTION *c,DT_TLS *t,const unsigned char *bytes,size_t count,ULONGLONG deadline) {
    while(count) {
        size_t n=count>t->sizes.cbMaximumMessage?t->sizes.cbMaximumMessage:count;
        memcpy(t->output+t->sizes.cbHeader,bytes,n);
        SecBuffer sb[4]={{t->sizes.cbHeader,SECBUFFER_STREAM_HEADER,t->output},{(ULONG)n,SECBUFFER_DATA,t->output+t->sizes.cbHeader},
            {t->sizes.cbTrailer,SECBUFFER_STREAM_TRAILER,t->output+t->sizes.cbHeader+n},{0,SECBUFFER_EMPTY,NULL}};
        SecBufferDesc desc={SECBUFFER_VERSION,4,sb};if(EncryptMessage(&t->context,0,&desc,0)!=SEC_E_OK)return 0;
        if(!dt_raw_write(c,t->output,(size_t)sb[0].cbBuffer+sb[1].cbBuffer+sb[2].cbBuffer,deadline))return 0;
        bytes+=n;count-=n;
    }return 1;
}
/* 1 plaintext, 0 incomplete, 2 authenticated close_notify, -1 failure. */
static int dt_tls_decode(DT_TLS *t) {
    if(t->plaintext_at<t->plaintext_bytes)return 1;
    t->plaintext_at=t->plaintext_bytes=0;if(!t->encrypted_bytes)return 0;
    SecBuffer sb[4]={{(ULONG)t->encrypted_bytes,SECBUFFER_DATA,t->encrypted},{0,SECBUFFER_EMPTY,NULL},{0,SECBUFFER_EMPTY,NULL},{0,SECBUFFER_EMPTY,NULL}};
    SecBufferDesc desc={SECBUFFER_VERSION,4,sb};SECURITY_STATUS status=DecryptMessage(&t->context,&desc,0,NULL);
    if(status==SEC_E_INCOMPLETE_MESSAGE)return 0;
    if(status==SEC_I_CONTEXT_EXPIRED)return 2; /* Renegotiation is deliberately rejected. */
    if(status!=SEC_E_OK)return -1;
    size_t extra=0;
    for(unsigned i=0;i<4;i++) {
        if(sb[i].BufferType==SECBUFFER_DATA){if(sb[i].cbBuffer>sizeof(t->plaintext)-t->plaintext_bytes)return -1;
            memcpy(t->plaintext+t->plaintext_bytes,sb[i].pvBuffer,sb[i].cbBuffer);t->plaintext_bytes+=sb[i].cbBuffer;}
        if(sb[i].BufferType==SECBUFFER_EXTRA)extra=sb[i].cbBuffer;
    }
    if(extra>t->encrypted_bytes)return -1;
    memmove(t->encrypted,t->encrypted+t->encrypted_bytes-extra,extra);t->encrypted_bytes=extra;
    return t->plaintext_bytes?1:3; /* An empty authenticated record was consumed. */
}
static int dt_admission(DT_CONNECTION *c,DT_TLS *t,ULONGLONG deadline) {
    static const char expected[]="S9A1-DIRECT-OK0\n";char received[sizeof(expected)-1];size_t used=0;
    if(!dt_tls_write(c,t,(const unsigned char*)dt_config.ticket,dt_config.ticket_bytes,deadline))return 0;
    while(used<sizeof(received)) {
        int result=dt_tls_decode(t);if(result<0||result==2)return 0;
        if(result==3)continue;
        if(result==0){if(!dt_raw_read(c,t,deadline))return 0;continue;}
        size_t n=t->plaintext_bytes-t->plaintext_at;if(n>sizeof(received)-used)n=sizeof(received)-used;
        memcpy(received+used,t->plaintext+t->plaintext_at,n);t->plaintext_at+=n;used+=n;
    }
    received[sizeof(received)-2]-=(char)dt_config.expected_native_town_profile140;
    return !memcmp(received,expected,sizeof(received));
}
static DWORD WINAPI dt_worker(void *argument) {
    DT_CONNECTION *c=argument;DT_TLS *t=calloc(1,sizeof(*t));int error=WSAECONNABORTED,clean=0,ready=0;
    ULONGLONG deadline=GetTickCount64()+15000;
    if(!t)goto finished;
    if(WSAEventSelect(c->socket,c->network,FD_CONNECT|FD_READ|FD_WRITE|FD_CLOSE))goto finished;
    int result=dt_real_connect(c->socket,(const struct sockaddr*)&c->remote,sizeof(c->remote));
    if(result==SOCKET_ERROR&&WSAGetLastError()!=WSAEWOULDBLOCK)goto finished;
    if(result==SOCKET_ERROR) {
        for(;;){if(!dt_wait(c,deadline,0))goto finished;int status=0;int n=sizeof(status);
            if(getsockopt(c->socket,SOL_SOCKET,SO_ERROR,(char*)&status,&n)||status){if(status)error=status;goto finished;}
            struct sockaddr_in peer;int bytes=sizeof(peer);if(!getpeername(c->socket,(struct sockaddr*)&peer,&bytes))break;
        }
    }
    if(!dt_tls_handshake(c,t,deadline)||!dt_admission(c,t,deadline))goto finished;
    EnterCriticalSection(&c->gate);c->connecting=0;c->connected=1;ready=1;
    dt_notify(c,FD_CONNECT,0);WakeAllConditionVariable(&c->changed);LeaveCriticalSection(&c->gate);
#ifdef DIRECT_TRANSPORT_TESTING
    if(dt_test_pause){HANDLE handles[2]={c->stop,dt_test_pause};if(WaitForMultipleObjects(2,handles,FALSE,INFINITE)==WAIT_OBJECT_0)goto finished;}
#endif
    while(!dt_stopping(c)) {
        unsigned char outbound[16384];size_t sending;
        EnterCriticalSection(&c->gate);sending=dt_ring_get(&c->sending,outbound,sizeof(outbound),1);LeaveCriticalSection(&c->gate);
        if(sending) {
            if(!dt_tls_write(c,t,outbound,sending,GetTickCount64()+30000))goto finished;
            EnterCriticalSection(&c->gate);dt_ring_get(&c->sending,outbound,sending,0);
            if(c->write_blocked){c->write_blocked=0;dt_notify(c,FD_WRITE,0);}WakeAllConditionVariable(&c->changed);LeaveCriticalSection(&c->gate);
            SecureZeroMemory(outbound,sizeof(outbound));
        }
        int progress=sending!=0,room;
        for(;;) {
            EnterCriticalSection(&c->gate);room=c->received.count<DT_RING_CAP;LeaveCriticalSection(&c->gate);if(!room)break;
            int decoded=dt_tls_decode(t);if(decoded<0)goto finished;if(decoded==2){clean=1;goto finished;}if(decoded==3){progress=1;continue;}
            if(decoded==1) {
                EnterCriticalSection(&c->gate);size_t copied=dt_ring_put(&c->received,t->plaintext+t->plaintext_at,t->plaintext_bytes-t->plaintext_at);
                t->plaintext_at+=copied;dt_read_notice(c);WakeAllConditionVariable(&c->changed);LeaveCriticalSection(&c->gate);progress=1;continue;
            }
            if(t->encrypted_bytes==sizeof(t->encrypted)){error=WSAEMSGSIZE;goto finished;}
            int n=dt_network_recv(c->socket,(char*)t->encrypted+t->encrypted_bytes,(int)(sizeof(t->encrypted)-t->encrypted_bytes));
            if(n>0){t->encrypted_bytes+=(size_t)n;progress=1;continue;}
            if(n==0){error=WSAECONNRESET;goto finished;}
            if(WSAGetLastError()!=WSAEWOULDBLOCK)goto finished;break;
        }
        if(!progress&&!dt_wait(c,0,1))goto finished;
    }
finished:
    if(t)dt_tls_free(t);
    EnterCriticalSection(&c->gate);c->done=1;c->connecting=0;c->error=clean?0:error;
    if(!ready)dt_notify(c,FD_CONNECT,c->error);dt_read_notice(c);WakeAllConditionVariable(&c->changed);LeaveCriticalSection(&c->gate);
    dt_release(c);return 0;
}
static int dt_allowed_port(unsigned port) {
#ifdef DIRECT_TRANSPORT_TESTING
    if(dt_test_port&&port==dt_test_port)return 1;
#endif
    static const unsigned short ports[]={7001,10019,10501,10252,10063,10023,10032,10045,10050,10054,10066,10067,10068,10069,10071,10072,10073,10074,10075,10076,10078};
    for(unsigned i=0;i<sizeof(ports)/sizeof(ports[0]);i++)if(port==ports[i])return 1;return 0;
}
static int dt_call_scope(uintptr_t return_address,int connect_call) {
#ifdef DIRECT_TRANSPORT_TESTING
    (void)return_address;(void)connect_call;return dt_test_scope;
#else
    uintptr_t rva=return_address-dt_image;
    return connect_call?(rva==0x331FB45||rva==0x51AB243):(rva==0x51AB186||rva==0x51AB3C3||rva==0x51AEB13);
#endif
}
static int WSAAPI dt_hook_async(SOCKET socket,HWND hwnd,unsigned int message,long mask) {
    DT_CONNECTION *c=dt_find(socket);
    if(!c&&!dt_call_scope((uintptr_t)__builtin_return_address(0),0))return dt_real_async(socket,hwnd,message,mask);
    if(!c){c=dt_new(socket);if(!c){WSASetLastError(WSAENOBUFS);return SOCKET_ERROR;}}
    EnterCriticalSection(&c->gate);c->hwnd=hwnd;c->message=message;c->mask=mask;c->nonblocking=1;
    if(c->connected&&(mask&FD_WRITE))dt_notify(c,FD_WRITE,0);dt_read_notice(c);LeaveCriticalSection(&c->gate);dt_release(c);return 0;
}
static int WSAAPI dt_hook_connect(SOCKET socket,const struct sockaddr *address,int length) {
    if(!dt_call_scope((uintptr_t)__builtin_return_address(0),1))return dt_real_connect(socket,address,length);
    if(!address||length!=(int)sizeof(struct sockaddr_in)||address->sa_family!=AF_INET){WSASetLastError(WSAEACCES);return SOCKET_ERROR;}
    const struct sockaddr_in *remote=(const struct sockaddr_in*)address;
    if(remote->sin_addr.s_addr!=dt_address||!dt_allowed_port(ntohs(remote->sin_port))||dt_config.expires_unix_seconds<=dt_now()){WSASetLastError(WSAEACCES);return SOCKET_ERROR;}
    DT_CONNECTION *c=dt_find(socket);if(!c)c=dt_new(socket);if(!c){WSASetLastError(WSAENOBUFS);return SOCKET_ERROR;}
    EnterCriticalSection(&c->gate);
    if(c->thread||c->close_owner){LeaveCriticalSection(&c->gate);dt_release(c);WSASetLastError(WSAEALREADY);return SOCKET_ERROR;}
    c->remote=*remote;c->connecting=1;InterlockedIncrement(&c->refs);c->thread=CreateThread(NULL,0,dt_worker,c,0,NULL);
    if(!c->thread){c->connecting=0;c->done=1;c->error=WSAENOBUFS;dt_release(c);}
    int nonblocking=c->nonblocking;
    if(!c->thread){int error=c->error;LeaveCriticalSection(&c->gate);dt_release(c);WSASetLastError(error);return SOCKET_ERROR;}
    if(nonblocking){LeaveCriticalSection(&c->gate);dt_release(c);WSASetLastError(WSAEWOULDBLOCK);return SOCKET_ERROR;}
    while(c->connecting&&!c->close_owner)SleepConditionVariableCS(&c->changed,&c->gate,INFINITE);
    int success=c->connected,error=c->error;LeaveCriticalSection(&c->gate);dt_release(c);
    if(!success)WSASetLastError(error?error:WSAECONNABORTED);return success?0:SOCKET_ERROR;
}
static int WSAAPI dt_hook_send(SOCKET socket,const char *bytes,int length,int flags) {
    DT_CONNECTION *c=dt_find(socket);if(!c)return dt_real_send(socket,bytes,length,flags);
    int result=SOCKET_ERROR,error=0;
    EnterCriticalSection(&c->gate);
    if(length<0||(!bytes&&length)||flags){error=WSAEINVAL;goto done;}
    if(!length){result=0;goto done;}
    while(!c->done&&!c->close_owner&&c->connected&&c->sending.count==DT_RING_CAP&&!c->nonblocking)SleepConditionVariableCS(&c->changed,&c->gate,INFINITE);
    if(c->done||c->close_owner){error=c->error?c->error:WSAESHUTDOWN;goto done;}
    if(!c->connected){error=WSAENOTCONN;goto done;}
    result=(int)dt_ring_put(&c->sending,(const unsigned char*)bytes,(size_t)length);
    if(!result){c->write_blocked=1;result=SOCKET_ERROR;error=WSAEWOULDBLOCK;}else SetEvent(c->wake);
done:LeaveCriticalSection(&c->gate);dt_release(c);if(error)WSASetLastError(error);return result;
}
static int WSAAPI dt_hook_recv(SOCKET socket,char *bytes,int length,int flags) {
    DT_CONNECTION *c=dt_find(socket);if(!c)return dt_real_recv(socket,bytes,length,flags);
    int result=SOCKET_ERROR,error=0;EnterCriticalSection(&c->gate);
    if(length<0||(!bytes&&length)||(flags!=0&&flags!=MSG_PEEK)){error=WSAEINVAL;goto done;}
    if(!length){result=0;goto done;}
    c->read_posted=0;
    while(!c->received.count&&!c->done&&!c->close_owner&&c->connected&&!c->nonblocking)SleepConditionVariableCS(&c->changed,&c->gate,INFINITE);
    if(c->received.count){result=(int)dt_ring_get(&c->received,(unsigned char*)bytes,(size_t)length,flags==MSG_PEEK);SetEvent(c->wake);dt_read_notice(c);goto done;}
    if(c->close_owner){error=WSAESHUTDOWN;goto done;}
    if(c->done){if(c->error)error=c->error;else result=0;dt_read_notice(c);goto done;}
    error=c->connected?WSAEWOULDBLOCK:WSAENOTCONN;
done:LeaveCriticalSection(&c->gate);dt_release(c);if(error)WSASetLastError(error);return result;
}
static int WSAAPI dt_hook_close(SOCKET socket) {
    DT_CONNECTION *c=dt_find(socket);if(!c)return dt_real_close(socket);
    if(InterlockedCompareExchange(&c->close_owner,1,0)){dt_release(c);WSASetLastError(WSAENOTSOCK);return SOCKET_ERROR;}
    SetEvent(c->stop);SetEvent(c->wake);EnterCriticalSection(&c->gate);WakeAllConditionVariable(&c->changed);HANDLE thread=c->thread;LeaveCriticalSection(&c->gate);
    shutdown(socket,SD_BOTH);if(thread)WaitForSingleObject(thread,INFINITE);
    AcquireSRWLockExclusive(&dt_table_lock);
    int result=dt_real_close(socket),error=WSAGetLastError();
    for(unsigned i=0;i<DT_MAX_CONNECTIONS;i++)if(dt_connections[i]==c){dt_connections[i]=NULL;dt_release(c);break;}
    ReleaseSRWLockExclusive(&dt_table_lock);dt_release(c);WSASetLastError(error);return result;
}
static DWORD dt_initialize(const DT_CONFIG *config,int test_mode) {
    if(!dt_validate_config(config,dt_now(),test_mode))return ERROR_INVALID_DATA;
    if(InterlockedCompareExchange(&dt_initialized,1,0))return ERROR_ALREADY_INITIALIZED;
    dt_config=*config;dt_ipv4(dt_config.ipv4,&dt_address,test_mode);return ERROR_SUCCESS;
}
typedef struct DT_CALLSITE {uintptr_t rva;unsigned api;} DT_CALLSITE;
static const DT_CALLSITE dt_callsites[17]={
    {0x331FB3F,0},{0x51AB23D,0},
    {0x332037C,1},{0x332047D,1},{0x332053D,1},{0x332063C,1},{0x51AF20E,1},
    {0x3320151,2},{0x3320176,2},{0x51AED15,2},
    {0x331FBA1,3},{0x331FE10,3},{0x331FE5F,3},{0x51AB5BA,3},
    {0x51AB180,4},{0x51AB3BD,4},{0x51AEB0D,4}};
typedef struct DT_DISPATCH_RESULT {DWORD error;unsigned released;} DT_DISPATCH_RESULT;
static int dt_readable(const void *pointer,size_t bytes) {
    uintptr_t address=(uintptr_t)pointer;MEMORY_BASIC_INFORMATION info;
    if(!address||address>UINTPTR_MAX-bytes||!VirtualQuery(pointer,&info,sizeof(info))||info.State!=MEM_COMMIT
       ||(info.Protect&(PAGE_NOACCESS|PAGE_GUARD)))return 0;
    return address+bytes<=(uintptr_t)info.BaseAddress+info.RegionSize;
}
static int dt_validate_callsite_gates(uintptr_t image,uintptr_t gates,uintptr_t dispatch) {
    static const unsigned char prefix[42]={0x51,0x52,0x41,0x50,0x41,0x51,0x48,0x83,0xec,0x28,
        0x48,0xb9,0,0,0,0,0,0,0,0,0x48,0xb8,0,0,0,0,0,0,0,0,0xff,0xd0,
        0x48,0x83,0xc4,0x28,0x41,0x59,0x41,0x58,0x5a,0x59};
    static const unsigned char pattern[34]={0x49,0xbb,0,0,0,0,0,0,0,0,0x49,0xba,0,0,0,0,0,0,0,0,
        0x49,0x8b,0x03,0x4c,0x39,0xd0,0x75,0x04,0xf3,0x90,0xeb,0xf4,0xff,0xe0};
    MEMORY_BASIC_INFORMATION code,data,following;
    if(!image||image>UINTPTR_MAX-0x51AF214||!gates||(gates&4095)||gates>=0x800000000000ULL-8192
       ||dispatch!=gates+4096||!VirtualQuery((void*)gates,&code,sizeof(code))
       ||!VirtualQuery((void*)dispatch,&data,sizeof(data))||!VirtualQuery((void*)(dispatch+4096),&following,sizeof(following)))return 0;
    if(code.State!=MEM_COMMIT||data.State!=MEM_COMMIT||code.Type!=MEM_PRIVATE||data.Type!=MEM_PRIVATE
       ||code.Protect!=PAGE_EXECUTE_READ||data.Protect!=PAGE_READWRITE
       ||code.AllocationProtect!=PAGE_READWRITE||data.AllocationProtect!=PAGE_READWRITE
       ||(uintptr_t)code.BaseAddress!=gates||code.RegionSize!=4096||(uintptr_t)data.BaseAddress!=dispatch||data.RegionSize!=4096
       ||(uintptr_t)code.AllocationBase!=gates||(uintptr_t)data.AllocationBase!=gates||(uintptr_t)following.AllocationBase==gates)return 0;
    for(unsigned i=0;i<5;i++) {
        unsigned char expected[DT_CALLSITE_GATE_BYTES];memcpy(expected,prefix,sizeof(prefix));memcpy(expected+sizeof(prefix),pattern,sizeof(pattern));
        uint64_t slot=dispatch+i*8,self=gates+i*DT_CALLSITE_GATE_STRIDE,context=dispatch+64,bootstrap=gates+1024;
        memcpy(expected+12,&context,8);memcpy(expected+22,&bootstrap,8);memcpy(expected+44,&slot,8);memcpy(expected+54,&self,8);
        if(memcmp((void*)(uintptr_t)self,expected,sizeof(expected))||*(void*volatile*)(uintptr_t)slot!=(void*)(uintptr_t)self)return 0;
    }
    for(unsigned n=0;n<17;n++) {
        uintptr_t address=image+dt_callsites[n].rva;if(!dt_readable((void*)address,6))return 0;
        const unsigned char *call=(const unsigned char*)address;int32_t displacement;
        if(call[0]!=0xff||call[1]!=0x15)return 0;memcpy(&displacement,call+2,4);
        if(address+6+(intptr_t)displacement!=dispatch+dt_callsites[n].api*8)return 0;
    }
    return 1;
}
static DT_DISPATCH_RESULT dt_publish_callsite_dispatch(uintptr_t gates,uintptr_t dispatch) {
    static const unsigned order[5]={1,2,3,4,0};
    void *hooks[5]={(void*)dt_hook_connect,(void*)dt_hook_send,(void*)dt_hook_recv,(void*)dt_hook_close,(void*)dt_hook_async};
    for(unsigned n=0;n<5;n++) {
        unsigned api=order[n];void *expected=(void*)(gates+api*DT_CALLSITE_GATE_STRIDE);
        if(InterlockedCompareExchangePointer((void*volatile*)(dispatch+api*8),hooks[api],expected)!=expected)
            return (DT_DISPATCH_RESULT){ERROR_WRITE_FAULT,n};
    }
    return (DT_DISPATCH_RESULT){ERROR_SUCCESS,5};
}
static DWORD dt_finish_callsite_publication(DT_DISPATCH_RESULT published) {
    if(!published.error)return ERROR_SUCCESS;
    if(published.released) {
        /* Even a released async/send adapter can own state. A partial
           publication cannot be undone by restoring call instructions. */
        TerminateProcess(GetCurrentProcess(),published.error);ExitProcess(published.error);
    }
    SecureZeroMemory(&dt_config,sizeof(dt_config));dt_address=0;dt_image=0;InterlockedExchange(&dt_initialized,0);
    return published.error;
}
DWORD WINAPI DirectTransportInitializeCallsites(void *configuration) {
    if(!configuration||!dt_readable(configuration,sizeof(DT_CALLSITE_CONFIG)))return ERROR_INVALID_PARAMETER;
    DT_CONFIG config;memcpy(&config,configuration,sizeof(config));
    if(!dt_validate_config(&config,dt_now(),0)){SecureZeroMemory(&config,sizeof(config));return ERROR_INVALID_DATA;}
    uintptr_t image=(uintptr_t)GetModuleHandleW(NULL);IMAGE_DOS_HEADER *dos=(IMAGE_DOS_HEADER*)image;
    if(!dt_readable(dos,sizeof(*dos))||dos->e_magic!=IMAGE_DOS_SIGNATURE||dos->e_lfanew<=0||dos->e_lfanew>1024*1024) {
        SecureZeroMemory(&config,sizeof(config));return ERROR_BAD_EXE_FORMAT;
    }
    IMAGE_NT_HEADERS64 *nt=(IMAGE_NT_HEADERS64*)(image+(uintptr_t)dos->e_lfanew);
    if(!dt_readable(nt,sizeof(*nt))||nt->Signature!=IMAGE_NT_SIGNATURE||nt->FileHeader.Machine!=IMAGE_FILE_MACHINE_AMD64
       ||nt->OptionalHeader.Magic!=IMAGE_NT_OPTIONAL_HDR64_MAGIC||nt->OptionalHeader.SizeOfImage<=0x51AF214) {
        SecureZeroMemory(&config,sizeof(config));return ERROR_BAD_EXE_FORMAT;
    }
    uint64_t gates,dispatch;memcpy(&gates,(unsigned char*)configuration+328,8);memcpy(&dispatch,(unsigned char*)configuration+336,8);
    if(!dt_validate_callsite_gates(image,(uintptr_t)gates,(uintptr_t)dispatch)) {
        SecureZeroMemory(&config,sizeof(config));return ERROR_REVISION_MISMATCH;
    }
    DWORD error=dt_initialize(&config,0);SecureZeroMemory(&config,sizeof(config));if(error)return error;
    dt_image=image;
    /* No original IAT or protector proxy is read, called, or written here.
       Every adapter is ready before connect's dispatcher can leave its gate. */
    return dt_finish_callsite_publication(dt_publish_callsite_dispatch((uintptr_t)gates,(uintptr_t)dispatch));
}
static int dt_validate_startup_gate(uintptr_t gate,uintptr_t image,uintptr_t original,int asynchronous) {
    static const unsigned char pattern[114]={0x4C,0x8B,0x14,0x24,0x49,0xBB,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x4D,0x39,0xDA,0x0F,0x84,0x32,0x00,0x00,0x00,0x49,0xBB,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x4D,0x39,0xDA,0x0F,0x84,0x1F,0x00,0x00,0x00,0x49,0xBB,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x4D,0x39,0xDA,0x0F,0x84,0x0C,0x00,0x00,0x00,0x48,0xB8,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0xFF,0xE0,0x49,0xBB,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x49,0x8B,0x03,0x49,0xBA,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x4C,0x39,0xD0,0x0F,0x85,0x07,0x00,0x00,0x00,0xF3,0x90,0xE9,0xE3,0xFF,0xFF,0xFF,0xFF,0xE0};
    MEMORY_BASIC_INFORMATION info;
    if(!gate||gate>UINTPTR_MAX-sizeof(pattern)||!VirtualQuery((void*)gate,&info,sizeof(info))
       ||info.State!=MEM_COMMIT||info.Type!=MEM_PRIVATE||info.Protect!=PAGE_EXECUTE_READ
       ||gate+sizeof(pattern)>(uintptr_t)info.BaseAddress+info.RegionSize)return 0;
    unsigned char expected[sizeof(pattern)];memcpy(expected,pattern,sizeof(expected));
    const unsigned offsets[6]={6,25,44,63,75,88};
    uint64_t values[6]={image+(asynchronous?0x51AB186:0x331FB45),image+(asynchronous?0x51AB3C3:0x51AB243),
        asynchronous?image+0x51AEB13:0,original,image+(asynchronous?0x7156090:0x7156178),gate};
    for(unsigned i=0;i<6;i++)memcpy(expected+offsets[i],&values[i],8);
    return memcmp((const void*)gate,expected,sizeof(expected))==0;
}
#ifndef DIRECT_TRANSPORT_TESTING
static DWORD dt_install_production(void *configuration,uintptr_t connect_gate,uintptr_t async_gate) {
    if(!configuration||!dt_readable(configuration,sizeof(DT_CONFIG)))return ERROR_INVALID_PARAMETER;
    DT_CONFIG config;memcpy(&config,configuration,sizeof(config));
    if(!dt_validate_config(&config,dt_now(),0)){SecureZeroMemory(&config,sizeof(config));return ERROR_INVALID_DATA;}
    uintptr_t image=(uintptr_t)GetModuleHandleW(NULL);IMAGE_DOS_HEADER *dos=(IMAGE_DOS_HEADER*)image;
    if(!dos||dos->e_magic!=IMAGE_DOS_SIGNATURE||dos->e_lfanew<=0){SecureZeroMemory(&config,sizeof(config));return ERROR_BAD_EXE_FORMAT;}
    IMAGE_NT_HEADERS64 *nt=(IMAGE_NT_HEADERS64*)(image+(uintptr_t)dos->e_lfanew);
    if(nt->Signature!=IMAGE_NT_SIGNATURE||nt->FileHeader.Machine!=IMAGE_FILE_MACHINE_AMD64||nt->OptionalHeader.SizeOfImage<=0x7156190){SecureZeroMemory(&config,sizeof(config));return ERROR_BAD_EXE_FORMAT;}
    static const struct {uintptr_t rva;unsigned char code[6];} signatures[]={
        {0x331FB3F,{0xff,0x15,0x33,0x66,0xe3,0x03}},{0x51AB23D,{0xff,0x15,0x35,0xaf,0xfa,0x01}},
        {0x51AB180,{0xff,0x15,0x0a,0xaf,0xfa,0x01}},{0x51AB3BD,{0xff,0x15,0xcd,0xac,0xfa,0x01}},
        {0x51AEB0D,{0xff,0x15,0x7d,0x75,0xfa,0x01}},{0x51AED15,{0xff,0x15,0x25,0x74,0xfa,0x01}},
        {0x51AF20E,{0xff,0x15,0x24,0x6f,0xfa,0x01}},{0x51AB5BA,{0xff,0x15,0x88,0xab,0xfa,0x01}}};
    for(unsigned i=0;i<sizeof(signatures)/sizeof(signatures[0]);i++)if(!dt_readable((void*)(image+signatures[i].rva),6)||memcmp((void*)(image+signatures[i].rva),signatures[i].code,6)){SecureZeroMemory(&config,sizeof(config));return ERROR_REVISION_MISMATCH;}
    const uintptr_t rvas[5]={0x7156178,0x7156138,0x7156140,0x7156148,0x7156090};
    void *expected[5]={(void*)dt_real_connect,(void*)dt_real_send,(void*)dt_real_recv,(void*)dt_real_close,(void*)dt_real_async};
    void *replacement[5]={(void*)dt_hook_connect,(void*)dt_hook_send,(void*)dt_hook_recv,(void*)dt_hook_close,(void*)dt_hook_async};
    if(connect_gate||async_gate) {
        if(!connect_gate||!async_gate||!dt_validate_startup_gate(connect_gate,image,(uintptr_t)dt_real_connect,0)
           ||!dt_validate_startup_gate(async_gate,image,(uintptr_t)dt_real_async,1)) {
            SecureZeroMemory(&config,sizeof(config));return ERROR_REVISION_MISMATCH;
        }
        expected[0]=(void*)connect_gate;expected[4]=(void*)async_gate;
    }
    for(unsigned i=0;i<5;i++)if(!dt_readable((void*)(image+rvas[i]),8)||*(void**)(image+rvas[i])!=expected[i]){SecureZeroMemory(&config,sizeof(config));return ERROR_REVISION_MISMATCH;}
    DWORD result=dt_initialize(&config,0);SecureZeroMemory(&config,sizeof(config));if(result)return result;dt_image=image;
    DWORD old;if(!VirtualProtect((void*)(image+0x7156000),4096,PAGE_READWRITE,&old)){SecureZeroMemory(&dt_config,sizeof(dt_config));InterlockedExchange(&dt_initialized,0);return GetLastError();}
    /* Install connect last: all plaintext adapters exist before a new managed
       connection can start. Startup invokes this before releasing TCLS. */
    static const unsigned order[5]={1,2,3,4,0};unsigned installed=0;
    for(;installed<5;installed++){unsigned i=order[installed];
        if(InterlockedCompareExchangePointer((void*volatile*)(image+rvas[i]),replacement[i],expected[i])!=expected[i])break;}
    DWORD ignored;int protected_ok=VirtualProtect((void*)(image+0x7156000),4096,old,&ignored)!=0;
    if(installed!=5||!protected_ok){
        /* Once connect was released an in-flight worker may exist; restoring
           pointers cannot undo that ownership. This owned startup must stop. */
        if(installed==5)TerminateProcess(GetCurrentProcess(),ERROR_WRITE_FAULT);
        if(protected_ok&&!VirtualProtect((void*)(image+0x7156000),4096,PAGE_READWRITE,&ignored))TerminateProcess(GetCurrentProcess(),ERROR_WRITE_FAULT);
        for(unsigned n=0;n<installed;n++){unsigned i=order[n];if(InterlockedCompareExchangePointer((void*volatile*)(image+rvas[i]),expected[i],replacement[i])!=replacement[i])TerminateProcess(GetCurrentProcess(),ERROR_WRITE_FAULT);}
        if(!VirtualProtect((void*)(image+0x7156000),4096,old,&ignored))TerminateProcess(GetCurrentProcess(),ERROR_WRITE_FAULT);
        SecureZeroMemory(&dt_config,sizeof(dt_config));InterlockedExchange(&dt_initialized,0);return ERROR_WRITE_FAULT;
    }
    return ERROR_SUCCESS;
}
DWORD WINAPI DirectTransportInitialize(void *configuration) {return dt_install_production(configuration,0,0);}
DWORD WINAPI DirectTransportInitializeGated(void *configuration) {
    if(!configuration||!dt_readable(configuration,sizeof(DT_GATED_CONFIG)))return ERROR_INVALID_PARAMETER;
    uint64_t connect_gate,async_gate;
    memcpy(&connect_gate,(const unsigned char*)configuration+328,8);
    memcpy(&async_gate,(const unsigned char*)configuration+336,8);
    if(!connect_gate||!async_gate)return ERROR_INVALID_DATA;
    return dt_install_production(configuration,(uintptr_t)connect_gate,(uintptr_t)async_gate);
}
BOOL WINAPI DllMain(HINSTANCE instance,DWORD reason,LPVOID reserved) {(void)reserved;if(reason==DLL_PROCESS_ATTACH)DisableThreadLibraryCalls(instance);return TRUE;}
#else
DWORD WINAPI DirectTransportInitialize(void *configuration) { return dt_initialize(configuration,1); }
DWORD WINAPI DirectTransportInitializeGated(void *configuration) {
    if(!configuration)return ERROR_INVALID_PARAMETER;
    const DT_GATED_CONFIG *input=configuration;return dt_initialize(&input->configuration,1);
}
#endif
