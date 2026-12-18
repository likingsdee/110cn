using System.Collections.Immutable;
using System.Text;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class LocalGmHostTests
{
    private static async Task Apc()
    {
        int preparations=0;
        Action<uint> prepare=id=>{preparations++;if(id!=5409)throw new InvalidDataException("APC编号不存在");};
        Func<uint,LocalGmApcDefinition?> catalog=id=>id==5409?new(id,new('A',64)):null;
        Task Seed(LocalGmGameTests.Fixture f)
        {
            var room=new LocalDungeonRoom(1,2,76126,[new(1,5,3)]);
            var definition=new LocalDungeonDefinition(3,1,1,2,0,room){Rooms=[room],ResourceHash=new('D',64)};
            f.Run=new(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Ready,2,[3u],definition)
            {RunId=Guid.NewGuid(),Room=room,InitializedRooms=ImmutableHashSet.Create(((byte)1,(byte)2))};return Task.CompletedTask;
        }
        await using var h=await Harness.New(new(["local"]),seed:Seed,apcs:catalog,prepareApc:prepare);
        using var socket=await h.Connect();var before=await Facts(h.Fixture);
        await Send(socket,"//apc 5409",201);
        var first=await LocalEntryTests.ReadExpected(socket,0,0x7F42,201);
        Check.Bytes(Convert.FromHexString("41504331F4012115000001000102"),first.Body);
        await Send(socket,"//apc 5409 -1 neutral",202);
        Check.Bytes(Convert.FromHexString("41504331F5012115000001010102"),(await LocalEntryTests.ReadExpected(socket,0,0x7F42,202)).Body);
        await Send(socket,"//apc 5409 60 2",203);
        Check.Bytes(Convert.FromHexString("41504331F601211500003C020102"),(await LocalEntryTests.ReadExpected(socket,0,0x7F42,203)).Body);
        await Send(socket,"//apc 5409 0",204);
        Check.True(Encoding.Unicode.GetString((await LocalEntryTests.ReadExpected(socket,0,0x7F43,204)).Body).Contains("用法"));
        await Send(socket,"//apc 999",205);
        Check.True(Encoding.Unicode.GetString((await LocalEntryTests.ReadExpected(socket,0,0x7F43,205)).Body).Contains("编号不存在"));
        Check.Equal(4,preparations);Check.Equal(3,h.Owner.Snapshot.Get<LocalDungeonState>()!.GmApcs.Length);
        Check.Equal(0,h.Store.PreparedWrites);Check.Equal(before,await Facts(h.Fixture));
        await using var denied=await Harness.New(new([]),seed:Seed,apcs:catalog,prepareApc:prepare);
        using var deniedSocket=await denied.Connect();await Send(deniedSocket,"//apc 5409",206);
        Check.True(Encoding.Unicode.GetString((await LocalEntryTests.ReadExpected(deniedSocket,0,0x7F43,206)).Body).Contains("没有GM"));
        Check.Equal(4,preparations);Check.Equal(0,denied.Store.PreparedWrites);
    }
}
