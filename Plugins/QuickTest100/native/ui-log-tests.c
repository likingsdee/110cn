#include <stdarg.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include "ui-log.h"

static unsigned assertions;
#define CHECK(condition) do{assertions++;if(!(condition)){fprintf(stderr,"FAIL line %d: %s\n",__LINE__,#condition);exit(1);}}while(0)

static const uint16_t prefix[]={ '[',0x6d4b,0x8bd5,0x63d2,0x4ef6,']',' ' };

static size_t text_length(const uint16_t text[QT_UI_TEXT_UNITS]){
    size_t i=0;
    while(i<QT_UI_TEXT_UNITS && text[i])i++;
    CHECK(i<QT_UI_TEXT_UNITS);
    return i;
}

static void check_prefix(const uint16_t text[QT_UI_TEXT_UNITS]){
    CHECK(!memcmp(text,prefix,sizeof(prefix)));
}

static void check_ascii(const uint16_t text[QT_UI_TEXT_UNITS],const char *expected){
    check_prefix(text);
    size_t n=strlen(expected);
    CHECK(text_length(text)==QT_UI_PREFIX_UNITS+n);
    for(size_t i=0;i<n;i++)CHECK(text[QT_UI_PREFIX_UNITS+i]==(unsigned char)expected[i]);
}

static void check_rejected(QuickTestUiLogs *logs,const char *input){
    QuickTestUiLogs before=*logs;
    CHECK(!qt_ui_log_push(logs,input));
    CHECK(!memcmp(logs,&before,sizeof(before)));
}

static int format_text(char *out,size_t size,const char *format,...){
    va_list args;
    va_start(args,format);
    int result=vsnprintf(out,size,format,args);
    va_end(args);
    return result;
}

static void test_fifo_and_overflow(void){
    QuickTestUiLogs logs={0};
    uint16_t out[QT_UI_TEXT_UNITS];
    char input[32];
    CHECK(QT_UI_LOG_CAPACITY==32 && QT_UI_TEXT_UNITS==512);
    out[0]=0xabcd;
    CHECK(!qt_ui_log_pop(&logs,out) && !out[0]);
    CHECK(qt_ui_log_push(&logs,"first"));
    CHECK(qt_ui_log_push(&logs,"second"));
    CHECK(!qt_ui_log_pop(&logs,NULL) && logs.count==2);
    CHECK(qt_ui_log_pop(&logs,out));check_ascii(out,"first");
    CHECK(qt_ui_log_pop(&logs,out));check_ascii(out,"second");
    CHECK(!qt_ui_log_pop(&logs,out) && !out[0]);
    /* Alternating batches traverse the ring repeatedly without losing FIFO. */
    for(unsigned round=0;round<8;round++){
        for(unsigned i=0;i<17;i++){
            snprintf(input,sizeof(input),"%u",round*17+i);
            CHECK(qt_ui_log_push(&logs,input));
        }
        for(unsigned i=0;i<17;i++){
            snprintf(input,sizeof(input),"%u",round*17+i);
            CHECK(qt_ui_log_pop(&logs,out));check_ascii(out,input);
        }
    }
    CHECK(!logs.count && !logs.dropped);
    for(unsigned i=0;i<100;i++){
        snprintf(input,sizeof(input),"%u",i);
        CHECK(qt_ui_log_push(&logs,input));
    }
    CHECK(logs.count==32 && logs.dropped==68);
    for(unsigned i=68;i<100;i++){
        snprintf(input,sizeof(input),"%u",i);
        CHECK(qt_ui_log_pop(&logs,out));check_ascii(out,input);
    }
    CHECK(!logs.count && logs.dropped==68);
    qt_ui_log_clear(&logs);
    CHECK(!logs.count && !logs.head && !logs.dropped);
    for(unsigned i=0;i<32;i++)CHECK(qt_ui_log_push(&logs,"old"));
    logs.dropped=UINT64_MAX-1;
    CHECK(qt_ui_log_push(&logs,"new1") && logs.dropped==UINT64_MAX);
    CHECK(qt_ui_log_push(&logs,"new2") && logs.dropped==UINT64_MAX);
    CHECK(qt_ui_log_push(&logs,"new3") && logs.dropped==UINT64_MAX);
    CHECK(logs.count==32);
    for(unsigned i=0;i<29;i++){CHECK(qt_ui_log_pop(&logs,out));check_ascii(out,"old");}
    CHECK(qt_ui_log_pop(&logs,out));check_ascii(out,"new1");
    CHECK(qt_ui_log_pop(&logs,out));check_ascii(out,"new2");
    CHECK(qt_ui_log_pop(&logs,out));check_ascii(out,"new3");
    CHECK(qt_ui_log_push(&logs,"clear me"));
    qt_ui_log_clear(&logs);
    CHECK(!qt_ui_log_pop(&logs,out) && !out[0] && !logs.dropped);
    qt_ui_log_clear(NULL);
    CHECK(!qt_ui_log_push(NULL,"text"));
    CHECK(!qt_ui_log_pop(NULL,out) && !out[0]);
}

