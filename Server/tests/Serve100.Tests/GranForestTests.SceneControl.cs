using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class GranForestTests
{
    private static async Task SceneControlLoop()
    {
        Check.Equal(((byte)0,(byte)0),LocalDungeonPackets.ReadSceneControl([0,0]));
        Check.Equal(((byte)1,(byte)0),LocalDungeonPackets.ReadSceneControl([1,0]));
        Check.Bytes([0x34,0x12,0,0],LocalDungeonPackets.SceneControl(0x1234,0));
        Check.Bytes([0x34,0x12,1,0],LocalDungeonPackets.SceneControl(0x1234,1));
        Check.Bytes([0x34,0x12,1,1],LocalDungeonPackets.SceneControl(0x1234,1,1));
        Check.Bytes([0x34,0x12,1,3],LocalDungeonPackets.SceneControl(0x1234,1,3));
        foreach(var bad in new byte[][]{[],[0],[0,0,0]})
            Check.Throws<ProtocolException>(()=>LocalDungeonPackets.ReadSceneControl(bad));
        Check.Throws<ProtocolException>(()=>LocalDungeonPackets.SceneControl(1,2));

        await using var f=await Fixture.Create();using var socket=await f.Open();
        await LocalEntryTests.List(socket);ushort id=await LocalEntryTests.Create(socket,"SCENESYNC",2);
        await Ready(socket,3);await EntranceReady(socket,id);
        await Rejected([1,0],16); // A town report cannot acquire a dungeon scene.
        await Selector(socket,20);await Rejected([0,0],22);
        await LocalEntryTests.Send(socket,16,EntryBody(),24);await EntryReplies(socket,24,id);
        await Accepted(0,26); // Loading scene is valid; this must not mark it loaded.
        Check.Equal(LocalDungeonPhase.Loading,f.Owner.Snapshot.Get<LocalDungeonState>()!.Phase);
        await LocalEntryTests.Send(socket,37,new byte[8],28);await Until(socket,0,3);
        await Accepted(0,30);await Accepted(1,32);await Accepted(1,34);await Accepted(0,36);
        await AcceptedKind(0,1,38);await AcceptedKind(1,1,40);
        await AcceptedKind(0,3,42);await AcceptedKind(1,3,44);
        await Rejected([2,0],46);await Rejected([1,2],48);await Rejected([1,255],50);

        var account=f.Account;var owner=f.Owner;var run=owner.Snapshot.Get<LocalDungeonState>()!;
        var executor=new LocalDungeonExecutor(f.Store,Routes(),new SyntheticCatalog(),
            new LocalEntryExecutor(f.Store,new LocalEntryTests.SyntheticTemplates(),Routes()));
        CommandContext Context(LocalDungeonState value)=>new(owner.Id,new(true,0,null,
            ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),account).Add(typeof(LocalDungeonState),value)));
        foreach(var stale in new[]{run with {Owner=Guid.NewGuid()},run with {Epoch=run.Epoch+1},run with {CharacterId=(ushort)(id+1)},
            run with {Phase=LocalDungeonPhase.Idle}})
        {
            var result=await executor.ExecuteAsync(new LocalDungeonSceneControlCommand(1,0),Context(stale),default);
            Check.Equal(LocalDungeonStatus.Rejected,((LocalDungeonOutcome)result.Outcome!).Result);
            Check.True(result.Prepared is null);
        }
        var settledRun=run with {DungeonCleared=true};
        var settlement=new LocalDungeonSettlementState(settledRun.Owner,settledRun.Epoch,settledRun.CharacterId,settledRun.RunId,0)
            {ResultSent=true,ExitOption=1};
        var settledContext=new CommandContext(owner.Id,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot),account).Add(typeof(LocalDungeonState),settledRun)
            .Add(typeof(LocalDungeonSettlementState),settlement)));
        var late=await executor.ExecuteAsync(new LocalDungeonSceneControlCommand(1,0),settledContext,default);
        var lateOutcome=(LocalDungeonOutcome)late.Outcome!;
        Check.Equal(LocalDungeonStatus.SceneControl,lateOutcome.Result);
        Check.Equal((byte)1,lateOutcome.SceneControlState);
        Check.Equal((byte)0,lateOutcome.SceneControlKind);
        Check.True(late.Prepared is null);
        var lateKind1=await executor.ExecuteAsync(new LocalDungeonSceneControlCommand(1,1),settledContext,default);
        var lateKind1Outcome=(LocalDungeonOutcome)lateKind1.Outcome!;
        Check.Equal(LocalDungeonStatus.SceneControl,lateKind1Outcome.Result);
        Check.Equal((byte)1,lateKind1Outcome.SceneControlKind);
        Check.Equal(LocalDungeonStatus.Rejected,((LocalDungeonOutcome)(await executor.ExecuteAsync(new LocalDungeonSceneControlCommand(1,2),settledContext,default)).Outcome!).Result);
        using var replacement=await f.Open();
        try
        {
            await executor.ExecuteAsync(new LocalDungeonSceneControlCommand(1,0),Context(run),default);
            throw new InvalidOperationException("Replaced owner synchronized an old scene");
        }
        catch(LocalEntryLeaseException){}

        async Task Accepted(byte state,ushort sequence)
        {
            var before=f.Account;var scene=f.Owner.Snapshot.Get<LocalDungeonState>();
            await LocalEntryTests.Send(socket,191,[state,0],sequence);
            Check.Bytes([(byte)id,(byte)(id>>8),state,0],(await LocalEntryTests.ReadExpected(socket,0,170,sequence)).Body);
            await Barrier((ushort)(sequence+1)); // Also proves no generic ACK or extra actor reset was sent.
            Check.Equal(before,f.Account);Check.Equal(scene,f.Owner.Snapshot.Get<LocalDungeonState>());
            Check.Equal(System.Text.Json.JsonSerializer.Serialize(before.Selected),
                System.Text.Json.JsonSerializer.Serialize((await f.Store.ReadLocalEntryAsync(f.Owner.Id,before.Epoch,default)).Selected));
        }
        async Task AcceptedKind(byte state,byte kind,ushort sequence)
        {
            var before=f.Account;var scene=f.Owner.Snapshot.Get<LocalDungeonState>();
            await LocalEntryTests.Send(socket,191,[state,kind],sequence);
            Check.Bytes([(byte)id,(byte)(id>>8),state,kind],(await LocalEntryTests.ReadExpected(socket,0,170,sequence)).Body);
            await Barrier((ushort)(sequence+1));
            Check.Equal(before,f.Account);Check.Equal(scene,f.Owner.Snapshot.Get<LocalDungeonState>());
        }
        async Task Rejected(byte[] body,ushort sequence)
        {
            var before=f.Account;var scene=f.Owner.Snapshot.Get<LocalDungeonState>();
            await LocalEntryTests.Send(socket,191,body,sequence);await Barrier((ushort)(sequence+1));
            Check.Equal(before,f.Account);Check.Equal(scene,f.Owner.Snapshot.Get<LocalDungeonState>());
        }
        async Task Barrier(ushort sequence)
        {
            await LocalEntryTests.Send(socket,1715,new byte[17],sequence);
            await LocalEntryTests.ReadExpected(socket,1,1715,sequence);
        }
    }
}
