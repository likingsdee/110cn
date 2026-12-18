using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Diagnostics;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class ExpertJobTutorialQuestTests
{
    private sealed record BootState(QuestCinematicTests.Fixture Fixture):IModuleOutcome
    {
        public string Status=>"SyntheticTutorialBoot";
        public ImmutableArray<IModuleState> StateChanges=>[Fixture.Account,Fixture.Assets,Fixture.Replay];
    }
    private sealed class Boot:ICommandExecutor
    {
        internal QuestCinematicTests.Fixture Fixture=null!;
        internal ICommandExecutor Inner=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"SyntheticTutorialBoot"}
                ?ValueTask.FromResult(new CommandEffect("SyntheticTutorialBoot",new BootState(Fixture))):Inner.ExecuteAsync(command,context,token);
    }
    private static async Task SevenTcp()
    {
        using var r=new Resources();
        foreach(byte job in new byte[]{1,2,3,4})
        {
            var boot=new Boot();await using var owner=new GameSession(8,boot);
            await using var f=await QuestCinematicTests.Fixture.CreateMySql(owner.Id,catalog:r.Quests);
            await f.Save(f.Account.Selected! with {Level=100});await Grant(f,r,3037,100);await Enroll(f,r,job);
            foreach(var input in Rows.Where(row=>row.Job==job&&row.Seeking))await Grant(f,r,(uint)input.Data[0],(uint)input.Data[1]);
            boot.Fixture=f;boot.Inner=Executor(f,r);await owner.SubmitAsync(new ObserveFrameCommand("SyntheticTutorialBoot"));
            using var entry=new LocalEntryModule(f.EntryStore,[],()=>0);
            var quests=new LocalQuestsModule(r.Quests,LocalAssetsModule.ProjectGameplayAsync);
            await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0,ReceiveQueueCapacity=8,SendQueueCapacity=8,SessionQueueCapacity=8},
                new RouteRegistry(quests.Routes(entry.Routes())),new MemorySink(),NullLogger.Instance,()=>owner);
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(45));await server.StartAsync(deadline.Token);
            using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
            using var cancellation=deadline.Token.Register(socket.Dispose);await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
            ushort sequence=10;
            var rows=Rows.Where(row=>row.Job==job).ToArray();
            for(int at=0;at<rows.Length;at++)
            {
                var row=rows[at];uint remaining=row.Seeking?0u:1u;
                await LocalEntryTests.Send(socket,31,new PacketWriter().U16(31).U16(row.Id).Bytes(),sequence);
                Check.Bytes(LocalQuestsPackets.Accepted(row.Id,remaining,[]),(await LocalEntryTests.ReadExpected(socket,1,31,sequence)).Body);
                await Projection(row.Id,remaining,[]);sequence++;
                if(!row.Seeking)
                {
                    await LocalEntryTests.Send(socket,33,new PacketWriter().U16(33).U16(row.Id).U8(0).U8(0).Bytes(),sequence);
                    Check.Bytes(LocalQuestsPackets.Triggered(row.Id,0),(await LocalEntryTests.ReadExpected(socket,1,33,sequence)).Body);
                    await Projection(row.Id,0,[]);sequence++;
                }
                await LocalEntryTests.Send(socket,34,new PacketWriter().U16(34).U16(row.Id).U16(ushort.MaxValue).U16(1).U16(ushort.MaxValue).Bytes(),sequence);
                Check.Bytes(LocalQuestsPackets.Completed(row.Id,0),(await LocalEntryTests.ReadExpected(socket,1,34,sequence)).Body);
                await Projection(0,0,at+1<rows.Length?[rows[at+1].Id]:[]);
                bool tail=false;
                for(int packet=0;packet<32;packet++)
                {
                    var notice=await LocalEntryTests.Read(socket);Check.Equal((byte)0,notice.Class);
                    if(notice.Opcode==13&&notice.Body.AsSpan().SequenceEqual(new byte[]{48,0,0})){tail=true;break;}
                }
                Check.True(tail,"Complete gameplay projection did not reach its final container");
                f.Sync(owner);Check.Equal((byte)1,f.Account.Selected!.Gameplay.Quests.Cleared[row.Id]);sequence++;
            }
            await server.StopAsync();
            async Task Projection(ushort active,uint remaining,ushort[] available)
            {
                var body=(await LocalEntryTests.ReadExpected(socket,0,561,sequence)).Body;
                var expected=new byte[active==0?4:10];
                if(active!=0){BinaryPrimitives.WriteUInt32LittleEndian(expected,1);BinaryPrimitives.WriteUInt16LittleEndian(expected.AsSpan(4),active);BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(6),remaining);}
                Check.Bytes(expected,body);
                // Native N21 retains accepted quests until they are handed in.
                ushort[] manual=available.Concat(active==0?[]:new[]{active}).Distinct().Order().ToArray();
                Check.Bytes(LocalQuestsPackets.Available(100,manual),(await LocalEntryTests.ReadExpected(socket,0,21,sequence)).Body);
                var cleared=await LocalEntryTests.Read(socket);Check.Equal((byte)0,cleared.Class);Check.Equal((ushort)356,cleared.Opcode);Check.True(cleared.Compressed);
                var flags=Compression.Expand(cleared.Body);Check.Equal(30004,flags.Length);Check.Equal(30000U,BinaryPrimitives.ReadUInt32LittleEndian(flags));
                var current=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
                foreach(var row in Rows)Check.Equal(current.Gameplay.Quests.Cleared.GetValueOrDefault(row.Id),flags[4+row.Id]);
            }
        }
    }
}