static void test_controls_and_formatting(void){
    QuickTestUiLogs logs={0};
    uint16_t out[QT_UI_TEXT_UNITS];
    char input[64];
    check_rejected(&logs,NULL);
    check_rejected(&logs,"");
    check_rejected(&logs," \r\n\t \x1b\x1e\x7f");
    for(unsigned control=1;control<=0x1f;control++){
        input[0]='A';input[1]=(char)control;input[2]='B';input[3]=0;
        CHECK(qt_ui_log_push(&logs,input));
        CHECK(qt_ui_log_pop(&logs,out));
        check_ascii(out,(control=='\r' || control=='\n' || control=='\t') ? "A B" : "AB");
    }
    CHECK(qt_ui_log_push(&logs,"A\x7f" "B"));
    CHECK(qt_ui_log_pop(&logs,out));check_ascii(out,"AB");
    for(unsigned i=1;i<=0x1f;i++)input[i-1]=(char)i;
    input[31]=0x7f;input[32]=0;
    check_rejected(&logs,input);
    CHECK(qt_ui_log_push(&logs," \t A \r\n\t  B  \x1b\x1e\x7f "));
    CHECK(qt_ui_log_pop(&logs,out));check_ascii(out,"A B");
    CHECK(qt_ui_log_push(&logs,"%n %s %% {color} [31m"));
    CHECK(qt_ui_log_pop(&logs,out));check_ascii(out,"%n %s %% {color} [31m");
    CHECK(format_text(input,sizeof(input),"mode=%s rate=%u%%","fast",150)==19);
    CHECK(qt_ui_log_push(&logs,input));
    CHECK(qt_ui_log_pop(&logs,out));check_ascii(out,"mode=fast rate=150%");
}

static void test_utf8_vectors(void){
    QuickTestUiLogs logs={0};
    uint16_t out[QT_UI_TEXT_UNITS];
    const char *bad[]={
        "\x80","\xbf","\xc0\xaf","\xc1\xbf","\xe0\x80\x80","\xe0\x9f\xbf",
        "\xf0\x80\x80\x80","\xf0\x8f\xbf\xbf","\xed\xa0\x80","\xed\xbf\xbf",
        "\xf4\x90\x80\x80","\xf5\x80\x80\x80","\xfe","\xff",
        "A\xc2 B","A\xe2\x28\xa1","A\xe2\x82 B","A\xf0\x28\x8c\xbc",
        "A\xf0\x9f\x98 B","ok\xe0\x80","ok\xed\xa0","ok\xf0\x80","ok\xf4\x90"
    };
    CHECK(qt_ui_log_push(&logs,"preserved"));
    for(unsigned i=0;i<sizeof(bad)/sizeof(bad[0]);i++)check_rejected(&logs,bad[i]);
    CHECK(qt_ui_log_pop(&logs,out));check_ascii(out,"preserved");
    /* Independently specified expected UTF-16 scalars at each legal boundary. */
    const char boundaries[]={
        (char)0xc2,(char)0x80,(char)0xdf,(char)0xbf,
        (char)0xe0,(char)0xa0,(char)0x80,(char)0xed,(char)0x9f,(char)0xbf,
        (char)0xee,(char)0x80,(char)0x80,(char)0xef,(char)0xbf,(char)0xbf,
        (char)0xf0,(char)0x90,(char)0x80,(char)0x80,
        (char)0xf4,(char)0x8f,(char)0xbf,(char)0xbf,0
    };
    const uint16_t expected[]={0x0080,0x07ff,0x0800,0xd7ff,0xe000,0xffff,0xd800,0xdc00,0xdbff,0xdfff};
    CHECK(qt_ui_log_push(&logs,boundaries));
    CHECK(qt_ui_log_pop(&logs,out));check_prefix(out);
    CHECK(text_length(out)==QT_UI_PREFIX_UNITS+sizeof(expected)/sizeof(expected[0]));
    CHECK(!memcmp(out+QT_UI_PREFIX_UNITS,expected,sizeof(expected)));
    CHECK(qt_ui_log_push(&logs,"\xe4\xb8\xad\xe6\x96\x87\xf0\x9f\x98\x80"));
    CHECK(qt_ui_log_pop(&logs,out));check_prefix(out);
    CHECK(out[7]==0x4e2d && out[8]==0x6587 && out[9]==0xd83d && out[10]==0xde00 && !out[11]);
    const char *incomplete[]={"\xc2","\xe2","\xe2\x82","\xf0","\xf0\x9f","\xf0\x9f\x98"};
    for(unsigned i=0;i<sizeof(incomplete)/sizeof(incomplete[0]);i++){
        char input[16];
        check_rejected(&logs,incomplete[i]);
        snprintf(input,sizeof(input),"ok%s",incomplete[i]);
        CHECK(qt_ui_log_push(&logs,input));
        CHECK(qt_ui_log_pop(&logs,out));check_ascii(out,"ok");
    }
    /* vsnprintf really cuts a four-byte emoji after its first three bytes. */
    char formatted[7];
    CHECK(format_text(formatted,sizeof(formatted),"%s","\xe4\xb8\xad\xf0\x9f\x98\x80")==7);
    CHECK(qt_ui_log_push(&logs,formatted));
    CHECK(qt_ui_log_pop(&logs,out));
    CHECK(text_length(out)==8 && out[7]==0x4e2d);
}

