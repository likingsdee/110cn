using System.Collections.Immutable;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Diagnostics;
using Serve100.Infrastructure.Storage;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class RevivalMigrationTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Revival independent native death6 ACK4 state4 and currency153 vectors",Wire);
        yield return("Revival deadline is monotonic and only current cycle can expire",Deadline);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Revival late request returns without spending and recovery denies all town interactions",LateRequest);
        yield return("Revival full-health manual TCP return keeps durable revision and awaits real town confirmation",AliveReturn);
        yield return("Revival level100 real TCP town recovery restores mastery after actor rebuild without awarding or saving again",()=>AliveReturnCore(true));
        yield return("Revival real MySQL death coin rollback replay and replacement owner retain facts",Storage);
        yield return("Revival real TCP exact death revive replay and idle production clock return",Tcp);
        yield return("Revival countdown coin MySQL purchase rollback replay scene and balance gates",CountdownCoinStorage);
        yield return("Revival countdown coin real TCP captured purchase wallet then revive",CountdownCoinTcp);
    }
    private static Task Wire()
    {
        var death=LocalRevivalPackets.ReadDeath(Convert.FromHexString("BB021C010000"));
        Check.Equal((ushort)699,death.X);Check.Equal((ushort)284,death.Y);Check.Equal((ushort)0,death.Related);
        Check.Equal((ushort)14,LocalRevivalPackets.ReadRevive([14,0]));
        Check.Throws<ProtocolException>(()=>LocalRevivalPackets.ReadDeath(new byte[7]));
        Check.Throws<ProtocolException>(()=>LocalRevivalPackets.ReadRevive(new byte[1]));
        Check.Bytes([1,14,0,0],LocalRevivalPackets.Accepted(14));Check.Bytes([14,0,0,0],LocalRevivalPackets.State(14,false));
        Check.Bytes([14,0,1,0],LocalRevivalPackets.State(14,true));Check.Bytes([0,0,0],LocalRevivalPackets.Rejected());
        var expected=new byte[156];Convert.FromHexString("00010001000100000009000000").CopyTo(expected,0);
        Check.Bytes(expected,LocalRevivalPackets.Coin(9));return Task.CompletedTask;
    }
    private static Task Deadline()
    {
        var run=new LocalDungeonState(Guid.NewGuid(),1,14,LocalDungeonPhase.Ready,2,[])
        {RunId=Guid.NewGuid(),DeathCycle=1,Death=new(699,284,0,500,"full input")};
        Check.True(!LocalRevivalRules.Due(run,10499,1000));Check.True(LocalRevivalRules.Due(run,10500,1000));
        Check.True(!LocalRevivalRules.Due(run,499,1000));Check.True(!LocalRevivalRules.Due(run with {Death=null},50000,1000));
        return Task.CompletedTask;
    }
    private static readonly LocalQuestDefinition RecoveryQuest=LocalQuestCatalog.Parse(100,LocalGameplayRulesTests.MeetNpc);
    private sealed record Seed(byte? State=null,bool Quests=false,long Coin=10,long Cera=0,Guid? RunId=null,bool Mastery=false) : SessionCommand;
    private sealed class Templates : ILocalCharacterTemplates
    {
        public LocalCharacterTemplate? Get(byte job)
        {
            var stats=ImmutableDictionary.CreateBuilder<string,long>();
            foreach(string key in new[]{"strength","vitality","intelligence","spirit","fire_resistance","water_resistance","dark_resistance","light_resistance","inventory_limit","hp_regen_speed","mp_regen_speed","move_speed","attack_speed","cast_speed","hit_recovery","jump_power","weight"})stats[key]=0;
            stats["hp_max"]=200;stats["mp_max"]=90;return new(job,new(stats.ToImmutable()),new string('A',64));
        }
    }
    private sealed class FixtureExecutor(MySqlStateStore store,Func<long>? clock=null,ILocalCommerceCatalog? commerce=null,TimeProvider? timeProvider=null) : ICommandExecutor
    {
        private readonly ICommandExecutor _inner=new LocalRevivalExecutor(store,new LocalAssetsExecutor(store,new LocalEntryExecutor(store,new Templates())),clock);
        public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is not Seed seed)return commerce is null?await _inner.ExecuteAsync(command,context,token)
                :await new LocalCommerceExecutor(store,commerce,new CoinTemplates(),_inner,timeProvider:timeProvider).ExecuteAsync(command,context,token);
            var account=context.Snapshot.Get<LocalAccountSnapshot>()!;
            var assets=await store.ReadAssetsAsync(account,token);
            var profile=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=200,Mp=90}};
            if(seed.Mastery)profile=profile with {Progression=profile.Progression with {Experience=5319353723UL,
                ExperiencePresentation=new(5317313722UL,[1000000UL,1040000UL,1081600UL])}};
            if(seed.Quests)profile=profile with {Quests=LocalQuestState.Empty with
                {Active=LocalQuestState.Empty.Active.Add(100,new(RecoveryQuest.Hash,[1],ImmutableHashSet<string>.Empty)),
                 Cleared=LocalQuestState.Empty.Cleared.Add(101,1)}};
            var next=account.Selected! with {Gameplay=profile,State=seed.State??account.Selected.State,
                Level=seed.Mastery?(byte)100:account.Selected.Level};
            var weapon=new LocalItemTemplate(100,LocalItemKind.Weapon,9,64,12,1,45,1,ushort.MaxValue,new string('A',64)){WornSlotIsNative=true,WeaponQualification=LocalWeaponQualification.None};
            // Seed this revival fixture's exact starting wallet, independently of creation policy.
            var changed=LocalAssetMutations.PlanChange(account,assets,[],[new(weapon,1,new(1234567,45))],new(Coin:seed.Coin-assets.Coin,Cera:seed.Cera-assets.Cera));
            var write=await store.PrepareGameplayChangeAsync(account,assets,next,changed,token);
            var room=new LocalDungeonRoom(0,1,58548,[]);
            var run=new LocalDungeonState(account.OwnerGuid,account.Epoch,next.Id,LocalDungeonPhase.Ready,2,[3],
                new(3,1,0,0,1,room){ResourceHash=new string('A',64)},7)
                {RunId=seed.RunId??Guid.Parse("12345678-1234-1234-1234-123456789abc"),Room=room,InitializedRooms=ImmutableHashSet.Create((room.X,room.Y))};
            return new("Fixture",Prepared:new SeedWrite(write,run));
        }
    }
    private static async Task LateRequest()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var store=new MySqlStateStore(lease);await store.InitializeLocalEntryAsync(default);
        long ticks=Stopwatch.GetTimestamp();
        await using var session=new GameSession(8,new FixtureExecutor(store,()=>ticks));
        foreach(SessionCommand command in new SessionCommand[]{new LocalLoginCommand(),new LocalListCommand(),new LocalCreateCommand(0,"迟到复活"),
            new LocalSelectCommand(0),new LocalTownSyncCommand(),new LocalTownSyncCommand(),new Seed()})await session.SubmitAsync(command);
        ushort id=session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Id;
        await session.SubmitAsync(new LocalPlayerDeathCommand(699,284,0));ticks+=11*Stopwatch.Frequency;
        Check.Equal("Returned",(await session.SubmitAsync(new LocalCoinRevivalCommand(id))).Status);
        Check.Equal(10L,session.Snapshot.Get<LocalAssetsSnapshot>()!.Coin);
        var account=session.Snapshot.Get<LocalAccountSnapshot>()!;var recovery=session.Snapshot.Get<LocalTownRecovery>()!;
        Check.True(recovery.Current(account));Check.True(!LocalAssetsRules.CanMove(account,LocalDungeonState.Empty,recovery));
        var move=new LocalAssetMove(60,0,9,100,0,3,12,0,0,uint.MaxValue,0,0);
        Check.Equal("Rejected",(await session.SubmitAsync(new LocalAssetsMoveCommand(move))).Status);
        Check.Equal(0,session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Worn.Length);
        Check.True((await session.SubmitAsync(new LocalTownRecoveryConfirmedCommand())).Outcome is LocalTownRecoveryOutcome {Restored:true});
        Check.Equal("Moved",(await session.SubmitAsync(new LocalAssetsMoveCommand(move))).Status);
    }
    private sealed class SeedWrite(IPreparedLocalAssetsWrite write,LocalDungeonState run) : IPreparedCommandEffect
    {
        public CommandEffect Success { get; }=new("Fixture",new LocalRevivalOutcome(LocalRevivalStatus.Revived,write.ProposedAccount,write.ProposedAssets,run,true));
        public CommandEffect? Commit(){write.Commit();return null;}
        public void Dispose()=>write.Dispose();
    }
    private static async Task Storage()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var store=new MySqlStateStore(lease);await store.InitializeLocalEntryAsync(default);
        await using var session=new GameSession(8,new FixtureExecutor(store));
        await session.SubmitAsync(new LocalLoginCommand());await session.SubmitAsync(new LocalListCommand());
        await session.SubmitAsync(new LocalCreateCommand(0,"复活验收"));await session.SubmitAsync(new LocalSelectCommand(0));
        await session.SubmitAsync(new LocalTownSyncCommand());await session.SubmitAsync(new LocalTownSyncCommand());
        await session.SubmitAsync(new Seed());
        var before=session.Snapshot.Get<LocalAccountSnapshot>()!;ushort target=before.Selected!.Id;
        var dead=await session.SubmitAsync(new LocalPlayerDeathCommand(699,284,0));Check.Equal("Dead",dead.Status);
        var run=session.Snapshot.Get<LocalDungeonState>()!;long started=run.Death!.Started;
        Check.Equal(0U,session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Progression.Hp);
        var repeat=await session.SubmitAsync(new LocalPlayerDeathCommand(699,284,0));Check.Equal("Replay",repeat.Status);
        Check.Equal(started,session.Snapshot.Get<LocalDungeonState>()!.Death!.Started);
        Check.Equal("Rejected",(await session.SubmitAsync(new LocalPlayerDeathCommand(700,284,0))).Status);
        Check.Equal("Rejected",(await session.SubmitAsync(new LocalCoinRevivalCommand(checked((ushort)(target+1))))).Status);
        Check.Equal("Ignored",(await session.SubmitAsync(new LocalDeathExpiryCommand(Guid.NewGuid(),run.DeathCycle))).Status);
        var account=session.Snapshot.Get<LocalAccountSnapshot>()!;var assets=session.Snapshot.Get<LocalAssetsSnapshot>()!;
        var beforeDiscard=await ReadFacts(database,target);
        using(var candidate=await store.PrepareGameplayChangeAsync(account,assets,account.Selected!,assets with {Coin=9},default))
        {
            Check.Equal(9L,candidate.ProposedAssets.Coin);
            Check.Equal(beforeDiscard.Revision+1,candidate.ProposedAccount.Selected!.Revision);
            Check.Equal(beforeDiscard,await ReadFacts(database,target)); // An independent session cannot see prepared rows.
        }
        Check.Equal(beforeDiscard,await ReadFacts(database,target));
        Check.Equal(10L,(await store.ReadAssetsAsync(account,default)).Coin);
        Check.Equal("Revived",(await session.SubmitAsync(new LocalCoinRevivalCommand(target))).Status);
        Check.Equal(9L,session.Snapshot.Get<LocalAssetsSnapshot>()!.Coin);
        Check.Equal(200U,session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Progression.Hp);
        Check.Equal(90U,session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Progression.Mp);
        var revived=await ReadFacts(database,target);
        Check.Equal("Replay",(await session.SubmitAsync(new LocalCoinRevivalCommand(target))).Status);
        Check.Equal(revived,await ReadFacts(database,target));
        Check.Equal(9L,session.Snapshot.Get<LocalAssetsSnapshot>()!.Coin);
        Check.Equal(2,session.Snapshot.Get<LocalAssetsSnapshot>()!.Receipts.Count);
        var old=session.Snapshot.Get<LocalAccountSnapshot>()!;
        await database.Factory.ClearPoolAsync();
        var cold=new MySqlStateStore(lease);
        await using var replacement=new GameSession(4,new LocalEntryExecutor(cold,new Templates()));
        await replacement.SubmitAsync(new LocalLoginCommand());await replacement.SubmitAsync(new LocalListCommand());await replacement.SubmitAsync(new LocalSelectCommand(0));
        var saved=replacement.Snapshot.Get<LocalAccountSnapshot>()!;
        Check.Equal(200U,saved.Selected!.Gameplay.Progression.Hp);
        Check.Equal(90U,saved.Selected.Gameplay.Progression.Mp);
        var restored=await cold.ReadAssetsAsync(saved,default);
        Check.Equal(9L,restored.Coin);
        Check.True(LocalItemRules.SameAssets(session.Snapshot.Get<LocalAssetsSnapshot>()!,restored));
        Check.True(saved.OwnerGuid!=old.OwnerGuid);
        Check.True(saved.Epoch>old.Epoch);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>await cold.ReadAssetsAsync(old,default));
    }
    private sealed class FixtureLifecycle(MySqlStateStore store,byte? state=null,bool quests=false,bool mastery=false) : IConnectionLifecycle
    {
        public async ValueTask OpenedAsync(TransportKind transport,RouteContext context,CancellationToken token)
        {
            if(transport!=TransportKind.Game)return;
            foreach(SessionCommand command in new SessionCommand[]{new LocalLoginCommand(),new LocalListCommand(),new LocalCreateCommand(0,"时钟验收"),new LocalSelectCommand(0),new LocalTownSyncCommand(),new LocalTownSyncCommand(),new Seed(state)})
                await context.Session.SubmitAsync(command is Seed?new Seed(state,quests,Mastery:mastery):command,token);
        }
        public async ValueTask ClosedAsync(TransportKind transport,GameSession session)
        {if(transport==TransportKind.Game)await store.ReleaseOwnerAsync(session.Id,default);}
    }
    private static async Task Tcp()
    {
        string folder=Path.Combine(Program.Work,"revival-tcp-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var store=new MySqlStateStore(lease);await store.InitializeLocalEntryAsync(default);
        await using var sink=new JsonLinesDiagnosticSink(Path.Combine(folder,"frames.jsonl"));
        using var entry=new LocalEntryModule(store,[1],()=>0);
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(LocalRevivalModule.Routes(LocalAssetsModule.Routes(entry.Routes()),new LocalGameplayRulesTests.QuestCatalog(RecoveryQuest)),false),sink,NullLogger.Instance,
            ()=>new GameSession(8,new FixtureExecutor(store)),new LocalDeathLifecycle(new FixtureLifecycle(store,quests:true)),nativePartyNotices:true);
        await server.StartAsync();using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
        await socket.ConnectAsync(IPAddress.Loopback,server.GamePort);
        await LocalEntryTests.Send(socket,40,Convert.FromHexString("BB021C010000"),50);
        Check.Bytes([1,0,0,0],(await LocalEntryTests.ReadExpected(socket,0,32,50)).Body);
        await LocalEntryTests.Send(socket,41,[1,0],51);
        Check.Bytes([1,1,0,0],(await LocalEntryTests.ReadExpected(socket,1,41,51)).Body);
        Check.Bytes([1,0,1,0],(await LocalEntryTests.ReadExpected(socket,0,32,51)).Body);
        Check.Bytes(LocalRevivalPackets.Coin(9),(await LocalEntryTests.ReadExpected(socket,0,14,51)).Body);
        await LocalEntryTests.Send(socket,41,[1,0],52);
        Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,1,41,52)).Body);
        var watch=Stopwatch.StartNew();await LocalEntryTests.Send(socket,40,Convert.FromHexString("BC021C010000"),53);
        await LocalEntryTests.ReadExpected(socket,0,32,53);
        // No client42, heartbeat or synthetic tick is sent. Read waits for the
        // actual lifecycle timer, including native idle expiry and teardown.
        var area=await ReadClockPacket(socket);
        Check.Equal((ushort)23,area.Opcode);Check.True(watch.Elapsed>=TimeSpan.FromSeconds(9.9));
        var town=await LocalEntryTests.Read(socket);Check.Equal((ushort)24,town.Opcode);
        Check.Equal((byte)0,town.Body[^1]);
        await LocalEntryTests.Send(socket,42,[],58); // Native timeout may follow the server's clock.
        Check.Bytes(area.Body,(await LocalEntryTests.ReadExpected(socket,0,23,58)).Body);
        Check.Bytes(town.Body,(await LocalEntryTests.ReadExpected(socket,0,24,58)).Body);
        Check.True(!socket.Poll(200000,SelectMode.SelectRead)); // No fabricated C35 or premature rebind.
        var move=new PacketWriter(28).U8(0).U16(9).U32(100).U32(0).U8(3).U16(12).U32(0).U32(0).U32(uint.MaxValue).U8(0).U8(0).Bytes();
        await LocalEntryTests.Send(socket,19,move,56);
        Check.Equal((byte)0,(await LocalEntryTests.ReadExpected(socket,1,19,56)).Body[0]);
        await LocalEntryTests.Send(socket,35,Convert.FromHexString("BB021C01056400"),54);
        await LocalEntryTests.ReadExpected(socket,0,2,54);await LocalEntryTests.ReadExpected(socket,0,2,54);
        // GameplayPackets restores mileage immediately after N53; this
        // synthetic account has zero balance, cashshop and today's mileage.
        foreach(ushort opcode in new ushort[]{13,14,53,413,13,13,13,2,13,13,105,14,14,14,97,19})
        {
            var restored=await LocalEntryTests.ReadExpected(socket,0,opcode,54);
            if(opcode==413)Check.Bytes(new byte[13],restored.Body);
        }
        Check.Bytes([1,0,0,0,100,0,1,0,0,0],(await LocalEntryTests.ReadExpected(socket,0,561,54)).Body);
        Check.Bytes([6,0,0,0,8,21,16,1,32,100],(await LocalEntryTests.ReadExpected(socket,0,21,54)).Body);
        var cleared=await LocalEntryTests.ReadExpected(socket,0,356,0);
        Check.True(cleared.Compressed);Check.Equal((byte)1,cleared.Raw[15]);
        using(var input=new MemoryStream(cleared.Body,false))
        using(var zlib=new System.IO.Compression.ZLibStream(input,System.IO.Compression.CompressionMode.Decompress))
        using(var output=new MemoryStream())
        {
            zlib.CopyTo(output);var expected=new byte[30004];BinaryPrimitives.WriteUInt32LittleEndian(expected,30000);expected[105]=1;
            Check.Bytes(expected,output.ToArray());
        }
        await LocalEntryTests.ReadExpected(socket,0,120,54);
        await LocalEntryTests.Send(socket,35,Convert.FromHexString("BC021C01056400"),55);
        Check.True(!socket.Poll(200000,SelectMode.SelectRead)); // Repeated native position does not replace assets again.
    }
    private static Task AliveReturn()=>AliveReturnCore(false);
    private static async Task AliveReturnCore(bool mastery)
    {
        string folder=Path.Combine(Program.Work,"alive-return-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var store=new MySqlStateStore(lease);await store.InitializeLocalEntryAsync(default);
        await using var sink=new JsonLinesDiagnosticSink(Path.Combine(folder,"frames.jsonl"));
        using var entry=new LocalEntryModule(store,[1],()=>0);
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(LocalRevivalModule.Routes(LocalAssetsModule.Routes(entry.Routes())),false),sink,NullLogger.Instance,
            ()=>new GameSession(8,new FixtureExecutor(store)),new LocalDeathLifecycle(new FixtureLifecycle(store,0,mastery:mastery)),nativePartyNotices:true);
        await server.StartAsync();using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
        await socket.ConnectAsync(IPAddress.Loopback,server.GamePort);
        // The rejected alive revive is a processed-request barrier for lifecycle seeding.
        await LocalEntryTests.Send(socket,41,[1,0],60);
        Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,1,41,60)).Body);
        var before=await ReadFacts(database,1);Check.Equal(0L,before.State);
        await LocalEntryTests.Send(socket,42,[],61);
        await LocalEntryTests.ReadExpected(socket,0,23,61);
        Check.Equal((byte)0,(await LocalEntryTests.ReadExpected(socket,0,24,61)).Body[^1]);
        Check.Equal(before,await ReadFacts(database,1));
        await LocalEntryTests.Send(socket,42,[],65);
        await LocalEntryTests.ReadExpected(socket,0,23,65);await LocalEntryTests.ReadExpected(socket,0,24,65);
        Check.Equal(before,await ReadFacts(database,1));
        var move=new PacketWriter(28).U8(0).U16(9).U32(100).U32(0).U8(3).U16(12).U32(0).U32(0).U32(uint.MaxValue).U8(0).U8(0).Bytes();
        await LocalEntryTests.Send(socket,19,move,62);
        Check.Equal((byte)0,(await LocalEntryTests.ReadExpected(socket,1,19,62)).Body[0]);
        Check.Equal(before,await ReadFacts(database,1));
        await LocalEntryTests.Send(socket,35,Convert.FromHexString("BB021C01056400"),63);
        var townActor=await LocalEntryTests.ReadExpected(socket,0,2,63);
        if(mastery)
        {
            Check.Equal(2U,BinaryPrimitives.ReadUInt32LittleEndian(townActor.Body.AsSpan(^32)));
            Check.Equal(1UL,BinaryPrimitives.ReadUInt64LittleEndian(townActor.Body.AsSpan(^28)));
        }
        await LocalEntryTests.ReadExpected(socket,0,2,63);
        // The same complete town restoration includes N413 even when every
        // mileage field is zero; retain every surrounding restoration frame.
        foreach(ushort opcode in new ushort[]{13,14,53,413,13,13,13,2,13,13,105,14,14,14,97,19})
        {
            var restored=await LocalEntryTests.ReadExpected(socket,0,opcode,63);
            if(opcode==413)Check.Bytes(new byte[13],restored.Body);
        }
        if(mastery)
        {
            // The final N37 must match the baseline already installed by Mode0.
            var restored=await LocalEntryTests.ReadExpected(socket,0,37,63);
            Check.Equal(91,restored.Body.Length);
            Check.Equal(5317313722UL,BinaryPrimitives.ReadUInt64LittleEndian(restored.Body.AsSpan(1)));
            Check.Equal(2U,BinaryPrimitives.ReadUInt32LittleEndian(restored.Body.AsSpan(59)));
            Check.Equal(1UL,BinaryPrimitives.ReadUInt64LittleEndian(restored.Body.AsSpan(63)));
        }
        await LocalEntryTests.ReadExpected(socket,0,120,63);
        var restoredFacts=await ReadFacts(database,1);
        // The first real position report moves450/234 to699/284 and saves
        // exactly that revision; the mastery projection performs no write.
        Check.Equal(before with {Revision=before.Revision+1},restoredFacts);
        await LocalEntryTests.Send(socket,35,Convert.FromHexString("BB021C01056400"),66);
        await LocalEntryTests.Send(socket,41,[1,0],67);
        // The rejection is a real TCP processing barrier: duplicate35 sends no
        // extra actor/progression frames and neither request changes the save.
        Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,1,41,67)).Body);
        Check.Equal(restoredFacts,await ReadFacts(database,1));
        await LocalEntryTests.Send(socket,19,move,64);
        Check.Equal((byte)1,(await LocalEntryTests.ReadExpected(socket,1,19,64)).Body[0]);
    }
    private sealed record RevivalFacts(long Revision,long State,long Gold,long Coin,long Cera,long AssetRevision,
        string StatsHex,string GameplayHex,string ReceiptsHex);

    private static async Task<RevivalFacts> ReadFacts(MySqlTestDatabase database,ushort id)
    {
        await using var db=await database.Factory.OpenAsync(default,dedicated:true);
        using var command=db.CreateCommand();
        command.CommandText="""
            SELECT c.revision,c.state,c.gold,c.coin,a.cera,a.asset_revision,
                   HEX(c.stats_json),HEX(c.gameplay_json),HEX(r.receipts_json)
            FROM local_entry_characters c
            JOIN local_entry_accounts a ON a.account=c.account
            JOIN local_character_receipts r ON r.character_id=c.id
            WHERE c.id=@id
            """;
        command.Parameters.AddWithValue("@id",id);
        await using var row=await command.ExecuteReaderAsync();
        Check.True(await row.ReadAsync());
        return new(row.GetInt64(0),row.GetInt64(1),row.GetInt64(2),row.GetInt64(3),row.GetInt64(4),row.GetInt64(5),
            row.GetString(6),row.GetString(7),row.GetString(8));
    }
    private static async Task<WirePacket> ReadClockPacket(Socket socket)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(13));
        async Task Exact(Memory<byte> bytes)
        {int count=0;while(count<bytes.Length){int read=await socket.ReceiveAsync(bytes[count..],SocketFlags.None,timeout.Token);if(read==0)throw new EndOfStreamException();count+=read;}}
        byte[] header=new byte[16];await Exact(header);
        int length=BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(3));Check.True(length is >=16 and <=65536);
        byte[] raw=new byte[length];header.CopyTo(raw,0);await Exact(raw.AsMemory(16));
        return PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient);
    }
}
