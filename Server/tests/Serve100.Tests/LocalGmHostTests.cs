using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

// Independent ASCII bridge vectors over real loopback TCP. Client UI remains NOT_OBSERVED.
internal static partial class LocalGmHostTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("GM launch readiness exposes explicit local account permission and disables nonlocal entry",LaunchReadiness);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("GM offline mail CLI persists intent and later online owner delivers exactly once",OfflineMail);
        yield return("GM launcher mail pipe selected target cold readback replay and conflict",LauncherMail);
        yield return("GM mail reaches dungeon, other role and character list through current MySQL owner", MailOutsideTown);
        yield return("GM real TCP item projection unknown text class rejection and reconnect retain committed UID",Items);
        yield return("GM real TCP forbidden and invalid owner never prepare resources or write player facts",Forbidden);
        yield return("GM real TCP quest clear projects complete flags without reward or unrelated task changes",QuestClear);
        yield return("GM special direct grants TCP project avatar pet artifact containers and real creature serial",SpecialItems);
        yield return("GM APC real TCP spawn defaults repeated requests and explicit rejection feedback",Apc);
        yield return("Teleport potion237 real TCP consumes once projects committed location replays and rejects cooldown",TeleportPotion);
        yield return("Aura teleport237 real TCP moves without consuming potion and replays one committed position",TeleportAura);
    }
    private static async Task LaunchReadiness()
    {
        await using var server = new TcpServer(new() { ChannelPort = 0, GamePort = 0 }, new RouteRegistry([]),
            new MemorySink(), NullLogger.Instance);
        await server.StartAsync();
        string root=Path.Combine(Program.Work,"gm launch readiness");Directory.CreateDirectory(Path.Combine(root,"runtime"));
        foreach(var (local,enabled,expected) in new[]{(true,false,false),(true,true,true),(false,true,false)})
        {
            await ClientLaunchPreparation.WriteReadyAsync(root,server,local,default,"test-run",localGmCommands:enabled);
            using var ready=JsonDocument.Parse(await File.ReadAllTextAsync(ClientLaunchPreparation.ReadyPath(root)));
            Check.Equal(expected,ready.RootElement.GetProperty("LocalGmCommands").GetBoolean());
            Check.Equal(server.GamePort,ready.RootElement.GetProperty("GamePort").GetInt32());
        }
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("GM actual PVF mailbox twelve shared materials and ordinary categories claim merge replay and switch",ActualMailMatrix);
        yield return("GM actual PVF dynamic item preparation carries weight and persists TCP grant without bypassing rejection",ActualResources);
        yield return("GM special actual PVF dynamic direct grants prepare full products and project three categories",ActualSpecialItems);
        yield return("GM actual PVF broad acquisition grants teleport111 title recipe emblem rune and timed special details",ActualBroadItems);
    }
    private sealed record BootstrapSeed : SessionCommand;
    private sealed record SeedOutcome(LocalGmGameTests.Fixture Fixture) : IModuleOutcome
    {public string Status=>"SyntheticGmTcpSeed";public ImmutableArray<IModuleState> StateChanges=>Fixture.Run is {} run
        ?[Fixture.Account,Fixture.Assets,run,new LocalDungeonActorSpace(Fixture.Account.OwnerGuid,500)]:[Fixture.Account,Fixture.Assets];}
    private sealed class DelegatingExecutor : ICommandExecutor
    {
        public LocalGmGameTests.Fixture Fixture=null!;public ICommandExecutor Inner=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is BootstrapSeed?ValueTask.FromResult(new CommandEffect("SyntheticGmTcpSeed",new SeedOutcome(Fixture))):Inner.ExecuteAsync(command,context,token);
    }
    private sealed class ObservedStore(ILocalAssetsStore inner) : ILocalAssetsStore
    {
        public int PreparedWrites;
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>inner.ReadAssetsAsync(expected,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
        {Interlocked.Increment(ref PreparedWrites);return inner.PrepareAssetsAsync(expected,before,next,token);}
        public ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)
        {Interlocked.Increment(ref PreparedWrites);return inner.PrepareGameplayChangeAsync(expected,before,character,next,token);}
        public ValueTask<IPreparedLocalAssetsWrite> PrepareTeleportAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalTeleportPlan plan,CancellationToken token)
        {Interlocked.Increment(ref PreparedWrites);return inner.PrepareTeleportAsync(expected,before,plan,token);}
    }
    private sealed class Harness : IAsyncDisposable
    {
        public required LocalGmGameTests.Fixture Fixture;public required GameSession Owner;public required ObservedStore Store;
        public required TcpServer Server;public required MemorySink Sink;public int ResourcePreparations;
        public required bool OwnsFixture;
        public LocalPvfItemTemplates? Items;public LocalPlayerMailPolicy? Carrying;
        public static async Task<Harness> New(LocalGmPolicy policy,ILocalQuestCatalog? quests=null,
            Func<LocalGmGameTests.Fixture,Task>? seed=null,LocalGmGameTests.Fixture? existing=null,bool invalidOwner=false,
            PvfResourceProvider? resources=null,long weight=1000,Func<uint,LocalGiftSpecialProduct?>? specialItems=null,bool specialResources=false,
            Func<uint,LocalGmApcDefinition?>? apcs=null,Action<uint>? prepareApc=null,
            ILocalTeleportCatalog? teleports=null,ILocalTownRoutes? teleportTowns=null)
        {
            var executor=new DelegatingExecutor();var owner=new GameSession(8,executor);
            LocalGmGameTests.Fixture? fixture = null;
            bool ownsFixture = existing is null;
            try
            {
                var items=resources is null?null:new LocalPvfItemTemplates(resources);
                var commerce=specialResources?new LocalCommerceCatalog(resources!):null;
                specialItems??=commerce is null?null:commerce.FindGmSpecialItem;
                var carrying=resources is null?null:new LocalPlayerMailPolicy(resources,items!);
                carrying?.Prepare([]); // Gold limits only; the requested item is first prepared by the production handler.
                fixture=existing is null?await LocalGmGameTests.NewMySql(owner.Id,carrying,weight):await Restore(existing,owner.Id,carrying);
                if(seed is not null)await seed(fixture);
                var store=new ObservedStore(fixture.AssetsStore);quests??=new LocalGameplayRulesTests.QuestCatalog();
                executor.Inner=items is null?fixture.Executor(quests,policy,store,specialItems:specialItems,apcs:apcs)
                    :new LocalGmExecutor(store,quests,items.GetGm,policy,new FoundationExecutor(),specialItems);executor.Fixture=fixture;
                if(teleports is not null)executor.Inner=new LocalTeleportExecutor(store,teleports,teleportTowns!,executor.Inner);
                if(invalidOwner)fixture.Account=fixture.Account with {OwnerGuid=Guid.NewGuid()};
                await owner.SubmitAsync(new BootstrapSeed());
                var sink=new MemorySink();Harness? harness=null;
                var gm=items is not null?new LocalGmModule(policy,quests,items,carrying!,commerce):new LocalGmModule(policy,quests,id=>
                {
                    Interlocked.Increment(ref harness!.ResourcePreparations);
                    if(id!=110&&specialItems?.Invoke(id) is null)throw new InvalidDataException("Synthetic PVF has no requested item template");
                },prepareApc);
                var server=new TcpServer(new(){ChannelPort=0,GamePort=0},new RouteRegistry(gm.Routes().Concat(teleports is null?[]:LocalTeleportModule.Routes())),sink,NullLogger.Instance,()=>owner);
                harness=new(){Fixture=fixture,Owner=owner,Store=store,Server=server,Sink=sink,Items=items,Carrying=carrying,OwnsFixture=ownsFixture};
                try{await server.StartAsync();return harness;}catch{await server.DisposeAsync();throw;}
            }
            catch
            {
                try { await owner.DisposeAsync(); }
                finally { if (ownsFixture && fixture is not null) await fixture.DisposeAsync(); }
                throw;
            }
        }
        public async Task<Socket> Connect()
        {
            var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
            try{await socket.ConnectAsync(IPAddress.Loopback,Server.GamePort);await Check.Eventually(()=>Sink.Count("Connected")>0);return socket;}
            catch{socket.Dispose();throw;}
        }
        public Task Dispatched(ushort sequence,string? outcome=null)=>Check.Eventually(()=>Sink.Traces.Any(t=>t.Opcode==176
            &&t.Payload?.Sequence==sequence&&t.Outcome==(outcome??"DispatchCompleted")));
        public async ValueTask DisposeAsync()
        {
            try { await Server.DisposeAsync(); }
            finally
            {
                try { await Owner.DisposeAsync(); }
                finally { if (OwnsFixture) await Fixture.DisposeAsync(); }
            }
        }
    }
    private static async Task<LocalGmGameTests.Fixture> Restore(LocalGmGameTests.Fixture existing,Guid owner,ILocalAssetCarryPolicy? carrying=null)
    {
        var store=await ColdStore(existing,carrying);LocalAccountSnapshot account;
        using(var write=await store.PrepareLoginAsync(owner,default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default))
        {write.Commit();account=write.Proposed;}
        return new(){Path="",EntryStore=store,Account=account,Assets=await store.ReadAssetsAsync(account,default),
            Database=existing.Database,Lease=existing.Lease};
    }
    private static byte[] Body(string text)
    {
        // SourceDeclared local bridge v1, encoded independently of LocalGmPackets.Text.
        byte[] value=Encoding.ASCII.GetBytes(text);byte[] body=new byte[4+value.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(body,checked((uint)value.Length));value.CopyTo(body,4);return body;
    }
    private static Task Send(Socket socket,string text,ushort sequence,byte packetClass=1)
        =>CounterTests.Write(socket,PacketCodec.EncodeGame(PacketDirection.ClientToServer,packetClass,176,sequence,Body(text)));
    private static async Task NoReply(Socket socket)
    {
        using var deadline=new CancellationTokenSource(150);
        await Check.ThrowsAsync<OperationCanceledException>(async()=>await socket.ReceiveAsync(new byte[1],SocketFlags.None,deadline.Token));
    }
    private static async Task AssertItemProjection(Socket socket,ushort sequence,uint count,uint template=110,ushort slot=3)
    {
        var bag=await LocalEntryTests.ReadExpected(socket,0,14,sequence);
        Check.Equal(156,bag.Body.Length);
        Check.Bytes(new PacketWriter().U8(0).U16(1).U16(slot).U32(template).U32(count).Bytes(),bag.Body[..13]);
        await NoReply(socket);
    }
    private static async Task Items()
    {
        await using var first=await Harness.New(new LocalGmPolicy(["local"]));using var socket=await first.Connect();
        var fixture=first.Fixture;await Send(socket,"//item 110 2",40);await AssertItemProjection(socket,40,2);await first.Dispatched(40);
        Check.Equal(1,first.ResourcePreparations);Check.Equal(1,first.Store.PreparedWrites);Check.Equal(2L,await Scalar(fixture,"SELECT SUM(count) FROM local_item_assets"));
        string uid=await Text(fixture,"SELECT instance_id FROM local_item_assets");Check.Equal(32,uid.Length);
        Check.True(uid!=new string('0',32));Check.Equal(119L,await Scalar(fixture,"SELECT length(raw119) FROM local_item_assets"));
        string facts=await Facts(fixture);
        await Send(socket,"//unknown-command",41);await first.Dispatched(41,"LocalGmRejected");await NoReply(socket);
        Check.Equal(facts,await Facts(fixture));Check.Equal(1,first.ResourcePreparations);Check.Equal(1,first.Store.PreparedWrites);
        await Send(socket,"//item 999",42);await first.Dispatched(42,"LocalGmResourceRejected");await NoReply(socket);
        Check.Equal(facts,await Facts(fixture));Check.Equal(2,first.ResourcePreparations);Check.Equal(1,first.Store.PreparedWrites);
        await Send(socket,"//item 110",43,packetClass:0);await first.Dispatched(43,"UnsupportedOpcode");await NoReply(socket);
        Check.Equal(facts,await Facts(fixture));Check.Equal(2,first.ResourcePreparations);Check.Equal(1,first.Store.PreparedWrites);
        // A succeeding second grant proves all three rejections left this TCP owner usable.
        await Send(socket,"//item 110",44);await AssertItemProjection(socket,44,3);await first.Dispatched(44);
        Check.Equal(3L,await Scalar(fixture,"SELECT SUM(count) FROM local_item_assets"));Check.Equal(uid,await Text(fixture,"SELECT instance_id FROM local_item_assets"));
        Check.True(first.Sink.Traces.Where(t=>t.Outcome=="Sent").All(t=>t.Opcode!=176&&t.Class==0));
        int channel=first.Server.ChannelPort,game=first.Server.GamePort;await first.Server.StopAsync();Check.Equal(0,first.Server.ActiveConnections);
        await first.Owner.Completion;Check.True(!first.Owner.Snapshot.Active);Bind(channel);Bind(game);
        var cold=await ColdStore(fixture);var account=await cold.ReadLocalEntryAsync(first.Owner.Id,fixture.Account.Epoch,default);
        var assets=await cold.ReadAssetsAsync(account,default);Check.Equal(3u,assets.Items.Single().Count);Check.Equal(uid,assets.Items.Single().InstanceId.ToString("N"));
        Check.Equal(2,assets.Receipts.Count);
        await using var restored=await Harness.New(new LocalGmPolicy(["local"]),existing:fixture);using var reconnect=await restored.Connect();
        Check.Equal(3u,restored.Owner.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Single().Count);
        await Send(reconnect,"//item 110",45);await AssertItemProjection(reconnect,45,4);await restored.Dispatched(45);
        Check.Equal(uid,await Text(fixture,"SELECT instance_id FROM local_item_assets"));Check.Equal(4L,await Scalar(fixture,"SELECT SUM(count) FROM local_item_assets"));
        var reconnected=restored.Owner.Snapshot.Get<LocalAccountSnapshot>()!;
        Check.Equal(restored.Owner.Id,reconnected.OwnerGuid);Check.True(reconnected.OwnerGuid!=account.OwnerGuid);
        Check.Equal(account.Epoch+1,reconnected.Epoch);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>await cold.ReadAssetsAsync(account,default));
    }
    private static async Task Forbidden()
    {
        await using var disabled=await Harness.New(new LocalGmPolicy([]));using var socket=await disabled.Connect();string facts=await Facts(disabled.Fixture);
        foreach(ushort sequence in new ushort[]{50,51})
        {await Send(socket,"//item 110",sequence);await disabled.Dispatched(sequence,"LocalGmForbidden");await NoReply(socket);}
        Check.Equal(0,disabled.ResourcePreparations);Check.Equal(0,disabled.Store.PreparedWrites);Check.Equal(facts,await Facts(disabled.Fixture));
        Check.True(disabled.Owner.Snapshot.Active);Check.Equal(0,disabled.Sink.Count("Sent"));
        await using var invalid=await Harness.New(new LocalGmPolicy(["local"]),invalidOwner:true);using var stale=await invalid.Connect();facts=await Facts(invalid.Fixture);
        await Send(stale,"//item 110",52);await invalid.Dispatched(52,"LocalGmLeaseLost");
        using(var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(5)))Check.Equal(0,await stale.ReceiveAsync(new byte[1],SocketFlags.None,deadline.Token));
        Check.Equal(0,invalid.ResourcePreparations);Check.Equal(0,invalid.Store.PreparedWrites);Check.Equal(facts,await Facts(invalid.Fixture));
        await invalid.Owner.Completion;Check.True(!invalid.Owner.Snapshot.Active);
    }
    private static async Task ActualResources()
    {
        // Full-only, explicitly configured read-only PVF and a disposable MySQL schema.
        using var effective=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        await using var h=await Harness.New(new LocalGmPolicy(["local"]),resources:resources);
        Check.True(h.Items!.Get(3330) is null);
        // Weight is a single authoritative resource scalar resolved on demand; the mail
        // attachment permission still comes only from the handler's prepared snapshot.
        Check.Equal(0L,h.Carrying!.ItemWeight(3330));Check.True(h.Carrying.Attachment(3330) is null);
        using var socket=await h.Connect();await Send(socket,"//item 3330 11",70);
        await AssertItemProjection(socket,70,11,3330,121);await h.Dispatched(70,"LocalGmGranted");
        Check.Equal(0L,h.Carrying!.ItemWeight(3330));Check.Equal(LocalItemKind.Stackable,h.Items.Get(3330)!.Kind);
        Check.Equal("E6E3CFA04083C3DCBEE5B6B02665FA093CCF4965F0AC7F20A4F9F06EE71AE943",h.Items.Get(3330)!.ResourceHash);
        Check.Equal(LocalMailAttachmentRule.Unsupported,h.Carrying.Attachment(3330)!.Rule);
        const string itemFilter=" FROM local_item_assets WHERE json_extract(CONVERT(template_json USING utf8mb4),'$.TemplateId')=3330";
        Check.Equal(1,h.Store.PreparedWrites);Check.Equal(11L,await Scalar(h.Fixture,"SELECT SUM(count)"+itemFilter));
        string uid=await Text(h.Fixture,"SELECT instance_id"+itemFilter);string facts=await Facts(h.Fixture);
        await Send(socket,"//item 2147483647",71);await h.Dispatched(71,"LocalGmResourceRejected");await NoReply(socket);
        Check.Equal(facts,await Facts(h.Fixture));Check.Equal(1,h.Store.PreparedWrites);
        Check.True(h.Items.Get(2147483647) is null);Check.Throws<InvalidDataException>(()=>h.Carrying.ItemWeight(2147483647));
        var account=h.Owner.Snapshot.Get<LocalAccountSnapshot>()!;int channel=h.Server.ChannelPort,game=h.Server.GamePort;
        await h.Server.StopAsync();await h.Owner.Completion;Bind(channel);Bind(game);
        var cold=await ColdStore(h.Fixture,h.Carrying);var saved=await cold.ReadLocalEntryAsync(h.Owner.Id,account.Epoch,default);
        var assets=await cold.ReadAssetsAsync(saved,default);var item=assets.Items.Single();
        Check.Equal(3330u,item.Template.TemplateId);Check.Equal(11u,item.Count);Check.Equal(uid,item.InstanceId.ToString("N"));Check.Equal(1,assets.Receipts.Count);

        await using(var forbidden=await Harness.New(new LocalGmPolicy([]),resources:resources))
        {
            using var denied=await forbidden.Connect();facts=await Facts(forbidden.Fixture);
            await Send(denied,"//item 3330 11",72);await forbidden.Dispatched(72,"LocalGmForbidden");await NoReply(denied);
            Check.Equal(facts,await Facts(forbidden.Fixture));Check.Equal(0,forbidden.Store.PreparedWrites);Check.Equal(0,forbidden.Sink.Count("Sent"));
            Check.True(forbidden.Items!.Get(3330) is null);
            Check.Equal(0L,forbidden.Carrying!.ItemWeight(3330));Check.True(forbidden.Carrying.Attachment(3330) is null);
        }
        await using(var heavy=await Harness.New(new LocalGmPolicy(["local"]),resources:resources,weight:0))
        {
            using var capped=await heavy.Connect();facts=await Facts(heavy.Fixture);
            await Send(capped,"//item 1107",73);await heavy.Dispatched(73,"LocalGmRejected");await NoReply(capped);
            Check.Equal(20L,heavy.Carrying!.ItemWeight(1107));Check.True(heavy.Items!.Get(1107) is not null);
            Check.True(heavy.Sink.Traces.Any(t=>t.Outcome=="LocalGmRejected"&&t.Detail?.Contains("Carried inventory weight would exceed the character limit",StringComparison.Ordinal)==true));
            Check.Equal(facts,await Facts(heavy.Fixture));Check.Equal(0,heavy.Store.PreparedWrites);Check.Equal(0,heavy.Sink.Count("Sent"));
        }
    }
    private static async Task QuestClear()
    {
        var q=LocalQuestCatalog.Parse(100,LocalGameplayRulesTests.MeetNpc) with {Materials=[new(110,2)],Rewards=[new(110,5)],AwakeningAward=new(0,0)};
        var other=LocalQuestCatalog.Parse(101,LocalGameplayRulesTests.MeetNpc);var old=LocalQuestCatalog.Parse(77,LocalGameplayRulesTests.MeetNpc);
        var catalog=new LocalGameplayRulesTests.QuestCatalog(q,other,old);
        await using var h=await Harness.New(new LocalGmPolicy(["local"]),catalog,async fixture=>
        {
            var state=new LocalQuestState(ImmutableDictionary<ushort,LocalActiveQuest>.Empty
                .Add(100,new(q.Hash,[1],ImmutableHashSet<string>.Empty)).Add(101,new(other.Hash,[1],ImmutableHashSet<string>.Empty)),
                ImmutableDictionary<ushort,byte>.Empty.Add(77,2));
            var character=fixture.Account.Selected! with {Gameplay=fixture.Account.Selected!.Gameplay with {Quests=state}};
            var item=new LocalItemTemplate(110,LocalItemKind.Stackable,65,120,ushort.MaxValue,5,0,1,1,new('A',64));
            await fixture.Save(character,LocalAssetMutations.PlanGrant(fixture.Account,fixture.Assets,new LocalAssetGrant(item,2,new(0,0))));
        });
        using var socket=await h.Connect();var original=h.Fixture.Account.Selected!;string uid=await Text(h.Fixture,"SELECT instance_id FROM local_item_assets");
        await Send(socket,"//questclear2 100",60);
        Check.Bytes([1,0,0,0,101,0,1,0,0,0],(await LocalEntryTests.ReadExpected(socket,0,561,60)).Body);
        await LocalEntryTests.ReadExpected(socket,0,21,60);
        var clear=await LocalEntryTests.ReadExpected(socket,0,356,0);Check.True(clear.Compressed);byte[] profile=Compression.Expand(clear.Body);
        Check.Equal(30004,profile.Length);Check.Equal(30000u,BinaryPrimitives.ReadUInt32LittleEndian(profile));
        Check.Equal((byte)1,profile[4+100]);Check.Equal((byte)2,profile[4+77]);Check.True(profile.Skip(4).Where((_,i)=>i is not (77 or 100)).All(b=>b==0));
        await h.Dispatched(60);await NoReply(socket);Check.Equal(1,h.Store.PreparedWrites);Check.Equal(0,h.ResourcePreparations);
        Check.Equal(1L,await Scalar(h.Fixture,"SELECT CAST(json_extract(CONVERT(gameplay_json USING utf8mb4),'$.Quests.Cleared.\"100\"') AS UNSIGNED) FROM local_entry_characters"));
        Check.Equal(0L,await Scalar(h.Fixture,"SELECT CAST(json_extract(CONVERT(gameplay_json USING utf8mb4),'$.Progression.Experience') AS UNSIGNED) FROM local_entry_characters"));
        Check.Equal(2L,await Scalar(h.Fixture,"SELECT SUM(count) FROM local_item_assets"));Check.Equal(uid,await Text(h.Fixture,"SELECT instance_id FROM local_item_assets"));
        var account=h.Owner.Snapshot.Get<LocalAccountSnapshot>()!;Check.Equal(original.Gameplay.Progression,account.Selected!.Gameplay.Progression);
        Check.Equal(original.Level,account.Selected.Level);Check.True(account.Selected.Gameplay.Quests.Active.ContainsKey(101));
        Check.True(!h.Owner.Snapshot.Get<LocalAssetsSnapshot>()!.Receipts.ContainsKey("quest:100"));string facts=await Facts(h.Fixture);
        await Send(socket,"//questclear2 100",61);await h.Dispatched(61,"LocalGmUnchanged");await NoReply(socket);
        await Send(socket,"//questclear2 999",62);await h.Dispatched(62,"LocalGmRejected");await NoReply(socket);
        Check.Equal(facts,await Facts(h.Fixture));Check.Equal(1,h.Store.PreparedWrites);Check.Equal(0,h.ResourcePreparations);
        Check.True(h.Sink.Traces.Where(t=>t.Outcome=="Sent").All(t=>t.Class==0&&t.Opcode!=176));
        var cold=await ColdStore(h.Fixture);var saved=await cold.ReadLocalEntryAsync(h.Owner.Id,account.Epoch,default);
        Check.Equal((byte)1,saved.Selected!.Gameplay.Quests.Cleared[100]);Check.Equal((byte)2,saved.Selected.Gameplay.Quests.Cleared[77]);
        Check.Equal(original.Gameplay.Progression,saved.Selected.Gameplay.Progression);
    }
    private static void Bind(int port)
    {using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);socket.Bind(new IPEndPoint(IPAddress.Loopback,port));}
    private static async Task<MySqlStateStore> ColdStore(LocalGmGameTests.Fixture fixture, ILocalAssetCarryPolicy? carrying = null)
    {
        await fixture.Database!.Factory.ClearPoolAsync();
        var store = new MySqlStateStore(fixture.Lease!);
        if (carrying is not null) store.BindAssetCarryPolicy(carrying);
        return store;
    }
    private static async Task<object> Query(LocalGmGameTests.Fixture fixture, string sql)
    {
        await using var db = await fixture.OpenMySqlAsync();
        using var command = db.CreateCommand();
        command.CommandText = sql;
        return await command.ExecuteScalarAsync() ?? throw new InvalidDataException("Expected a durable MySQL fact");
    }
    private static async Task<long> Scalar(LocalGmGameTests.Fixture fixture, string sql) => Convert.ToInt64(await Query(fixture, sql));
    private static async Task<string> Text(LocalGmGameTests.Fixture fixture, string sql)
        => new UTF8Encoding(false, true).GetString((byte[])await Query(fixture, sql));
    private static async Task<string> Facts(LocalGmGameTests.Fixture fixture)
    {
        await using var db = await fixture.OpenMySqlAsync();
        await using var read = await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, isReadOnly: true);
        var tables = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var table in MySqlSchemaDefinition.ForModule("local-entry"))
        {
            using var command = db.CreateCommand();
            command.Transaction = read;
            command.CommandText = "SELECT * FROM " + table.Name;
            await using var reader = await command.ExecuteReaderAsync();
            var rows = new List<string>();
            while (await reader.ReadAsync())
            {
                var values = new object[reader.FieldCount];
                reader.GetValues(values);
                rows.Add(JsonSerializer.Serialize(values));
            }
            rows.Sort(StringComparer.Ordinal);
            tables.Add(table.Name, rows);
        }
        return JsonSerializer.Serialize(tables);
    }
}
