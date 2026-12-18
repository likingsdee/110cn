using System.Collections.Immutable;
using System.Net.Sockets;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;
internal static partial class DungeonDropIntegrationTests
{
    private static LocalDungeonDefinition FirstHuntDefinition()
    {
        var definition=new DungeonCatalog(3).Get(2,3,1)!;
        return definition with {Start=definition.Start with {Monsters=[new(101,5,0),new(101,5,0),new(102,5,0)]}};
    }
    private static LocalDungeonFirstHuntProof HuntProof(Fixture f,LocalDungeonState run,ushort actor)
    {
        var receipt=f.Assets.Receipts[LocalDungeonCombatRules.DeathKey(run,run.Room!,actor)];
        var input=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(receipt.Input)!;
        var result=JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(receipt.Result)!;
        LocalDungeonFirstHuntRules.ValidateCommitted(f.Assets,input,result,receipt);
        return result.FirstHunt!;
    }
    private static async Task FirstHuntTransactions()
    {
        var definition=FirstHuntDefinition();var catalog=DungeonDropResourceTests.FirstHuntCatalog(definition,probabilities:"1 5 0 0 10000 0 0");
        await using var f=await Fixture.Create(definition:definition,dropCatalog:catalog);using var socket=await f.Open();
        await LocalEntryTests.List(socket);ushort id=await LocalEntryTests.Create(socket,"FIRSTHUNT",2);
        await SelectTown(f,socket,id,3);await Enter(f,socket,id,6);var run=f.Run;var before=f.Account;
        var assisted=LocalDungeonSettlementTests.Report(402,ushort.MaxValue,0,(0x0111,id,69991,6,0)).CompleteBody.ToArray();
        await SealFailure(f,true);await LocalEntryTests.Send(socket,39,assisted,20);
        Check.Bytes([0,0x92,1],(await LocalEntryTests.ReadExpected(socket,1,39,20)).Body);await Barrier(socket,21);await SealFailure(f,false);
        Check.Equal(before,f.Account);Check.True(f.Assets.Receipts.IsEmpty&&f.Run.DeadActors.IsEmpty);
        Check.Equal(0,(await f.Store.ReadAssetsAsync(f.Account,f.Token)).Receipts.Count);
        Check.Equal(8,(await Kill(socket,assisted,22,10)).Length);await Barrier(socket,23);
        var first=HuntProof(f,run,402);Check.Equal(LocalDungeonHuntHistory.First,first.History);Check.Equal(0U,first.Multiplier);
        string key=LocalDungeonFirstHuntRules.IndexKey(LocalDungeonHuntKind.Named,101,0);
        var death=f.Assets.Receipts[LocalDungeonCombatRules.DeathKey(run,run.Room!,402)];var index=f.Assets.Receipts[key];
        Check.Equal(2,f.Assets.Receipts.Count);Check.Equal(death.Revision,index.Revision);Check.True(death.Revision>0);Check.True(index.Grants.IsEmpty);
        long revision=f.Assets.Revision;
        await LocalEntryTests.Send(socket,39,assisted,24);await LocalEntryTests.ReadExpected(socket,0,38,24);await Barrier(socket,25);
        Check.Equal(revision,f.Assets.Revision);Check.Equal(2,f.Assets.Receipts.Count);
        Check.Equal(135,(await Kill(socket,Death(403,id),26,20)).Length);await Barrier(socket,27);
        var second=HuntProof(f,run,403);Check.Equal(LocalDungeonHuntHistory.Seen,second.History);Check.Equal(1U,second.Multiplier);
        Check.Equal(death.Key,second.PreviousKey!);Check.Equal(index,f.Assets.Receipts[key]);
        var ground=f.Run.GroundDrops.Values.Single();
        var picked=await Pickup(socket,GoldPickup,28,id,false,0,expectedItemCore:Core(9,120,ground.Reward.QualitySeed,ground.Reward.Durability));
        Check.Equal(156,picked.Update.Length);Guid uid=f.Assets.Weapons.Single().Weapon.InstanceId;Check.True(uid!=Guid.Empty);
        socket.Dispose();await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using var reconnect=await f.Open();await LocalEntryTests.List(reconnect);await SelectTown(f,reconnect,id,40);
        Check.Equal(uid,f.Assets.Weapons.Single().Weapon.InstanceId);Check.Equal(index,f.Assets.Receipts[key]);
        await Enter(f,reconnect,id,44,atEntrance:true);Check.Equal(135,(await Kill(reconnect,Death(402,id),60,30)).Length);await Barrier(reconnect,61);
        Check.Equal(LocalDungeonHuntHistory.Seen,HuntProof(f,f.Run,402).History);
        Check.Equal(index,f.Assets.Receipts[key]);
    }
    private static async Task FirstHuntUnknownCommit()
    {
        var definition=FirstHuntDefinition();var catalog=DungeonDropResourceTests.FirstHuntCatalog(definition,probabilities:"1 5 0 0 10000 0 0");
        await using var f=await Fixture.Create(definition:definition,dropCatalog:catalog);using var socket=await f.Open();
        await LocalEntryTests.List(socket);ushort id=await LocalEntryTests.Create(socket,"HUNTLOST",2);
        await SelectTown(f,socket,id,3);await Enter(f,socket,id,6);var owner=f.Owner;var before=owner.Snapshot;var run=f.Run;
        f.Faults.LoseNextCommit=true;await LocalEntryTests.Send(socket,39,Death(402,id),20);
        using(var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10)))
        {try{Check.Equal(0,await socket.ReceiveAsync(new byte[1],SocketFlags.None,timeout.Token));}catch(SocketException){Check.True(true);}}
        await owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));await Check.Eventually(()=>f.Server.ActiveConnections==0);
        Check.True(ReferenceEquals(f.Faults.Error,owner.UncertainCommit!.Cause));
        Check.True(ReferenceEquals(before.Get<LocalAssetsSnapshot>(),owner.Snapshot.Get<LocalAssetsSnapshot>()));
        Check.True(!f.Sink.Traces.Any(t=>t.Outcome=="Sent"&&t.Class==0&&t.Opcode==38&&t.Payload?.Sequence==20));
        using var reconnect=await f.Open();await LocalEntryTests.List(reconnect);await SelectTown(f,reconnect,id,30);
        Check.Equal(2,f.Assets.Receipts.Count);Check.Equal(LocalDungeonHuntHistory.First,HuntProof(f,run,402).History);
        Check.Equal(10UL,f.Character.Gameplay.Progression.Experience);
        await Enter(f,reconnect,id,34,atEntrance:true);Check.Equal(135,(await Kill(reconnect,Death(402,id),50,20)).Length);await Barrier(reconnect,51);
        Check.Equal(LocalDungeonHuntHistory.Seen,HuntProof(f,f.Run,402).History);
    }
}
