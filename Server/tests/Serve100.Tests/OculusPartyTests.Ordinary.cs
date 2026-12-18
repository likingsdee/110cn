using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class OculusPartyTests
{
    private static async Task OrdinaryPartyTcp()
    {
        await using var f=await Fixture.Create(network:true,nativePartyNotices:true,nativeChannelInformation:true,mySql:true);
        var socket=await f.Open(19);
        await Enter(1);
        string facts=await f.ReadMySqlImageAsync();
        byte[] create=Convert.FromHexString("000604000000000500000000000007");
        // Independent packet vector: preset6 has no U32 title-length field.
        // N9 has preset6, capacity4, difficulty5 and only real UID1 in slot0.
        byte[] expected=Convert.FromHexString("01000F27010000130000000000060004000000000500000000000000000000000000000000000000010001000000000000000000000000000000000000000000000000000000");
        foreach(ushort sequence in new ushort[]{10,11})
        {
            await LocalEntryTests.Send(socket,12,create,sequence);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,12,sequence)).Body);
            Check.Bytes(expected,(await LocalEntryTests.ReadExpected(socket,0,9,sequence)).Body);
            Check.True(f.Owner.Snapshot.Get<LocalOrdinaryPartyState>()!.Current(f.Account,f.Owner.Snapshot.Get<LocalChannelState>()));
            Check.Equal(facts,await f.ReadMySqlImageAsync());
        }
        byte[] changed=(byte[])create.Clone();changed[2]=2;
        await LocalEntryTests.Send(socket,12,changed,12);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,12,12)).Body);
        byte[] updated=(byte[])expected.Clone();updated[15]=2;
        Check.Bytes(updated,(await LocalEntryTests.ReadExpected(socket,0,9,12)).Body);await Barrier(socket,13);
        // Opening the selector retains the explicit party and sends no N9.
        await LocalEntryTests.Send(socket,15,new byte[4],14);
        await LocalEntryTests.ReadExpected(socket,1,15,14);
        foreach(ushort opcode in new ushort[]{36,5,27})await LocalEntryTests.ReadExpected(socket,0,opcode,14);
        await LocalEntryTests.Send(socket,12,create,15);
        Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,1,12,15)).Body);
        await LocalEntryTests.ReadExpected(socket,0,488,15);
        Check.True(f.Owner.Snapshot.Get<LocalOrdinaryPartyState>()!.Active);
        // Reselection invalidates the old party even for the same character.
        await LocalEntryTests.Send(socket,7,[],16);
        await LocalEntryTests.ReadExpected(socket,1,7,16);await LocalEntryTests.ReadExpected(socket,0,2,16);
        await Enter(20);
        Check.True(!f.Owner.Snapshot.Get<LocalOrdinaryPartyState>()!.Current(f.Account,f.Owner.Snapshot.Get<LocalChannelState>()));
        await LocalEntryTests.Send(socket,12,changed,30);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,12,30)).Body);
        await LocalEntryTests.ReadExpected(socket,0,9,30);
        string beforeLeave=await f.ReadMySqlImageAsync();
        await LocalEntryTests.Send(socket,13,new byte[4],31);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,13,31)).Body);
        Check.Bytes(Convert.FromHexString("01000F270100001300030000"),(await LocalEntryTests.ReadExpected(socket,0,9,31)).Body);
        Check.True(!f.Owner.Snapshot.Get<LocalOrdinaryPartyState>()!.Active);
        await LocalEntryTests.Send(socket,13,new byte[4],32);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,13,32)).Body);
        await Barrier(socket,33);Check.Equal(beforeLeave,await f.ReadMySqlImageAsync());
        // Bad supported settings release the native command without disconnecting.
        changed[2]=0;
        await LocalEntryTests.Send(socket,12,changed,34);
        Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,1,12,34)).Body);
        await LocalEntryTests.ReadExpected(socket,0,488,34);await Barrier(socket,35);
        Check.Equal(0,f.Sink.Count("ConnectionFailure"));
        // Entering as a true solo owner also sends no create/remove N9.
        await LocalEntryTests.Send(socket,15,new byte[4],40);
        await LocalEntryTests.ReadExpected(socket,1,15,40);
        foreach(ushort opcode in new ushort[]{36,5,27})await LocalEntryTests.ReadExpected(socket,0,opcode,40);
        await LocalEntryTests.Send(socket,16,Convert.FromHexString("030000000000000000FFFF00000000000000000000"),41);
        Check.Equal((byte)1,(await LocalEntryTests.ReadExpected(socket,1,16,41)).Body[0]);
        foreach(ushort opcode in new ushort[]{5,2,2,28,29,36,2,120})
            await LocalEntryTests.ReadExpected(socket,0,opcode,41);
        Check.Equal(LocalDungeonPhase.Loading,f.Owner.Snapshot.Get<LocalDungeonState>()!.Phase);
        using(var replacement=await f.EntryStore.PrepareLoginAsync(Guid.NewGuid(),f.Token))replacement.Commit();
        string replaced=await f.ReadMySqlImageAsync();
        await LocalEntryTests.Send(socket,12,create,42);
        Check.Equal(0,await socket.ReceiveAsync(new byte[1],System.Net.Sockets.SocketFlags.None,f.Token));
        Check.Equal(replaced,await f.ReadMySqlImageAsync());

        async Task Enter(ushort sequence)
        {
            await LocalEntryTests.Send(socket,4,[0,0],sequence);
            await LocalEntryTests.ReadExpected(socket,1,4,sequence);await LocalEntryTests.ReadExpected(socket,0,1378,sequence);
            await LocalEntryTests.Send(socket,120,[],++sequence);
            await LocalEntryTests.ReadExpected(socket,1,120,sequence);
            foreach(ushort opcode in new ushort[]{376,2,2,124,120,22,23,53,24})
                await LocalEntryTests.ReadExpected(socket,0,opcode,sequence);
            await LocalEntryTests.Send(socket,120,[],++sequence);
            await LocalEntryTests.ReadExpected(socket,1,120,sequence);await LocalEntryTests.ReadExpected(socket,0,2,sequence);
        }
    }
}
