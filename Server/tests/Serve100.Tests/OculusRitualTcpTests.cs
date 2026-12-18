using System.Buffers.Binary;
using System.Net.Sockets;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class OculusRitualTcpTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()=>[];
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Oculus real TCP voluntary failure retains entry and sends one ACK state and native lobby teardown",Forfeit);
        yield return("Oculus real TCP idle connection clock publishes progress and commits timeout refund before native lobby teardown",IdleTimeout);
        yield return("Oculus idle progress fences a replaced durable owner and closes the old connection without late state publication",ReplacedOwner);
    }
    private sealed class Clock:TimeProvider
    {
        private long _timestamp=1000;
        public override long TimestampFrequency=>1000;
        public override long GetTimestamp()=>Interlocked.Read(ref _timestamp);
        public void Advance(long milliseconds)=>Interlocked.Add(ref _timestamp,milliseconds);
    }
    private static async Task<Socket> Start(OculusPartyTests.Fixture f)
    {
        var socket=await f.Open();await f.EnterTcp(socket);
        await LocalEntryTests.Send(socket,12,Convert.FromHexString("08000300000041424301000000000500000006020007"),10);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,12,10)).Body);
        await LocalEntryTests.ReadExpected(socket,0,9,10);
        await LocalEntryTests.Send(socket,36,Convert.FromHexString("5100000002BC020401055100000001000000000000"),11);
        await LocalEntryTests.ReadExpected(socket,0,23,11);await LocalEntryTests.ReadExpected(socket,0,24,11);
        await LocalEntryTests.Send(socket,1736,[],12);await LocalEntryTests.ReadExpected(socket,1,1736,12);
        Check.Bytes(Convert.FromHexString("010000000000000000060000000000"),(await LocalEntryTests.ReadExpected(socket,0,1771,12)).Body);
        await LocalEntryTests.Send(socket,15,Convert.FromHexString("8585D7170000"),13);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,15,13)).Body);
        await LocalEntryTests.Send(socket,16,Convert.FromHexString("8585D7170400000000FFFF0000000000000000000000000000"),14);
        Check.Bytes([1,3,1,0],(await LocalEntryTests.ReadExpected(socket,1,16,14)).Body);
        foreach(ushort opcode in new ushort[]{5,2,2,28,29,36,2,120,1771})await LocalEntryTests.ReadExpected(socket,0,opcode,14);
        Check.Bytes([1,0,1,0,0,0,1,1,0,1,0,0,0,1,0,0,0,0,0,0,0,0],
            (await LocalEntryTests.ReadExpected(socket,0,1769,14)).Body);
        return socket;
    }
    private static async Task Lobby(Socket socket,ushort sequence)
    {
        await LocalEntryTests.ReadExpected(socket,0,23,sequence);
        var town=await LocalEntryTests.ReadExpected(socket,0,24,sequence);
        Check.Equal((byte)81,town.Body[0]);Check.Equal((byte)2,town.Body[1]);
        Check.Equal((ushort)700,BinaryPrimitives.ReadUInt16LittleEndian(town.Body.AsSpan(6,2)));
        Check.Equal((ushort)260,BinaryPrimitives.ReadUInt16LittleEndian(town.Body.AsSpan(8,2)));
    }
    private static async Task Barrier(Socket socket,ushort sequence)
    {
        await LocalEntryTests.Send(socket,63,[],sequence);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,63,sequence)).Body);
        await LocalEntryTests.ReadExpected(socket,0,53,sequence);
    }
    private static async Task Cold(OculusPartyTests.Fixture f,byte used)
    {
        var store=await f.ColdMySqlStoreAsync();
        var account=await store.ReadLocalEntryAsync(f.Owner.Id,f.Account.Epoch,f.Token);
        var assets=await store.ReadAssetsAsync(account,f.Token);
        var counts=LocalOculusEntryRules.Read(assets,f.Clock);
        Check.Equal(used,counts.DailyUsed);Check.Equal(used,counts.WeeklyUsed);
        Check.Equal(4,assets.Receipts.Count);Check.Equal((ushort)30,account.Selected!.Gameplay.Progression.Fatigue);
        Check.Equal((byte)8,account.Selected.Town);Check.Equal((byte)2,account.Selected.Area);
        Check.Equal(LocalDungeonPhase.Idle,f.Owner.Snapshot.Get<LocalDungeonState>()!.Phase);
        Check.Equal(LocalOculusPhase.Failed,f.Party.Phase);
    }
    private static async Task ConfirmLobby(OculusPartyTests.Fixture f,Socket socket,ushort sequence)
    {
        Check.True(f.Owner.Snapshot.Get<LocalTownRecovery>()!.Current(f.Account));
        long revision=f.Account.Selected!.Revision;
        await LocalEntryTests.Send(socket,35,Convert.FromHexString("BC020401056400"),sequence);
        // Real C35 is the restoration barrier. No synthetic client request is
        // used to release the pending recovery state.
        var first=await LocalEntryTests.ReadExpected(socket,0,2,sequence);Check.Equal((byte)0,first.Body[0]);
        int count=0;WirePacket packet;
        do{packet=await LocalEntryTests.Read(socket);Check.Equal(sequence,packet.Sequence);Check.True(++count<40);}
        while(packet.Opcode!=120);
        Check.True(!f.Owner.Snapshot.Get<LocalTownRecovery>()!.Current(f.Account));
        Check.Equal(revision,f.Account.Selected!.Revision);
        var position=f.Owner.Snapshot.Get<LocalChannelState>()!.Position!;
        Check.Equal((ushort)81,position.Town);Check.Equal((ushort)2,position.Area);
        await Barrier(socket,checked((ushort)(sequence+1)));
    }
    private static async Task Forfeit()
    {
        var clock=new Clock();await using var f=await OculusPartyTests.Fixture.Create(network:true,admission:true,monotonicClock:clock,mySql:true);
        var socket=await Start(f);var run=f.Party.PartyId;
        await LocalEntryTests.Send(socket,1735,[],20);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,1735,20)).Body);
        Check.Bytes(Convert.FromHexString("050000000200000000060000000000"),(await LocalEntryTests.ReadExpected(socket,0,1771,20)).Body);
        await Lobby(socket,20);await Cold(f,1);
        var revision=f.Account.Selected!.Revision;
        await LocalEntryTests.Send(socket,1735,[],21);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,1735,21)).Body);await Barrier(socket,22);
        Check.Equal(revision,f.Account.Selected!.Revision);
        Check.Equal(4,f.Owner.Snapshot.Get<LocalAssetsSnapshot>()!.Receipts.Count);
        Check.True(f.Owner.Snapshot.Get<LocalAssetsSnapshot>()!.Receipts.ContainsKey(LocalOculusEntryRules.EndKey(run)));
        await ConfirmLobby(f,socket,30);
        Check.Equal(0,f.Sink.Count("ConnectionFailure"));
    }
    private static async Task IdleTimeout()
    {
        var clock=new Clock();await using var f=await OculusPartyTests.Fixture.Create(network:true,admission:true,
            monotonicClock:clock,ritualClock:true,mySql:true);
        var socket=await Start(f);
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(8));using var registration=deadline.Token.Register(socket.Dispose);
        long revision=f.Account.Selected!.Revision;
        clock.Advance(12000);
        Check.Bytes(Convert.FromHexString("020000000000000001060000000000"),(await LocalEntryTests.ReadExpected(socket,0,1771,0)).Body);
        Check.Equal(revision,f.Account.Selected!.Revision);Check.Equal(3,f.Owner.Snapshot.Get<LocalAssetsSnapshot>()!.Receipts.Count);
        clock.Advance(1188000);
        Check.Bytes(Convert.FromHexString("050000000200000064060000000000"),(await LocalEntryTests.ReadExpected(socket,0,1771,0)).Body);
        await Lobby(socket,0);await Cold(f,0);
        revision=f.Account.Selected!.Revision;
        await LocalEntryTests.Send(socket,1735,[],23);Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,1735,23)).Body);
        await Barrier(socket,24);Check.Equal(revision,f.Account.Selected!.Revision);
        await ConfirmLobby(f,socket,30);
        // Disposing the actual connection joins its existing single clock.
        socket.Dispose();await Check.Eventually(()=>f.Server!.ActiveConnections==0);
        Check.Equal(0,f.Sink.Count("ConnectionFailure"));Check.Equal(0,f.Sink.Count("LocalDeathClockStopped"));
    }
    private static async Task ReplacedOwner()
    {
        var clock=new Clock();await using var f=await OculusPartyTests.Fixture.Create(network:true,admission:true,
            monotonicClock:clock,ritualClock:true,mySql:true);
        var socket=await Start(f);var old=f.Owner;var party=f.Party;
        Guid replacement=Guid.NewGuid();long epoch;
        var cold=await f.ColdMySqlStoreAsync();
        using(var login=await cold.PrepareLoginAsync(replacement,f.Token)){login.Commit();epoch=login.Proposed.Epoch;}
        clock.Advance(12000);
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(8));
        try{Check.Equal(0,await socket.ReceiveAsync(new byte[1],SocketFlags.None,deadline.Token));}
        catch(SocketException){Check.True(true);}
        await Check.Eventually(()=>f.Server!.ActiveConnections==0);
        Check.Equal(party,old.Snapshot.Get<LocalOculusState>()!);Check.True(!old.Snapshot.Active);
        var current=await cold.ReadLocalEntryAsync(replacement,epoch,f.Token);
        Check.Equal(replacement,current.OwnerGuid);Check.True(current.Selected is null);
        Check.Equal(1,f.Sink.Count("LocalDeathClockStopped"));
    }
}
