using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class DuelTrainingPersistenceTests
{
    private sealed record TcpSyntheticState(Fixture Fixture):IModuleOutcome
    {
        public string Status=>"SyntheticTrainingAdmission";
        public ImmutableArray<IModuleState> StateChanges=>Fixture.Training is {} training
            ?[Fixture.F.Account,Fixture.F.Assets,Fixture.F.Replay,Fixture.Channel,Fixture.Room??LocalArcadeState.Empty,Fixture.Automatic,training]
            :[Fixture.F.Account,Fixture.F.Assets,Fixture.F.Replay,Fixture.Channel,Fixture.Room??LocalArcadeState.Empty,Fixture.Automatic];
    }
    private sealed class TcpExecutor:ICommandExecutor
    {
        public Fixture Fixture=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)=>
            command is ObserveFrameCommand {Name:"SyntheticTrainingAdmission"}
                ?ValueTask.FromResult(new CommandEffect("SyntheticTrainingAdmission",new TcpSyntheticState(Fixture)))
                :Fixture.Executor(command).ExecuteAsync(command,context,token);
    }
    private static async Task TcpFlow()
    {
        var executor=new TcpExecutor();await using var owner=new GameSession(16,executor);
        var f=await Fixture.Create("tcp",owner.Id);executor.Fixture=f;
        f.Channel=new(LocalChannelKind.Town);await f.SelectPhase(LocalEntryPhase.TownReady);
        await owner.SubmitAsync(new ObserveFrameCommand("SyntheticTrainingAdmission"));
        using var entry=new LocalEntryModule(f.F.Store,[],()=>0);var sink=new MemorySink();
        var routes=new LocalQuestsModule(f.Catalog,LocalAssetsModule.ProjectGameplayAsync)
            .Routes(LocalSkillsModule.Routes(LocalArcadeModule.Routes(entry.Routes()),f.Catalog));
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0,ReceiveQueueCapacity=16,SendQueueCapacity=16,SessionQueueCapacity=16},
            new RouteRegistry(routes),sink,NullLogger.Instance,()=>owner);
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(40));await server.StartAsync(deadline.Token);
        using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var cancellation=deadline.Token.Register(socket.Dispose);await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
        ushort sequence=10;var cleared=new HashSet<ushort>{2671};string ordinary=Ordinary(f.F.Account.Selected!);

        await Accept(2672,0x40201);
        // Acceptance in the ordinary handbook persists; only the later training
        // operations require entering the ranked Sizki scene.
        f.Channel=new(LocalChannelKind.RankedDuel,true,LocalDuelEntryRules.Spawn(LocalChannelKind.RankedDuel));
        await f.SelectPhase();await owner.SubmitAsync(new ObserveFrameCommand("SyntheticTrainingAdmission"));
        await LobbyAutoSkills();ordinary=Ordinary(f.F.Account.Selected!);
        f.Channel=new(LocalChannelKind.RankedDuel,true,LocalDuelEntryRules.ArcadeEntrance);
        await owner.SubmitAsync(new ObserveFrameCommand("SyntheticTrainingAdmission"));
        string autoFact=f.F.Facts();await Confirm(2672,0,0x40200);Check.Equal(autoFact,f.F.Facts());
        await Practice(2672,12,false);await Battle(2672);await Claim(2672,2673,9,0);
        await Accept(2673,1);
        await Battle(2673);
        await Claim(2673,2674,9,0);
        await Accept(2674,0x40201);await AutoSkills(2674);
        await Practice(2674,13,true);
        // The final room completion is a synthetic shortcut: the real four-win
        // gate and its rollback matrix are covered by ChainAndManual.
        await SyntheticFinalBattle();
        await LocalEntryTests.Send(socket,1261,[],++sequence);
        await Assets(1);await Projection(2674,0,[2674]);Sync();Check.Equal(1u,f.Manuals);
        await Confirm(2674,2,0);await Claim(2674,0,11,0);
        string paid=f.F.Facts();await Claim(2674,0,11,0);Check.Equal(paid,f.F.Facts());
        var final=f.F.Account.Selected!;
        Check.Equal(75UL,final.Gameplay.Progression.Experience);Check.Equal((ushort)11,final.Gameplay.Progression.Tp);
        Check.Equal(0u,f.Manuals);Check.Equal(4,f.F.Assets.Receipts.Count);
        Check.Equal(ordinary,Ordinary(final with {Gameplay=final.Gameplay with {Progression=final.Gameplay.Progression with {Tp=9},DuelSkills=final.Gameplay.DuelSkills! with {Tp=4}}}));
        Check.Equal(0,sink.Traces.Count(t=>t.Outcome=="Sent"&&(t.Opcode==45||t.Class==1&&t.Opcode is 52 or 1261 or 1279)));
        await server.StopAsync();

        void Sync()
        {f.F.Sync(owner);f.Training=owner.Snapshot.Get<LocalDuelTrainingSkills>();f.Room=owner.Snapshot.Get<LocalArcadeState>();f.Automatic=owner.Snapshot.Get<LocalDuelAutoAllocation>()??LocalDuelAutoAllocation.Empty;}
        async Task Accept(ushort id,uint remaining)
        {
            byte[] body=[31,0,0,0];BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2),id);
            await LocalEntryTests.Send(socket,31,body,++sequence);
            Check.Bytes(TcpQuestAck(id,remaining,true),(await LocalEntryTests.ReadExpected(socket,1,31,sequence)).Body);
            await Projection(id,remaining,[id]);Sync();
        }
        async Task AutoSkills(ushort id)
        {
            string before=f.F.Facts();await LocalEntryTests.Send(socket,483,[0,3],++sequence);
            AssertTcpSkills((await LocalEntryTests.ReadExpected(socket,0,19,sequence)).Body,10770,0,[new(10,1,0),new(11,1,1)]);
            Check.Bytes([1,0,1],(await LocalEntryTests.ReadExpected(socket,1,483,sequence)).Body);Sync();Check.Equal(before,f.F.Facts());
            // Tree0, count1, U16 skill12, refundfalse, delta2, native tail mode3.
            await LocalEntryTests.Send(socket,29,Convert.FromHexString("00010C00000203"),++sequence);
            Check.Bytes(Convert.FromHexString("0100FE29000001020C00020003"),(await LocalEntryTests.ReadExpected(socket,1,29,sequence)).Body);
            AssertTcpSkills((await LocalEntryTests.ReadExpected(socket,0,19,sequence)).Body,10750,0,[new(10,1,0),new(11,1,1),new(12,2,2)]);
            await Projection(id,0x40200,[id]);
            // Nonzero remaining keeps combo/battle unfinished while ACK33
            // reevaluates the native Start button after auto-allocation.
            Check.Bytes(TcpQuestAck(id,0x40200,false),(await LocalEntryTests.ReadExpected(socket,1,33,sequence)).Body);
            Sync();Check.Equal(0u,f.Active(id).Remaining[0]);Check.Equal(ordinary,Ordinary(f.F.Account.Selected!));
        }
        async Task LobbyAutoSkills()
        {
            // Actual reported path: C483/0001 then C29/mode1, not the training-only mode3.
            await LocalEntryTests.Send(socket,483,[0,1],++sequence);
            AssertTcpSkills((await LocalEntryTests.ReadExpected(socket,0,19,sequence)).Body,98,4,[new(10,1,6),new(11,1,101)]);
            Check.Bytes([1,0,1],(await LocalEntryTests.ReadExpected(socket,1,483,sequence)).Body);Sync();
            Check.Equal(1u,f.Active(2672).Remaining[0]);
            await LocalEntryTests.Send(socket,29,Convert.FromHexString("00010C00000201"),++sequence);
            Check.Bytes(Convert.FromHexString("01004E00040001000C00020001"),(await LocalEntryTests.ReadExpected(socket,1,29,sequence)).Body);
            AssertTcpSkills((await LocalEntryTests.ReadExpected(socket,0,19,sequence)).Body,78,4,[new(10,1,6),new(11,1,101),new(12,2,0)]);
            await Projection(2672,0x40200,[2672]);
            Check.Bytes(Convert.FromHexString("01700A00020400"),(await LocalEntryTests.ReadExpected(socket,1,33,sequence)).Body);
            Sync();Check.Equal(0u,f.Active(2672).Remaining[0]);
        }
        async Task Confirm(ushort id,int stage,uint remaining)
        {
            await LocalEntryTests.Send(socket,33,TcpTrigger(id,stage),++sequence);
            Check.Bytes(TcpQuestAck(id,remaining,false),(await LocalEntryTests.ReadExpected(socket,1,33,sequence)).Body);Sync();
        }
        async Task Practice(ushort id,byte ordinal,bool leave)
        {
            Sync();var previous=f.Room;string before=f.F.Facts();
            await LocalEntryTests.Send(socket,50,[0,2,0,0,0,65,73,0,0,0,1,0],++sequence);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,50,sequence)).Body);
            var roomPacket=await LocalEntryTests.ReadExpected(socket,0,41,sequence);Sync();var practice=f.Room!;
            // Native037186D6 selects the combination UI only for mode6.
            // WAIT remains state1; kind1 is not the room mode.
            Check.Bytes(TcpRoom(practice.RoomId,f.F.Account.Selected!.Id,6),roomPacket.Body);
            if(previous is {Closed:false})Check.Bytes(TcpRoomRemoval(previous.RoomId,previous.Mode),(await LocalEntryTests.ReadExpected(socket,0,42,sequence)).Body);
            Check.Equal((byte)6,practice.Mode);Check.Equal(ordinal,practice.PracticeIndex);Check.Equal(id,practice.TrainingQuestId);
            Check.Equal((byte)1,practice.TrainingStage);Check.True(practice.TrainingQualified);Check.Equal(before,f.F.Facts());
            if(leave)
            {
                await LocalEntryTests.Send(socket,52,[0,254],++sequence);
                byte[] left=[0,0,6,1,0,255,255,255];BinaryPrimitives.WriteUInt16LittleEndian(left,practice.RoomId);
                byte[] wait=TcpRoomRemoval(practice.RoomId,6);wait[2]=1;
                Check.Bytes(wait,(await LocalEntryTests.ReadExpected(socket,0,42,sequence)).Body);
                Check.Bytes(left,(await LocalEntryTests.ReadExpected(socket,0,43,sequence)).Body);
                Check.Bytes(TcpRoomRemoval(practice.RoomId,6),(await LocalEntryTests.ReadExpected(socket,0,42,sequence)).Body);Sync();
                await LocalEntryTests.ReadArcadeLobby(socket,sequence,f.F.Account.Selected!.Id);
                Check.True(f.Room!.Closed&&f.Room.TrainingQualified);Check.Equal(before,f.F.Facts());
            }
            await LocalEntryTests.Send(socket,33,TcpTrigger(id,1),++sequence);
            Check.Bytes(TcpQuestAck(id,0x40000,false),(await LocalEntryTests.ReadExpected(socket,1,33,sequence)).Body);
            await Projection(id,0x40000,[id]);Sync();Check.Equal(0u,f.Active(id).Remaining[1]);
        }
        async Task Battle(ushort id)
        {
            Sync();var previous=f.Room;
            await LocalEntryTests.Send(socket,50,[0,2,0,0,0,65,73,0,0,0,3,1],++sequence);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,50,sequence)).Body);
            var room=await LocalEntryTests.ReadExpected(socket,0,41,sequence);Sync();
            Check.Bytes(TcpRoom(f.Room!.RoomId,f.F.Account.Selected!.Id,10),room.Body);
            if(previous is {Closed:false})Check.Bytes(TcpRoomRemoval(previous.RoomId,previous.Mode),(await LocalEntryTests.ReadExpected(socket,0,42,sequence)).Body);
            Check.True(!f.Room.TrainingQualified);
            for(byte round=1;round<=2;round++)
            {
                uint opponent=round==1?1201u:1202u;
                await LocalEntryTests.Send(socket,1279,TcpRound(0,opponent,2,round),++sequence);
                await LocalEntryTests.Send(socket,1279,TcpRound(1,opponent,2,round),++sequence);
            }
            await LocalEntryTests.Send(socket,33,TcpTrigger(id,id==2673?0:2),++sequence);
            Check.Bytes(TcpQuestAck(id,0,false),(await LocalEntryTests.ReadExpected(socket,1,33,sequence)).Body);
            await Projection(id,0,[id]);Sync();Check.True(f.Room!.TrainingQualified);
        }
        async Task SyntheticFinalBattle()
        {
            Sync();var character=f.F.Account.Selected!;
            f.Room=new(f.F.Account.OwnerGuid,f.F.Account.Epoch,character.Id,99,50036,
                new(1,4,99,ImmutableHashSet.Create(1201u,1202u),Hash),[],4,Closed:true)
            {TrainingQuestId=2674,TrainingObjectiveHash=Hash,TrainingAcceptanceKey=LocalQuestDuelTraining.AcceptanceKey(f.Active(2674)),TrainingStage=2,TrainingQualified=true};
            await owner.SubmitAsync(new ObserveFrameCommand("SyntheticTrainingAdmission"));
        }
        async Task Claim(ushort id,ushort next,ushort tp,uint manuals)
        {
            byte[] body=[34,0,0,0,255,255,1,0,255,255];BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2),id);
            await LocalEntryTests.Send(socket,34,body,++sequence);
            byte[] expected=id==2674?Convert.FromHexString("01720A0019000000001D"):new byte[11];
            if(id!=2674){expected[0]=1;BinaryPrimitives.WriteUInt16LittleEndian(expected.AsSpan(1),id);BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(4),25);}
            Check.Bytes(expected,(await LocalEntryTests.ReadExpected(socket,1,34,sequence)).Body);
            cleared.Add(id);await Projection(0,0,next==0?[]:[next]);
            AssertTcpSkills((await LocalEntryTests.ReadExpected(socket,0,19,sequence)).Body,78,checked((ushort)(tp-5)),[new(10,1,6),new(11,1,101),new(12,2,0)]);
            await LocalEntryTests.ReadExpected(socket,0,2,sequence);await Assets(manuals);Sync();
        }
        async Task Projection(ushort id,uint remaining,uint[] available)
        {
            byte[] active=id==0?new byte[4]:new byte[10];
            if(id!=0){BinaryPrimitives.WriteUInt32LittleEndian(active,1);BinaryPrimitives.WriteUInt16LittleEndian(active.AsSpan(4),id);BinaryPrimitives.WriteUInt32LittleEndian(active.AsSpan(6),remaining);}
            Check.Bytes(active,(await LocalEntryTests.ReadExpected(socket,0,561,sequence)).Body);
            Check.True(TcpAvailable((await LocalEntryTests.ReadExpected(socket,0,21,sequence)).Body).SetEquals(available));
            var flags=await LocalEntryTests.ReadExpected(socket,0,356,0);Check.True(flags.Compressed);
            byte[] expected=new byte[30004];BinaryPrimitives.WriteUInt32LittleEndian(expected,30000);foreach(ushort q in cleared)expected[4+q]=1;
            Check.Bytes(expected,Compression.Expand(flags.Body));
        }
        async Task Assets(uint manuals)
        {
            var bag=(await LocalEntryTests.ReadExpected(socket,0,13,sequence)).Body;Check.Equal((byte)0,bag[0]);
            int count=BinaryPrimitives.ReadUInt16LittleEndian(bag.AsSpan(3));Check.Equal(5+153*count,bag.Length);uint actual=0;
            for(int at=5;at<bag.Length;at+=153)if(BinaryPrimitives.ReadUInt32LittleEndian(bag.AsSpan(at+2))==LocalQuestDuelTraining.Manual)
                actual+=BinaryPrimitives.ReadUInt32LittleEndian(bag.AsSpan(at+6));
            Check.Equal(manuals,actual);
            foreach(ushort opcode in new ushort[]{14,53,413})await LocalEntryTests.ReadExpected(socket,0,opcode,sequence);
            if(f.F.Assets.PersonalCargoCapacity>0)await LocalEntryTests.ReadExpected(socket,0,13,sequence);
            if(f.F.Assets.AccountCargoCapacity>0)await LocalEntryTests.ReadExpected(socket,0,13,sequence);
            await LocalEntryTests.ReadExpected(socket,0,13,sequence);
            await LocalEntryTests.ReadExpected(socket,0,13,sequence);
        }
    }
    private static byte[] TcpTrigger(ushort id,int stage)
    {byte[] body=[33,0,0,0,(byte)(0x10<<stage),0,0];BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2),id);return body;}
    private static byte[] TcpQuestAck(ushort id,uint remaining,bool accept)
    {var body=new byte[accept?8:7];body[0]=1;BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1),id);BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(3),remaining);return body;}
    private static byte[] TcpRound(byte phase,uint opponent,byte total,byte round)
    {
        var body=new byte[19];body[0]=phase;BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(1),opponent);body[5]=total;body[6]=round;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(7),phase==0?0u:500u);body[12]=phase;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(13),123);BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(15),456);return body;
    }
    private static byte[] TcpRoomRemoval(ushort room,byte mode)
    {
        var body=new byte[11];BinaryPrimitives.WriteUInt16LittleEndian(body,room);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),50036);body[6]=mode;return body;
    }
    private static byte[] TcpRoom(ushort room,ushort character,byte mode)
    {
        var body=new byte[43];BinaryPrimitives.WriteUInt16LittleEndian(body,1);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2),room);body[9]=1;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(11),50036);body[13]=mode;body[14]=1;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(15),character);Array.Fill(body,(byte)255,17,21);return body;
    }
    private static HashSet<uint> TcpAvailable(byte[] body)
    {
        Check.Equal((uint)(body.Length-4),BinaryPrimitives.ReadUInt32LittleEndian(body));int at=4;var ids=new HashSet<uint>();
        while(at<body.Length){uint field=TcpVar(body,ref at);Check.Equal(0u,field&7);uint value=TcpVar(body,ref at);if(field>>3==4)ids.Add(value);}return ids;
    }
    private static void AssertTcpSkills(byte[] body,ushort sp,ushort tp,LocalLearnedSkill[] expected)
    {
        Check.Equal((uint)(body.Length-4),BinaryPrimitives.ReadUInt32LittleEndian(body));int at=4,styles=0;
        Check.Equal(8u,TcpVar(body,ref at));Check.Equal(19u,TcpVar(body,ref at));
        while(at<body.Length)
        {
            Check.Equal(18u,TcpVar(body,ref at));int length=checked((int)TcpVar(body,ref at)),end=checked(at+length);
            Check.True(end<=body.Length);uint actualSp=uint.MaxValue,actualTp=uint.MaxValue;var rows=new List<LocalLearnedSkill>();
            while(at<end)
            {
                uint field=TcpVar(body,ref at);
                if(field==8)actualSp=TcpVar(body,ref at);
                else if(field==16)actualTp=TcpVar(body,ref at);
                else
                {
                    Check.Equal(26u,field);int rowLength=checked((int)TcpVar(body,ref at)),rowEnd=checked(at+rowLength);Check.True(rowEnd<=end);
                    Check.Equal(8u,TcpVar(body,ref at));ushort slot=checked((ushort)TcpVar(body,ref at));
                    Check.Equal(16u,TcpVar(body,ref at));ushort id=checked((ushort)TcpVar(body,ref at));
                    Check.Equal(24u,TcpVar(body,ref at));byte level=checked((byte)TcpVar(body,ref at));
                    Check.Equal(rowEnd,at);rows.Add(new(id,level,slot));
                }
            }
            Check.Equal(end,at);Check.Equal((uint)sp,actualSp);Check.Equal((uint)tp,actualTp);
            Check.True(rows.SequenceEqual(expected.OrderBy(row=>row.Id)));styles++;
        }
        Check.Equal(2,styles);
    }
    private static uint TcpVar(byte[] bytes,ref int at)
    {
        uint value=0;for(int shift=0;shift<=28&&at<bytes.Length;shift+=7){byte b=bytes[at++];value|=(uint)(b&127)<<shift;if(b<128)return value;}
        throw new InvalidDataException("Truncated bounded protobuf");
    }
}
