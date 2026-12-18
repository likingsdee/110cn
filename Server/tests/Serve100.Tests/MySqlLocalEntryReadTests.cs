using System.Collections.Immutable;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class MySqlLocalEntryReadTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("MySQL local-entry and asset reads preserve saved facts and reject stale or corrupt rows", SnapshotFacts);
        yield return ("MySQL dungeon character fence avoids roster materialization and rejects every stale identity", CharacterFence);
        yield return ("MySQL heartbeat fences the durable owner without materializing character profiles", HeartbeatFence);
        yield return ("MySQL published snapshot revision fence detects durable account and character changes", PublishedFence);
        yield return ("MySQL dungeon room count checks its owner revisions and exact receipt generation", RoomCountReceipts);
        yield return ("MySQL repeated roster reads reuse bounded profile parses and detect changed SQL bytes", ProfileReuse);
    }

    private static async Task RoomCountReceipts()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token=deadline.Token;
        await using var fixture=await MySqlTestDatabase.CreateAsync(token);
        await using var lease=await MySqlLocalEntryTests.Activate(fixture);
        var store=new MySqlStateStore(lease);
        var account=await MySqlLocalEntryTests.Roster(store,Guid.NewGuid());
        var template=new LocalCharacterTemplate(0,new(ImmutableDictionary<string,long>.Empty.Add("Hp",250)),new string('a',64));
        account=MySqlLocalEntryTests.Commit(await store.PrepareCreateAsync(account,"换房计数",template,100,token));
        account=MySqlLocalEntryTests.Commit(await store.PrepareSaveAsync(account,account with
            {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,token));
        var assets=await store.ReadAssetsAsync(account,token);
        Check.True(await store.AreDungeonCountReceiptsCurrentAsync(account,assets,token));
        Check.True(!await store.AreDungeonCountReceiptsCurrentAsync(account,assets with {ReceiptStoreSnapshot=null},token));
        var key="unverified";
        Check.True(!await store.AreDungeonCountReceiptsCurrentAsync(account,assets with
            {Receipts=assets.Receipts.Add(key,new(key,"{}","{}",assets.Revision))},token));
        foreach (var invalid in new[]{account with {Account="cloud:999"},account with {OwnerGuid=Guid.NewGuid()},
            account with {Epoch=account.Epoch+1},account with {Phase=LocalEntryPhase.CharacterList},
            account with {Selected=account.Selected! with {Revision=account.Selected.Revision+1}},account with {AssetRevision=account.AssetRevision+1}})
            Check.True(!await store.AreDungeonCountReceiptsCurrentAsync(invalid,assets,token));
        await MySqlCounterTests.ExecuteAsync(fixture.Factory,"UPDATE local_character_receipts SET receipts_json=CONCAT(receipts_json, ' ')",token);
        Check.True(!await store.AreDungeonCountReceiptsCurrentAsync(account,assets,token));
        var refreshed=await store.ReadAssetsAsync(account,assets,token);
        Check.True(await store.AreDungeonCountReceiptsCurrentAsync(account,refreshed,token));
        await MySqlCounterTests.ExecuteAsync(fixture.Factory,"UPDATE local_entry_accounts SET asset_revision=asset_revision+1",token);
        Check.True(!await store.AreDungeonCountReceiptsCurrentAsync(account,refreshed,token));
    }

    private static async Task CharacterFence()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token=deadline.Token;
        await using var fixture=await MySqlTestDatabase.CreateAsync(token);
        await using var lease=await MySqlLocalEntryTests.Activate(fixture);
        var store=new MySqlStateStore(lease);ILocalEntryStore entries=store;
        var account=await MySqlLocalEntryTests.Roster(store,Guid.NewGuid());
        var template=new LocalCharacterTemplate(0,new(ImmutableDictionary<string,long>.Empty.Add("Hp",250)),new string('a',64));
        account=MySqlLocalEntryTests.Commit(await store.PrepareCreateAsync(account,"场景栅栏",template,100,token));
        account=MySqlLocalEntryTests.Commit(await store.PrepareSaveAsync(account,account with
            {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,token));
        await entries.ValidateLocalCharacterAsync(account,token);
        foreach(var invalid in new[]{account with {Account="cloud:999"},account with {OwnerGuid=Guid.NewGuid()},
            account with {Epoch=account.Epoch+1},account with {Phase=LocalEntryPhase.CharacterList},
            account with {Selected=null},account with {Selected=account.Selected! with {Id=2}},
            account with {Selected=account.Selected! with {Revision=account.Selected.Revision+1}}})
            await Check.ThrowsAsync<LocalEntryLeaseException>(()=>entries.ValidateLocalCharacterAsync(invalid,token));
        // Same input and connection factory, API query boundary only (not wire
        // response latency). Keep the former full-read path as a local comparison.
        for(int n=0;n<5;n++){await entries.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,token);await entries.ValidateLocalCharacterAsync(account,token);}
        foreach(bool narrow in new[]{false,true})
        {
            long allocated=GC.GetTotalAllocatedBytes();var samples=new double[100];var watch=Stopwatch.StartNew();
            for(int n=0;n<samples.Length;n++)
            {
                long started=Stopwatch.GetTimestamp();
                if(narrow)await entries.ValidateLocalCharacterAsync(account,token);
                else await entries.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,token);
                samples[n]=Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            }
            allocated=GC.GetTotalAllocatedBytes()-allocated;Array.Sort(samples);
            Console.WriteLine($"Storage character-fence narrow={narrow} n=100 totalMs={watch.Elapsed.TotalMilliseconds:F3} p50={samples[49]:F3} p95={samples[94]:F3} p99={samples[98]:F3} max={samples[^1]:F3} allocatedBytes={allocated}");
        }
        var executor=new LocalEntryExecutor(new MovementReadGuard(store),new EmptyTemplates());
        var context=new CommandContext(account.OwnerGuid,new(true,0,null,
            ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),account)));
        var move=await executor.ExecuteAsync(new LocalPositionCommand(101,102,1),context,token);
        using(var prepared=move.Prepared ?? throw new InvalidOperationException("Movement was not prepared"))
        {
            Check.True(prepared.Commit() is null);
            Check.Equal(LocalEntryStatus.PositionSaved,((LocalEntryOutcome)prepared.Success.Outcome!).Status);
        }
        var moved=await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,token);
        Check.Equal((ushort)101,moved.Selected!.X);Check.Equal((ushort)102,moved.Selected.Y);
        Check.Equal(account.Selected!.Revision+1,moved.Selected.Revision);
        var stale=await executor.ExecuteAsync(new LocalPositionCommand(103,104,1),context,token);
        Check.Equal(LocalEntryStatus.LeaseLost,((LocalEntryOutcome)stale.Outcome!).Status);
        account=moved;
        await MySqlCounterTests.ExecuteAsync(fixture.Factory,"UPDATE local_entry_characters SET gameplay_json='null' WHERE id=1",token);
        await Check.ThrowsAsync<InvalidDataException>(()=>entries.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,token));
        await entries.ValidateLocalCharacterAsync(account,token);
        // Same expected snapshot must observe changes to durable facts on every query.
        await MySqlCounterTests.ExecuteAsync(fixture.Factory,"UPDATE local_entry_characters SET revision=revision+1 WHERE id=1",token);
        await Check.ThrowsAsync<LocalEntryLeaseException>(()=>entries.ValidateLocalCharacterAsync(account,token));
    }
    private sealed class MovementReadGuard(ILocalEntryStore inner):ILocalEntryStore
    {
        public Task InitializeLocalEntryAsync(CancellationToken t)=>inner.InitializeLocalEntryAsync(t);
        public Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid owner,long epoch,CancellationToken t)
            =>throw new InvalidOperationException("Movement must not reload the roster before its fully validated save");
        public Task ValidateLocalCharacterAsync(LocalAccountSnapshot expected,CancellationToken t)=>inner.ValidateLocalCharacterAsync(expected,t);
        public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner,CancellationToken t)=>inner.PrepareLoginAsync(owner,t);
        public ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot expected,string name,LocalCharacterTemplate template,uint created,CancellationToken t)
            =>inner.PrepareCreateAsync(expected,name,template,created,t);
        public ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot expected,LocalAccountSnapshot next,bool release,CancellationToken t)
            =>inner.PrepareSaveAsync(expected,next,release,t);
        public Task ReleaseOwnerAsync(Guid owner,CancellationToken t)=>inner.ReleaseOwnerAsync(owner,t);
    }
    private static async Task PublishedFence()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token=deadline.Token;
        await using var fixture=await MySqlTestDatabase.CreateAsync(token);
        await using var lease=await MySqlLocalEntryTests.Activate(fixture);
        var store=new MySqlStateStore(lease);ILocalEntryStore entries=store;
        var account=await MySqlLocalEntryTests.Roster(store,Guid.NewGuid());
        var template=new LocalCharacterTemplate(0,new(ImmutableDictionary<string,long>.Empty.Add("Hp",250)),new string('a',64));
        account=MySqlLocalEntryTests.Commit(await store.PrepareCreateAsync(account,"快照栅栏",template,100,token));
        account=MySqlLocalEntryTests.Commit(await store.PrepareSaveAsync(account,account with
            {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,token));
        Check.True(await entries.IsLocalEntryCurrentAsync(account,token));
        await MySqlCounterTests.ExecuteAsync(fixture.Factory,"UPDATE local_entry_accounts SET asset_revision=asset_revision+1",token);
        Check.True(!await entries.IsLocalEntryCurrentAsync(account,token));
        await MySqlCounterTests.ExecuteAsync(fixture.Factory,"UPDATE local_entry_characters SET revision=revision+1",token);
        Check.True(!await entries.IsLocalEntryCurrentAsync(account,token));
        account=await entries.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,token);
        Check.True(await entries.IsLocalEntryCurrentAsync(account,token));
    }

    private static async Task ProfileReuse()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        await using var lease = await MySqlLocalEntryTests.Activate(fixture);
        var store = new MySqlStateStore(lease);
        var account = await MySqlLocalEntryTests.Roster(store, Guid.NewGuid());
        var template = new LocalCharacterTemplate(0, new(ImmutableDictionary<string,long>.Empty.Add("Hp",250)), new string('a',64));
        account = MySqlLocalEntryTests.Commit(await store.PrepareCreateAsync(account, "缓存甲乙", template, 100, token));
        account = MySqlLocalEntryTests.Commit(await store.PrepareCreateAsync(account, "缓存丙丁", template with
        {
            Gameplay = LocalGameplayProfile.Empty with { ClassReplacementCount = 1 }
        }, 101, token));
        var first = await store.ReadLocalEntryAsync(account.OwnerGuid, account.Epoch, token);
        var second = await store.ReadLocalEntryAsync(account.OwnerGuid, account.Epoch, token);
        Check.True(ReferenceEquals(first.Characters[0].Gameplay, second.Characters[0].Gameplay));
        Check.True(ReferenceEquals(first.Characters[1].Gameplay, second.Characters[1].Gameplay));
        await using (var db = await fixture.Factory.OpenAsync(token))
        using (var change = db.CreateCommand())
        {
            change.CommandText = "UPDATE local_entry_characters SET gameplay_json=@json WHERE id=@id";
            change.Parameters.AddWithValue("@id", account.Characters[0].Id);
            change.Parameters.AddWithValue("@json", JsonSerializer.SerializeToUtf8Bytes(
                LocalGameplayProfile.Empty with { ClassReplacementCount = 2 }));
            await change.ExecuteNonQueryAsync(token);
        }
        var changed = await store.ReadLocalEntryAsync(account.OwnerGuid, account.Epoch, token);
        Check.Equal((byte)2, changed.Characters[0].Gameplay.ClassReplacementCount);
        Check.Equal((byte)0, first.Characters[0].Gameplay.ClassReplacementCount);
        Check.True(!ReferenceEquals(first.Characters[0].Gameplay, changed.Characters[0].Gameplay));
    }

    private static async Task HeartbeatFence()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        await using var lease = await MySqlLocalEntryTests.Activate(fixture);
        var store = new MySqlStateStore(lease);
        var roster = await MySqlLocalEntryTests.Roster(store, Guid.NewGuid());
        var template = new LocalCharacterTemplate(0, new(ImmutableDictionary<string,long>.Empty.Add("Hp",250)), new string('a',64));
        _ = MySqlLocalEntryTests.Commit(await store.PrepareCreateAsync(roster, "心跳验证", template, 100, token));
        await using var session = new GameSession(8, new LocalEntryExecutor(store, new EmptyTemplates()));
        await session.SubmitAsync(new LocalLoginCommand(), token);
        var before = session.Snapshot.Get<LocalAccountSnapshot>()!;
        for (int index = 0; index < 5; index++)
            await session.SubmitAsync(new LocalHeartbeatCommand(), token);
        var watch = Stopwatch.StartNew();
        for (int index = 0; index < 100; index++)
            await session.SubmitAsync(new LocalHeartbeatCommand(), token);
        Console.WriteLine($"Storage heartbeat100 owner queue+query ms={watch.Elapsed.TotalMilliseconds:F3}");
        await MySqlCounterTests.ExecuteAsync(fixture.Factory,
            "UPDATE local_entry_characters SET gameplay_json='null' WHERE id=1", token);
        // Full snapshot reads retain their integrity checks. A clock has no need
        // to materialize this profile and must leave the published state alone.
        await Check.ThrowsAsync<InvalidDataException>(() => store.ReadLocalEntryAsync(session.Id, before.Epoch, token));
        var heartbeat = await session.SubmitAsync(new LocalHeartbeatCommand(), token);
        Check.Equal(LocalEntryStatus.Heartbeat, ((LocalEntryOutcome)heartbeat.Outcome!).Status);
        Check.True(ReferenceEquals(before, session.Snapshot.Get<LocalAccountSnapshot>()));
        await MySqlCounterTests.ExecuteAsync(fixture.Factory,
            "UPDATE local_entry_accounts SET epoch=epoch+1 WHERE account='local'", token);
        var retired = await session.SubmitAsync(new LocalHeartbeatCommand(), token);
        Check.Equal(LocalEntryStatus.LeaseLost, ((LocalEntryOutcome)retired.Outcome!).Status);
        Check.True(ReferenceEquals(before, session.Snapshot.Get<LocalAccountSnapshot>()));
    }

    private sealed class EmptyTemplates : ILocalCharacterTemplates
    {
        public LocalCharacterTemplate? Get(byte job) => null;
    }

    private static async Task SnapshotFacts()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        var prepared = await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, ["foundation", "local-entry"], token);
        var owner = Guid.NewGuid();
        var options = new byte[372];
        options[^1] = 0x81;
        byte[] hotkeys = [0x00, 0xFF, 0x81, 0x7F];
        var weaponId = Guid.NewGuid();
        var rawWeapon = new byte[119];
        rawWeapon[^1] = 0xA5;
        byte[] detail = [0, 0xFF, 0x81];
        var template = new LocalItemTemplate(900001, LocalItemKind.Weapon, 9, 64, 12, 1, 45, 1, 1, new string('B',64))
        {
            WeaponQualification = new(true, [new(0,33)])
        };
        var itemId = Guid.NewGuid();
        var itemTemplate = new LocalItemTemplate(101, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 100, 0, 1, 1, new string('C',64));
        var receipt = new LocalRewardReceipt("fixture-receipt", "请求", "结果", 7);
        await using (var db = await fixture.Factory.OpenAsync(token))
        {
            using var seed = db.CreateCommand();
            seed.CommandText = """
                INSERT INTO local_entry_accounts(account,owner,epoch,phase,selected_id,game_options,hotkeys,asset_revision,cera,cargo_gold,cargo_capacity)
                    VALUES ('local',@owner,4,4,1,@options,@hotkeys,7,200,2147483647,20);
                INSERT INTO local_entry_characters(id,account,storage_slot,name,name_key,job,level,created,revision,
                    stats_json,resource_hash,town,area,x,y,direction,state,wire_tail,gold,coin)
                    VALUES (1,'local',0,'雪🚀',@nameKey,0,1,4294967295,9007199254740993,@stats,REPEAT('A',64),38,0,1,2,0,3,100,4294967295,123);
                INSERT INTO local_character_receipts(character_id,receipts_json) VALUES (1,@receipts);
                INSERT INTO local_character_id_sequence(account,high_water) VALUES ('local',1);
                INSERT INTO local_asset_sequences(name,next) VALUES ('pet_serial',1);
                INSERT INTO local_weapon_assets(character_id,instance_id,template_id,quality_seed,durability,maximum_durability,
                    minimum_level,usable_jobs,resource_hash,location,slot,raw119,detail)
                    VALUES (1,@weaponId,900001,123,45,45,1,1,REPEAT('B',64),3,12,@raw,@detail);
                INSERT INTO local_item_assets(character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail)
                    VALUES (1,@itemId,@itemTemplate,3,0,65,@attributes,@raw,@detail);
                INSERT INTO local_cash_purchases(account,restriction_id,period_start,count) VALUES ('local',77,42,5);
                UPDATE s9a1_storage_state SET phase='Active',write_admission_opened=1 WHERE singleton=1
                """;
            seed.Parameters.Add("@owner", MySqlDbType.VarBinary).Value = Encoding.ASCII.GetBytes(owner.ToString("N"));
            seed.Parameters.Add("@options", MySqlDbType.VarBinary).Value = options;
            seed.Parameters.Add("@hotkeys", MySqlDbType.VarBinary).Value = hotkeys;
            seed.Parameters.Add("@nameKey", MySqlDbType.VarBinary).Value = Encoding.UTF8.GetBytes("雪🚀");
            seed.Parameters.Add("@stats", MySqlDbType.LongBlob).Value = """{"Values":{"hp max":9007199254740993}}"""u8.ToArray();
            seed.Parameters.Add("@weaponId", MySqlDbType.VarBinary).Value = Encoding.ASCII.GetBytes(weaponId.ToString("N"));
            seed.Parameters.Add("@raw", MySqlDbType.VarBinary).Value = rawWeapon;
            seed.Parameters.Add("@detail", MySqlDbType.MediumBlob).Value = detail;
            seed.Parameters.Add("@itemId", MySqlDbType.VarBinary).Value = Encoding.ASCII.GetBytes(itemId.ToString("N"));
            seed.Parameters.Add("@itemTemplate", MySqlDbType.LongBlob).Value = JsonSerializer.SerializeToUtf8Bytes(itemTemplate);
            seed.Parameters.Add("@attributes", MySqlDbType.LongBlob).Value = JsonSerializer.SerializeToUtf8Bytes(new LocalItemAttributes(0,0));
            seed.Parameters.Add("@receipts", MySqlDbType.LongBlob).Value = JsonSerializer.SerializeToUtf8Bytes(
                new Dictionary<string,LocalRewardReceipt> { [receipt.Key] = receipt });
            await seed.ExecuteNonQueryAsync(token);
        }

        await using var lease = await MySqlWriteLease.AcquireAsync(fixture.Factory, prepared.DatabaseId, token);
        var store = new MySqlStateStore(lease);
        store.BindWeaponTemplates(new WeaponCatalog(template));
        var snapshot = await store.ReadLocalEntryAsync(owner, 4, token);
        Check.True(ReferenceEquals(snapshot.Characters.Single(), snapshot.Selected));
        Check.Equal("雪🚀", snapshot.Selected!.Name);
        Check.Equal(uint.MaxValue, snapshot.Selected.Created);
        Check.Equal(9007199254740993L, snapshot.Selected.Revision);
        Check.Equal(9007199254740993L, snapshot.Selected.Stats.Get("hp max"));
        Check.True(snapshot.Selected.RoomReturnPoint is null);
        Check.Equal(weaponId, snapshot.Selected.Weapon!.InstanceId);
        Check.Equal(template.WeaponQualification, snapshot.Selected.Weapon.Qualification);
        var worn = snapshot.Selected.Worn.Single();
        Check.True(rawWeapon.SequenceEqual(worn.Raw119) && detail.SequenceEqual(worn.Detail));
        Check.True(options.SequenceEqual(snapshot.GameOptions) && hotkeys.SequenceEqual(snapshot.Hotkeys));
        await Check.ThrowsAsync<LocalEntryLeaseException>(() => store.ReadLocalEntryAsync(owner, 3, token));

        var assets = await store.ReadAssetsAsync(snapshot, token);
        Check.Equal(4294967295L, assets.Gold);
        Check.Equal(123L, assets.Coin);
        Check.Equal(2147483647L, assets.AccountCargoGold);
        Check.Equal((ushort)20, assets.AccountCargoCapacity);
        Check.Equal(7L, assets.AccountRevision);
        Check.Equal(receipt, assets.Receipts[receipt.Key]);
        Check.Equal(new LocalCashPurchaseCount(42,5), assets.CashPurchases[77]);
        var item = assets.Items.Single();
        Check.Equal(itemId, item.InstanceId);
        Check.Equal(itemTemplate, item.Template);
        Check.Equal(3U, item.Count);
        Check.True(rawWeapon.SequenceEqual(item.Raw119) && detail.SequenceEqual(item.Detail));
        await Check.ThrowsAsync<LocalEntryLeaseException>(() => store.ReadAssetsAsync(snapshot with { AssetRevision = 6 }, token));
        await Check.ThrowsAsync<LocalEntryLeaseException>(() => store.ReadAssetsAsync(snapshot with
        {
            Selected = snapshot.Selected with { Revision = snapshot.Selected.Revision - 1 }
        }, token));

        await using (var db = await fixture.Factory.OpenAsync(token))
        {
            using var corrupt = db.CreateCommand();
            corrupt.CommandText = "UPDATE local_entry_characters SET return_town=38 WHERE id=1";
            await corrupt.ExecuteNonQueryAsync(token);
        }
        await Check.ThrowsAsync<InvalidDataException>(() => store.ReadLocalEntryAsync(owner, 4, token));

        await using (var db = await fixture.Factory.OpenAsync(token))
        {
            using var corrupt = db.CreateCommand();
            corrupt.CommandText = """
                UPDATE local_entry_characters SET return_town=NULL WHERE id=1;
                DELETE FROM local_character_receipts WHERE character_id=1
                """;
            await corrupt.ExecuteNonQueryAsync(token);
        }
        bool missingReceiptRejected = await RejectsInvalidSnapshot();
        await using (var db = await fixture.Factory.OpenAsync(token))
        {
            using var corrupt = db.CreateCommand();
            corrupt.CommandText = """
                INSERT INTO local_character_receipts(character_id) VALUES (1);
                UPDATE local_weapon_assets SET location=255,character_id=NULL
                """;
            await corrupt.ExecuteNonQueryAsync(token);
        }
        bool stagedAssetRejected = await RejectsInvalidSnapshot();
        if (!missingReceiptRejected || !stagedAssetRejected)
            throw new InvalidOperationException($"Snapshot corruption checks: missing receipt={missingReceiptRejected}, staged asset={stagedAssetRejected}.");

        async Task<bool> RejectsInvalidSnapshot()
        {
            try { _ = await store.ReadLocalEntryAsync(owner, 4, token); }
            catch (InvalidDataException) { return true; }
            return false;
        }
    }

    private sealed class WeaponCatalog(LocalItemTemplate template) : ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint templateId) => template.TemplateId == templateId ? template : null;
    }
}
