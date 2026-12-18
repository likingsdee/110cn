using Serve100.Game;

namespace Serve100.Tests;

internal static partial class OculusPartyTests
{
    private static async Task OrdinaryPartySettingsTcp()
    {
        await using var f=await Fixture.Create(network:true,nativePartyNotices:true,nativeChannelInformation:true,mySql:true);
        var socket=await f.Open(19);
        await LocalEntryTests.Send(socket,4,[0,0],1);
        await LocalEntryTests.ReadExpected(socket,1,4,1);await LocalEntryTests.ReadExpected(socket,0,1378,1);
        await LocalEntryTests.Send(socket,120,[],2);await LocalEntryTests.ReadExpected(socket,1,120,2);
        foreach(ushort opcode in new ushort[]{376,2,2,124,120,22,23,53,24})
            await LocalEntryTests.ReadExpected(socket,0,opcode,2);
        await LocalEntryTests.Send(socket,120,[],3);
        await LocalEntryTests.ReadExpected(socket,1,120,3);await LocalEntryTests.ReadExpected(socket,0,2,3);
        string facts=await f.ReadMySqlImageAsync();
        byte[] create=Convert.FromHexString("000604000000000500000000000007");
        await LocalEntryTests.Send(socket,12,create,10);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,12,10)).Body);
        await LocalEntryTests.ReadExpected(socket,0,9,10);
        var original=f.Owner.Snapshot.Get<LocalOrdinaryPartyState>()!;

        // C12 is SET_PARTY_INFO: the same owner can edit the current party.
        // The title is an opaque native multibyte string; dungeon/settings are
        // display metadata and must not establish a dungeon admission.
        byte[] update=Convert.FromHexString("000004000000B6B4B2EC027856341203EFBE0100000007");
        byte[] expected=Convert.FromHexString("01000F270100001300000000000004000000B6B4B2EC00027856341203EFBE0100000000000000000000000000000000010001000000000000000000000000000000000000000000000000000000");
        LocalOrdinaryPartyState? updated=null;
        foreach(ushort sequence in new ushort[]{11,12})
        {
            await LocalEntryTests.Send(socket,12,update,sequence);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,12,sequence)).Body);
            Check.Bytes(expected,(await LocalEntryTests.ReadExpected(socket,0,9,sequence)).Body);
            var state=f.Owner.Snapshot.Get<LocalOrdinaryPartyState>()!;
            Check.Equal(original.Owner,state.Owner);Check.Equal(original.Epoch,state.Epoch);
            Check.Equal(original.Character,state.Character);Check.Equal(original.SelectionGeneration,state.SelectionGeneration);
            Check.Bytes([0xB6,0xB4,0xB2,0xEC],state.TitleBytes.ToArray());
            Check.Equal(0x12345678U,state.Dungeon);Check.Equal((ushort)0xBEEF,state.DetailRaw6);
            if(updated is not null)Check.True(ReferenceEquals(updated,state));
            updated=state;
            Check.Equal(LocalDungeonPhase.Idle,f.Owner.Snapshot.Get<LocalDungeonState>()?.Phase??LocalDungeonPhase.Idle);
            Check.Equal(facts,await f.ReadMySqlImageAsync());
        }
        var before=f.Owner.Snapshot.Get<LocalOrdinaryPartyState>();
        await LocalEntryTests.Send(socket,16,Convert.FromHexString("785634120300000000FFFF00000000000000000000"),13);
        Check.Bytes([0,4,0,0],(await LocalEntryTests.ReadExpected(socket,1,16,13)).Body);
        await Barrier(socket,14);
        Check.Equal(LocalDungeonPhase.Idle,f.Owner.Snapshot.Get<LocalDungeonState>()?.Phase??LocalDungeonPhase.Idle);
        Check.Equal(facts,await f.ReadMySqlImageAsync());
        // The native N9 reader accepts a byte length strictly below 64.
        // Overlong titles must fail before publication or any success ACK.
        byte[] tooLong=[0,0,64,0,0,0,..Enumerable.Repeat((byte)65,64),2,0,0,0,0,3,0,0,0,0,0,0,7];
        await LocalEntryTests.Send(socket,12,tooLong,15);
        Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,1,12,15)).Body);
        await LocalEntryTests.ReadExpected(socket,0,488,15);await Barrier(socket,16);
        Check.True(ReferenceEquals(before,f.Owner.Snapshot.Get<LocalOrdinaryPartyState>()));
        Check.Equal(facts,await f.ReadMySqlImageAsync());
        // Replacing a custom title with a preset and then the empty fallback
        // clears the old bytes and restores the correct conditional layout.
        var titles=new[]{
            (Request:create,Expected:Convert.FromHexString("01000F27010000130000000000060004000000000500000000000000000000000000000000000000010001000000000000000000000000000000000000000000000000000000"),Sequence:(ushort)17),
            (Request:Convert.FromHexString("00000000000004000000000500000000000007"),Expected:Convert.FromHexString("01000F2701000013000000000000000000000004000000000500000000000000000000000000000000000000010001000000000000000000000000000000000000000000000000000000"),Sequence:(ushort)18)};
        foreach(var title in titles)
        {
            await LocalEntryTests.Send(socket,12,title.Request,title.Sequence);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,12,title.Sequence)).Body);
            Check.Bytes(title.Expected,(await LocalEntryTests.ReadExpected(socket,0,9,title.Sequence)).Body);
            Check.True(f.Owner.Snapshot.Get<LocalOrdinaryPartyState>()!.TitleBytes.IsEmpty);
        }
        Check.Equal(facts,await f.ReadMySqlImageAsync());
        await LocalEntryTests.Send(socket,13,new byte[4],19);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,13,19)).Body);
        Check.Bytes(Convert.FromHexString("01000F270100001300030000"),(await LocalEntryTests.ReadExpected(socket,0,9,19)).Body);
        Check.Equal(0,f.Sink.Count("ConnectionFailure"));
    }
}
