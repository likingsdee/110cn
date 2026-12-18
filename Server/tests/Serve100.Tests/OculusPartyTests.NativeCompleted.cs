using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class OculusPartyTests
{
    private static readonly LocalTownPoint NativeRecruit=new(81,1,990,328,5);

    private static async Task SeedNativeCompleted(Fixture f)
    {
        // This fixture owns a new independent schema and has no connected
        // player owner yet. Seed an already completed native opening without
        // weakening the generic gameplay-write guards.
        await using var db=await f.OpenMySqlAsync();using var command=db.CreateCommand();
        command.CommandText="SELECT gameplay_json FROM local_entry_characters WHERE id=1";
        var saved=await command.ExecuteScalarAsync(f.Token);
        var json=JsonNode.Parse(saved is byte[] bytes?Encoding.UTF8.GetString(bytes):(string)saved!)!;
        json["Tutorial"]=JsonSerializer.SerializeToNode(new LocalTutorialProgress(777,new('A',64),new(8,2,345,456,3),true));
        command.CommandText="UPDATE local_entry_characters SET gameplay_json=@profile WHERE id=1";
        command.Parameters.AddWithValue("@profile",Encoding.UTF8.GetBytes(json.ToJsonString()));
        Check.Equal(1,await command.ExecuteNonQueryAsync(f.Token));
    }

    private static async Task<LocalCharacter> SelectNativeCompleted(Fixture f,Socket socket)
    {
        await LocalEntryTests.Send(socket,4,[0,0],17);
        var selected=await LocalEntryTests.ReadExpected(socket,1,4,17);
        Check.Equal(234,selected.Body.Length);
        // Independent fixed offsets: four U32 tracked quests precede the
        // native TownByte, opaque byte, completed-count and completed key31.
        Check.Bytes(new byte[16],selected.Body[206..222]);
        Check.Bytes([81,0,1,31],selected.Body[222..226]);
        await LocalEntryTests.ReadExpected(socket,0,1378,17);
        var character=f.Account.Selected!;Check.True(character.Gameplay.Tutorial is {Completed:true});
        Check.Equal(LocalEntryPhase.Selected,f.Account.Phase);
        Check.Equal(new LocalTownPoint(8,2,345,456,3),LocalTownRules.Point(character));
        return character;
    }

    private static async Task<List<WirePacket>> NativeArrivalFrames(Socket socket,ushort barrier)
    {
        var frames=new List<WirePacket>();
        for(int i=0;i<80;i++)
        {
            var frame=await LocalEntryTests.Read(socket);frames.Add(frame);
            if(frame.Class==1&&frame.Opcode==1715&&frame.Sequence==barrier)return frames;
        }
        throw new InvalidDataException("The native Oculus entry did not finish before its ordered ping barrier");
    }

    private static void NativeInitialProfile(Fixture f,List<WirePacket> frames)
    {
        Check.Bytes([0,0],frames.Single(p=>p.Class==1&&p.Opcode==120).Body);
        foreach(ushort opcode in new ushort[]{376,124,120,22,23,53,24,13,14,413,19,1352,356,561,105,97,938})
            Check.True(frames.Any(p=>p.Class==0&&p.Opcode==opcode),"Missing first Oculus projection "+opcode);
        Check.True(frames.Count(p=>p.Class==0&&p.Opcode==13)>=3);
        foreach(ushort opcode in new ushort[]{19,1352,356,561,105,938})
            Check.Equal(1,frames.Count(p=>p.Class==0&&p.Opcode==opcode));
        var flags=frames.Single(p=>p.Class==0&&p.Opcode==356);
        var cleared=flags.Compressed?Compression.Expand(flags.Body):flags.Body;
        Check.Equal(30004,cleared.Length);Check.Equal((byte)1,cleared[4+12167]);
        var movies=frames.Single(p=>p.Class==0&&p.Opcode==1352);
        var bitmap=movies.Compressed?Compression.Expand(movies.Body):movies.Body;
        Check.Equal(3754,bitmap.Length);Check.Equal(3750U,BinaryPrimitives.ReadUInt32LittleEndian(bitmap));
        Check.True(bitmap.AsSpan(4).ToArray().All(b=>b==0));
        Check.True(frames.FindIndex(p=>p.Opcode==1352)<frames.FindIndex(p=>p.Opcode==19));
        var actors=frames.Where(p=>p.Class==0&&p.Opcode==2).ToArray();
        Check.Equal(2,actors.Length);Check.Equal((byte)0,actors[0].Body[0]);Check.Equal((byte)1,actors[1].Body[0]);
        var displayed=LocalEntryModule.View(f.Account.Selected!) with
            {Town=81,Area=1,X=990,Y=328,Direction=5,Channel=63};
        Check.Bytes(LocalEntryPackets.Mode1(displayed,full:true),actors[1].Body);
        var town=frames.Single(p=>p.Class==0&&p.Opcode==24);Check.Bytes([81,1],town.Body[..2]);
        Check.Equal(LocalEntryPhase.TownReady,f.Account.Phase);
        Check.True(f.Owner.Snapshot.Get<LocalChannelState>() is {Ready:true});
        Check.Equal(NativeRecruit,f.Owner.Snapshot.Get<LocalChannelState>()!.Position);
    }

    private static async Task NativeCompletedBootstrap()
    {
        await using var f=await Fixture.Create(network:true,gold:567,characterProjection:true,mySql:true,nativeChannelInformation:true);
        await SeedNativeCompleted(f);var socket=await f.Open();var selected=await SelectNativeCompleted(f,socket);
        await LocalEntryTests.Send(socket,120,[],22);
        await LocalEntryTests.Send(socket,1715,new byte[17],24);
        var frames=await NativeArrivalFrames(socket,24);
        // This is the primary regression assertion: native completed31 sends
        // no143 or second120, and previously remained TownLoading forever.
        Check.Equal(LocalEntryPhase.TownReady,f.Account.Phase);
        NativeInitialProfile(f,frames);
        Check.Equal(LocalTownRules.Point(selected),LocalTownRules.Point(f.Account.Selected!));
        Check.Equal(selected.Revision,f.Account.Selected!.Revision);
        var stable=await f.ReadMySqlImageAsync();
        await LocalEntryTests.Send(socket,35,Convert.FromHexString("00000000056800"),25);
        await LocalEntryTests.Send(socket,1715,new byte[17],26);
        var arrival=await NativeArrivalFrames(socket,26);
        Check.Equal(2,arrival.Count);Check.True(arrival.All(p=>p.Opcode!=35));
        var correction=arrival.Single(p=>p.Class==0&&p.Opcode==22);
        var view=LocalEntryModule.View(f.Account.Selected!) with {Town=81,Area=1,X=990,Y=328,Direction=5};
        Check.Bytes(LocalEntryPackets.Position(view),correction.Body);
        Check.Equal(NativeRecruit,f.Owner.Snapshot.Get<LocalChannelState>()!.Position);
        Check.Equal(stable,await f.ReadMySqlImageAsync());
        Check.Equal(0,f.Sink.Count("ConnectionFailure"));Check.Equal(0,f.Sink.Count("RejectedProtocol"));
    }

    private static async Task NativeCompletedQueuedArrival()
    {
        await using var f=await Fixture.Create(network:true,gold:567,characterProjection:true,mySql:true,nativeChannelInformation:true);
        await SeedNativeCompleted(f);var socket=await f.Open();var selected=await SelectNativeCompleted(f,socket);
        // Reproduce the actual cloud order without waiting for any first120
        // projection: zero-placement35 is already queued while entry runs.
        await LocalEntryTests.Send(socket,120,[],22);
        await LocalEntryTests.Send(socket,35,Convert.FromHexString("00000000056800"),23);
        await LocalEntryTests.Send(socket,1715,new byte[17],24);
        var frames=await NativeArrivalFrames(socket,24);NativeInitialProfile(f,frames);
        var correction=frames.Single(p=>p.Class==0&&p.Opcode==22&&p.Sequence==23);
        var view=LocalEntryModule.View(selected) with {Town=81,Area=1,X=990,Y=328,Direction=5};
        Check.Bytes(LocalEntryPackets.Position(view),correction.Body);
        Check.True(!frames.Any(p=>p.Class==1&&p.Opcode==35));
        Check.Equal(LocalTownRules.Point(selected),LocalTownRules.Point(f.Account.Selected!));
        Check.Equal(selected.Revision,f.Account.Selected!.Revision);
        string stable=await f.ReadMySqlImageAsync();
        var cold=await f.ColdMySqlStoreAsync();var persisted=await cold.ReadLocalEntryAsync(f.Owner.Id,f.Account.Epoch,f.Token);
        Check.Equal(LocalEntryPhase.TownReady,persisted.Phase);
        Check.Equal(LocalTownRules.Point(selected),LocalTownRules.Point(persisted.Selected!));
        Check.Equal(selected.Revision,persisted.Selected!.Revision);
        await LocalEntryTests.Send(socket,35,Convert.FromHexString("4C049001096800"),25); //1100,400,axis9,104
        await LocalEntryTests.Send(socket,1715,new byte[17],26);
        var movement=await NativeArrivalFrames(socket,26);Check.Equal(1,movement.Count);
        Check.Equal(new LocalTownPoint(81,1,1100,400,5),f.Owner.Snapshot.Get<LocalChannelState>()!.Position);
        Check.Equal(stable,await f.ReadMySqlImageAsync());
        foreach(ushort retry in new ushort[]{120,143})
        {
            var packets=await BootstrapBatch(socket,retry,(ushort)(retry+100));
            Check.True(!packets.Any(p=>p.Class==0&&p.Opcode is 13 or 14 or 19 or 1352 or 356 or 561 or 105 or 938));
            Check.Equal(stable,await f.ReadMySqlImageAsync());
        }
        // A fresh admission may receive real movement before any zero report.
        // That separate Oculus movement path must retire the initial marker.
        await f.Owner.SubmitAsync(new LocalReturnCommand());await f.Owner.SubmitAsync(new LocalSelectCommand(0));
        await f.Owner.SubmitAsync(new LocalTownSyncCommand());
        Check.True(f.Owner.Snapshot.Get<LocalInitialTownArrival>()!.Current(f.Account,f.Owner.Snapshot.Get<LocalChannelState>()));
        var moved=await f.Owner.SubmitAsync(new LocalPositionCommand(1101,401,7,104));
        Check.Equal(LocalEntryStatus.OculusMovementObserved,((LocalEntryOutcome)moved.Outcome!).Status);
        Check.Equal(Guid.Empty,f.Owner.Snapshot.Get<LocalInitialTownArrival>()!.Owner);
        Check.Equal(new LocalTownPoint(81,1,1101,401,5),f.Owner.Snapshot.Get<LocalChannelState>()!.Position);
        Check.Equal(LocalTownRules.Point(selected),LocalTownRules.Point(f.Account.Selected!));
        Check.Equal(selected.Revision,f.Account.Selected!.Revision);
        Check.Equal(0,f.Sink.Count("ConnectionFailure"));Check.Equal(0,f.Sink.Count("RejectedProtocol"));
    }
}
