#include <stdio.h>
#include <stdlib.h>
#include "room-bootstrap.h"
#include "actor-profile.h"
static unsigned assertions;
#define CHECK(c) do{assertions++;if(!(c)){fprintf(stderr,"FAIL line %d: %s\n",__LINE__,#c);exit(1);}}while(0)
int main(void){
    QuickTestState s={0};s.kill_enabled=1;s.speed_enabled=1;
    QuickTestRoomBootstrap b={0};
    QuickTestRoomSnapshot room={0};
    room.identity=(QuickTestRoomIdentity){0x10000,0x20000,0x30000,0x40000,0x50000,0x50370,76121,0,1};
    room.keys[0]=402;room.keys[1]=406;room.count=2;
    QuickTestRoomIdentity after=room.identity;
    CHECK(!qt_bootstrap_allowed(&b,&s,0,123,3,0));
    CHECK(!qt_bootstrap_commit(&b,&s,&room,&after,0,123,3,0) && !s.ready && !s.map);
    qt_bootstrap_ack(&b,&s,0,123);
    CHECK(qt_bootstrap_allowed(&b,&s,0,123,3,0));
    CHECK(!qt_bootstrap_allowed(&b,&s,1,123,3,0));
    CHECK(!qt_bootstrap_allowed(&b,&s,0,124,3,0));
    CHECK(!qt_bootstrap_allowed(&b,&s,0,123,1,0));
    CHECK(!qt_bootstrap_allowed(&b,&s,0,123,3,1));
    CHECK(qt_bootstrap_monster(0x211,1,QT_ACTOR_ORDINARY));
    CHECK(qt_bootstrap_monster(0x211,1,QT_ACTOR_PROXY));
    CHECK(!qt_bootstrap_monster(0x111,1,QT_ACTOR_PROXY));
    CHECK(!qt_bootstrap_monster(0x211,0,QT_ACTOR_ORDINARY));
    CHECK(!qt_bootstrap_monster(0x211,1,0));
    for(unsigned field=0;field<9;field++){
        after=room.identity;
        switch(field){case 0:after.scene+=8;break;case 1:after.wrapper+=8;break;case 2:after.controller+=8;break;
        case 3:after.group+=8;break;case 4:after.begin+=8;break;case 5:after.end+=8;break;
        case 6:after.map++;break;case 7:after.x++;break;case 8:after.y++;break;}
        CHECK(!qt_bootstrap_commit(&b,&s,&room,&after,0,123,3,0) && !s.ready && !s.map && !s.generation);
    }
    after=room.identity;
    room.keys[1]=402;CHECK(!qt_bootstrap_commit(&b,&s,&room,&after,0,123,3,0));room.keys[1]=406;
    room.keys[0]=401;CHECK(!qt_bootstrap_commit(&b,&s,&room,&after,0,123,3,0));
    room.keys[0]=UINT16_MAX;CHECK(!qt_bootstrap_commit(&b,&s,&room,&after,0,123,3,0));room.keys[0]=402;
    room.count=QT_MAX_ACTORS+1;CHECK(!qt_bootstrap_commit(&b,&s,&room,&after,0,123,3,0));room.count=2;
    QuickTestRoomIdentity invalid=room.identity;
    invalid.end=invalid.begin-8;CHECK(!qt_bootstrap_identity_valid(&invalid));
    invalid=room.identity;invalid.end=invalid.begin+8*(QT_BOOTSTRAP_GROUP_LIMIT+1);CHECK(!qt_bootstrap_identity_valid(&invalid));
    invalid=room.identity;invalid.end++;CHECK(!qt_bootstrap_identity_valid(&invalid));
    invalid=room.identity;invalid.begin++;CHECK(!qt_bootstrap_identity_valid(&invalid));
    invalid=room.identity;invalid.x=-1;CHECK(!qt_bootstrap_identity_valid(&invalid));
    invalid=room.identity;invalid.y=256;CHECK(!qt_bootstrap_identity_valid(&invalid));
    invalid=room.identity;invalid.map=0;CHECK(!qt_bootstrap_identity_valid(&invalid));
    CHECK(qt_bootstrap_commit(&b,&s,&room,&after,0,123,3,0));
    CHECK(s.ready && s.map==76121 && s.x==0 && s.y==1 && s.count==2 && s.keys[0]==402 && s.keys[1]==406);
    CHECK(s.kill_enabled && s.speed_enabled && s.generation==1 && !s.handled[0] && !b.ack && qt_can_kill(&s,3));
    CHECK(!qt_bootstrap_commit(&b,&s,&room,&after,0,123,3,0));
    qt_clear_room(&s);qt_bootstrap_ack(&b,&s,0,123);CHECK(!b.ack && !qt_bootstrap_allowed(&b,&s,0,123,3,0));
    s=(QuickTestState){0};b=(QuickTestRoomBootstrap){0};qt_bootstrap_ack(&b,&s,1,123);CHECK(!b.ack);
    s.map=76122;qt_bootstrap_ack(&b,&s,0,123);CHECK(!b.ack);
    s=(QuickTestState){0};qt_bootstrap_ack(&b,&s,0,123);room.count=0;
    CHECK(qt_bootstrap_commit(&b,&s,&room,&after,0,123,3,0) && s.ready && !s.count);
    printf("PASS: %u room bootstrap assertions\n",assertions);return 0;
}
