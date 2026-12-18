using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalGuildMembershipTcpTests
{
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Guild two native TCP owners invite decline accept leave appoint delegate kick and dissolve with durable identities",Lifecycle);
        yield return("Guild expelling an unselected character does not overwrite its online alternate other guild view",OtherGuildAlt);
    }
    private static async Task OtherGuildAlt()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(60));var token=deadline.Token;
        await using var database=await MySqlTestDatabase.CreateAsync(token);await using var lease=await MySqlLocalEntryTests.Activate(database);
        var store=LocalGuildMembershipMySqlTests.Store(lease);await using var first=new GameSession(16,new Executor(store));await using var second=new GameSession(16,new Executor(store));
        var a=await LocalGuildMembershipMySqlTests.Create(store,first.Id,"cloud:77","GuildKickFirst",token);
        var b=await LocalGuildMembershipMySqlTests.Create(store,second.Id,"cloud:78","GuildKickSecond",token);
        LocalGuildSnapshot guild;
        using(var create=await store.PrepareGuildCreateAsync(a.Account,a.Assets!,"FirstGuild",LocalGuildMembershipMySqlTests.Definition,token))
        {create.Commit();a=new(create.ProposedAccount,create.ProposedAssets);guild=create.Guild;}
        ushort original=b.Account.Selected!.Id;
        using(var join=await store.PrepareGuildLifecycleAsync(new(guild,a.Account.Selected!.Id,original,LocalGuildLifecycleOperation.Join,0,[a,b]),token))
        {join.Commit();a=join.ProposedParticipants.Single(p=>p.Account.Account==a.Account.Account);b=join.ProposedParticipants.Single(p=>p.Account.Account==b.Account.Account);}
        var stats=b.Account.Selected!.Stats;
        using(var roster=await store.PrepareSaveAsync(b.Account,b.Account with{Phase=LocalEntryPhase.CharacterList,Selected=null},false,token))
        {roster.Commit();b=new(roster.Proposed,null);}
        using(var create=await store.PrepareCreateAsync(b.Account,"GuildOtherAlt",new(0,stats,new string('A',64)),1,token))
        {create.Commit();b=new(create.Proposed,null);}
        using(var select=await store.PrepareSaveAsync(b.Account,b.Account with{Phase=LocalEntryPhase.TownReady,Selected=b.Account.Characters.Last()},false,token))
        {select.Commit();b=new(select.Proposed,await store.ReadAssetsAsync(select.Proposed,token));}
        var living=b.Account.Selected! with{Gameplay=b.Account.Selected!.Gameplay with{Initialized=true,Progression=b.Account.Selected.Gameplay.Progression with{Hp=100,Mp=80}}};
        using(var seed=await store.PrepareGameplayChangeAsync(b.Account,b.Assets!,living,LocalAssetsRules.PlanChange(b.Account,b.Assets!,[],[],new(Gold:1000000)),token))
        {seed.Commit();b=new(seed.ProposedAccount,seed.ProposedAssets);}
        using(var create=await store.PrepareGuildCreateAsync(b.Account,b.Assets!,"OtherGuild",LocalGuildMembershipMySqlTests.Definition,token))
        {create.Commit();b=new(create.ProposedAccount,create.ProposedAssets);}
        var selectedAssets=b.Assets!;uint otherGuild=b.Account.Selected!.Gameplay.Guild!.Id;
        await first.SubmitAsync(new Seed(a),token);await second.SubmitAsync(new Seed(b),token);
        var left=new List<WirePacket>();var right=new List<WirePacket>();RouteContext[] peers=[];
        RouteContext Context(GameSession session,List<WirePacket> frames)=>new(session,(bytes,_)=>
            {frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask){OnlinePeers=()=>peers};
        var sender=Context(first,left);peers=[Context(first,left),Context(second,right)];
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,153,30,Target("GuildKickSecond")),TransportKind.Game,PacketDirection.ClientToServer);
        var outcome=await new LocalGuildLifecycleModule(store,store).Routes().Single(p=>p.Key.Opcode==153).Value.HandleAsync(packet,sender,token);
        Check.Equal("LocalGuildMembershipCommitted",outcome.Outcome);Check.Equal(0,right.Count);
        Check.Equal(otherGuild,Account(second).Selected!.Gameplay.Guild!.Id);Check.True(Account(second).Characters.Single(c=>c.Id==original).Gameplay.Guild is null);
        Check.True(LocalItemRules.SameAssets(selectedAssets,second.Snapshot.Get<LocalAssetsSnapshot>()!));
        Check.Equal(1,(await store.ReadGuildAsync(Account(second),token))!.Members.Length);
        Check.True(left.Any(p=>p.Class==1&&p.Opcode==153&&p.Body[0]==1));Check.True(first.Snapshot.Active&&second.Snapshot.Active);
    }
    private sealed record Seed(LocalSocialParticipant Participant):SessionCommand;
    private sealed record Catalog(LocalGuildDefinition Definition):ILocalGuildCatalog;
    private sealed class Executor(MySqlStateStore store):ICommandExecutor
    {
        private readonly ICommandExecutor _guild=new LocalGuildServicesExecutor(store,new LocalGuildExecutor(store,store,new Catalog(LocalGuildMembershipMySqlTests.Definition),new FoundationExecutor()));
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is not Seed seed)return _guild.ExecuteAsync(command,context,token);
            return ValueTask.FromResult(new CommandEffect("GuildFixture",new LocalSocialOutcome("Seeded",
                [seed.Participant.Account,seed.Participant.Assets!,new LocalChannelState(LocalChannelKind.Town)])));
        }
    }
    private sealed class Clock:TimeProvider
    {public DateTimeOffset Current=DateTimeOffset.UtcNow;public override DateTimeOffset GetUtcNow()=>Current;}
    private sealed class ReadyTown:IFrameHandler
    {public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)=>ValueTask.FromResult(new RouteResult("SyntheticReadyTown"));}
    private static async Task Lifecycle()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(60));var token=deadline.Token;
        await using var database=await MySqlTestDatabase.CreateAsync(token);await using var lease=await MySqlLocalEntryTests.Activate(database);
        var store=LocalGuildMembershipMySqlTests.Store(lease);await using var first=new GameSession(16,new Executor(store));await using var second=new GameSession(16,new Executor(store));
        var a=await LocalGuildMembershipMySqlTests.Create(store,first.Id,"cloud:73","GuildTcpFirst",token);
        var b=await LocalGuildMembershipMySqlTests.Create(store,second.Id,"cloud:74","GuildTcpSecond",token);
        using(var create=await store.PrepareGuildCreateAsync(a.Account,a.Assets!,"TcpGuild",LocalGuildMembershipMySqlTests.Definition,token))
        {create.Commit();a=new(create.ProposedAccount,create.ProposedAssets);}
        await first.SubmitAsync(new Seed(a),token);await second.SubmitAsync(new Seed(b),token);
        var queue=new ConcurrentQueue<GameSession>([first,second]);var clock=new Clock();var sink=new MemorySink();
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0,MaximumConnections=2,ReceiveQueueCapacity=16,SendQueueCapacity=16,SessionQueueCapacity=16},
            new RouteRegistry(new LocalGuildLifecycleModule(store,store,clock).Routes(LocalGuildModule.Routes().Concat(LocalGuildServicesModule.Routes()).Append(
                new KeyValuePair<RouteKey,IFrameHandler>(new(TransportKind.Game,PacketDirection.ClientToServer,1,120),new ReadyTown())))),sink,NullLogger.Instance,
            ()=>queue.TryDequeue(out var session)?session:throw new InvalidOperationException("Fixture has only two owners"),socialTownPresence:false);
        await server.StartAsync(token);
        using var left=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var right=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var cancel=token.Register(()=>{left.Dispose();right.Dispose();});
        await left.ConnectAsync(IPAddress.Loopback,server.GamePort,token);await right.ConnectAsync(IPAddress.Loopback,server.GamePort,token);
        await Check.Eventually(()=>server.ActiveConnections==2);
        // The fixture's selected actor is already ready. Exercise the same
        // entry wrapper as production without claiming a second full login UI.
        var nextSequence=new Dictionary<Socket,ushort>{{left,1},{right,1}};
        var nativeSequences=new Dictionary<ushort,ushort>();
        await Send(left,120,[],8);await Body(left,0,70,8);Check.Bytes([1],await Body(left,0,127,8));
        await SearchAndCheck(2,new byte[5],1);
        await SearchAndCheck(0,new PacketWriter().Block("pGu"u8).Bytes(),1);
        await SearchAndCheck(1,new PacketWriter().Block("tcpFirst"u8).Bytes(),1);
        await SearchAndCheck(0,new PacketWriter().Block("%"u8).Bytes(),0);
        await SearchAndCheck(2,[1,0,0,0,0],0);
        await Send(right,737,new PacketWriter().Block("TcpGuild"u8).U32(0).Bytes(),35);
        var detail=new PacketReader(await Body(right,1,737,35));
        Check.Equal((byte)1,detail.U8());Check.Equal(1U,detail.U32());Check.Bytes("TcpGuild"u8.ToArray(),detail.Block(255).ToArray());
        Check.Equal((ushort)1,detail.U16());Check.Bytes("GuildTcpFirst"u8.ToArray(),detail.Block(255).ToArray());
        Check.Equal(0U,detail.U32());Check.Equal((byte)0,detail.U8());Check.Equal(0,detail.Block(255).Length);
        detail.U8();Check.Equal(0U,detail.U32());Check.Equal(0U,detail.U32());Check.True(detail.U32()>0);Check.Equal(300U,detail.U32());
        Check.Equal(0U,detail.U32());Check.Bytes([0,1],detail.Raw(2).ToArray());detail.End();
        await Send(right,737,new PacketWriter().Block("Missing"u8).U32(1).Bytes(),36);Check.Equal((byte)0,(await Body(right,1,737,36))[0]);
        await Send(right,1446,[],32);Check.Bytes([1,0,0],await Body(right,1,1446,32));
        await Invite(10);
        await Send(right,152,[0],11);Check.Bytes([1],await Body(right,1,152,11));Check.Bytes(LocalGuildPackets.InvitationReply(false,"GuildTcpSecond"),await Body(left,0,148,11));
        await Invite(12);
        await Send(left,151,Target("GuildTcpSecond"),13);Check.Bytes([0,0,0],await Body(left,1,151,13));
        clock.Current=clock.Current.AddSeconds(121);
        await Send(right,152,[1],14);Check.Bytes([0,0,0],await Body(right,1,152,14));
        Check.True(Account(second).Selected!.Gameplay.Guild is null);
        await Invite(15);await Accept(16);
        Check.Equal((byte)4,Account(second).Selected!.Gameplay.Guild!.Grade);Check.Equal(2,(await store.ReadGuildAsync(Account(first),token))!.Members.Length);
        await Send(left,67,[],26);Check.Equal((byte)1,(await Body(left,1,67,26))[0]);
        await Send(right,153,new byte[5],17);Check.Bytes(LocalGuildPackets.Seceded(1,"TcpGuild","GuildTcpSecond"),await Body(right,1,153,17));
        await Body(right,0,59,17);Check.Bytes([],await Body(right,0,151,17));await Body(right,0,2,17);
        await Body(left,0,59,17);await Body(left,0,70,17);Check.Bytes([1],await Body(left,0,127,17));Check.True(Account(second).Selected!.Gameplay.Guild is null);
        await Send(right,152,[1],18);Check.Bytes([0,0,0],await Body(right,1,152,18));
        byte[] apply=new PacketWriter().Block("TcpGuild"u8).Block("Join please"u8).Bytes();
        ushort applicantId=Account(second).Selected!.Id;
        byte[] approve=new PacketWriter().U32(applicantId).U8(1).Bytes(),deny=new PacketWriter().U32(applicantId).U32(1).Bytes();
        await Send(right,348,apply,40);Check.Equal((byte)1,(await Body(right,1,348,40))[0]);
        await Send(right,365,[],41);Check.Equal((byte)1,(await Body(right,0,308,41))[0]);
        await Send(right,736,[],56);Check.Bytes(LocalGuildPackets.AccountApplications([("GuildTcpSecond","TcpGuild")]),await Body(right,1,736,56));
        await Send(right,1446,[],57);var pendingIndex=new PacketReader(await Body(right,1,1446,57));
        Check.Equal((byte)1,pendingIndex.U8());Check.Equal((byte)1,pendingIndex.U8());DirectoryRow(ref pendingIndex,1,"GuildTcpFirst",false);
        Check.Equal((byte)0,pendingIndex.U8());pendingIndex.End();
        await Send(left,352,[],42);var applicants=new PacketReader(await Body(left,1,352,42));
        Check.Equal((byte)1,applicants.U8());Check.Equal(1U,applicants.U32());Check.Equal((uint)applicantId,applicants.U32());
        Check.Bytes("GuildTcpSecond"u8.ToArray(),applicants.Block(511).ToArray());applicants.Raw(4);
        Check.Bytes("Join please"u8.ToArray(),applicants.Block(511).ToArray());Check.True(applicants.U32()>0);
        Check.Bytes([0,1],applicants.Raw(2).ToArray());applicants.End();
        await Send(right,349,new PacketWriter().U32(1).Bytes(),43);
        await Send(right,365,[],44);Check.Bytes([0],await Body(right,0,308,44));
        await Send(right,348,apply,45);Check.Equal((byte)1,(await Body(right,1,348,45))[0]);
        // The old manager display refers to the cancelled submission, even with identical text.
        await Send(left,351,deny,62);var refreshed=await Body(left,1,352,62);Check.Equal(1U,BinaryPrimitives.ReadUInt32LittleEndian(refreshed.AsSpan(1)));
        await Send(left,351,deny,46);Check.Bytes([1,0,0,0,0],await Body(left,1,352,46));
        await Send(right,365,[],47);Check.Bytes([0],await Body(right,0,308,47));
        await Send(right,348,apply,48);Check.Equal((byte)1,(await Body(right,1,348,48))[0]);
        await Send(right,352,[],63);Check.Bytes([0,36,0],await Body(right,1,352,63));
        await Send(left,350,approve,64);Check.Bytes([0,0,0,..approve],await Body(left,1,350,64));await Body(left,1,352,64);
        await Send(left,350,approve,49);Check.Bytes([1,..approve],await Body(left,1,350,49));await Body(left,0,58,49);
        await Body(left,0,70,49);await Body(left,0,127,49);await Body(left,1,352,49);
        await Body(right,0,58,49);await Body(right,0,2,49);await Body(right,0,70,49);Check.Bytes([4],await Body(right,0,127,49));
        Check.Bytes([0],await Body(right,0,308,49));
        await Send(right,365,[],50);Check.Bytes([0],await Body(right,0,308,50));
        byte[] freeMode=new PacketWriter().U32(2).Block([]).U8(0).U32(0).U8(1).Bytes();
        await Send(right,732,freeMode,65);Check.Bytes([0,7,0],await Body(right,1,732,65));
        await Send(right,153,new byte[5],66);
        await Body(right,1,153,66);await Body(right,0,59,66);await Body(right,0,151,66);await Body(right,0,2,66);
        await Body(left,0,59,66);await Body(left,0,70,66);await Body(left,0,127,66);
        await Send(right,348,apply,67);Check.Equal((byte)0,(await Body(right,1,348,67))[^1]);
        await Send(left,732,freeMode,68);Check.Bytes([1],await Body(left,1,732,68));
        var recruitment=(await Body(left,0,70,68));
        Check.Equal((byte)1,recruitment[^(29+4+1)]);
        await Send(right,1446,[],69);
        var freeIndex=new PacketReader(await Body(right,1,1446,69));freeIndex.Raw(2);
        DirectoryRow(ref freeIndex,1,"GuildTcpFirst",false,1);
        Check.Equal((byte)0,freeIndex.U8());freeIndex.End();
        long beforeFree=Account(second).Selected!.Revision;
        await Send(right,348,apply,70);Check.Equal((byte)1,(await Body(right,1,348,70))[^1]);
        await Body(right,0,58,70);await Body(right,0,2,70);await Body(right,0,70,70);
        Check.Bytes([4],await Body(right,0,127,70));Check.Bytes([0],await Body(right,0,308,70));await Body(left,0,58,70);
        Check.Equal(beforeFree+1,Account(second).Selected!.Revision);
        await Send(right,348,apply,71);Check.Equal((byte)1,(await Body(right,1,348,71))[^1]);
        await Body(right,0,70,71);Check.Bytes([4],await Body(right,0,127,71));Check.Bytes([0],await Body(right,0,308,71));
        Check.Equal(beforeFree+1,Account(second).Selected!.Revision);
        await Send(left,352,[],72);Check.Bytes([1,0,0,0,0],await Body(left,1,352,72));
        await Send(right,736,[],73);Check.Bytes([1,0],await Body(right,1,736,73));
        var durableJoin=await store.ReadSocialParticipantAsync(Account(second),token);
        Check.Equal((byte)4,durableJoin.Account.Selected!.Gameplay.Guild!.Grade);
        Check.True(LocalItemRules.SameAssets(durableJoin.Assets!,second.Snapshot.Get<LocalAssetsSnapshot>()!));
        byte[] approvalMode=(byte[])freeMode.Clone();approvalMode[^1]=0;
        await Send(left,732,approvalMode,74);Check.Bytes([1],await Body(left,1,732,74));
        Check.Equal((byte)0,(await Body(left,0,70,74))[^(29+4+1)]);

        await Send(left,126,new PacketWriter().Raw(Target("GuildTcpSecond")).U8(2).Bytes(),21);
        Check.Bytes(LocalGuildPackets.GradeChanged("GuildTcpSecond",2),await Body(left,1,126,21));await Body(left,0,70,21);await Body(left,0,127,21);
        Check.Bytes([2],await Body(right,0,140,21));await Body(right,0,2,21);await Body(right,0,70,21);Check.Bytes([2],await Body(right,0,127,21));Check.Equal((byte)2,Account(second).Selected!.Gameplay.Guild!.Grade);
        await Send(left,155,Target("GuildTcpSecond"),22);Check.Bytes([1],await Body(left,1,155,22));
        await Body(left,0,149,22);Check.Bytes([2],await Body(left,0,140,22));await Body(left,0,2,22);await Body(left,0,70,22);Check.Bytes([2],await Body(left,0,127,22));
        await Body(right,0,149,22);Check.Bytes([],await Body(right,0,150,22));Check.Bytes([1],await Body(right,0,140,22));await Body(right,0,2,22);await Body(right,0,70,22);Check.Bytes([1],await Body(right,0,127,22));
        Check.Equal((byte)2,Account(first).Selected!.Gameplay.Guild!.Grade);Check.Equal((byte)1,Account(second).Selected!.Gameplay.Guild!.Grade);
        await Send(left,1446,[],33);
        var index=new PacketReader(await Body(left,1,1446,33));
        Check.Equal((byte)1,index.U8());Check.Equal((byte)1,index.U8());
        DirectoryRow(ref index,2,"GuildTcpSecond",false);
        Check.Equal((byte)1,index.U8());Check.Equal(1U,index.U32());Check.Equal((byte)1,index.U8());
        Check.Bytes("GuildTcpFirst"u8.ToArray(),index.Block(255).ToArray());index.End();
        await Send(left,1447,[],34);var grades=new PacketReader(await Body(left,1,1447,34));
        Check.Equal((byte)1,grades.U8());Check.Equal(1U,grades.U32());Check.Equal((ushort)2,grades.U16());Check.Equal((ushort)2,grades.U16());
        foreach(var entry in new[]{("GuildTcpFirst",2),("GuildTcpSecond",1)})
        {
            Check.Equal((byte)1,grades.U8());Check.Bytes(System.Text.Encoding.ASCII.GetBytes(entry.Item1),grades.Block(49).ToArray());
            Check.Equal((byte)entry.Item2,grades.U8());Check.Bytes([0,0],grades.Raw(2).ToArray());
        }
        grades.End();
        await Send(right,120,[],27);await Body(right,0,70,27);Check.Bytes([1],await Body(right,0,127,27));
        await Send(left,153,Target("GuildTcpSecond"),23);Check.Bytes([0,0,0],await Body(left,1,153,23));
        await Send(right,153,Target("GuildTcpFirst"),24);Check.Bytes(LocalGuildPackets.Seceded(2,"TcpGuild","GuildTcpFirst"),await Body(right,1,153,24));
        await Body(right,0,59,24);await Body(right,0,70,24);await Body(right,0,127,24);await Body(left,0,59,24);Check.Bytes([],await Body(left,0,151,24));await Body(left,0,2,24);
        Check.True(Account(first).Selected!.Gameplay.Guild is null);
        await Send(right,303,[],25);Check.Bytes([1],await Body(right,1,303,25));Check.Bytes([],await Body(right,0,151,25));await Body(right,0,2,25);
        Check.True(Account(second).Selected!.Gameplay.Guild is null);
        foreach(var session in new[]{first,second})
        {
            var durable=await store.ReadSocialParticipantAsync(Account(session),token);
            Check.True(durable.Account.Selected!.Gameplay.Guild is null);Check.True(LocalItemRules.SameAssets(durable.Assets!,session.Snapshot.Get<LocalAssetsSnapshot>()!));
        }
        Check.Equal(700000L,first.Snapshot.Get<LocalAssetsSnapshot>()!.Gold);Check.Equal(1000000L,second.Snapshot.Get<LocalAssetsSnapshot>()!.Gold);
        await server.StopAsync();
        async Task SearchAndCheck(byte mode,byte[] arguments,uint expected)
        {
            await Send(right,1445,[mode,..arguments],31);
            var result=new PacketReader(await Body(right,1,1445,31));
            Check.Equal((byte)1,result.U8());Check.Equal(expected,result.U32());Check.Equal((byte)0,result.U8());
            Check.Equal((byte)expected,result.U8());
            if(expected!=0)DirectoryRow(ref result,1,"GuildTcpFirst",true);
            result.End();
        }
        static void DirectoryRow(ref PacketReader row,ushort size,string master,bool search,byte mode=0)
        {
            Check.Equal(1U,row.U32());Check.Equal(mode,row.U8());Check.Equal(0U,row.U32());Check.Equal(size,row.U16());Check.Equal(1U,row.U32());
            Check.Bytes("TcpGuild"u8.ToArray(),row.Block(255).ToArray());
            Check.Bytes(System.Text.Encoding.ASCII.GetBytes(master),row.Block(255).ToArray());
            Check.Equal(0,row.Block(255).Length);if(search)Check.Equal(0U,row.U32());
            Check.Bytes([0,1],row.Raw(2).ToArray());
        }
        async Task Invite(ushort seq)
        {
            await Send(left,151,Target("GuildTcpSecond"),seq);var reply=await Body(left,1,151,seq);
            Check.True(reply.AsSpan().SequenceEqual(new byte[]{1}),"Guild ACK151="+Convert.ToHexString(reply)+"; "+
                string.Join("; ",sink.Traces.Where(t=>t.Outcome.Contains("Guild",StringComparison.Ordinal)).Select(t=>t.Outcome+":"+t.Detail)));
            var view=new LocalGuildView(1,"TcpGuild",1,[new(Account(first).Selected!.Id,"GuildTcpFirst",0,0,10,1)]);
            Check.Bytes(LocalGuildPackets.Invitation(view,"GuildTcpFirst"),await Body(right,0,147,seq));
        }
        async Task Accept(ushort seq)
        {
            await Send(right,152,[1],seq);Check.Bytes([1],await Body(right,1,152,seq));
            await Body(right,0,58,seq);await Body(right,0,2,seq);await Body(right,0,70,seq);Check.Bytes([4],await Body(right,0,127,seq));
            await Body(left,0,58,seq);Check.Bytes(LocalGuildPackets.InvitationReply(true,"GuildTcpSecond"),await Body(left,0,148,seq));await Body(left,0,70,seq);Check.Bytes([1],await Body(left,0,127,seq));
        }
        async Task Send(Socket socket,ushort opcode,byte[] body,ushort sequence)
        {
            ushort native=nextSequence[socket]++;nativeSequences[sequence]=native;
            byte[] frame=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,native,body);int at=0;
            while(at<frame.Length){int sent=await socket.SendAsync(frame.AsMemory(at),SocketFlags.None,token);if(sent==0)throw new EndOfStreamException();at+=sent;}
        }
        async Task<byte[]> Body(Socket socket,byte cls,ushort opcode,ushort sequence)
        {
            byte[] prefix=new byte[16];await Exact(prefix);int length=BinaryPrimitives.ReadInt32LittleEndian(prefix.AsSpan(3));
            if(length is <16 or >1048576)throw new InvalidDataException("Invalid guild TCP frame length");
            byte[] bytes=new byte[length];prefix.CopyTo(bytes,0);await Exact(bytes.AsMemory(16));
            var frame=PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient);
            Check.Equal(cls,frame.Class);Check.Equal(opcode,frame.Opcode);Check.Equal(nativeSequences[sequence],frame.Sequence);return frame.Body;
            async Task Exact(Memory<byte> output)
            {int at=0;while(at<output.Length){int n=await socket.ReceiveAsync(output[at..],SocketFlags.None,token);if(n==0)throw new EndOfStreamException("Guild TCP closed");at+=n;}}
        }
    }
    private static byte[] Target(string name)=>new PacketWriter().U8(1).Block(Encoding.ASCII.GetBytes(name)).Bytes();
    private static LocalAccountSnapshot Account(GameSession session)=>session.Snapshot.Get<LocalAccountSnapshot>()!;
}
