using System.Collections.Immutable;
using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class MySqlSnapshotBatchTests
{
    private static async Task SelectedWornPayload()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = deadline.Token;
        await using var database = await MySqlTestDatabase.CreateAsync(token);
        await using var lease = await MySqlLocalEntryTests.Activate(database);
        var store = new MySqlStateStore(lease);
        var account = await MySqlLocalEntryTests.Roster(store, Guid.NewGuid());
        var character = new LocalCharacterTemplate(0, new(ImmutableDictionary<string,long>.Empty.Add("Hp",250)), new string('A',64));
        account = MySqlLocalEntryTests.Commit(await store.PrepareCreateAsync(account,"WornRows",character,100,token));
        account = MySqlLocalEntryTests.Commit(await store.PrepareSaveAsync(account,
            account with { Phase=LocalEntryPhase.TownReady, Selected=account.Characters.Single() }, false, token));
        await MySqlCounterTests.ExecuteAsync(database.Factory, "UPDATE local_entry_accounts SET cargo_capacity=20", token);
        var empty = await store.ReadAssetsAsync(account, token);
        var weapon = new LocalItemTemplate(120,LocalItemKind.Weapon,9,64,12,1,50,1,1,new string('B',64))
            { WeaponQualification=LocalWeaponQualification.None, PvfGiftItem=true };
        var armor = weapon with { TemplateId=130, Kind=LocalItemKind.Equipment, WornSlot=13, WornSlotIsNative=true };
        var stack = new LocalItemTemplate(101,LocalItemKind.Stackable,65,120,ushort.MaxValue,999,0,1,1,new string('C',64));
        var weaponCore = new byte[119]; weaponCore[9]=0xAB; weaponCore[10]=3;
        var armorCore = new byte[119]; armorCore[9]=0xCD; armorCore[10]=4;
        var grant = LocalAssetsRules.PlanChange(account,empty,[],
            [new(weapon,1,new(12345,42,3),[..weaponCore]), new(weapon with {TemplateId=121},1,new(12346,41)),
             new(weapon with {TemplateId=122},1,new(12347,40)), new(armor,1,new(56789,39,4),[..armorCore]),
             new(stack,7,new(0,0)), new(stack with {TemplateId=102},3,new(0,0)), new(stack with {TemplateId=103},6,new(0,0)),
             new(stack with {TemplateId=3033,FirstBagSlot=121,LastBagSlot=176},5,new(0,0))],new(),preferQuickSlots:false);
        LocalAssetsSnapshot assets;
        using (var write = await store.PrepareGameplayChangeAsync(account,empty,account.Selected!,grant,token))
        {
            write.Commit();
            account=write.ProposedAccount;
            assets=write.ProposedAssets;
        }
        var layout = LocalItemRules.WithItems(assets, LocalItemRules.All(assets).Select(row => row.Template.TemplateId switch
        {
            120 => row with {Location=3, Slot=12},
            122 => row with {Location=12, Slot=4},
            130 => row with {Location=3, Slot=13},
            102 => row with {Location=2, Slot=1},
            103 => row with {Location=12, Slot=2},
            _ => row
        }));
        using (var write = await store.PrepareAssetsAsync(account,assets,layout,token))
        {
            write.Commit();
            account=write.ProposedAccount;
            assets=write.ProposedAssets;
        }
        // Opaque detail on already committed equipment is supported on recovery.
        await using var db = await database.Factory.OpenAsync(token);
        var worn = assets.Worn.Select(row => row with {Detail=[0,(byte)row.Slot,0xFF]}).ToArray();
        foreach (var row in worn)
        {
            using var seed = db.CreateCommand();
            string table = row.Template.Kind==LocalItemKind.Weapon ? "local_weapon_assets" : "local_item_assets";
            seed.CommandText=$"UPDATE {table} SET detail=@detail WHERE instance_id=@uid";
            seed.Parameters.AddWithValue("@uid",row.InstanceId.ToString("N"));
            seed.Parameters.AddWithValue("@detail",row.Detail.ToArray());
            Check.Equal(1,await seed.ExecuteNonQueryAsync(token));
        }
        var expected = LocalItemRules.WithItems(assets,LocalItemRules.All(assets).Select(row =>
            row.Location==3 ? worn.Single(w=>w.InstanceId==row.InstanceId) : row));
        account = await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,token);
        var (read,readCommands) = await TraceSnapshot(()=>store.ReadAssetsAsync(account,token));
        Check.True(LocalItemRules.SameAssets(expected,read));
        Check.True(read.Weapons.Select(row=>row.Weapon.InstanceId).SequenceEqual(expected.Weapons
            .OrderBy(row=>row.Location).ThenBy(row=>row.Slot).Select(row=>row.Weapon.InstanceId)));
        Check.True(read.Items.Select(row=>row.InstanceId).SequenceEqual(expected.Items
            .OrderBy(row=>row.Location).ThenBy(row=>row.Slot).Select(row=>row.InstanceId)));
        Check.True(read.Worn.Length==2 && worn.Zip(read.Worn).All(pair=>LocalItemRules.Same(pair.First,pair.Second)));

        // A wallet-only write leaves both worn payloads identical on either side of the UPDATE.
        var reward = LocalAssetsRules.PlanChange(account,read,[],[],new(Gold:17));
        var (prepared,writeCommands) = await TraceSnapshot(async () =>
        {
            using var write = await store.PrepareGameplayChangeAsync(account,read,account.Selected!,reward,token);
            write.Commit();
            return write.ProposedAccount;
        });
        Check.Equal(account.Selected!.Weapon,prepared.Selected!.Weapon);
        Check.True(prepared.Selected.Worn.Length==2 && worn.Zip(prepared.Selected.Worn).All(pair=>LocalItemRules.Same(pair.First,pair.Second)));
        Check.Equal(read.Gold+17,(await store.ReadAssetsAsync(prepared,token)).Gold);
        int update = Array.FindIndex(writeCommands,sql=>sql.TrimStart().StartsWith("UPDATE local_entry_characters",StringComparison.OrdinalIgnoreCase));
        Check.True(update>=0,"Expected to observe the character wallet write between the two projections.");
        var readCounts = await CountWornPayloads(db,account,readCommands,worn,token);
        var beforeCounts = await CountWornPayloads(db,account,writeCommands[..update],worn,token);
        var afterCounts = await CountWornPayloads(db,account,writeCommands[(update+1)..],worn,token);
        string counts = $"read=[{string.Join(',',readCounts)}] writeBefore=[{string.Join(',',beforeCounts)}] writeAfter=[{string.Join(',',afterCounts)}]";
        Console.WriteLine("WORN_PAYLOAD_COPIES slots=12,13 "+counts);
        Check.True(readCounts.Concat(beforeCounts).Concat(afterCounts).All(count=>count==1),counts);
    }

    private static async Task<int[]> CountWornPayloads(MySqlConnection db,LocalAccountSnapshot account,
        IEnumerable<string> commands,LocalItemAsset[] worn,CancellationToken token)
    {
        var counts = new int[worn.Length];
        using var query = db.CreateCommand();
        query.Parameters.AddWithValue("@account",account.Account);
        query.Parameters.AddWithValue("@id",(long)account.Selected!.Id);
        // Replay the connector's actual asset SELECTs against this unchanged inventory.
        // Count the distinctive cores in the returned columns, independent of SELECT shape or order.
        foreach (string sql in commands.SelectMany(batch=>batch.Split(';',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)))
        {
            if (!(sql.StartsWith("SELECT",StringComparison.OrdinalIgnoreCase)||sql.StartsWith("WITH",StringComparison.OrdinalIgnoreCase))
                || !(sql.Contains("local_weapon_assets",StringComparison.OrdinalIgnoreCase)||sql.Contains("local_item_assets",StringComparison.OrdinalIgnoreCase)))
                continue;
            query.CommandText=sql;
            await using var reader=await query.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token))
                for (int field=0;field<reader.FieldCount;field++)
                    if (reader.GetValue(field) is byte[] {Length:119} core)
                        for (int i=0;i<worn.Length;i++)
                            if (worn[i].Raw119.AsSpan().SequenceEqual(core)) counts[i]++;
        }
        return counts;
    }
}
