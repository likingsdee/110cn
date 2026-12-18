using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalGuildCreationMySqlTests
{
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Guild creation native TCP certification keeps invitation enabled and commits both founders after retryable SQL rollback",Creation);
        yield return("Guild creation native TCP rejects unauthenticated stale wrong-server canceled and expired certification",Guards);
        yield return("Guild creation connection lifecycle closes only the matching pending recipient dialog",Disconnect);
        yield return("Guild creation TCP unknown COMMIT retires both owners with the original error and cold-recovers actual facts",UnknownCommit);
    }
    private static async Task Creation()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(90));var token=deadline.Token;
        await using var h=await Harness.Create(token);await h.Open();
        var first=h.Fixture.Creator;var second=h.Fixture.Witness;string before=await h.Fixture.Facts();
        await h.Invite();await h.Answer(false);
        Check.True(!Certification(h.Creator).Accepted&&!Certification(h.Witness).Accepted);
        await h.Introduction();await h.Invite();await h.Answer(true);
        Check.True(Certification(h.Creator).Accepted&&Certification(h.Witness).Accepted);
        // An accepted answer cannot become a second founding without the one real SQL transaction.
        await h.Fixture.Sql("CREATE TRIGGER founding_tcp_fail BEFORE INSERT ON local_guild_members FOR EACH ROW BEGIN IF NEW.grade=5 THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='TCP witness rollback'; END IF; END");
        try
        {
            ushort failed=await h.Left.Send(68,CreateBody());Check.Bytes([0,0,0],await h.Left.Body(1,68,failed));
            Check.Equal(before,await h.Fixture.Facts());Check.True(Certification(h.Creator).Accepted&&Certification(h.Witness).Accepted);
            Check.True(h.Creator.Snapshot.Active&&h.Witness.Snapshot.Active);
        }
        finally{await h.Fixture.Sql("DROP TRIGGER founding_tcp_fail");}
        ushort created=await h.Left.Send(68,CreateBody());Check.Bytes([1],await h.Left.Body(1,68,created));
        await h.Created(h.Left,created,1,true);await h.Created(h.Right,0,5,false);
        var creator=Current(h.Creator);var witness=Current(h.Witness);
        Check.Equal(700000L,creator.Assets!.Gold);Check.Equal(second.Assets!.Gold,witness.Assets!.Gold);
        Check.Equal((byte)1,creator.Account.Selected!.Gameplay.Guild!.Grade);Check.Equal((byte)5,witness.Account.Selected!.Gameplay.Guild!.Grade);
        Check.Equal(creator.Account.Selected.Gameplay.Guild.Id,witness.Account.Selected.Gameplay.Guild.Id);
        Check.True(!Certification(h.Creator).Active&&!Certification(h.Witness).Active);
        Check.True(LocalItemRules.SameAssets(first.Assets!,creator.Assets with{Gold=first.Assets!.Gold}));
        Check.True(LocalItemRules.SameAssets(second.Assets!,witness.Assets));Check.Equal(second.Assets.LastMove,witness.Assets.LastMove);
        Check.Equal(777L,creator.Account.Selected.Stats.Values["founding_unrelated"]);Check.Equal(777L,witness.Account.Selected.Stats.Values["founding_unrelated"]);
        await h.Fixture.Database.Factory.ClearPoolAsync();var cold=LocalGuildFoundingMySqlTests.Fixture.NewStore(h.Fixture.Lease);
        foreach(var person in new[]{creator,witness})
        {
            var restored=await cold.ReadSocialParticipantAsync(person.Account,token);
            Check.True(LocalAssetsRules.SameAccountFacts(person.Account,restored.Account));Check.True(LocalItemRules.SameAssets(person.Assets!,restored.Assets!));
            var guild=(await cold.ReadGuildAsync(restored.Account,token))!;
            Check.Equal(2,guild.Members.Length);Check.Equal(h.Intro,guild.Notice);Check.Equal("Founders",guild.Name);
            Check.True(guild.Members.Any(m=>m.Id==first.Account.Selected!.Id&&m.Grade==1));Check.True(guild.Members.Any(m=>m.Id==second.Account.Selected!.Id&&m.Grade==5));
        }
        string after=await h.Fixture.Facts();
        // Exact retransmission and a fresh repeated confirmation both preserve the committed wallet and UID facts.
        await h.Left.SendAt(68,CreateBody(),created);Check.Bytes([0,0,0],await h.Left.Body(1,68,created));
        ushort repeated=await h.Left.Send(68,CreateBody());Check.Bytes([0,0,0],await h.Left.Body(1,68,repeated));
        Check.Equal(after,await h.Fixture.Facts());Check.Equal(2L,await h.Fixture.Number("SELECT COUNT(*) FROM local_guild_members"));
        Check.Equal(0,h.Sink.Count("ConnectionFailure"));
    }
    private static async Task Guards()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(90));var token=deadline.Token;
        await using var h=await Harness.Create(token);await h.Open();string before=await h.Fixture.Facts();
        ushort unauth=await h.Left.Send(68,CreateBody());Check.Bytes([0],await h.Left.Body(0,673,0));Check.Bytes([0,0,0],await h.Left.Body(1,68,unauth));
        await h.Introduction();
        ushort wrong=await h.Left.Send(733,Target(2,"Witness"));Check.Bytes([0,0,0],await h.Left.Body(1,733,wrong));
        Check.Bytes(LocalServerNoticePackets.Announcement("请选择本服的认证角色。"),await h.Left.Body(0,488,0));
        Check.True(!Certification(h.Creator).Accepted&&!Certification(h.Witness).Active);
        await h.Introduction();await h.Invite();
        await h.Left.Send(735,[]);Check.Bytes([],await h.Right.Body(0,674,0));
        // The next ordinary ACK is a bounded barrier: no ACK735 or false N673 may precede it.
        ushort barrier=await h.Left.Send(156,Text("Founders"));Check.Bytes([1],await h.Left.Body(1,156,barrier));
        ushort canceled=await h.Right.Send(734,[1]);Check.Bytes([0,0,0],await h.Right.Body(1,734,canceled));
        await h.Introduction();await h.Invite();h.Clock.Current=h.Clock.Current.AddSeconds(61);
        ushort expired=await h.Right.Send(734,[1]);
        Check.Bytes([0],await h.Left.Body(0,673,0));Check.Bytes([],await h.Right.Body(0,674,0));Check.Bytes([0,0,0],await h.Right.Body(1,734,expired));
        Check.True(!Certification(h.Creator).Accepted&&!Certification(h.Witness).Accepted);
        await h.Introduction();await h.Invite();
        var witness=h.Fixture.Witness;
        await h.Witness.SubmitAsync(new Seed(witness with{Account=witness.Account with{Epoch=witness.Account.Epoch+1},
            Assets=witness.Assets! with{Epoch=witness.Account.Epoch+1}}),token);
        ushort changedOwner=await h.Right.Send(734,[1]);Check.Bytes([0],await h.Left.Body(0,673,0));
        Check.Bytes([0,0,0],await h.Right.Body(1,734,changedOwner));
        Check.True(!Certification(h.Creator).Accepted&&!Certification(h.Witness).Accepted);
        await h.Witness.SubmitAsync(new Seed(witness),token);
        await h.Introduction();await h.Invite();
        ushort accepted=await h.Right.Send(734,[1]);Check.Bytes([1],await h.Right.Body(1,734,accepted));
        Check.Bytes([1],await h.Left.Body(0,673,0));Check.Bytes([],await h.Right.Body(0,674,0));
        // A replayed earlier answer cannot alter the accepted intent or authorize a new one.
        await h.Right.SendAt(734,[1],expired);Check.Bytes([0,0,0],await h.Right.Body(1,734,expired));
        Check.True(Certification(h.Creator).Accepted&&Certification(h.Witness).Accepted);
        await h.Left.Send(735,[]);Check.Bytes([],await h.Right.Body(0,674,0));
        barrier=await h.Left.Send(156,Text("Founders"));Check.Bytes([1],await h.Left.Body(1,156,barrier));
        ushort noConsent=await h.Left.Send(68,CreateBody());Check.Bytes([0,0,0],await h.Left.Body(1,68,noConsent));
        await h.Introduction();
        h.Right.Socket.Shutdown(SocketShutdown.Both);h.Right.Socket.Dispose();
        await Check.Eventually(()=>!h.Witness.Snapshot.Active);
        ushort offline=await h.Left.Send(733,Target(1,"Witness"));
        Check.Bytes([0,0,0],await h.Left.Body(1,733,offline));
        Check.Bytes(LocalServerNoticePackets.Announcement("认证角色未在线，请对方登录该角色并进入城镇后再邀请。"),await h.Left.Body(0,488,0));
        Check.Equal(before,await h.Fixture.Facts());Check.True(h.Creator.Snapshot.Active&&!Certification(h.Creator).Accepted);
        Check.Equal(0,h.Sink.Count("ConnectionFailure"));
    }
    private static async Task Disconnect()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(60));var token=deadline.Token;
        await using var h=await Harness.Create(token);await h.Open();await h.Invite();string before=await h.Fixture.Facts();
        h.Left.Socket.Shutdown(SocketShutdown.Both);h.Left.Socket.Dispose();
        Check.Bytes([],await h.Right.Body(0,674,0));await Check.Eventually(()=>!h.Creator.Snapshot.Active);
        Check.True(!Certification(h.Witness).Active);ushort old=await h.Right.Send(734,[1]);Check.Bytes([0,0,0],await h.Right.Body(1,734,old));
        Check.Equal(before,await h.Fixture.Facts());Check.True(h.Witness.Snapshot.Active);
    }
    private static async Task UnknownCommit()
    {
        foreach(bool committed in new[]{false,true})
        {
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(90));var token=deadline.Token;
            await using var h=await Harness.Create(token,committed);await h.Open();await h.Invite();await h.Answer(true);
            var first=h.Fixture.Creator;var second=h.Fixture.Witness;
            await h.Left.Send(68,CreateBody());await Check.Eventually(()=>!h.Creator.Snapshot.Active&&!h.Witness.Snapshot.Active);
            var cause=h.Creator.UncertainCommit?.Cause;Check.True(cause is not null&&cause is not LocalEntryPersistenceException);
            Check.True(ReferenceEquals(cause,h.Witness.UncertainCommit?.Cause));
            Check.True(ReferenceEquals(cause,typeof(MySqlWriteTransaction).GetField("_commitFailure",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(h.Fault!.Transaction)));
            Check.True(Account(h.Creator).Selected!.Gameplay.Guild is null&&Account(h.Witness).Selected!.Gameplay.Guild is null);
            await h.Left.ClosedWithoutSuccess();await h.Right.ClosedWithoutSuccess();
            await h.Fixture.Database.Factory.ClearPoolAsync();var cold=LocalGuildFoundingMySqlTests.Fixture.NewStore(h.Fixture.Lease);
            foreach(var person in new[]{first,second})
            {
                var current=await cold.ReadLocalEntryAsync(person.Account.OwnerGuid,person.Account.Epoch,token);
                var restored=await cold.ReadSocialParticipantAsync(current,token);
                Check.Equal(committed&&person==first?700000L:1000000L,restored.Assets!.Gold);
                Check.Equal(committed,current.Selected!.Gameplay.Guild is not null);
                Check.True(LocalItemRules.SameAssets(person.Assets!,restored.Assets with{Gold=person.Assets!.Gold}));
            }
            Check.Equal(committed?2L:0L,await h.Fixture.Number("SELECT COUNT(*) FROM local_guild_members"));
        }
    }
    private sealed record Catalog(LocalGuildDefinition Definition):ILocalGuildCatalog;
    private sealed record Seed(LocalSocialParticipant Person):SessionCommand;
    private sealed class Executor:ICommandExecutor
    {
        public MySqlStateStore? Store;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is Seed seed?ValueTask.FromResult(new CommandEffect("GuildCreationTcpSeed",new LocalSocialOutcome("Seeded",
                [seed.Person.Account,seed.Person.Assets!,new LocalChannelState(LocalChannelKind.Town,true){SelectionGeneration=1}]))):
                new LocalGuildExecutor(Store!,Store!,new Catalog(LocalGuildFoundingMySqlTests.Definition),new FoundationExecutor()).ExecuteAsync(command,context,token);
    }
    private sealed class Clock:TimeProvider
    {public DateTimeOffset Current=DateTimeOffset.UtcNow;public override DateTimeOffset GetUtcNow()=>Current;}
    private sealed class Lifecycle(LocalGuildCreationModule module):IConnectionLifecycle
    {
        private Func<IReadOnlyList<RouteContext>>? _peers;
        public ValueTask OpenedAsync(TransportKind transport,RouteContext context,CancellationToken token)
        {if(transport==TransportKind.Game)_peers=context.OnlinePeers;return ValueTask.CompletedTask;}
        public ValueTask ClosedAsync(TransportKind transport,GameSession session)
            =>transport==TransportKind.Game?module.ClosedAsync(session,_peers?.Invoke()??[],CancellationToken.None):ValueTask.CompletedTask;
    }
    private sealed class FaultFounding(MySqlStateStore store,bool committed):ILocalGuildFoundingStore
    {
        public MySqlWriteTransaction? Transaction;
        public async ValueTask<IPreparedLocalGuildFoundingWrite> PrepareGuildFoundingAsync(LocalGuildFoundingPlan plan,CancellationToken token)
        {
            var prepared=await store.PrepareGuildFoundingAsync(plan,token);
            try
            {
                Transaction=(MySqlWriteTransaction)prepared.GetType().GetFields(BindingFlags.Instance|BindingFlags.NonPublic)
                    .Single(f=>f.FieldType==typeof(MySqlWriteTransaction)).GetValue(prepared)!;
                return new Write(prepared,Transaction,committed);
            }
            catch{prepared.Dispose();throw;}
        }
        private sealed class Write(IPreparedLocalGuildFoundingWrite inner,MySqlWriteTransaction write,bool committed):IPreparedLocalGuildFoundingWrite
        {
            public LocalSocialParticipant ProposedCreator=>inner.ProposedCreator;
            public LocalSocialParticipant ProposedWitness=>inner.ProposedWitness;
            public LocalGuildSnapshot Guild=>inner.Guild;
            public void Commit(){if(committed)write.Transaction.Commit();else write.Transaction.Rollback();inner.Commit();}
            public void Dispose()=>inner.Dispose();
        }
    }
    private sealed class Harness:IAsyncDisposable
    {
        public LocalGuildFoundingMySqlTests.Fixture Fixture=null!;
        public GameSession Creator=null!,Witness=null!;public Peer Left=null!,Right=null!;
        public readonly Clock Clock=new();public readonly MemorySink Sink=new();public FaultFounding? Fault;
        public TcpServer Server=null!;public string Intro=>"初始公告\r\n共同建会";
        private CancellationToken _token;
        public static async Task<Harness> Create(CancellationToken token,bool? unknownCommit=null)
        {
            var h=new Harness{_token=token};var creator=new Executor();var witness=new Executor();
            h.Creator=new(16,creator);h.Witness=new(16,witness);
            try
            {
                h.Fixture=await LocalGuildFoundingMySqlTests.Fixture.Create(token,h.Creator.Id,h.Witness.Id);
                h.Fixture.Creator=await CompleteActor(h.Fixture.Store,h.Fixture.Creator,token);
                h.Fixture.Witness=await CompleteActor(h.Fixture.Store,h.Fixture.Witness,token);
                creator.Store=witness.Store=h.Fixture.Store;
                await h.Creator.SubmitAsync(new Seed(h.Fixture.Creator),token);await h.Witness.SubmitAsync(new Seed(h.Fixture.Witness),token);
                ILocalGuildFoundingStore founding=h.Fixture.Founding;
                if(unknownCommit is {} commit)founding=h.Fault=new FaultFounding(h.Fixture.Store,commit);
                var module=new LocalGuildCreationModule(h.Fixture.Store,h.Fixture.Store,founding,new Catalog(LocalGuildFoundingMySqlTests.Definition),h.Clock);
                var sessions=new ConcurrentQueue<GameSession>([h.Creator,h.Witness]);byte[] key=RandomNumberGenerator.GetBytes(32);
                h.Server=new(new(){ChannelPort=0,GamePort=0,MaximumConnections=2,ReceiveQueueCapacity=16,SendQueueCapacity=32,SessionQueueCapacity=16},
                    new RouteRegistry(module.Routes(LocalGuildModule.Routes())),h.Sink,NullLogger.Instance,
                    ()=>sessions.TryDequeue(out var session)?session:throw new InvalidOperationException("Only two founding owners are seeded"),new Lifecycle(module),
                    cloudAdmission:new CloudTunnelAdmission(key),socialTownPresence:false);
                await h.Server.StartAsync(token);h.Left=new(token,h.Sink);h.Right=new(token,h.Sink);
                await h.Left.Socket.ConnectAsync(IPAddress.Loopback,h.Server.GamePort,token);await h.Left.Authenticate(key,h.Fixture.Creator.Account.Account);
                await h.Right.Socket.ConnectAsync(IPAddress.Loopback,h.Server.GamePort,token);await h.Right.Authenticate(key,h.Fixture.Witness.Account.Account);
                await Check.Eventually(()=>h.Server.ActiveConnections==2&&h.Server.Players.TryGetIdentity(h.Creator,out _)&&h.Server.Players.TryGetIdentity(h.Witness,out _));return h;
            }
            catch{await h.DisposeAsync();throw;}
        }
        private static async Task<LocalSocialParticipant> CompleteActor(MySqlStateStore store,LocalSocialParticipant person,CancellationToken token)
        {
            var values=person.Account.Selected!.Stats.Values.ToBuilder();
            foreach(string key in new[]{"hp_max","mp_max","strength","vitality","intelligence","spirit","fire_resistance","water_resistance","dark_resistance","light_resistance",
                "inventory_limit","hp_regen_speed","mp_regen_speed","move_speed","attack_speed","cast_speed","hit_recovery","jump_power","weight"})
                if(!values.ContainsKey(key))values.Add(key,key=="inventory_limit"?100000:1);
            var character=person.Account.Selected with{Level=10,Stats=new(values.ToImmutable())};
            using var seed=await store.PrepareGameplayChangeAsync(person.Account,person.Assets!,character,person.Assets!,token);seed.Commit();
            return new(seed.ProposedAccount,seed.ProposedAssets with{LastMove=person.Assets!.LastMove});
        }
        public async Task Open()
        {
            await Left.Send(158,[]);ushort check=await Left.Send(156,Text("Founders"));
            Check.Bytes([1],await Left.Body(1,156,check)); // Any premature N673 fails this exact next-frame assertion.
            await Introduction();
        }
        public async Task Introduction(){ushort seq=await Left.Send(731,Text(Intro));Check.Bytes([1],await Left.Body(1,731,seq));}
        private byte WitnessRealm()
        {
            // Mirror the window's selection from the published directory before sending C733.
            var directory=new PacketReader(ChannelDirectoryPackets.Directory([new(19,checked((uint)Server.GamePort))]));
            uint groups=directory.U32();
            var selectable=new List<byte>();
            for(uint i=0;i<groups;i++)
            {
                uint realm=directory.U32();
                int channels=checked((int)directory.U32());
                directory.Raw(checked(48*channels));
                if(realm is >=1 and <=249)selectable.Add((byte)realm);
            }
            directory.End();
            return selectable.Single();
        }
        public async Task Invite()
        {
            ushort seq=await Left.Send(733,Target(WitnessRealm(),"Witness"));Check.Bytes([1],await Left.Body(1,733,seq));
            Check.Bytes(LocalGuildCreationPackets.Invitation("Founders",1,"Founder",Intro),await Right.Body(0,672,0));
        }
        public async Task Answer(bool accept)
        {
            ushort seq=await Right.Send(734,[(byte)(accept?1:0)]);Check.Bytes([1],await Right.Body(1,734,seq));
            Check.Bytes([(byte)(accept?1:0)],await Left.Body(0,673,0));Check.Bytes([],await Right.Body(0,674,0));
        }
        public async Task Created(Peer peer,ushort seq,byte grade,bool creator)
        {
            var guild=(await Fixture.Store.ReadGuildAsync(creator?Account(Creator):Account(Witness),_token))!;
            var view=new LocalGuildView(guild.Id,guild.Name,guild.Mark,guild.Members.Select(m=>new LocalGuildMemberView(m.Id,m.Name,m.Job,m.GrowType,m.Level,m.Grade,19)).ToArray())
                {Notice=Intro,Reform=new(0,1,0)};
            Check.Bytes(LocalGuildPackets.Created(view),await peer.Body(0,71,seq));Check.Bytes(LocalGuildPackets.Info(view,grade),await peer.Body(0,70,seq));
            Check.Bytes([grade],await peer.Body(0,127,seq));await peer.Body(0,2,seq);if(creator)await peer.Body(0,13,seq);
        }
        public async ValueTask DisposeAsync()
        {
            Left?.Socket.Dispose();Right?.Socket.Dispose();if(Server is not null)await Server.DisposeAsync();
            if(Creator is not null)await Creator.DisposeAsync();if(Witness is not null)await Witness.DisposeAsync();if(Fixture is not null)await Fixture.DisposeAsync();
        }
    }
    private sealed class Peer(CancellationToken token,MemorySink sink)
    {
        public Socket Socket {get;}=new(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        private ushort _sequence;
        public async Task<ushort> Send(ushort opcode,byte[] body){ushort seq=checked(++_sequence);await SendAt(opcode,body,seq);return seq;}
        public async Task SendAt(ushort opcode,byte[] body,ushort seq)
        {
            await Raw(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,seq,body));
        }
        public async Task Authenticate(byte[] key,string account)
        {
            await Raw(CloudTunnelTicket.Create(key,account,DateTimeOffset.UtcNow));byte[] reply=new byte[Encoding.ASCII.GetByteCount(CloudTunnelTicket.Accepted)];
            await Exact(reply,token);Check.Equal(CloudTunnelTicket.Accepted,Encoding.ASCII.GetString(reply));
        }
        private async Task Raw(byte[] bytes)
        {
            int at=0;
            while(at<bytes.Length){int n=await Socket.SendAsync(bytes.AsMemory(at),SocketFlags.None,token);if(n==0)throw new EndOfStreamException();at+=n;}
        }
        public async Task<byte[]> Body(byte kind,ushort opcode,ushort sequence)
        {
            var frame=await Read();Check.Equal(kind,frame.Class);Check.Equal(opcode,frame.Opcode);Check.Equal(sequence,frame.Sequence);return frame.Body;
        }
        public async Task ClosedWithoutSuccess()
        {
            try{var frame=await Read();throw new InvalidDataException($"Unknown founding COMMIT produced frame {frame.Class}/{frame.Opcode}");}
            catch(EndOfStreamException){}
            catch(SocketException){}
        }
        private async Task<WirePacket> Read()
        {
            using var waiting=CancellationTokenSource.CreateLinkedTokenSource(token);waiting.CancelAfter(TimeSpan.FromSeconds(10));
            try
            {
                byte[] head=new byte[16];await Exact(head,waiting.Token);int length=BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(3));
                if(length is <16 or >1048576)throw new InvalidDataException("Invalid founding TCP frame length");
                byte[] bytes=new byte[length];head.CopyTo(bytes,0);await Exact(bytes.AsMemory(16),waiting.Token);
                return PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient);
            }
            catch(OperationCanceledException error){throw new InvalidDataException("Guild founding TCP response timeout; "+string.Join(';',sink.Traces.Where(t=>t.Outcome=="ConnectionFailure").Select(t=>t.Detail)),error);}
        }
        private async Task Exact(Memory<byte> bytes,CancellationToken waiting)
        {int at=0;while(at<bytes.Length){int n=await Socket.ReceiveAsync(bytes[at..],SocketFlags.None,waiting);if(n==0)throw new EndOfStreamException("Founding TCP closed");at+=n;}}
    }
    private static LocalAccountSnapshot Account(GameSession session)=>session.Snapshot.Get<LocalAccountSnapshot>()!;
    private static LocalSocialParticipant Current(GameSession session)=>new(Account(session),session.Snapshot.Get<LocalAssetsSnapshot>()!);
    private static LocalGuildCertification Certification(GameSession session)=>session.Snapshot.Get<LocalGuildCertification>()??LocalGuildCertification.Empty;
    private static byte[] CreateBody()=>[1,0,0,0];
    private static byte[] Target(byte server,string name)=>new PacketWriter().U8(server).Raw(Text(name)).Bytes();
    private static byte[] Text(string value)
    {Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);return new PacketWriter().Block(Encoding.GetEncoding(54936).GetBytes(value)).Bytes();}
}
