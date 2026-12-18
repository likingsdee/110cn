using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalPartyTcpTests
{
    private static async Task NearbyMovement()
    {
        await using var f=await Fixture.Create(mySql:true,townRoutes:new SharedTowns());
        var mover=await f.Open(1);
        var observer=await f.Open(2);
        // Newly created MySQL characters start in separate private Seria rooms.
        foreach(var peer in new[]{mover,observer})
        {
            var origin=peer.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
            var move=new PacketWriter().U32(38).U8(0).U16(450).U16(234).U8(5)
                .U32(origin.Town).U8(checked((byte)origin.Area)).Raw(new byte[6]).Bytes();
            ushort sequence=await peer.Send(36,move);
            await peer.Expect(0,23,sequence);
            await peer.Expect(0,24,sequence);
        }
        await Barriers(mover,observer);
        Check.True(observer.Actors.Contains((mover.Character,0))&&observer.Actors.Contains((mover.Character,1)));
        var before=mover.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
        int offset=f.Sink.Traces.Count;
        for(ushort i=1;i<=8;i++)
        {
            var position=LocalEntryTests.Position((ushort)(450+i),234,8,100);
            if(i%2==1)await mover.Send(35,position);
            else await mover.Send(623,[..position,3,0,0,0,0,0]);
        }
        await Barriers(mover,observer);
        var peerFrames=f.Sink.Traces.Skip(offset).Where(t=>t.Outcome=="Sent"&&t.Context?.SessionId==observer.Session.Id
            &&t.Class==0&&t.Opcode is 2 or 22 or 23).ToArray();
        int positions=peerFrames.Count(t=>t.Opcode==22);
        int profiles=peerFrames.Count(t=>t.Opcode==2);
        int bytes=peerFrames.Sum(t=>t.Raw.Length);
        Console.WriteLine($"Town movement, eight steps and one observer: positions={positions}, actor frames={profiles}, bytes={bytes}");
        Check.Equal(8,positions);Check.Equal(8,peerFrames.Length);
        for(int i=0;i<positions;i++)
        {
            var packet=PacketCodec.Decode(peerFrames[i].Raw,TransportKind.Game,PacketDirection.ServerToClient);
            Check.Equal((ushort)0,packet.Sequence);
            Check.Bytes(new PacketWriter().U16(mover.Character).U16((ushort)(451+i)).U16(234).U8(before.Direction).U16(100).Bytes(),packet.Body);
        }
        var saved=await f.Store.ReadLocalEntryAsync(mover.Session.Id,mover.Session.Snapshot.Get<LocalAccountSnapshot>()!.Epoch,default);
        Check.Equal((ushort)458,saved.Selected!.X);Check.Equal(before.Revision+8,saved.Selected.Revision);
    }

    private sealed class MovementCatalog : ILocalQuestCatalog
    {
        public int FullReads {get;private set;}
        public List<ushort> Lookups {get;}=[];
        public ImmutableArray<LocalQuestDefinition> All {get{FullReads++;return [];}}
        public LocalQuestDefinition? Get(ushort id){Lookups.Add(id);return null;}
        public uint ExperienceReward(LocalQuestDefinition quest,byte level)=>0;
    }

    private sealed class ChangeStatsOnMove : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var account=context.Session.Snapshot.Get<LocalAccountSnapshot>()!;
            var before=account.Selected!;
            var after=before with {X=612,Revision=before.Revision+1,
                Stats=new(before.Stats.Values.SetItem("strength",before.Stats.Get("strength")+2))};
            await context.Session.SubmitAsync(new PublishFixtureStates([account with {
                Selected=after,Characters=account.Characters.Replace(before,after)}]),token);
            return new("LocalEntryPositionSaved");
        }
    }

    private static async Task MovementWithStatChange()
    {
        await using var f=await Fixture.Create(townArea:0);
        var mover=await f.Open(1);var observer=await f.Open(2);
        var received=new List<WirePacket>();
        var receiver=new RouteContext(observer.Session,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask)
        {
            TrySendBatch=(frames,guard)=>{
                Check.True(guard());
                received.AddRange(frames.Select(raw=>PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient)));
                return true;
            }
        };
        var source=new RouteContext(mover.Session,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask){OnlinePeers=()=>[receiver]};
        var packet=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,35,100,false,LocalEntryTests.Position(612,234),[]);
        await new LocalPartyModule(f.World).HandleAsync(packet,new ChangeStatsOnMove(),source,default);
        Check.True(received.Select(p=>p.Opcode).SequenceEqual(new ushort[]{2,2,22}));
        Check.Equal((ushort)612,U16(received[^1].Body,2));
    }

    private static async Task MovementQuestLookups()
    {
        await using var f=await Fixture.Create();
        var mover=await f.Open(1);
        var account=mover.Session.Snapshot.Get<LocalAccountSnapshot>()!;
        var c=account.Selected!;
        const ushort missingQuest=3030;
        var quests=c.Gameplay.Quests with {Active=c.Gameplay.Quests.Active
            .Add(missingQuest,new(new string('A',64),[1],ImmutableHashSet<string>.Empty))};
        var selected=c with {Gameplay=c.Gameplay with {Quests=quests}};
        account=account with {Selected=selected,Characters=account.Characters.Replace(c,selected)};
        await mover.Session.SubmitAsync(new PublishFixtureStates([account,new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,c.Id,c.Revision,[])]));
        var catalog=new MovementCatalog();
        var packet=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,35,100,false,LocalEntryTests.Position(455,234),[]);
        var routes=new LocalQuestsModule(catalog,LocalAssetsModule.ProjectGameplayAsync).Routes([new(packet.Key,f.EntryHandler(35))]);
        var handler=routes.Single(r=>r.Key==packet.Key).Value;
        var context=new RouteContext(mover.Session,(_,_)=>throw new InvalidOperationException("Unexpected movement reply"),(_,_)=>ValueTask.CompletedTask);
        var result=await handler.HandleAsync(packet,context,default);
        Check.Equal("LocalEntryPositionSaved",result.Outcome);
        Check.True(catalog.Lookups.Contains(missingQuest));
        Check.Equal(0,catalog.FullReads);
    }
}