static void test_truncation(void){
    QuickTestUiLogs logs={0};
    struct {uint16_t before;uint16_t text[QT_UI_TEXT_UNITS];uint16_t after;} out={0xaaaa,{0},0xbbbb};
    char input[2200];
    /* Prefix uses seven units; 504 ASCII units occupy the remaining payload. */
    memset(input,'a',600);input[600]=0;
    CHECK(qt_ui_log_push(&logs,input));
    CHECK(qt_ui_log_pop(&logs,out.text));check_prefix(out.text);
    CHECK(text_length(out.text)==511 && !out.text[511]);
    for(unsigned i=7;i<511;i++)CHECK(out.text[i]=='a');
    CHECK(out.before==0xaaaa && out.after==0xbbbb);
    memset(input,'a',502);memcpy(input+502,"\xf0\x9f\x98\x80",5);
    CHECK(qt_ui_log_push(&logs,input));CHECK(qt_ui_log_pop(&logs,out.text));
    CHECK(text_length(out.text)==511 && out.text[509]==0xd83d && out.text[510]==0xde00);
    memset(input,'a',503);memcpy(input+503,"\xf0\x9f\x98\x80" "b",6);
    CHECK(qt_ui_log_push(&logs,input));CHECK(qt_ui_log_pop(&logs,out.text));
    CHECK(text_length(out.text)==510 && out.text[509]=='a' && !out.text[510]);
    memset(input,'a',504);memcpy(input+504,"\xf0\x9f\x98\x80",5);
    CHECK(qt_ui_log_push(&logs,input));CHECK(qt_ui_log_pop(&logs,out.text));
    CHECK(text_length(out.text)==511 && out.text[510]=='a');
    memset(input,'a',502);memcpy(input+502," \xf0\x9f\x98\x80",6);
    CHECK(qt_ui_log_push(&logs,input));CHECK(qt_ui_log_pop(&logs,out.text));
    CHECK(text_length(out.text)==509 && out.text[508]=='a');
    for(unsigned i=0;i<600;i++)memcpy(input+3*i,"\xe4\xb8\xad",3);
    input[1800]=0;
    CHECK(qt_ui_log_push(&logs,input));CHECK(qt_ui_log_pop(&logs,out.text));
    CHECK(text_length(out.text)==511);
    for(unsigned i=7;i<511;i++)CHECK(out.text[i]==0x4e2d);
    /* Malformed bytes after the visible cutoff still reject the entire input. */
    memset(input,'a',600);memcpy(input+600,"\xc0\xaf",3);
    CHECK(qt_ui_log_push(&logs,"preserved"));
    check_rejected(&logs,input);
    CHECK(qt_ui_log_pop(&logs,out.text));check_ascii(out.text,"preserved");
    CHECK(out.before==0xaaaa && out.after==0xbbbb);
}

int main(void){
    test_fifo_and_overflow();
    test_controls_and_formatting();
    test_utf8_vectors();
    test_truncation();
    printf("ui-log tests: %u assertions passed\n",assertions);
    return 0;
}
