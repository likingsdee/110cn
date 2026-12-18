using System.Collections.Immutable;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class MySqlAssetReadBatchTests
{
    private static readonly string[] ProjectionSql =
    [
        "FROM local_weapon_assets",
        "FROM local_item_assets",
        "SELECT restriction_id,period_start,`count` FROM local_cash_purchases",
        "SELECT c.gold,c.coin,c.personal_capacity_100,a.cargo_capacity,c.bag_expansion,"
    ];

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("MySQL asset read batches four projection SELECTs into one command and preserves empty full sorted and durable results",CompleteBatch);
        yield return("MySQL asset batch second-result parse failure returns no snapshot closes its reader and permits healthy reread",ParseFailureRecovery);
    }

    private static async Task CompleteBatch()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(40));var token=deadline.Token;
        await using var fixture=await MySqlTestDatabase.CreateAsync(token);
        await using var lease=await MySqlLocalEntryTests.Activate(fixture);
        var store=new MySqlStateStore(lease);
        var account=await MySqlLocalEntryTests.Roster(store,Guid.NewGuid());
        var characterTemplate=new LocalCharacterTemplate(0,new(ImmutableDictionary<string,long>.Empty.Add("Hp",250)),new string('A',64));
        account=MySqlLocalEntryTests.Commit(await store.PrepareCreateAsync(account,"读取合批",characterTemplate,1,token));
        account=MySqlLocalEntryTests.Commit(await store.PrepareSaveAsync(account,
            account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,token));
        await MySqlCounterTests.ExecuteAsync(fixture.Factory,"UPDATE local_entry_accounts SET cargo_capacity=20",token);
        var (empty,emptyCommands)=await MySqlSnapshotBatchTests.TraceSnapshot(()=>store.ReadAssetsAsync(account,token));
        Check.True(empty.Weapons.IsEmpty&&empty.Items.IsEmpty&&empty.CashPurchases.IsEmpty&&empty.Receipts.IsEmpty);
        Check.Equal((ushort)20,empty.AccountCargoCapacity);

        var weapon=new LocalItemTemplate(120,LocalItemKind.Weapon,9,64,12,1,45,1,1,new string('B',64))
            {WeaponQualification=LocalWeaponQualification.None};
        var stack=new LocalItemTemplate(101,LocalItemKind.Stackable,65,120,ushort.MaxValue,9999,0,1,1,new string('C',64));
        var crystal=stack with {TemplateId=3033,FirstBagSlot=121,LastBagSlot=176};
        var receipt=new LocalRewardReceipt("read-batch-grant","frozen input","frozen result");
        var next=LocalAssetsRules.PlanChange(account,empty,[],
            [new(weapon,1,new(78,45)),new(weapon with {TemplateId=121},1,new(79,44)),
             new(stack,3,new(0,0)),new(stack with {TemplateId=102},4,new(0,0)),new(crystal,5,new(0,0))],
            new(17,2,3),receipt,preferQuickSlots:false);
        LocalAssetsSnapshot expected;
        using(var grant=await store.PrepareGameplayChangeAsync(account,empty,account.Selected!,next,token))
        {grant.Commit();account=grant.ProposedAccount;expected=grant.ProposedAssets;}
        // Exercise both ordinary character rows and the account-cargo scope;
        // the shared crystal remains in the UNION ALL result at native slot363.
        var moved=expected with
        {
            Weapons=expected.Weapons.Select(row=>row.Weapon.TemplateId==120?row with {Location=12,Slot=2}:row).ToImmutableArray(),
            Items=expected.Items.Select(row=>row.Template.TemplateId==102?row with {Location=2,Slot=1}:row).ToImmutableArray()
        };
        using(var move=await store.PrepareAssetsAsync(account,expected,moved,token))
        {move.Commit();account=move.ProposedAccount;expected=move.ProposedAssets;}
        await MySqlCounterTests.ExecuteAsync(fixture.Factory,"""
            UPDATE local_entry_characters SET gold=234,coin=7,personal_capacity_100=201,bag_expansion=8;
            UPDATE local_entry_accounts SET cera=1755,cargo_gold=321,treasure_gauge=88,unique_avatar_gauge=44;
            INSERT INTO local_cash_purchases(account,restriction_id,period_start,`count`)
                VALUES('local',77,22,5),('local',78,21,3),('local',77,11,2)
            """,token);
        // Seed a complete persisted account compass into the isolated fixture.
        // Its NULL character owner must be included by the shared-list predicate.
        var compassTemplate=new LocalItemTemplate(490015177,LocalItemKind.WeiyangCompass,0,99,ushort.MaxValue,1,0,1,ushort.MaxValue,new string('D',64))
            {WeaponQualification=LocalWeaponQualification.None,Weiyang=new(0,2,"[account]",1,400000189)};
        var compass=new LocalItemAsset(Guid.NewGuid(),compassTemplate,1,48,7,
            new(0,0){WeiyangCompass=new(First:1,Second:9,NormalMonsterCount:21)},new byte[119].ToImmutableArray(),[]);
        await using(var db=await fixture.Factory.OpenAsync(token))
        {
            using var insert=db.CreateCommand();insert.CommandText="""
                INSERT INTO local_asset_uid_registry(uid) VALUES(@binaryUid);
                INSERT INTO local_asset_position_registry(account,location,slot) VALUES('local',48,7);
                INSERT INTO local_item_assets(account,character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail)
                  VALUES('local',NULL,@uid,@template,1,48,7,@attributes,@raw,X'')
                """;
            insert.Parameters.AddWithValue("@binaryUid",compass.InstanceId.ToByteArray());
            insert.Parameters.AddWithValue("@uid",compass.InstanceId.ToString("N"));
            insert.Parameters.AddWithValue("@template",JsonSerializer.SerializeToUtf8Bytes(compass.Template));
            insert.Parameters.AddWithValue("@attributes",JsonSerializer.SerializeToUtf8Bytes(compass.Attributes));
            insert.Parameters.AddWithValue("@raw",compass.Raw119.ToArray());await insert.ExecuteNonQueryAsync(token);
        }
        expected=expected with {Items=expected.Items.Add(compass)};
        account=await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,token);
        expected=expected with
        {
            Gold=234,Coin=7,Cera=1755,AccountCargoGold=321,PersonalCargoCapacity=201,BagExpansion=8,
            TreasureGauge=88,UniqueAvatarGauge=44,
            CashPurchases=ImmutableDictionary<uint,LocalCashPurchaseCount>.Empty.Add(77,new(22,5)).Add(78,new(21,3))
        };
        var (full,fullCommands)=await MySqlSnapshotBatchTests.TraceSnapshot(()=>store.ReadAssetsAsync(account,token));
        Check.True(LocalItemRules.SameAssets(expected,full),"A multi-result asset read must preserve the complete committed snapshot.");
        Check.Equal(2,full.Weapons.Length);Check.Equal(4,full.Items.Length);
        Check.True(LocalItemRules.Same(compass,full.Items.Single(row=>row.Location==48)));
        Check.Equal((ushort)363,full.Items.Single(row=>row.Template.TemplateId==3033).Slot);
        Check.True(full.Weapons.Select(row=>(row.Location,row.Slot)).SequenceEqual(
            full.Weapons.OrderBy(row=>row.Location).ThenBy(row=>row.Slot).Select(row=>(row.Location,row.Slot))));
        Check.True(full.Items.Select(row=>(row.Location,row.Slot)).SequenceEqual(
            full.Items.OrderBy(row=>row.Location).ThenBy(row=>row.Slot).Select(row=>(row.Location,row.Slot))));
        var cold=await new MySqlStateStore(lease).ReadAssetsAsync(account,token);
        Check.True(LocalItemRules.SameAssets(expected,cold));
        await Check.ThrowsAsync<LocalEntryLeaseException>(()=>store.ReadAssetsAsync(account with {AssetRevision=account.AssetRevision-1},token));
        AssertProjectionAndReceipts(emptyCommands,warm:false);
        AssertProjectionAndReceipts(fullCommands,warm:true);
    }

    private static async Task ParseFailureRecovery()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(35));var token=deadline.Token;
        await using var fixture=await MySqlTestDatabase.CreateAsync(token);
        await using var lease=await MySqlLocalEntryTests.Activate(fixture);
        var store=new MySqlStateStore(lease);
        var account=await MySqlLocalEntryTests.Roster(store,Guid.NewGuid());
        account=MySqlLocalEntryTests.Commit(await store.PrepareCreateAsync(account,"读取故障",new(0,
            new(ImmutableDictionary<string,long>.Empty.Add("Hp",250)),new string('A',64)),1,token));
        account=MySqlLocalEntryTests.Commit(await store.PrepareSaveAsync(account,
            account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,token));
        var before=await store.ReadAssetsAsync(account,token);
        var weapon=new LocalItemTemplate(120,LocalItemKind.Weapon,9,64,12,1,45,1,1,new string('B',64))
            {WeaponQualification=LocalWeaponQualification.None};
        var stack=new LocalItemTemplate(101,LocalItemKind.Stackable,65,120,ushort.MaxValue,9999,0,1,1,new string('C',64));
        var next=LocalAssetsRules.PlanChange(account,before,[],[new(weapon,1,new(78,45)),new(stack,3,new(0,0))],
            new(17),new("batch-parse-recovery","input","result"),preferQuickSlots:false);
        LocalAssetsSnapshot expected;
        using(var grant=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,next,token))
        {grant.Commit();account=grant.ProposedAccount;expected=grant.ProposedAssets;}
        await using var db=await fixture.Factory.OpenAsync(token,dedicated:true);
        using var sql=db.CreateCommand();sql.Parameters.AddWithValue("@uid",expected.Items.Single().InstanceId.ToString("N"));
        sql.CommandText="SELECT template_json FROM local_item_assets WHERE instance_id=@uid";
        byte[] original=(byte[])(await sql.ExecuteScalarAsync(token))!;
        byte[] invalid=Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(original)
            .Replace("\"CashPackage\":false","\"CashPackage\":12345",StringComparison.Ordinal));
        Check.Equal(original.Length,invalid.Length);Check.True(!original.AsSpan().SequenceEqual(invalid));
        sql.CommandText="UPDATE local_item_assets SET template_json=@json WHERE instance_id=@uid";
        var json=sql.Parameters.AddWithValue("@json",invalid);Check.Equal(1,await sql.ExecuteNonQueryAsync(token));
        await using(var transaction=await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead,isReadOnly:true,cancellationToken:token))
        {
            // Bypass the earlier global-index read solely to put the malformed
            // current SQL row in the projection batch's second result set.
            var read=typeof(MySqlStateStore).GetMethod("ReadAssetsAndReceipts",BindingFlags.Instance|BindingFlags.NonPublic)!;
            await Check.ThrowsAsync<JsonException>(async()=>
                await (Task)read.Invoke(store,[db,transaction,account,token,null,true])!);
            using var probe=db.CreateCommand();probe.Transaction=transaction;probe.CommandText="SELECT 1";
            Check.Equal(1,Convert.ToInt32(await probe.ExecuteScalarAsync(token)));
            await transaction.RollbackAsync(token);
        }
        json.Value=original;Check.Equal(1,await sql.ExecuteNonQueryAsync(token));
        var healthy=await store.ReadAssetsAsync(account,token);
        Check.True(LocalItemRules.SameAssets(expected,healthy));Check.Equal(17L,healthy.Gold);
        Check.Equal(1,healthy.Receipts.Count);Check.Equal(3U,healthy.Items.Single().Count);
    }

    private static void AssertProjectionAndReceipts(string[] commands,bool warm)
    {
        var projections=commands.Where(sql=>ProjectionSql.Any(part=>sql.Contains(part,StringComparison.Ordinal))).ToArray();
        Check.Equal(1,projections.Length);
        var statements=projections[0].Split(';',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
        foreach(string part in ProjectionSql)
            Check.Equal(1,statements.Count(sql=>sql.Contains(part,StringComparison.Ordinal)));

        const string generation="SELECT receipt_generation,prefix_generation FROM local_character_receipt_generations";
        const string document="SELECT receipts_json FROM local_character_receipts";
        var histories=commands.Where(sql=>sql.Contains(document,StringComparison.Ordinal)).ToArray();
        Check.True(!projections[0].Contains(document,StringComparison.Ordinal));
        if(warm)
        {
            Check.True(projections[0].Contains(generation,StringComparison.Ordinal));
            Check.Equal(1,commands.Count(sql=>sql.Contains(generation,StringComparison.Ordinal)));
            Check.Equal(0,histories.Length);
        }
        else
        {
            Check.Equal(1,histories.Length);
            Check.True(histories[0].Contains("FROM local_character_receipt_appends WHERE character_id=@id ORDER BY append_no",StringComparison.Ordinal));
            Check.True(histories[0].Contains(generation,StringComparison.Ordinal));
        }
    }
}
