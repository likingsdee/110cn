using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net.Sockets;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalEntryTests
{
    private sealed class SyntheticArcadeCatalog : ILocalArcadeCatalog
    {
        public LocalArcadeDefinition? Get(LocalCharacter character,byte difficulty)=>difficulty>2?null:
            new(difficulty,5+difficulty,99,ImmutableHashSet.Create((uint)(1201+4*difficulty),(uint)(1202+4*difficulty)),
                "Synthetic Arcade definition for independent owner/TCP tests");
    }

    // Independent native vectors: do not construct expected frames with the
    // production Arcade writer, or a shared layout error would go unnoticed.
    private static byte[] ArcadeCreateVector(byte difficulty)=>[0,2,0,0,0,65,73,0,0,0,3,(byte)(difficulty+1)];
    private static byte[] ArcadeRoomVector(ushort room,ushort character)
    {
        byte[] body=[1,0,0,0,0,0,0,0,0,1,0,0x74,0xC3,10,1,0,0,
            255,255,255,255,255,255,255,255,255,255,255,255,255,255,255,255,255,255,255,255,255,0,0,0,0,0];
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2),room);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(15),character);return body;
    }
    private static byte[] ArcadeReportVector(byte phase,uint opponent,byte total,byte round,bool won=true)
    {
        var body=new byte[19];body[0]=phase;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(1),opponent);
        body[5]=total;body[6]=round;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(7),phase==0?0U:500U);
        body[11]=0;body[12]=(byte)(phase!=0 && won?1:0);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(13),123);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(15),456);return body;
    }
    private static LocalArcadeRoundCommand ArcadeReport(byte phase,uint opponent,byte total,byte round,bool won=true)=>
        new(phase,opponent,total,round,phase==0?0U:500U,0,phase!=0 && won,123,456);
    private static async Task ArcadeBarrier(Socket client,ushort sequence)
    {await Send(client,1715,new byte[17],sequence);await ReadExpected(client,1,1715,sequence);}
    internal static async Task ReadArcadeLobby(Socket client,ushort sequence,ushort character)
    {
        byte[] area=Convert.FromHexString("00000A0000000426022C010500");
        byte[] town=Convert.FromHexString("0A040100000026022C010500");
        BinaryPrimitives.WriteUInt16LittleEndian(area,character);
        BinaryPrimitives.WriteUInt16LittleEndian(town.AsSpan(4),character);
        Check.Bytes(area,(await ReadExpected(client,0,23,sequence)).Body);
        Check.Bytes(town,(await ReadExpected(client,0,24,sequence)).Body);
    }
    private static async Task NavigateArcade(Socket client,byte fromArea,ushort sequence)
    {
        byte[] navigation=Convert.FromHexString("0A0000000426022C01050A00000000000000000000");
        navigation[14]=fromArea;
        await Send(client,36,navigation,sequence);await ReadExpected(client,0,23,sequence);await ReadExpected(client,0,24,sequence);
    }

    private static async Task<ushort> SeedArcadeCharacter(Fixture f,string name)
    {
        ushort id;
        using(var seed=await Open(f))
        {
            await List(seed);id=await Create(seed,name,2);
            await Send(seed,3,[1],3);await ReadExpected(seed,1,3,3);
        }
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        Sql(f.Database,"UPDATE local_entry_characters SET level=100 WHERE id="+id);return id;
    }
    private static async Task<Socket> OpenArcadeCharacter(Fixture f,ushort id)
    {
        var client=await Client(f.Server.GameChannelPort(252));
        try
        {
            await ReadExpected(client,1,1,0);
            await Send(client,4,[0,0],1);await ReadExpected(client,1,4,1);await ReadExpected(client,0,1378,1);
            await Send(client,120,[],2);
            byte area=(byte)LocalDuelEntryRules.Spawn(LocalChannelKind.RankedDuel).Area;
            await ReadDuelInitialization(client,2,id,area);
            // Follow the reported Arcade navigation before creating a room.
            await NavigateArcade(client,area,3);
            return client;
        }
        catch{client.Dispose();throw;}
    }

    private static async Task ArcadeBattleRoundTrip()
    {
        LeaseReadGateStore? observed=null;
        await using var f=await Fixture.Create(duelChannels:true,towns:new SyntheticDuelRoutes(),
            storeFactory:s=>observed=new(s),arcadeCatalog:new SyntheticArcadeCatalog());
        ushort id=await SeedArcadeCharacter(f,"ARCADEBATTLE");
        using var client=await OpenArcadeCharacter(f,id);
        var owner=f.GameSessions.Last();var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;
        string rows=DatabaseRows(f.Database);int writes=observed!.PreparedWrites;ushort sequence=20;
        for(byte difficulty=0;difficulty<3;difficulty++)
        {
            byte[] create=ArcadeCreateVector(difficulty);ushort room=(ushort)(difficulty+1);
            await Send(client,50,create,sequence);
            Check.Bytes([1],(await ReadExpected(client,1,50,sequence)).Body);
            Check.Bytes(ArcadeRoomVector(room,id),(await ReadExpected(client,0,41,sequence)).Body);
            var created=owner.Snapshot.Get<LocalArcadeState>()!;
            Check.Equal((byte)10,LocalArcadePackets.Mode);Check.Equal((ushort)50036,created.Map);
            Check.Equal(difficulty,created.Definition.Difficulty);Check.Equal(5+difficulty,created.Definition.Rounds);
            Check.Equal(owner.Id,created.Owner);Check.Equal(account.Epoch,created.Epoch);
            // The second click releases its wait without restarting native APCs.
            await Send(client,50,create,++sequence);Check.Bytes([1],(await ReadExpected(client,1,50,sequence)).Body);
            await ArcadeBarrier(client,++sequence);Check.True(ReferenceEquals(created,owner.Snapshot.Get<LocalArcadeState>()));
            byte total=(byte)(5+difficulty);uint opponent=(uint)(1201+4*difficulty);
            for(byte round=1;round<=total;round++)
            {
                byte[] start=ArcadeReportVector(0,opponent,total,round);
                await Send(client,1279,start,++sequence);await ArcadeBarrier(client,++sequence);
                var started=owner.Snapshot.Get<LocalArcadeState>()!;
                Check.Equal(ArcadeReport(0,opponent,total,round),started.Start!);
                Check.Equal(round-1,started.CompletedRounds);
                await Send(client,1279,start,++sequence);await ArcadeBarrier(client,++sequence);
                Check.True(ReferenceEquals(started,owner.Snapshot.Get<LocalArcadeState>()));
                byte[] finish=ArcadeReportVector(1,opponent,total,round);
                await Send(client,1279,finish,++sequence);await ArcadeBarrier(client,++sequence);
                var finished=owner.Snapshot.Get<LocalArcadeState>()!;
                Check.Equal((int)round,finished.CompletedRounds);Check.True(finished.Start is null);
                Check.Equal(round==total,finished.Finished);
                Check.Equal(ArcadeReport(1,opponent,total,round),finished.LastCompletion!);
                await Send(client,1279,finish,++sequence);await ArcadeBarrier(client,++sequence);
                Check.True(ReferenceEquals(finished,owner.Snapshot.Get<LocalArcadeState>()));
            }
            await Send(client,52,[0,254],++sequence);
            byte[] leave=[0,0,10,1,0,255,255,255];
            byte[] removed=[0,0,0,0,0x74,0xC3,10,0,0,0,0];
            BinaryPrimitives.WriteUInt16LittleEndian(leave,room);BinaryPrimitives.WriteUInt16LittleEndian(removed,room);
            byte[] wait=removed.ToArray();wait[2]=1;
            Check.Bytes(wait,(await ReadExpected(client,0,42,sequence)).Body);
            Check.Bytes(leave,(await ReadExpected(client,0,43,sequence)).Body);
            Check.Bytes(removed,(await ReadExpected(client,0,42,sequence)).Body);
            await ReadArcadeLobby(client,sequence,id);
            await ArcadeBarrier(client,++sequence);Check.True(owner.Snapshot.Get<LocalArcadeState>()!.Closed);
            // A repeated leave must not reinitialize an already deleted room.
            var closed=owner.Snapshot.Get<LocalArcadeState>();
            await Send(client,52,[0,254],++sequence);
            Check.Bytes(leave,(await ReadExpected(client,0,43,sequence)).Body);
            Check.Bytes(removed,(await ReadExpected(client,0,42,sequence)).Body);
            await ReadArcadeLobby(client,sequence,id);
            await ArcadeBarrier(client,++sequence);Check.True(ReferenceEquals(closed,owner.Snapshot.Get<LocalArcadeState>()));
            Check.True(ReferenceEquals(account,owner.Snapshot.Get<LocalAccountSnapshot>()));
            Check.Equal(rows,DatabaseRows(f.Database));Check.Equal(writes,observed.PreparedWrites);sequence++;
        }
        Check.Equal(0,f.Sink.Traces.Count(t=>t.Class==1 && (t.Opcode is 1279 or 52) && t.Outcome=="Sent"));
    }

    private static async Task ArcadeBattleRejected()
    {
        LeaseReadGateStore? observed=null;
        await using var f=await Fixture.Create(duelChannels:true,towns:new SyntheticDuelRoutes(),
            storeFactory:s=>observed=new(s),arcadeCatalog:new SyntheticArcadeCatalog());
        ushort id=await SeedArcadeCharacter(f,"ARCADEREJECT");
        using(var ordinary=await Open(f))
        {
            await EnterTown(ordinary,2,id);
            var ordinaryOwner=f.GameSessions.Last();var ordinaryAccount=ordinaryOwner.Snapshot.Get<LocalAccountSnapshot>();
            string ordinaryRows=DatabaseRows(f.Database);int ordinaryWrites=observed!.PreparedWrites;
            await Send(ordinary,50,ArcadeCreateVector(0),30);
            Check.Bytes([0,0,0],(await ReadExpected(ordinary,1,50,30)).Body);
            await ArcadeBarrier(ordinary,31);Check.True(ordinaryOwner.Snapshot.Get<LocalArcadeState>() is {Closed:true});
            Check.True(ReferenceEquals(ordinaryAccount,ordinaryOwner.Snapshot.Get<LocalAccountSnapshot>()));
            Check.Equal(ordinaryRows,DatabaseRows(f.Database));Check.Equal(ordinaryWrites,observed.PreparedWrites);
            await Send(ordinary,3,[1],32);await ReadExpected(ordinary,1,3,32);
        }
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using var client=await OpenArcadeCharacter(f,id);
        var owner=f.GameSessions.Last();var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;
        string rows=DatabaseRows(f.Database);int writes=observed!.PreparedWrites;
        byte[] practice=ArcadeCreateVector(0);practice[^2]=1;practice[^1]=0;
        await Send(client,50,practice,40);Check.Bytes([0,0,0],(await ReadExpected(client,1,50,40)).Body);
        byte[] invalidDifficulty=ArcadeCreateVector(0);invalidDifficulty[^1]=4;
        await Send(client,50,invalidDifficulty,41);Check.Bytes([0,0,0],(await ReadExpected(client,1,50,41)).Body);
        await Send(client,50,ArcadeCreateVector(0),42);await ReadExpected(client,1,50,42);await ReadExpected(client,0,41,42);
        async Task Reject(SessionCommand command)
        {
            var before=owner.Snapshot.Get<LocalArcadeState>();
            var result=await owner.SubmitAsync(command);
            Check.Equal(LocalArcadeStatus.Rejected,((LocalArcadeOutcome)result.Outcome!).Result);
            Check.True(ReferenceEquals(before,owner.Snapshot.Get<LocalArcadeState>()));
        }
        foreach(var report in new[]{ArcadeReport(2,1201,5,1),ArcadeReport(0,1201,5,0),
            ArcadeReport(0,1201,4,1),ArcadeReport(0,1201,5,6),ArcadeReport(0,999999,5,1),
            ArcadeReport(1,1201,5,1),ArcadeReport(0,1201,5,2)})await Reject(report);
        await Reject(new LocalArcadeCreateCommand(1,true,ArcadeCreateVector(1).ToImmutableArray()));
        await Reject(new LocalArcadeLeaveCommand(1,254));await Reject(new LocalArcadeLeaveCommand(0,0));
        var admitted=owner.Snapshot.Get<LocalArcadeState>();
        await Send(client,52,[1,254],45);await ArcadeBarrier(client,46);
        await Send(client,1279,ArcadeReportVector(0,999999,5,1),47);await ArcadeBarrier(client,48);
        Check.True(ReferenceEquals(admitted,owner.Snapshot.Get<LocalArcadeState>()));
        var start=await owner.SubmitAsync(ArcadeReport(0,1201,5,1));
        Check.Equal(LocalArcadeStatus.RoundStarted,((LocalArcadeOutcome)start.Outcome!).Result);
        await Reject(ArcadeReport(1,1202,5,1));await Reject(ArcadeReport(0,1202,5,1));
        await Reject(ArcadeReport(1,1201,5,2));
        var lost=await owner.SubmitAsync(ArcadeReport(1,1201,5,1,won:false));
        Check.Equal(LocalArcadeStatus.RoundFinished,((LocalArcadeOutcome)lost.Outcome!).Result);
        Check.Equal(0,owner.Snapshot.Get<LocalArcadeState>()!.CompletedRounds);
        Check.True(owner.Snapshot.Get<LocalArcadeState>()!.Finished);
        // An unstarted completion cannot turn a loss into a win. Starting again
        // allocates a fresh room and leaves the finished report immutable.
        await Reject(ArcadeReport(1,1201,5,1));
        await Send(client,50,ArcadeCreateVector(0),44);Check.Bytes([1],(await ReadExpected(client,1,50,44)).Body);
        Check.Bytes(ArcadeRoomVector(2,id),(await ReadExpected(client,0,41,44)).Body);
        Check.Bytes([1,0,0,0,0x74,0xC3,10,0,0,0,0],(await ReadExpected(client,0,42,44)).Body);
        await ArcadeBarrier(client,43);
        Check.True(ReferenceEquals(account,owner.Snapshot.Get<LocalAccountSnapshot>()));
        Check.Equal(rows,DatabaseRows(f.Database));Check.Equal(writes,observed.PreparedWrites);
        await Send(client,7,[],60);await ReadExpected(client,1,7,60);
        await ReadExpected(client,0,2,60);
        Check.True(ReferenceEquals(LocalArcadeState.Empty,owner.Snapshot.Get<LocalArcadeState>()));
        await Send(client,4,[0,0],61);await ReadExpected(client,1,4,61);await ReadExpected(client,0,1378,61);
        await Send(client,120,[],62);await ReadDuelInitialization(client,62,id,0);
        Check.True(ReferenceEquals(LocalArcadeState.Empty,owner.Snapshot.Get<LocalArcadeState>()));
        await NavigateArcade(client,0,63);
        await Send(client,50,ArcadeCreateVector(0),64);await ReadExpected(client,1,50,64);
        Check.Bytes(ArcadeRoomVector(1,id),(await ReadExpected(client,0,41,64)).Body);
        byte[] badPhase=ArcadeReportVector(2,1201,5,1);
        Check.Throws<ProtocolException>(()=>LocalArcadePackets.ReadRound(badPhase));
        byte[] badWin=ArcadeReportVector(1,1201,5,1);badWin[12]=2;
        Check.Throws<ProtocolException>(()=>LocalArcadePackets.ReadRound(badWin));
        Check.Throws<ProtocolException>(()=>LocalArcadePackets.ReadRound(badWin[..^1]));

        await using var disabled=await Fixture.Create(duelChannels:true,towns:new SyntheticDuelRoutes(),
            arcadeCatalog:new SyntheticArcadeCatalog(),delegatedCombat:false);
        ushort disabledId=await SeedArcadeCharacter(disabled,"ARCADEOFF");
        using var disabledClient=await OpenArcadeCharacter(disabled,disabledId);
        var disabledOwner=disabled.GameSessions.Last();var disabledAccount=disabledOwner.Snapshot.Get<LocalAccountSnapshot>();
        string disabledRows=DatabaseRows(disabled.Database);
        await Send(disabledClient,50,ArcadeCreateVector(0),50);
        Check.Bytes([0,0,0],(await ReadExpected(disabledClient,1,50,50)).Body);
        await ArcadeBarrier(disabledClient,51);Check.True(disabledOwner.Snapshot.Get<LocalArcadeState>() is {Closed:true});
        Check.True(ReferenceEquals(disabledAccount,disabledOwner.Snapshot.Get<LocalAccountSnapshot>()));
        Check.Equal(disabledRows,DatabaseRows(disabled.Database));
    }

    private static async Task ArcadeBattleStale()
    {
        LeaseReadGateStore? gate=null;
        await using var f=await Fixture.Create(duelChannels:true,towns:new SyntheticDuelRoutes(),
            storeFactory:s=>gate=new(s),arcadeCatalog:new SyntheticArcadeCatalog());
        ushort id=await SeedArcadeCharacter(f,"ARCADESTALE");
        using var old=await OpenArcadeCharacter(f,id);
        var retired=f.GameSessions.Last();var before=retired.Snapshot.Get<LocalAccountSnapshot>()!;
        string characters=DatabaseRows(f.Database,charactersOnly:true);int writes=gate!.PreparedWrites;
        gate.Arm();Socket? replacement=null;
        try
        {
            await Send(old,50,ArcadeCreateVector(0),77);await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            replacement=await Client(f.Server.GameChannelPort(252));
            await Check.Eventually(()=>!retired.Snapshot.Active);Check.Equal(writes,gate.PreparedWrites);
        }
        finally{gate.Release.TrySetResult();}
        using var next=replacement??throw new InvalidOperationException("Missing replacement Arcade connection");
        await retired.Completion.WaitAsync(TimeSpan.FromSeconds(10));await Eof(old);
        await ReadExpected(next,1,1,0);
        Check.True(ReferenceEquals(before,retired.Snapshot.Get<LocalAccountSnapshot>()));
        Check.True(retired.Snapshot.Get<LocalArcadeState>() is {Closed:true});
        Check.Equal(characters,DatabaseRows(f.Database,charactersOnly:true));
        Check.Equal(0,f.Sink.Traces.Count(t=>(t.Opcode is 50 or 41) && t.Payload?.Sequence==77 && t.Outcome=="Sent"));
        await Check.ThrowsAsync<OperationCanceledException>(()=>retired.SubmitAsync(new LocalArcadeLeaveCommand(0,254)));
        await Send(next,4,[0,0],1);await ReadExpected(next,1,4,1);await ReadExpected(next,0,1378,1);
        await Send(next,120,[],2);
        byte nextArea=(byte)LocalDuelEntryRules.Spawn(LocalChannelKind.RankedDuel).Area;
        await ReadDuelInitialization(next,2,id,nextArea);await NavigateArcade(next,nextArea,3);
        await Send(next,50,ArcadeCreateVector(0),78);
        Check.Bytes([1],(await ReadExpected(next,1,50,78)).Body);
        Check.Bytes(ArcadeRoomVector(1,id),(await ReadExpected(next,0,41,78)).Body);
    }
}
