using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class FatigueItemProtocolTests
{
    private const ushort Sequence=0x3456;
    private static readonly byte[] Use=Convert.FromHexString("410000000000003A0000000000000000000000");
    private static readonly byte[] Accepted=Convert.FromHexString("014100003A000000");
    private static readonly byte[] Rejected=Convert.FromHexString("0000004100003A000000");
    private static readonly string Hash=new('A',64);
    private static LocalItemTemplate Template=>new(7005,LocalItemKind.Stackable,65,120,ushort.MaxValue,99,0,1,ushort.MaxValue,Hash);

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Fatigue diagnostic frozen source catalog stages and validation reject without writes or state changes",DiagnosticRejections);
        yield return("Fatigue diagnostic Host whitelist preserves native rejection packet and excludes private state",DiagnosticProjection);
        yield return("C507 rejects duplicate action ownership during route assembly",DuplicateActionOwnership);
        yield return("C507 reuses its parsed source action through middleware context copies",ParsedOnce);
        yield return("Fatigue item Host507 action58 native vectors preserve other actions and reject malformed inventory selectors",Routes);
        yield return("Fatigue item Host committed ACK36 inventory order replay refusal rejection lease and partial send failures",Projection);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Fatigue day is committed before selection ACK and projected on online rollover or first potion",RefreshTcp);
        yield return("Idle online character receives the 06 fatigue notice without sending a packet",IdleRefreshTcp);
        yield return("Fatigue item native507 real TCP MySQL once-only fatigue rollback replay and reconnect",Tcp);
        yield return("Fatigue item daily100 native507 TCP restores100 once and reconnect retains daily quota",DailyTcp);
    }

    private sealed class Original:IFrameHandler
    {
        public int Calls;public WirePacket? Last;public bool Echo;
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();Calls++;Last=packet;
            // A fixture-only ordered barrier proves a rejected use emitted no extra projection.
            if(Echo)await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,packet.Opcode,packet.Sequence,[0x5A]),token);
            return new("Original");
        }
    }
    private sealed class Owner:ICommandExecutor
    {
        public LocalFatigueItemStatus Status=LocalFatigueItemStatus.Rejected;
        public LocalAccountSnapshot Account=null!;public LocalAssetsSnapshot? Assets;
        public LocalFatigueItemDiagnostic? Diagnostic;public string Reason="Synthetic result";
        public List<SessionCommand> Commands {get;}=[];
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();Commands.Add(command);
            return ValueTask.FromResult(new CommandEffect("SyntheticFatigue",new LocalFatigueItemOutcome(Status,Account,Assets,Reason){Diagnostic=Diagnostic}));
        }
    }
    private static WirePacket Packet(ushort opcode,byte[] body)=>PacketCodec.Decode(
        PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,Sequence,body),TransportKind.Game,PacketDirection.ClientToServer);
    private static (IFrameHandler Fatigue,IFrameHandler Other,Original Inner) Handlers()
    {
        var original=new Original();var routes=LocalFatigueItemModule.Routes(
            [new(new(TransportKind.Game,PacketDirection.ClientToServer,1,507),original),
                new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1422),original)]).ToArray();
        Check.Equal(2,routes.Length);_ =new RouteRegistry(routes);
        return(routes.Single(r=>r.Key.Opcode==507).Value,routes.Single(r=>r.Key.Opcode==1422).Value,original);
    }
    private static Task DuplicateActionOwnership()
    {
        var key=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,507);
        KeyValuePair<RouteKey,IFrameHandler>[] routes=[new(key,new Original())];
        Check.Throws<InvalidOperationException>(()=>LocalFatigueItemModule.Routes(LocalFatigueItemModule.Routes(routes)).ToArray());
        return Task.CompletedTask;
    }
    private sealed class AlterBody(IFrameHandler inner):IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(packet.Body.AsSpan(7),72);
            return inner.HandleAsync(packet,context with {ChannelId=20},token);
        }
    }
    private static async Task ParsedOnce()
    {
        var owner=new Owner{Account=LocalAccountSnapshot.Empty(Guid.NewGuid())};await using var session=new GameSession(8,owner);
        var context=new RouteContext(session,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask);
        var handler=LocalItemActionModule.Wrap(Handlers().Fatigue,inner=>new AlterBody(inner));
        var packet=Packet(507,Use.ToArray());await handler.HandleAsync(packet,context,default);
        Check.Equal(new LocalFatigueItemCommand(Sequence,65,0),owner.Commands.Single());
        Check.Equal(72u,BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(7)));
    }
    private static async Task Routes()
    {
        Check.Equal(19,Use.Length);Check.Equal(8,Accepted.Length);Check.Equal(10,Rejected.Length);
        var dto=LocalQuestTicketPackets.Read(Use);Check.Equal(new LocalQuestTicketDto(65,0,0,58,0,0),dto);
        Check.Bytes(Accepted,LocalQuestTicketPackets.Accepted(dto));Check.Bytes(Rejected,LocalQuestTicketPackets.Rejected(dto));
        var owner=new Owner{Account=LocalAccountSnapshot.Empty(Guid.NewGuid())};await using var session=new GameSession(8,owner);
        var frames=new List<WirePacket>();var context=new RouteContext(session,(raw,_)=>
        {frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        var handlers=Handlers();Check.True(ReferenceEquals(handlers.Inner,handlers.Other));
        foreach(uint action in new uint[]{77,108,193,239})
        {
            var body=Use.ToArray();BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(7),action);
            Check.Equal("Original",(await handlers.Fatigue.HandleAsync(Packet(507,body),context,default)).Outcome);
            Check.Bytes(body,handlers.Inner.Last!.Body);
        }
        await handlers.Other.HandleAsync(Packet(1422,[]),context,default);
        Check.Equal(5,handlers.Inner.Calls);Check.Equal(0,owner.Commands.Count);Check.Equal(0,frames.Count);
        await handlers.Fatigue.HandleAsync(Packet(507,Use),context,default);
        Check.Equal(new LocalFatigueItemCommand(Sequence,65,0),owner.Commands.Single());Check.Bytes(Rejected,frames.Single().Body);
        // Reserved fields are business qualification, not a decoder rewrite.
        var opaque=Convert.FromHexString("FFFF00785634123A000000DDCCBBAA44332211");
        await handlers.Fatigue.HandleAsync(Packet(507,opaque),context,default);
        Check.Equal(new LocalFatigueItemCommand(Sequence,ushort.MaxValue,0,0x12345678,58,0xAABBCCDD,0x11223344),owner.Commands.Last());
        foreach(byte[] malformed in new[]{Use[..18],Use.Concat(new byte[]{0}).ToArray(),
            Convert.FromHexString("410001000000003A0000000000000000000000"),
            Convert.FromHexString("4100FF000000003A0000000000000000000000")})
            await Check.ThrowsAsync<ProtocolException>(async()=>await handlers.Fatigue.HandleAsync(Packet(507,malformed),context,default));
        Check.Equal(2,owner.Commands.Count);Check.Equal(5,handlers.Inner.Calls);
    }
    private static async Task Projection()
    {
        var owner=new Owner();await using var session=new GameSession(8,owner);
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)!;
        var character=new LocalCharacter(1,0,"Fatigue",0,22,1,1,template.Stats,38,0,450,234,5,0,template.SourceHash)
            {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,
                Progression=LocalProgressionState.Empty with {Fatigue=50,FatigueLimit=156,Hp=100,Mp=80}}};
        owner.Account=new("local",session.Id,1,LocalEntryPhase.TownReady,[character],character);
        var source=DiagnosticState(session.Id).Assets.Items.Single();
        var other=source with {InstanceId=Guid.NewGuid(),Slot=66};
        owner.Assets=new(session.Id,1,1,1,[]){PersonalCargoCapacity=0,Items=[source,other]};
        var frames=new List<WirePacket>();int failAfter=-1;var sendFailure=new IOException("Synthetic fatigue partial send failure");
        var context=new RouteContext(session,(raw,_)=>
        {
            Check.True(owner.Commands.Count>0,"Projection preceded the owner outcome");
            if(frames.Count==failAfter)throw sendFailure;
            frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        var handler=Handlers().Fatigue;var packet=Packet(507,Use);
        foreach(var status in new[]{LocalFatigueItemStatus.Used,LocalFatigueItemStatus.Replay})
        {
            owner.Status=status;frames.Clear();await handler.HandleAsync(packet,context,default);
            Check.True(frames.Select(f=>(f.Class,f.Opcode)).SequenceEqual(new (byte,ushort)[]{(1,507),(0,36),(0,14)}));
            Check.Bytes(status==LocalFatigueItemStatus.Used?Accepted:Rejected,frames[0].Body);
            // Native fatigue is used/limit, not remaining/limit; the three reserved U16 values stay zero.
            Check.Bytes(Convert.FromHexString("6A009C00000000000000"),frames[1].Body);
            Check.ConsumableSlot(frames[2].Body,65,Template.TemplateId,2);Check.True(frames.All(f=>f.Sequence==Sequence&&!f.Compressed));
        }
        owner.Assets=owner.Assets with {Items=[other]};
        owner.Status=LocalFatigueItemStatus.Used;frames.Clear();await handler.HandleAsync(packet,context,default);
        Check.ConsumableSlot(frames[2].Body,65,Template.TemplateId,0);
        foreach(var status in new[]{LocalFatigueItemStatus.Rejected,LocalFatigueItemStatus.PersistenceFailure})
        {
            owner.Status=status;frames.Clear();await handler.HandleAsync(packet,context,default);
            Check.Equal(1,frames.Count);Check.Bytes(Rejected,frames.Single().Body);
        }
        owner.Status=LocalFatigueItemStatus.LeaseLost;frames.Clear();
        await Check.ThrowsAsync<ProtocolException>(async()=>await handler.HandleAsync(packet,context,default));Check.Equal(0,frames.Count);
        owner.Status=LocalFatigueItemStatus.Used;
        foreach(int at in new[]{0,1,2})
        {
            frames.Clear();failAfter=at;int calls=owner.Commands.Count;Exception? observed=null;
            try{await handler.HandleAsync(packet,context,default);}catch(IOException ex){observed=ex;}
            Check.True(ReferenceEquals(sendFailure,observed));Check.Equal(calls+1,owner.Commands.Count);Check.Equal(at,frames.Count);
        }
        failAfter=-1;frames.Clear();var assets=owner.Assets;owner.Assets=assets! with {CharacterId=2};
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>await handler.HandleAsync(packet,context,default));Check.Equal(0,frames.Count);
        owner.Assets=null;await Check.ThrowsAsync<ProtocolException>(async()=>await handler.HandleAsync(packet,context,default));Check.Equal(0,frames.Count);
    }

    private sealed class Catalog(byte dailyLimit=0,ushort amount=30):ILocalFatigueItemCatalog
    {
        public LocalFatigueItemDefinition? GetFatigueItem(uint id)=>id==7005?new(Template,amount,100,1000,null,["village","seria room"]){DailyLimit=dailyLimit}:null;
    }
    private sealed class Towns:ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>town==38;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>town is 38 or 39;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>false;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
    }
    private sealed record Boot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {public string Status=>"SyntheticFatigueTcpBoot";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets,new LocalChannelState(LocalChannelKind.Town,true)];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture fixture,ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"SyntheticFatigueTcpBoot"}
                ?ValueTask.FromResult(new CommandEffect("SyntheticFatigueTcpBoot",new Boot(fixture.Account,fixture.Assets)))
                :inner.ExecuteAsync(command,context,token);
    }
    private sealed class TcpFixture:IAsyncDisposable
    {
        public required QuestCinematicTests.Fixture Seed;public required GameSession Owner;public required TcpServer Server;
        public required LocalEntryModule Entry;
        public LocalAccountSnapshot Account=>Owner.Snapshot.Get<LocalAccountSnapshot>()!;
        public LocalAssetsSnapshot Assets=>Owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        public static async Task<TcpFixture> Create(QuestCinematicTests.Fixture seed,Func<long> clock,ILocalFatigueItemCatalog? catalog=null,
            IConnectionLifecycle? lifecycle=null)
        {
            var entry=new LocalEntryModule(seed.EntryStore,[],()=>0);
            ICommandExecutor executor=new LocalFatigueItemExecutor(seed.AssetsStore,catalog??new Catalog(),new Towns(),
                new LocalEntryExecutor(seed.EntryStore,new LocalEntryTests.SyntheticTemplates()),clock);
            var owner=new GameSession(8,new Bootstrap(seed,executor));
            TcpServer? server=null;
            try
            {
                await FatigueItemTests.ReconnectCold(seed,owner.Id);
                await owner.SubmitAsync(new ObserveFrameCommand("SyntheticFatigueTcpBoot"));
                var original=new Original{Echo=true};var routes=LocalFatigueItemModule.Routes(entry.Routes().Where(r=>r.Key.Opcode is 4 or 7 or 1715).Concat(
                    [new(new(TransportKind.Game,PacketDirection.ClientToServer,1,507),original),
                        new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1422),original)]));
                server=new(new(){ChannelPort=0,GamePort=0,ReceiveQueueCapacity=8,SendQueueCapacity=8,SessionQueueCapacity=8},
                    new RouteRegistry(routes),new MemorySink(),NullLogger.Instance,()=>owner,lifecycle);
                await server.StartAsync();return new(){Seed=seed,Owner=owner,Server=server,Entry=entry};
            }
            catch{entry.Dispose();if(server is not null)await server.DisposeAsync();await owner.DisposeAsync();throw;}
        }
        public async Task<Socket> Open(CancellationToken token)
        {
            var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
            try{await socket.ConnectAsync(IPAddress.Loopback,Server.GamePort,token);return socket;}
            catch{socket.Dispose();throw;}
        }
        public void Sync(){Seed.Account=Account;Seed.Assets=Assets;}
        public async ValueTask DisposeAsync()
        {
            try{await Server.DisposeAsync();}
            finally{Entry.Dispose();await Owner.DisposeAsync();}
        }
    }
    private static uint Count(LocalAssetsSnapshot assets)=>LocalItemRules.All(assets).Where(i=>i.Template.TemplateId==7005).Aggregate(0u,(n,i)=>n+i.Count);
    private static async Task Projection(Socket socket,ushort sequence,bool success,ushort used,uint count)
    {
        Check.Bytes(success?Accepted:Rejected,(await LocalEntryTests.ReadExpected(socket,1,507,sequence)).Body);
        var fatigue=(await LocalEntryTests.ReadExpected(socket,0,36,sequence)).Body;
        Check.Equal(10,fatigue.Length);Check.Equal(used,BinaryPrimitives.ReadUInt16LittleEndian(fatigue));
        Check.Equal((ushort)156,BinaryPrimitives.ReadUInt16LittleEndian(fatigue.AsSpan(2)));
        Check.True(fatigue.AsSpan(4).IndexOfAnyExcept((byte)0)<0);
        Check.ConsumableSlot((await LocalEntryTests.ReadExpected(socket,0,14,sequence)).Body,65,Template.TemplateId,count);
    }
    private static async Task Barrier(Socket socket,ushort sequence)
    {
        await LocalEntryTests.Send(socket,1422,[],sequence);
        Check.Bytes([0x5A],(await LocalEntryTests.ReadExpected(socket,1,1422,sequence)).Body);
    }
    private sealed class BoundaryClock(DateTimeOffset initial):TimeProvider
    {
        private long milliseconds=initial.ToUnixTimeMilliseconds();
        public override DateTimeOffset GetUtcNow()=>DateTimeOffset.FromUnixTimeMilliseconds(Interlocked.Read(ref milliseconds));
        public void AdvanceSecond()=>Interlocked.Add(ref milliseconds,1000);
    }
    private sealed class EmptyLifecycle:IConnectionLifecycle
    {
        public ValueTask OpenedAsync(TransportKind transport,RouteContext context,CancellationToken token)=>ValueTask.CompletedTask;
        public ValueTask ClosedAsync(TransportKind transport,GameSession session)=>ValueTask.CompletedTask;
    }
    private static async Task IdleRefreshTcp()
    {
        var clock=new BoundaryClock(new DateTimeOffset(2026,11,19,5,59,59,TimeSpan.FromHours(8)));
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var seed=await QuestCinematicTests.Fixture.CreateMySql();
        var c=seed.Account.Selected!;
        await seed.Save(c with {Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with {Fatigue=0,FatigueDay=20261118}}});
        var lifecycle=new LocalDeathLifecycle(new EmptyLifecycle(),timeProvider:clock);
        await using var f=await TcpFixture.Create(seed,()=>clock.GetUtcNow().ToUnixTimeMilliseconds(),lifecycle:lifecycle);
        using var socket=await f.Open(deadline.Token);using var cancellation=deadline.Token.Register(socket.Dispose);
        await Barrier(socket,1);
        clock.AdvanceSecond();
        var notice=await LocalEntryTests.ReadExpected(socket,0,36,0);
        Check.Bytes(Convert.FromHexString("00009C00000000000000"),notice.Body);
        var saved=await seed.EntryStore.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.Equal(20261119L,saved.Selected!.Gameplay.Progression.FatigueDay);
        Check.Equal((ushort)156,saved.Selected.Gameplay.Progression.Fatigue);
        await Barrier(socket,2);
    }
    private static async Task RefreshTcp()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var seed=await QuestCinematicTests.Fixture.CreateMySql();
        var now=DateTimeOffset.UtcNow.AddDays(-2);
        var c=seed.Account.Selected!;
        await seed.Save(c with {Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with
            {Fatigue=0,FatigueDay=LocalProgressionRules.DayKey(now.AddDays(-1))}}});
        await FatigueItemTests.Grant(seed,Template,2,preferQuickSlots:false);
        await using var f=await TcpFixture.Create(seed,()=>now.ToUnixTimeMilliseconds(),new Catalog(amount:156));
        using var socket=await f.Open(deadline.Token);using var cancellation=deadline.Token.Register(socket.Dispose);
        await LocalEntryTests.Send(socket,507,Use,1);
        Check.Bytes(Rejected,(await LocalEntryTests.ReadExpected(socket,1,507,1)).Body);
        byte[] full=Convert.FromHexString("00009C00000000000000");
        Check.Bytes(full,(await LocalEntryTests.ReadExpected(socket,0,36,1)).Body);
        Check.Equal(2u,Count(f.Assets));

        now=now.AddDays(1);
        await LocalEntryTests.Send(socket,1715,new byte[17],2);
        await LocalEntryTests.ReadExpected(socket,1,1715,2);
        Check.Bytes(full,(await LocalEntryTests.ReadExpected(socket,0,36,2)).Body);
        long revision=f.Account.Selected!.Revision;
        await LocalEntryTests.Send(socket,1715,new byte[17],3);
        await LocalEntryTests.ReadExpected(socket,1,1715,3);
        Check.Equal(revision,f.Account.Selected!.Revision);
        f.Sync();
        var spent=seed.Account.Selected!;
        await seed.Save(spent with {Gameplay=spent.Gameplay with {Progression=spent.Gameplay.Progression with {Fatigue=0}}});
        await f.Owner.SubmitAsync(new ObserveFrameCommand("SyntheticFatigueTcpBoot"));
        await LocalEntryTests.Send(socket,7,[],4);
        await LocalEntryTests.ReadExpected(socket,1,7,4);
        await LocalEntryTests.ReadExpected(socket,0,2,4);
        now=now.AddDays(1);
        await LocalEntryTests.Send(socket,4,[0,0],5);
        var selected=await LocalEntryTests.ReadExpected(socket,1,4,5);
        Check.Bytes(full[..4],selected.Body.AsSpan(11,4).ToArray());
        await LocalEntryTests.ReadExpected(socket,0,1378,5);
        var saved=await seed.EntryStore.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.Equal(LocalProgressionRules.DayKey(now),saved.Selected!.Gameplay.Progression.FatigueDay);
    }

    private static async Task DailyTcp()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var seed=await QuestCinematicTests.Fixture.CreateMySql();var c=seed.Account.Selected!;
        long now=new DateTimeOffset(2026,10,17,2,0,0,TimeSpan.Zero).ToUnixTimeMilliseconds();
        await seed.Save(c with {Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with {Fatigue=0,FatigueDay=20261017}}});
        await FatigueItemTests.Grant(seed,Template,2,preferQuickSlots:false);
        var original=LocalItemRules.All(seed.Assets).Single();Check.Equal((ushort)65,original.Slot);
        await using(var f=await TcpFixture.Create(seed,()=>now,new Catalog(1,100)))
        {
            using var socket=await f.Open(deadline.Token);using var cancel=deadline.Token.Register(socket.Dispose);
            await LocalEntryTests.Send(socket,507,Use,801);await Projection(socket,801,true,56,1);f.Sync();
            Check.Equal((ushort)100,f.Account.Selected!.Gameplay.Progression.Fatigue);Check.Equal(1u,Count(f.Assets));
            Check.Equal(original.InstanceId,LocalItemRules.All(f.Assets).Single().InstanceId);
            Check.Equal(new LocalFatigueItemUse(20261017,1),f.Account.Selected.Gameplay.FatigueItemUses[7005]);
            string facts=await FatigueItemTests.ReadFacts(seed);
            await LocalEntryTests.Send(socket,507,Use,801);await Projection(socket,801,false,56,1);Check.Equal(1u,Count(f.Assets));
            Check.Equal(facts,await FatigueItemTests.ReadFacts(seed));
        }
        // Simulate spending fatigue before reconnect; the quota still rejects a
        // second bottle even after cooldown and when restoration would fit.
        c=seed.Account.Selected!;await seed.Save(c with {Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with {Fatigue=0}}});now+=1000;
        await using(var f=await TcpFixture.Create(seed,()=>now,new Catalog(1,100)))
        {
            using var socket=await f.Open(deadline.Token);using var cancel=deadline.Token.Register(socket.Dispose);
            string facts=await FatigueItemTests.ReadFacts(seed);await LocalEntryTests.Send(socket,507,Use,802);
            Check.Bytes(Rejected,(await LocalEntryTests.ReadExpected(socket,1,507,802)).Body);await Barrier(socket,803);
            Check.Equal(facts,await FatigueItemTests.ReadFacts(seed));
            Check.Equal((ushort)0,f.Account.Selected!.Gameplay.Progression.Fatigue);Check.Equal(1u,Count(f.Assets));
            var remaining=LocalItemRules.All(f.Assets).Single();
            Check.Equal(original.InstanceId,remaining.InstanceId);Check.Equal((ushort)65,remaining.Slot);
        }
    }
    private static async Task Tcp()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var seed=await QuestCinematicTests.Fixture.CreateMySql();var c=seed.Account.Selected!;
        long now=new DateTimeOffset(2026,10,17,2,0,0,TimeSpan.Zero).ToUnixTimeMilliseconds();
        await seed.Save(c with {Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with
            {Fatigue=20,FatigueLimit=156,FatigueDay=LocalProgressionRules.DayKey(DateTimeOffset.FromUnixTimeMilliseconds(now))}}});
        await FatigueItemTests.Grant(seed,Template,3,preferQuickSlots:false);
        var original=LocalItemRules.All(seed.Assets).Single();Check.Equal((ushort)65,original.Slot);
        await using(var fixture=await TcpFixture.Create(seed,()=>now))
        {
            using var socket=await fixture.Open(deadline.Token);using var cancel=deadline.Token.Register(socket.Dispose);
            long revision=fixture.Account.Selected!.Revision;
            await LocalEntryTests.Send(socket,507,Use,801);await Projection(socket,801,true,106,2);fixture.Sync();
            Check.Equal((ushort)50,fixture.Account.Selected!.Gameplay.Progression.Fatigue);Check.Equal(2u,Count(fixture.Assets));
            Check.Equal(original.InstanceId,LocalItemRules.All(fixture.Assets).Single().InstanceId);
            Check.Equal(revision+1,fixture.Account.Selected.Revision);Check.True(fixture.Assets.Receipts.IsEmpty);
            Check.Equal(now+1000,fixture.Account.Selected.Gameplay.PotionCooldowns["item:7005"]);
            var committed=fixture.Assets;string facts=await FatigueItemTests.ReadFacts(seed);
            await LocalEntryTests.Send(socket,507,Use,801);await Projection(socket,801,false,106,2);
            Check.Equal(facts,await FatigueItemTests.ReadFacts(seed));Check.True(LocalItemRules.SameAssets(committed,fixture.Assets));
            await LocalEntryTests.Send(socket,507,Use,802);Check.Bytes(Rejected,(await LocalEntryTests.ReadExpected(socket,1,507,802)).Body);
            await Barrier(socket,810);Check.Equal(facts,await FatigueItemTests.ReadFacts(seed));
            now+=1000;
            await FatigueItemTests.RejectGameplayWrite(seed);
            try
            {
                await LocalEntryTests.Send(socket,507,Use,803);Check.Bytes(Rejected,(await LocalEntryTests.ReadExpected(socket,1,507,803)).Body);
                await Barrier(socket,811);Check.Equal(facts,await FatigueItemTests.ReadFacts(seed));
                Check.True(LocalItemRules.SameAssets(committed,await seed.AssetsStore.ReadAssetsAsync(fixture.Account,default)));
            }
            finally{await seed.ExecuteMySqlAsync("DROP TRIGGER reject_fatigue");}
            await LocalEntryTests.Send(socket,507,Use,804);await Projection(socket,804,true,76,1);fixture.Sync();
            Check.Equal((ushort)80,fixture.Account.Selected!.Gameplay.Progression.Fatigue);Check.Equal(1u,Count(fixture.Assets));
        }
        await using(var fixture=await TcpFixture.Create(seed,()=>now))
        {
            using var socket=await fixture.Open(deadline.Token);using var cancel=deadline.Token.Register(socket.Dispose);
            Check.Equal((ushort)80,fixture.Account.Selected!.Gameplay.Progression.Fatigue);Check.Equal(1u,Count(fixture.Assets));
            // A new connection has no immediate-replay marker; saved cooldown still rejects the old request.
            string facts=await FatigueItemTests.ReadFacts(seed);await LocalEntryTests.Send(socket,507,Use,804);
            Check.Bytes(Rejected,(await LocalEntryTests.ReadExpected(socket,1,507,804)).Body);await Barrier(socket,812);
            Check.Equal(facts,await FatigueItemTests.ReadFacts(seed));
            var remaining=LocalItemRules.All(fixture.Assets).Single();
            Check.Equal(original.InstanceId,remaining.InstanceId);Check.Equal((ushort)65,remaining.Slot);
            now+=1000;await LocalEntryTests.Send(socket,507,Use,805);await Projection(socket,805,true,46,0);fixture.Sync();
            Check.Equal((ushort)110,fixture.Account.Selected!.Gameplay.Progression.Fatigue);Check.Equal(0u,Count(fixture.Assets));
            facts=await FatigueItemTests.ReadFacts(seed);
            await LocalEntryTests.Send(socket,507,Use,805);await Projection(socket,805,false,46,0);
            Check.Equal(facts,await FatigueItemTests.ReadFacts(seed));
            var malformed=Use.ToArray();malformed[2]=255;await LocalEntryTests.Send(socket,507,malformed,806);
            Check.Equal(0,await socket.ReceiveAsync(new byte[1],SocketFlags.None,deadline.Token));
            Check.Equal(facts,await FatigueItemTests.ReadFacts(seed));
        }
    }
}
