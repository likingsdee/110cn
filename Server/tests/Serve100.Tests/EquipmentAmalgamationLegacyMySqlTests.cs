using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class EquipmentAmalgamationLegacyMySqlTests
{
    private const uint Source=400150172,IneligibleTarget=97102;
    private sealed class Catalog : ILocalAmalgamationCatalog
    {
        public ImmutableArray<byte> OzmaFilmOptions(uint sourceTemplate)=>sourceTemplate==Source?[1,2,3]:[];
        public LocalAmalgamationQuote QuoteAmalgamation(uint sourceTemplate,uint targetTemplate)
            =>sourceTemplate==Source&&targetTemplate==EquipmentCraftTests.Armor
                ?new(4,ImmutableDictionary<uint,uint>.Empty,[],[],new string('A',64))
                :throw new InvalidDataException("Synthetic Ozma source does not qualify for this target");
    }

    internal static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Equipment Ozma legacy MySQL restores bag and worn projections without eager writes and persists on ordinary moves",Restoration);
    }

    private static async Task Restoration()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var f=await EquipmentCraftTests.Seed("legacy-ozma",database:database);
        var templates=new EquipmentCraftTests.Templates();
        var granted=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],
            Enumerable.Range(0,3).Select(i=>new LocalAssetGrant(templates.Get(EquipmentCraftTests.Armor)!,1,new((uint)(123457+i),50)))
                .Append(new(templates.Get(EquipmentCraftTests.Armor)! with{TemplateId=IneligibleTarget},1,new(123460,50))).ToImmutableArray(),new());
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,granted,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var armor=f.Assets.Items.Where(row=>row.Template.TemplateId==EquipmentCraftTests.Armor).OrderBy(row=>row.Slot).ToArray();
        Check.Equal(4,armor.Length);
        var equip=LocalAssetsRules.PlanContainerMove(f.Account,f.Assets,
            new(1,0,armor[0].Slot,EquipmentCraftTests.Armor,1,3,17,0,0,uint.MaxValue,0,0));
        using(var write=await f.AssetsStore.PrepareAssetsAsync(f.Account,f.Assets,equip.Next,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}

        // Only this private test schema receives historical rows. Two fused
        // instances lack ability metadata; a valid nonzero fusion and a plain
        // equipment row must remain byte-for-byte unchanged.
        var legacy=new Dictionary<Guid,LocalItemAsset>();
        async Task SaveLegacy(LocalItemAsset row)
        {
            legacy.Add(row.InstanceId,row);
            await using var connection=await database.Factory.OpenAsync(default);
            using var command=connection.CreateCommand();
            command.CommandText="UPDATE local_item_assets SET attributes_json=@attributes,raw119=@raw WHERE instance_id=@uid";
            command.Parameters.AddWithValue("@attributes",JsonSerializer.SerializeToUtf8Bytes(row.Attributes));
            command.Parameters.AddWithValue("@raw",row.Raw119.ToArray());
            command.Parameters.AddWithValue("@uid",System.Text.Encoding.UTF8.GetBytes(row.InstanceId.ToString("N")));
            Check.Equal(1,await command.ExecuteNonQueryAsync());
        }
        for(int i=0;i<armor.Length;i++)
        {
            var row=LocalItemRules.All(f.Assets).Single(row=>row.InstanceId==armor[i].InstanceId);
            var raw=row.Raw119.ToArray();raw.AsSpan(114,5).Clear();if(i==2)raw[114]=2;
            row=row with{Raw119=raw.ToImmutableArray(),Attributes=i<3?row.Attributes with{Amalgamation=new(Source)}:row.Attributes};
            await SaveLegacy(row);
        }
        var ineligible=f.Assets.Items.Single(row=>row.Template.TemplateId==IneligibleTarget);
        await SaveLegacy(ineligible with{Attributes=ineligible.Attributes with{Amalgamation=new(Source)}});
        var store=(MySqlStateStore)f.AssetsStore;
        string originalRows=await Rows(database);
        var withoutCatalog=await store.ReadAssetsAsync(f.Account,default);
        foreach(var id in armor.Take(2).Select(row=>row.InstanceId))
            Check.Bytes(new byte[5],LocalItemRules.All(withoutCatalog).Single(row=>row.InstanceId==id).Raw119.AsSpan(114,5).ToArray());

        var catalog=new Catalog();store.BindAmalgamationCatalog(catalog);store.BindAmalgamationCatalog(catalog);
        await Check.ThrowsAsync<InvalidOperationException>(()=>Task.Run(()=>store.BindAmalgamationCatalog(new Catalog())));
        var hot=await store.ReadAssetsAsync(f.Account,withoutCatalog,default);
        var hotAccount=await store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        var hotAgain=await store.ReadAssetsAsync(hotAccount,hot,default);
        Check.True(LocalItemRules.SameAssets(hot,hotAgain));
        var cold=await f.ColdMySqlStoreAsync();cold.BindAmalgamationCatalog(catalog);
        var coldAccount=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        var coldAssets=await cold.ReadAssetsAsync(coldAccount,default);
        Check.True(LocalItemRules.SameAssets(hot,coldAssets));
        Check.Equal(originalRows,await Rows(database));

        foreach(var original in legacy.Values)
        {
            var restored=LocalItemRules.All(hot).Single(row=>row.InstanceId==original.InstanceId);
            if(original.InstanceId==armor[0].InstanceId||original.InstanceId==armor[1].InstanceId)
            {
                Check.Equal(original.InstanceId,restored.InstanceId);Check.Equal(original.Template,restored.Template);
                Check.Equal(original.Location,restored.Location);Check.Equal(original.Slot,restored.Slot);
                Check.Equal(original.Attributes.QualitySeed,restored.Attributes.QualitySeed);
                Check.Equal(original.Attributes.Durability,restored.Attributes.Durability);
                Check.Bytes(original.Raw119.AsSpan(0,114).ToArray(),restored.Raw119.AsSpan(0,114).ToArray());
                Check.Bytes(original.Detail.ToArray(),restored.Detail.ToArray());
                Check.True(restored.Raw119[114] is >=1 and <=3,"A registered Ozma source must restore one stable resource option");
                Check.Bytes(new byte[4],restored.Raw119.AsSpan(115,4).ToArray());
                var wire=LocalAssetsPackets.ItemRow(LocalAssetsModule.ItemView(restored));
                Check.Equal(Source,BinaryPrimitives.ReadUInt32LittleEndian(wire.AsSpan(124)));
                Check.Bytes(restored.Raw119.AsSpan(114,5).ToArray(),wire.AsSpan(114,5).ToArray());
                if(original.Location==3)
                {
                    Check.True(LocalItemRules.Same(restored,hotAccount.Selected!.Worn.Single(row=>row.InstanceId==original.InstanceId)));
                    Check.True(LocalItemRules.Same(restored,coldAccount.Selected!.Worn.Single(row=>row.InstanceId==original.InstanceId)));
                    var actor=LocalEquipmentPackets.ActorRow(LocalAssetsModule.EquipmentView(restored));
                    Check.True(LocalEntryPackets.Mode3(LocalEntryModule.View(coldAccount.Selected!)).AsSpan().IndexOf(actor)>=0);
                }
            }
            else Check.True(LocalItemRules.Same(original,restored),"Nonzero fusion, unfused equipment and an unqualified source/target pair are outside the compatibility repair");
        }
        foreach(var unchanged in LocalItemRules.All(f.Assets).Where(row=>!legacy.ContainsKey(row.InstanceId)))
            Check.True(LocalItemRules.Same(unchanged,LocalItemRules.All(hot).Single(row=>row.InstanceId==unchanged.InstanceId)));

        f.Account=hotAccount;f.Assets=hot;
        foreach(Guid id in new[]{armor[1].InstanceId,armor[0].InstanceId})
        {
            var before=LocalItemRules.All(f.Assets).Single(row=>row.InstanceId==id);
            var expectedOthers=await Rows(database,id);
            ushort destination=Enumerable.Range(9,56).Select(slot=>(ushort)slot)
                .First(slot=>!LocalItemRules.All(f.Assets).Any(row=>row.Location==0&&row.Slot==slot));
            var move=LocalAssetsRules.PlanContainerMove(f.Account,f.Assets,
                new(2,before.Location,before.Slot,before.Template.TemplateId,1,0,destination,0,0,uint.MaxValue,0,0));
            using(var write=await store.PrepareAssetsAsync(f.Account,f.Assets,move.Next,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            var moved=LocalItemRules.All(f.Assets).Single(row=>row.InstanceId==id);
            Check.Bytes(moved.Raw119.ToArray(),await Core(database,id));
            Check.Equal(expectedOthers,await Rows(database,id));
            var reread=await cold.ReadAssetsAsync(f.Account,default);
            Check.True(LocalItemRules.SameAssets(f.Assets,reread));
        }
    }

    private static async Task<byte[]> Core(MySqlTestDatabase database,Guid id)
    {
        await using var connection=await database.Factory.OpenAsync(default);
        using var command=connection.CreateCommand();command.CommandText="SELECT raw119 FROM local_item_assets WHERE instance_id=@uid";
        command.Parameters.AddWithValue("@uid",System.Text.Encoding.UTF8.GetBytes(id.ToString("N")));
        return (byte[])(await command.ExecuteScalarAsync())!;
    }
    private static async Task<string> Rows(MySqlTestDatabase database,Guid? except=null)
    {
        await using var connection=await database.Factory.OpenAsync(default);
        using var command=connection.CreateCommand();
        command.CommandText="SELECT CONCAT_WS('|',HEX(instance_id),HEX(template_json),`count`,location,slot,HEX(attributes_json),HEX(raw119),HEX(detail)) FROM local_item_assets WHERE @except IS NULL OR instance_id<>@except ORDER BY instance_id";
        command.Parameters.AddWithValue("@except",except is {} id?System.Text.Encoding.UTF8.GetBytes(id.ToString("N")):DBNull.Value);
        await using var reader=await command.ExecuteReaderAsync();var rows=new List<string>();
        while(await reader.ReadAsync())rows.Add(reader.GetString(0));return string.Join('\n',rows);
    }
}
