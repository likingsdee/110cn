using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
using Serve100.Host;

namespace Serve100.Tests;

internal static class TownEpisodeTests
{
    internal const string EnterBody="52000000007F01F0000516000000040052E2F50500";
    internal const string ReturnBody="16000000049102F200055200000000006001000000";
    internal const string ObservedReturnBody="16000000049102FE00055200000000006001000000";
    internal static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Town episode native NPC target body16 preserves kind0 without ordinary route fallback",Wire);
        yield return("Town episode NPC pair composes accepted quest destination level fixed arrival and postcompletion return",Routes);
        yield return("Completed third awakening selection recovers the closed episode before native ACK4 without changing skills",ClosedEpisodeSelection);
    }
    private static async Task ClosedEpisodeSelection()
    {
        var actor=TownRouteCatalogTests.Character(100,3779,6420,6423) with {Town=82,Area=0,X=116,Y=240};
        actor=actor with {Gameplay=actor.Gameplay with {Initialized=true,Progression=actor.Gameplay.Progression with {GrowType=0x33},
            Tutorial=new(777,new('A',64),new(38,0,450,234,5),true)}};
        for(int failure=0;failure<3;failure++)
        {
            var store=new SelectionStore(actor);var routes=Catalog(brokenNpc:failure==1,closedHome:failure==2);
            if(failure==0)Check.Equal(new LocalTownPoint(22,4,657,242,5),routes.LoginRoomReturnPoint(actor)!);
            await using var owner=new GameSession(8,new LocalEntryExecutor(store,new LocalEntryTests.SyntheticTemplates(),routes));
            var frames=new List<WirePacket>();
            var context=new RouteContext(owner,(frame,_)=>{frames.Add(PacketCodec.Decode(frame,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask){ChannelId=19};
            using var module=new LocalEntryModule(store,[],()=>10019);
            await module.OpenedAsync(TransportKind.Game,context,default);
            await owner.SubmitAsync(new LocalListCommand());frames.Clear();
            if(failure>0)
            {
                var rejected=(LocalEntryOutcome)(await owner.SubmitAsync(new LocalSelectCommand(0))).Outcome!;
                Check.Equal(LocalEntryStatus.Invalid,rejected.Status);Check.Equal(LocalEntryPhase.CharacterList,store.Current.Phase);
                Check.Equal(actor,store.Current.Characters.Single());continue;
            }
            var request=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,4,1,[0,0]),TransportKind.Game,PacketDirection.ClientToServer);
            await module.Routes().Single(row=>row.Key.Transport==TransportKind.Game&&row.Key.Opcode==4).Value.HandleAsync(request,context,default);
            var reply=frames.Single(row=>row.Class==1&&row.Opcode==4).Body;
            Check.Equal((byte)1,reply[0]);Check.Equal((byte)38,reply[222]);
            var selected=store.Current.Selected!;Check.Equal(new LocalTownPoint(38,1,450,234,5),LocalTownRules.Point(selected));
            Check.Equal(new LocalTownPoint(22,4,640,230,5),selected.RoomReturnPoint!);
            Check.Equal(actor.Gameplay,selected.Gameplay);Check.Equal(actor.Revision+1,selected.Revision);
        }
    }
    private sealed class SelectionStore(LocalCharacter actor):ILocalEntryStore
    {
        public LocalAccountSnapshot Current {get;private set;}=new("local",Guid.Empty,0,LocalEntryPhase.Exited,[actor],null);
        public Task InitializeLocalEntryAsync(CancellationToken token)=>Task.CompletedTask;
        public Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid owner,long epoch,CancellationToken token)
        {if(Current.OwnerGuid!=owner||Current.Epoch!=epoch)throw new LocalEntryLeaseException();return Task.FromResult(Current);}
        public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner,CancellationToken token)=>ValueTask.FromResult<IPreparedLocalEntryWrite>(new Write(this,Current with {OwnerGuid=owner,Epoch=Current.Epoch+1,Phase=LocalEntryPhase.Authenticated}));
        public ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot expected,LocalAccountSnapshot next,bool releaseOwner,CancellationToken token)=>ValueTask.FromResult<IPreparedLocalEntryWrite>(new Write(this,next));
        public ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot expected,string name,LocalCharacterTemplate template,uint created,CancellationToken token)=>throw new NotSupportedException();
        public Task ReleaseOwnerAsync(Guid owner,CancellationToken token)=>Task.CompletedTask;
        private sealed class Write(SelectionStore store,LocalAccountSnapshot next):IPreparedLocalEntryWrite
        {public LocalAccountSnapshot Proposed=>next;public void Commit()=>store.Current=next;public void Dispose(){}}
    }
    internal static LocalTownRoutes Catalog(bool brokenNpc=false,bool missingSource=false,bool changedReturnPlacement=false,bool closedHome=false)
    {
        var towns=new Dictionary<ushort,string>
        {
            [38]="[area]\n0 `synthetic/out.map`\n[/area]\n[area]\n1 `synthetic/home.map`\n`[gate]` 450 234\n"+(closedHome?"[permission]\n[need level]\n101\n[/permission]\n":"")+"[/area]\n",
            [22]="[area]\n4 `synthetic/jelva.map`\n[permission]\n[need level]\n85\n[need quest]\n3779\n[/need quest]\n[/permission]\n[/area]\n",
            [82]="[area]\n0 `synthetic/episode.map`\n[permission]\n[need level]\n95\n[off quest]\n6423\n[/off quest]\n[in progress quest]\n6420\n[/in progress quest]\n[/permission]\n[/area]\n"
        };
        var maps=new Dictionary<string,string>
        {
            ["synthetic/out.map"]="[town movable area]\n0 0 20 20 38 1\n[/town movable area]\n",
            ["synthetic/home.map"]="[town movable area]\n858 103 30 300 38 0\n433 311 0 0 22 4\n433 311 0 0 -1 -1\n[/town movable area]\n",
            ["synthetic/jelva.map"]="[town movable area]\n640 230 0 0 38 1\n[/town movable area]\n"+
                (missingSource?"":"[NPC]\n352 `[left]` 657 "+(changedReturnPlacement?"213":"212")+" 0\n[/NPC]\n"),
            ["synthetic/episode.map"]="[NPC]\n100000338 `[right]` 383 210 0\n[/NPC]\n"
        };
        var npcs=new Dictionary<uint,string>
        {
            [352]="[role]\n`[move town]` 100000338\n[/role]\n[npc role data]\n`[move town]`\n[in progress quest]\n6420\n[/in progress quest]\n[open quest]\n6420 6421 6422\n[/open quest]\n[close quest]\n6423\n[/close quest]\n[/npc role data]\n",
            [100000338]="[role]\n`[move town]` "+(brokenNpc?"353":"352")+"\n[/role]\n"
        };
        return LocalTownRoutes.ParseCatalog(towns,maps,npcDefinitions:npcs);
    }
    private static Task Wire()
    {
        var enter=LocalEntryPackets.ReadTownChangeRequest(Convert.FromHexString(EnterBody));
        Check.Equal(82u,enter.Town);Check.Equal((ushort)383,enter.X);Check.Equal((ushort)240,enter.Y);
        Check.Equal(100000338u,enter.CanonicalTargetNpcId);Check.Equal((byte)0,enter.CanonicalSeriaWarpKind);
        var leave=LocalEntryPackets.ReadTownChangeRequest(Convert.FromHexString(ReturnBody));
        Check.Equal(22u,leave.Town);Check.Equal((byte)4,leave.Area);Check.Equal(352u,leave.CanonicalTargetNpcId);
        var observed=LocalEntryPackets.ReadTownChangeRequest(Convert.FromHexString(ObservedReturnBody));
        Check.Equal(22u,observed.Town);Check.Equal((byte)4,observed.Area);Check.Equal((ushort)657,observed.X);
        Check.Equal((ushort)254,observed.Y);Check.Equal(352u,observed.CanonicalTargetNpcId);
        foreach(int at in new[]{15,20})
        {
            byte[] body=Convert.FromHexString(EnterBody);body[at]=1;
            Check.Equal(0u,LocalEntryPackets.ReadTownChangeRequest(body).CanonicalTargetNpcId);
        }
        Check.True(!LocalTownRules.ValidChangeFields(new(82,0,383,240,5,22,4){TransitionKind=5,TargetNpcId=100000338}));
        return Task.CompletedTask;
    }
    private static Task Routes()
    {
        var routes=Catalog();var sourcePoint=new LocalTownPoint(22,4,640,230,5);var to=new LocalTownPoint(82,0,383,240,5);
        var c=TownRouteCatalogTests.Character(100,3779) with {Town=22,Area=4,X=640,Y=230};
        Check.True(!routes.AllowsNpcWarp(c,sourcePoint,to,100000338));
        var started=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with
            {Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(6420,new("SYNTHETIC",[1],ImmutableHashSet<string>.Empty))}}};
        Check.True(routes.AllowsNpcWarp(started,sourcePoint,to,100000338));
        var completed=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Cleared=c.Gameplay.Quests.Cleared.Add(6420,1)}}};
        Check.True(routes.AllowsNpcWarp(completed,sourcePoint,to,100000338));
        Check.True(!routes.AllowsTransition(completed,sourcePoint,to));
        Check.True(!routes.AllowsNpcWarp(completed,sourcePoint,to,352));
        Check.True(!routes.AllowsNpcWarp(completed,sourcePoint,to with {X=384},100000338));
        Check.True(!routes.AllowsNpcWarp(completed,sourcePoint with {Area=3},to,100000338));
        Check.True(!routes.AllowsNpcWarp(completed with {Level=94},sourcePoint,to,100000338));
        Check.True(!Catalog(brokenNpc:true).AllowsNpcWarp(completed,sourcePoint,to,100000338));
        Check.True(!Catalog(missingSource:true).AllowsNpcWarp(completed,sourcePoint,to,100000338));
        var finished=completed with {Gameplay=completed.Gameplay with {Quests=completed.Gameplay.Quests with
            {Cleared=completed.Gameplay.Quests.Cleared.Add(6423,1)}}};
        Check.True(!routes.AllowsNpcWarp(finished,sourcePoint,to,100000338));
        var inside=finished with {Town=82,Area=0,X=383,Y=240};
        Check.True(routes.AllowsNpcWarp(inside,to,new(22,4,657,242,5),352));
        var nativeReturn=new LocalTownPoint(22,4,657,254,5);
        Check.True(routes.AllowsNpcWarp(inside,to,nativeReturn,352));
        foreach(var bad in new[]{nativeReturn with {X=658},nativeReturn with {Y=253},nativeReturn with {Y=255},
            nativeReturn with {Direction=4},nativeReturn with {Area=3}})
            Check.True(!routes.AllowsNpcWarp(inside,to,bad,352));
        Check.True(!routes.AllowsNpcWarp(inside,to,nativeReturn,353));
        Check.True(!routes.AllowsNpcWarp(inside,to with {Town=81},nativeReturn,352));
        Check.True(!Catalog(brokenNpc:true).AllowsNpcWarp(inside,to,nativeReturn,352));
        Check.True(!Catalog(missingSource:true).AllowsNpcWarp(inside,to,nativeReturn,352));
        Check.True(!Catalog(changedReturnPlacement:true).AllowsNpcWarp(inside,to,nativeReturn,352));
        Check.True(!routes.AllowsPosition(inside,to));
        Check.True(routes.AllowsMovement(inside,to with {X=59,Y=316}));
        Check.True(routes.AllowsMovement(completed with {Town=82,Area=0},to));
        Check.True(!routes.AllowsMovement(finished,to));
        Check.True(!routes.AllowsMovement(inside,to with {Area=1}));
        Check.True(!routes.AllowsMovement(inside,to with {X=32768}));
        Check.True(!routes.AllowsMovement(inside,to with {Y=32768}));
        Check.True(!routes.AllowsMovement(inside with {Level=94},to));
        var unstarted=inside with {Gameplay=inside.Gameplay with {Quests=inside.Gameplay.Quests with
            {Cleared=inside.Gameplay.Quests.Cleared.Remove(6420)}}};
        Check.True(!routes.AllowsMovement(unstarted,to));
        var activity=new MovementActivity();var composed=new LocalFateTownRoutes(routes,activity);
        Check.True(composed.AllowsMovement(inside,to));
        var camp=activity.Definition!.Town.Camp;
        var camper=inside with {Town=camp.Town,Area=camp.Area};
        Check.True(composed.AllowsMovement(camper,camp));
        Check.True(!composed.AllowsMovement(inside,camp));
        Check.True(!composed.AllowsMovement(camper,camp with {X=32768}));
        Check.True(!composed.AllowsMovement(camper with {Level=0},camp));
        var noOutsidePermission=inside with {Gameplay=inside.Gameplay with {Quests=inside.Gameplay.Quests with
            {Cleared=inside.Gameplay.Quests.Cleared.Remove(3779)}}};
        Check.True(!routes.AllowsNpcWarp(noOutsidePermission,to,new(22,4,657,242,5),352));
        Check.True(!routes.AllowsNpcWarp(noOutsidePermission,to,nativeReturn,352));
        return Task.CompletedTask;
    }
    internal static void Actual(LocalTownRoutes routes)
    {
        var sourcePoint=new LocalTownPoint(22,4,657,242,5);var to=new LocalTownPoint(82,0,383,240,5);
        var c=TownRouteCatalogTests.Character(100,3779,6420) with {Town=22,Area=4,X=657,Y=242};
        Check.True(routes.AllowsNpcWarp(c,sourcePoint,to,100000338),"Actual NPC352 must enter episode via NPC100000338");
        Check.True(!routes.AllowsTransition(c,sourcePoint,to));
        var finished=c with {Town=82,Area=0,X=383,Y=240,Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with
            {Cleared=c.Gameplay.Quests.Cleared.Add(6423,1)}}};
        Check.True(!routes.AllowsPosition(finished,to));
        Check.True(routes.AllowsMovement(finished,to with {X=59,Y=316}),"Actual completed episode must retain local movement");
        Check.True(routes.AllowsNpcWarp(finished,to,sourcePoint,352),"Actual completed episode must allow its explicit return NPC");
        Check.True(routes.AllowsNpcWarp(finished,to,sourcePoint with {Y=254},352),"Observed native NPC352 return must match actual PVF route");
    }
    private sealed class MovementActivity : ILocalFateCatalog
    {public LocalFateDefinition? Definition {get;}=FateRulesTests.Definition();}
}
