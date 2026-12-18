using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalEntryTests
{
    private static async Task PartyLeaveTcp()
    {
        Check.Equal(0U,LocalPartyPackets.ReadLeave(new byte[4]));
        Check.Equal(1U,LocalPartyPackets.ReadLeave([1,0,0,0]));
        foreach(int size in new[]{0,1,3,5,8})Check.Throws<ProtocolException>(()=>LocalPartyPackets.ReadLeave(new byte[size]));
        await using var f=await Fixture.Create();using var socket=await Open(f);
        await Send(socket,13,new byte[4],20);Check.Bytes([0,0,0],(await ReadExpected(socket,1,13,20)).Body);
        await ReadExpected(socket,0,488,20);
        await List(socket);ushort id=await Create(socket,"LEAVEPARTY",2);await EnterTown(socket,3,id);
        var owner=f.GameSessions.Single();var before=owner.Snapshot.Get<LocalAccountSnapshot>()!;
        string facts=DatabaseRows(f.Database);
        foreach(ushort sequence in new ushort[]{30,31})
        {
            await Send(socket,13,new byte[4],sequence);Check.Bytes([1],(await ReadExpected(socket,1,13,sequence)).Body);
            // No current explicit party: acknowledge the replay without an N9
            // disband message. The next reply is a deterministic wire barrier.
            await Send(socket,63,[],(ushort)(sequence+10));await ReadExpected(socket,1,63,(ushort)(sequence+10));
            await ReadExpected(socket,0,53,(ushort)(sequence+10));
            Check.Equal(before,owner.Snapshot.Get<LocalAccountSnapshot>()!);Check.Equal(facts,DatabaseRows(f.Database));
        }
        await Send(socket,13,[1,0,0,0],32);Check.Bytes([0,0,0],(await ReadExpected(socket,1,13,32)).Body);
        await ReadExpected(socket,0,488,32);
        await Send(socket,63,[],33);await ReadExpected(socket,1,63,33);await ReadExpected(socket,0,53,33);
        Check.Equal(facts,DatabaseRows(f.Database));
        // Check the actual business boundary for every active dungeon phase,
        // pending recovery and a replaced durable owner, without forging C35.
        var executor=new LocalEntryExecutor(f.Store,new SyntheticTemplates());
        foreach(var phase in new[]{LocalDungeonPhase.Selecting,LocalDungeonPhase.Loading,LocalDungeonPhase.Ready})
        {
            var run=LocalDungeonState.Empty with {Phase=phase};
            var modules=owner.Snapshot.Modules!.SetItem(typeof(LocalDungeonState),run);
            var denied=(LocalPartyLeaveOutcome)(await executor.ExecuteAsync(new LocalPartyLeaveCommand(0),
                new(owner.Id,owner.Snapshot with {Modules=modules}),default)).Outcome!;
            Check.True(!denied.Accepted&&denied.StateChanges.IsEmpty);
        }
        var pending=owner.Snapshot.Modules!.SetItem(typeof(LocalTownRecovery),new LocalTownRecovery(owner.Id,before.Epoch,id,Guid.NewGuid()));
        Check.True(!((LocalPartyLeaveOutcome)(await executor.ExecuteAsync(new LocalPartyLeaveCommand(0),
            new(owner.Id,owner.Snapshot with {Modules=pending}),default)).Outcome!).Accepted);
        using(var replacement=await f.Store.PrepareLoginAsync(Guid.NewGuid(),default))replacement.Commit();
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>await executor.ExecuteAsync(new LocalPartyLeaveCommand(0),new(owner.Id,owner.Snapshot),default));
    }
}
