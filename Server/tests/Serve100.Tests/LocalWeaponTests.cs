using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Diagnostics;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalWeaponTests
{
    private const uint Template=0x11223344,Quality=0x01234567;
    private static readonly Guid Instance=Guid.Parse("11223344-5566-7788-99aa-bbccddeeff00");
    private static readonly byte[] SavedCore=Convert.FromHexString("0C004433221167452301002D00"+new string('0',212));
    private static readonly byte[] SavedActorRow=Convert.FromHexString("0C4433221167452301002D00"+new string('0',112)+"0400000000000000");
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Weapon plain native slot12 independent row and roster actor projections",Wire);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Weapon MySQL duplicate instance and invalid durability preserve stored data and wear qualification",Constraints);
        yield return("Weapon real TCP town dungeon replacement and restart retain one saved instance",Tcp);
    }
    private static Task Wire()
    {
        var stats=new byte[92];stats[84]=100;
        var view=new LocalCharacterView(1,"WEAPON",0,3,0,1,stats,true,Weapon:new(Template,Quality,51));
        byte[] expected=Convert.FromHexString("0C4433221167452301003300"+new string('0',112)+"0400000000000000");
        Check.Equal(76,expected.Length);
        foreach(var pair in new[]{(Body:LocalEntryPackets.Mode1(view,true),Mode:(byte)1,Offset:129),
            (Body:LocalEntryPackets.Mode3(view),Mode:(byte)3,Offset:121)})
        {
            Check.Bytes(expected,pair.Body[pair.Offset..(pair.Offset+76)]);
            var parsed=LocalEntryTests.WalkActor(pair.Body,pair.Mode);Check.Equal(1,parsed.Wear.Count);Check.Equal(Template,parsed.Wear[12]);
        }
        Check.Equal(0,LocalEntryTests.WalkActor(LocalEntryPackets.Mode1(view),1).Wear.Count);
        var appearance=LocalEntryTests.WalkActor(LocalEntryPackets.Mode0(view),0);
        Check.Equal(Template,appearance.Wear[12]);Check.True(appearance.Wear.Where(p=>p.Key!=12).All(p=>p.Value==uint.MaxValue));
        byte[] roster=LocalEntryPackets.Roster([view,view with {Id=2,Name="SECOND",Weapon=null}]);
        int summary=15+2+4+6+2+3+2;
        Check.Equal((byte)1,roster[summary]);Check.Equal((byte)12,roster[summary+1]);
        Check.Equal(Template,BinaryPrimitives.ReadUInt32LittleEndian(roster.AsSpan(summary+2)));
        Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(roster.AsSpan(summary+1+19+68)));
        Check.True(LocalEntryPackets.Roster(Enumerable.Range(1,32).Select(i=>view with
            {Id=(ushort)i,Name="ABCDEFGHIJKLMNOPQRSTUVWXYZ"+i.ToString("D4")}).ToArray()).Length>4096);
        Check.Throws<ProtocolException>(()=>LocalEntryPackets.Mode3(view with {Weapon=new(0,Quality,45)}));
        Check.Throws<ProtocolException>(()=>LocalEntryPackets.Mode3(view with {Weapon=new(Template,999_999_999,45)}));
        var weapon=new LocalEquippedWeapon(Instance,Template,Quality,45,45,3,1,new string('A',64));
        Check.True(weapon.IsValidFor(0,3));Check.True(!weapon.IsValidFor(0,1));Check.True(!weapon.IsValidFor(1,3));
        Check.True(!(weapon with {Durability=46}).IsValidFor(0,3));Check.True(!(weapon with {InstanceId=Guid.Empty}).IsValidFor(0,3));
        return Task.CompletedTask;
    }
    private static async Task<ushort> Seed(MySqlStateStore store,string name)
    {
        var state=await MySqlLocalEntryTests.Roster(store,Guid.NewGuid());
        state=MySqlLocalEntryTests.Commit(await store.PrepareCreateAsync(state,name,new LocalEntryTests.SyntheticTemplates().Get(0)!,1,default));
        await store.ReleaseOwnerAsync(state.OwnerGuid,default);
        return state.Characters.Single(character=>character.Name==name).Id;
    }
    private static async Task Grant(MySqlTestDatabase database,ushort id,bool registerUid=true,bool verifyQualification=false)
    {
        await using var db=await database.Factory.OpenAsync(default,dedicated:true);
        await using var transaction=await db.BeginTransactionAsync();
        using var command=db.CreateCommand();command.Transaction=transaction;
        command.CommandText="UPDATE local_entry_characters SET level=3,town=38,area=2,revision=revision+1 WHERE id=@id";
        command.Parameters.AddWithValue("@id",id);
        Check.Equal(1,await command.ExecuteNonQueryAsync());
        if(registerUid)
        {
            command.CommandText="INSERT INTO local_asset_uid_registry(uid) VALUES(@uid)";
            command.Parameters.AddWithValue("@uid",Convert.FromHexString(Instance.ToString("N")));
            Check.Equal(1,await command.ExecuteNonQueryAsync());
        }
        command.CommandText="""
            INSERT INTO local_weapon_assets(character_id,instance_id,template_id,quality_seed,durability,maximum_durability,
                minimum_level,usable_jobs,resource_hash,location,slot,raw119,weapon_qualification_json)
            VALUES(@id,@instance,@template,@quality,45,45,3,1,@hash,3,12,@raw,@qualification)
            """;
        command.Parameters.AddWithValue("@instance",Encoding.ASCII.GetBytes(Instance.ToString("N")));
        command.Parameters.AddWithValue("@template",(long)Template);
        command.Parameters.AddWithValue("@quality",(long)Quality);
        command.Parameters.AddWithValue("@hash",Encoding.ASCII.GetBytes(new string('A',64)));
        command.Parameters.AddWithValue("@raw",SavedCore);
        command.Parameters.AddWithValue("@qualification",verifyQualification
            ?JsonSerializer.SerializeToUtf8Bytes(LocalWeaponQualification.None):"null"u8.ToArray());
        Check.Equal(1,await command.ExecuteNonQueryAsync());
        await transaction.CommitAsync();
    }
    private static async Task Sql(MySqlTestDatabase database,string sql,ushort id)
    {
        await using var db=await database.Factory.OpenAsync(default,dedicated:true);
        using var command=db.CreateCommand();command.CommandText=sql;
        command.Parameters.AddWithValue("@id",id);
        Check.Equal(1,await command.ExecuteNonQueryAsync());
    }

    private static async Task ExpectSqlError(int code,string constraint,Func<Task> action)
    {
        try{await action();}
        catch(MySqlException error)
        {
            Check.Equal(code,error.Number);Check.True(error.Message.Contains(constraint,StringComparison.Ordinal));
            return;
        }
        throw new InvalidOperationException($"Expected MySQL error {code} for {constraint}");
    }

    private static async Task<string> ReadRows(MySqlTestDatabase database,string sql)
    {
        await using var db=await database.Factory.OpenAsync(default,dedicated:true);
        using var command=db.CreateCommand();command.CommandText=sql;
        await using var reader=await command.ExecuteReaderAsync();
        var rows=new List<object?[]>();
        while(await reader.ReadAsync())
        {
            var values=new object?[reader.FieldCount];
            for(int i=0;i<values.Length;i++)values[i]=reader.IsDBNull(i)?null:reader.GetValue(i);
            rows.Add(values);
        }
        return JsonSerializer.Serialize(rows);
    }

    private static Task<string> CharacterFacts(MySqlTestDatabase database)=>ReadRows(database,
        "SELECT id,level,town,area,revision,stats_json,gameplay_json FROM local_entry_characters ORDER BY id");
    private static Task<string> WeaponFacts(MySqlTestDatabase database)=>ReadRows(database,"""
        SELECT w.character_id,w.instance_id,w.template_id,w.quality_seed,w.durability,w.maximum_durability,
               w.minimum_level,w.usable_jobs,w.resource_hash,w.location,w.slot,w.raw119,w.attributes_json,w.detail,
               w.weapon_qualification_json,u.uid
        FROM local_weapon_assets w LEFT JOIN local_asset_uid_registry u ON u.uid=UNHEX(w.instance_id)
        ORDER BY w.instance_id
        """);

    private static void AssertWeapon(LocalWeaponAsset row,byte location=3,ushort slot=12)
    {
        Check.Equal(Instance,row.Weapon.InstanceId);Check.Equal(Template,row.Weapon.TemplateId);
        Check.Equal(Quality,row.Weapon.QualitySeed);Check.Equal((ushort)45,row.Weapon.Durability);
        Check.Equal((ushort)45,row.Weapon.MaximumDurability);Check.Equal((byte)3,row.Weapon.MinimumLevel);
        Check.Equal((ushort)1,row.Weapon.UsableJobs);
        Check.Equal(location,row.Location);Check.Equal(slot,row.Slot);
        Check.Bytes(SavedCore,row.Raw119.ToArray());Check.True(row.Detail.IsEmpty);
    }

    private static void AssertMode1Weapon(byte[] body)
    {
        var actor=LocalEntryTests.WalkActor(body,1);
        Check.Equal(1,actor.Wear.Count);Check.Equal(Template,actor.Wear[12]);
        Check.Bytes(SavedActorRow,body[129..205]);
    }

    private static async Task Constraints()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var store=new MySqlStateStore(lease);await store.InitializeLocalEntryAsync(default);
        ushort id=await Seed(store,"WEAPON");
        ushort other=await Seed(store,"SECOND");
        await Grant(database,id,verifyQualification:true);
        string characters=await CharacterFacts(database),weapon=await WeaponFacts(database);

        // The second role has an empty worn slot, so only the existing UID can conflict.
        await ExpectSqlError(1062,"PRIMARY",()=>Grant(database,other,registerUid:false));
        Check.Equal(characters,await CharacterFacts(database));Check.Equal(weapon,await WeaponFacts(database));
        await ExpectSqlError(3819,"local_weapon_assets_chk_15",
            ()=>Sql(database,"UPDATE local_weapon_assets SET durability=46 WHERE character_id=@id",id));
        Check.Equal(characters,await CharacterFacts(database));Check.Equal(weapon,await WeaponFacts(database));

        await Sql(database,"UPDATE local_entry_characters SET level=1 WHERE id=@id",id);
        await database.Factory.ClearPoolAsync();
        var cold=new MySqlStateStore(lease);
        await using var owner=new GameSession(8,new LocalAssetsExecutor(cold,new LocalEntryExecutor(cold,new LocalEntryTests.SyntheticTemplates())));
        await owner.SubmitAsync(new LocalLoginCommand());await owner.SubmitAsync(new LocalListCommand());
        await owner.SubmitAsync(new LocalSelectCommand(0));await owner.SubmitAsync(new LocalTownSyncCommand(true));await owner.SubmitAsync(new LocalTownSyncCommand());
        var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;
        var character=account.Selected!;
        Check.Equal(id,character.Id);Check.Equal((byte)1,character.Level);Check.Equal(Instance,character.Weapon!.InstanceId);
        Check.True(!character.Weapon.IsValidFor(character.Job,character.Level));
        Check.True(character.Weapon.Qualification.Allows(character.Job,character.Gameplay.Skills));
        AssertWeapon((await cold.ReadAssetsAsync(account,default)).Weapons.Single());
        AssertMode1Weapon(LocalEntryPackets.Mode1(LocalEntryModule.View(character),true));
        Check.Equal(weapon,await WeaponFacts(database));

        var unequip=new LocalAssetMove(40,3,12,Template,0,0,9,0,0,uint.MaxValue,0,0);
        var removed=(LocalAssetsOutcome)(await owner.SubmitAsync(new LocalAssetsMoveCommand(unequip))).Outcome!;
        Check.Equal(LocalAssetsStatus.Moved,removed.Result);Check.True(removed.Account.Selected!.Weapon is null);
        AssertWeapon((await cold.ReadAssetsAsync(removed.Account,default)).Weapons.Single(),0,9);
        characters=await CharacterFacts(database);weapon=await WeaponFacts(database);
        var equip=new LocalAssetMove(41,0,9,Template,0,3,12,0,0,uint.MaxValue,0,0);
        var refused=(LocalAssetsOutcome)(await owner.SubmitAsync(new LocalAssetsMoveCommand(equip))).Outcome!;
        Check.Equal(LocalAssetsStatus.Rejected,refused.Result);
        Check.Equal("Asset does not fit destination category, capacity or wearer",refused.Reason);
        Check.Equal(characters,await CharacterFacts(database));Check.Equal(weapon,await WeaponFacts(database));
    }
    private static async Task<WirePacket> Until(Socket socket,byte cls,ushort op)
    {for(int i=0;i<25;i++){var p=await LocalEntryTests.Read(socket);if(p.Class==cls && p.Opcode==op)return p;}throw new IOException("Expected weapon scene packet is absent");}
    private static async Task EnterTown(Socket socket)
    {
        await LocalEntryTests.Send(socket,4,[0,0],10);await LocalEntryTests.ReadExpected(socket,1,4,10);await LocalEntryTests.ReadExpected(socket,0,1378,10);
        await LocalEntryTests.Send(socket,143,Convert.FromHexString("002400000001"),11);
        await Until(socket,0,2); // actor mode0
        var binding=await Until(socket,0,2);Check.Equal(0,LocalEntryTests.WalkActor(binding.Body,1).Wear.Count);
        await Until(socket,0,24);
        await LocalEntryTests.Send(socket,120,[],12);await LocalEntryTests.ReadExpected(socket,1,120,12);
        AssertMode1Weapon((await LocalEntryTests.ReadExpected(socket,0,2,12)).Body);
    }
    private static async Task Tcp()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        ushort id;
        string weapon;
        MySqlStorageState prior;
        await using(var lease=await MySqlLocalEntryTests.Activate(database))
        {
            var store=new MySqlStateStore(lease);await store.InitializeLocalEntryAsync(default);
            id=await Seed(store,"WEAPON");
            await Grant(database,id);
            weapon=await WeaponFacts(database);
            prior=await StorageState(database);
            await using var first=await TcpFixture.Create(store);

            using var old=await first.Open();await LocalEntryTests.List(old);await EnterTown(old);var retired=first.Account;
            var retiredSession=first.Owner;
            using var socket=await first.Open();await LocalEntryTests.List(socket);await EnterTown(socket);
            Check.True(first.Account.OwnerGuid!=retired.OwnerGuid && first.Account.Epoch>retired.Epoch);
            Check.True(retiredSession.Completion.IsCompleted && !retiredSession.Snapshot.Active);
            await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>await store.ReadLocalEntryAsync(retired.OwnerGuid,retired.Epoch,default));
            // Selection now enters the home room. The preserved Gran entrance
            // is reached through the real room-return request before selecting.
            await LocalEntryTests.Send(socket,1418,[],19);await LocalEntryTests.ReadExpected(socket,1,1418,19);
            var area=await LocalEntryTests.ReadExpected(socket,0,23,19);
            Check.Equal((uint)38,BinaryPrimitives.ReadUInt32LittleEndian(area.Body.AsSpan(2)));Check.Equal((byte)2,area.Body[6]);
            var town=await LocalEntryTests.ReadExpected(socket,0,24,19);Check.Equal((byte)38,town.Body[0]);Check.Equal((byte)2,town.Body[1]);
            await LocalEntryTests.Send(socket,15,new byte[4],20);await Until(socket,0,27);
            var entry=new byte[21];entry[0]=3;entry[9]=255;entry[10]=255;
            await LocalEntryTests.Send(socket,16,entry,21);
            bool full=false;
            for(int i=0;i<11;i++)
            {
                var packet=await LocalEntryTests.Read(socket);
                if(packet.Class==0 && packet.Opcode==2 && packet.Body[0]==1)
                {
                    var actor=LocalEntryTests.WalkActor(packet.Body,1);
                    if(actor.Wear.Count==1)
                    {Check.Equal(Template,actor.Wear[12]);Check.Bytes(SavedActorRow,packet.Body[129..205]);full=true;}
                }
            }
            Check.True(full,"Dungeon full actor omitted the stored weapon");
            await LocalEntryTests.Send(socket,37,new byte[8],22);await Until(socket,0,3);
            Check.Equal(Instance,first.Account.Selected!.Weapon!.InstanceId);
            Check.Equal(Instance,(await store.ReadLocalEntryAsync(first.Account.OwnerGuid,first.Account.Epoch,default)).Selected!.Weapon!.InstanceId);
            AssertWeapon((await store.ReadAssetsAsync(first.Account,default)).Weapons.Single());
            Check.Equal(weapon,await WeaponFacts(database));
        }
        await AssertReleased(database);
        await database.Factory.ClearPoolAsync();
        await using(var lease=await MySqlWriteLease.AcquireAsync(database.Factory,prior.DatabaseId,default,
            expectedModules:prior.Modules,expectedGeneration:prior.WriterGeneration))
        {
            Check.Equal(prior.WriterGeneration+1,lease.Generation);
            var current=await StorageState(database);
            Check.Equal(prior.DatabaseId,current.DatabaseId);Check.Equal(lease.Generation,current.WriterGeneration);
            var store=new MySqlStateStore(lease);
            await using var restarted=await TcpFixture.Create(store);using var after=await restarted.Open();
            await LocalEntryTests.List(after);await EnterTown(after);
            Check.Equal(id,restarted.Account.Selected!.Id);Check.Equal(Instance,restarted.Account.Selected.Weapon!.InstanceId);
            AssertWeapon((await store.ReadAssetsAsync(restarted.Account,default)).Weapons.Single());
            Check.Equal(weapon,await WeaponFacts(database));
        }
        await AssertReleased(database);
    }

    private static async Task<MySqlStorageState> StorageState(MySqlTestDatabase database)
    {
        await using var db=await database.Factory.OpenAsync(default,dedicated:true);
        return await MySqlSchemaMigrations.ReadStateAsync(db,null,"",default)
            ?? throw new InvalidOperationException("Missing the weapon fixture storage state");
    }
    private static async Task AssertReleased(MySqlTestDatabase database)
    {
        await using var db=await database.Factory.OpenAsync(default,dedicated:true);
        using var command=db.CreateCommand();
        command.CommandText="SELECT IS_USED_LOCK(@lock),(SELECT COUNT(*) FROM local_entry_accounts WHERE owner IS NULL)";
        command.Parameters.AddWithValue("@lock",MySqlSchemaMigrations.LockName(database.Factory));
        await using var row=await command.ExecuteReaderAsync();
        Check.True(await row.ReadAsync());Check.True(row.IsDBNull(0));Check.Equal(1L,row.GetInt64(1));
    }

    // These are the same synthetic Gran room, entrance, and dungeon inputs as the legacy TCP fixture.
    private const string Town="""
        [area]
        0 `synthetic/outdoor.map`
        [need level]
        1
        `[normal]`
        [/area]
        [area]
        1 `synthetic/seria_room.map`
        [need level]
        1
        `[gate]` 450 234
        [/area]
        [area]
        2 `synthetic/entrance.map`
        [need level]
        1
        `[dungeon gate]` 2
        [/area]
        """;
    private const string Outdoor="[town movable area]\n10 196 90 142 38 2 622 196 0 0 38 1\n[/town movable area]";
    private const string Room="[town movable area]\n858 103 30 300 38 0 433 311 0 0 -1 -1\n[/town movable area]";
    private const string Entrance="[town movable area]\n1 193 80 160 -1 -1 1040 157 90 185 38 0\n[/town movable area]";
    private sealed class Catalog:ILocalDungeonCatalog
    {
        public ImmutableArray<uint> Available(int gate,byte level)=>gate==2 && level>=1 ? [3U] : [];
        public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>Available(gate,level).Contains(id)
            ? new(3,1,0,3,0,new(0,1,58548,[new(1,5,0),new(2,5,3)])) : null;
    }

    private sealed class TcpFixture:IAsyncDisposable
    {
        private readonly ConcurrentQueue<GameSession> sessions=new();
        public required TcpServer Server {get;init;}
        public required LocalEntryModule Module {get;init;}
        public required JsonLinesDiagnosticSink Sink {get;init;}
        public GameSession Owner=>sessions.Last(session=>session.Snapshot.Get<LocalAccountSnapshot>() is not null);
        public LocalAccountSnapshot Account=>Owner.Snapshot.Get<LocalAccountSnapshot>()!;

        public static async Task<TcpFixture> Create(MySqlStateStore store)
        {
            string directory=Path.Combine(Program.Work,"weapon-tcp-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var sink=new JsonLinesDiagnosticSink(Path.Combine(directory,"frames.jsonl"));
            var routes=LocalTownRoutes.Parse(Town,Outdoor,Room,Entrance);
            var catalog=new Catalog();
            var templates=new LocalEntryTests.SyntheticTemplates();
            TcpServer? server=null;TcpFixture? fixture=null;
            var module=new LocalEntryModule(store,Encoding.UTF8.GetBytes("[server]\n0\n19 `#ch.19` 22 `synthetic`\n[/server]\n"),()=>server!.GamePort);
            server=new(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(module.Routes(),false),sink,NullLogger.Instance,
                ()=>
                {
                    var session=new GameSession(8,new ChannelEntryExecutor(new LocalDungeonExecutor(store,routes,catalog,
                        new LocalEntryExecutor(store,templates,routes))));
                    fixture!.sessions.Enqueue(session);
                    return session;
                },module);
            fixture=new(){Server=server,Module=module,Sink=sink};
            try{await server.StartAsync();return fixture;}
            catch{await fixture.DisposeAsync();throw;}
        }
        public async Task<Socket> Open()
        {
            var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
            try
            {
                await socket.ConnectAsync(IPAddress.Loopback,Server.GamePort);
                await LocalEntryTests.ReadLogin(socket,Server.GamePort);
                return socket;
            }
            catch{socket.Dispose();throw;}
        }
        public async ValueTask DisposeAsync()
        {
            try{await Server.DisposeAsync();}
            finally{Module.Dispose();await Sink.DisposeAsync();}
            Check.True(sessions.All(session=>session.Completion.IsCompleted && !session.Snapshot.Active));
        }
    }
}
