using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class CondensedChaosLegacyTests
{
    // Independent physical archive witness recorded by the offline source audit.
    private const string ReviewedArchive="5480B0C2985738A3923169B24B946D98F738D881C62F254B9D9124068A209542";
    private static PvfResourceProvider Provider(bool verified=true)
    {
        string pvf=Environment.GetEnvironmentVariable("SERVE100_SELECTION_PVF_PATH")??Path.Combine(Program.Root,"Data","Pvf","Script.pvf");
        return new(pvf,Path.Combine(Path.GetDirectoryName(Path.GetFullPath(pvf))!,"Client100Profile.json"),
            sourceSha256:verified?ReviewedArchive:null,stableSource:verified);
    }
    private static LocalItemAsset Legacy(LocalItemTemplate template,ushort slot=9,bool oldTemplate=true)
    {
        if(oldTemplate)template=template with {OzmaFilmVariants=null};
        var grant=LocalGiftBoxRules.Grant(template,1,DateTimeOffset.UnixEpoch,123456);
        return new(Guid.NewGuid(),template,1,0,slot,grant.Attributes with {DisjointRestricted=true,BanTransportStone=true},grant.Raw119,[]);
    }
    internal static Task SourceGuards()
    {
        using var provider=Provider();var gifts=new LocalPvfGiftBoxCatalog(provider);gifts.Prepare([490021465,400170164]);
        var recovery=LocalCondensedChaosLegacyRecovery.Prepare(provider,ReviewedArchive);
        var rows=gifts.Get(490021465)!.Categories.SelectMany(category=>category.Rewards).Select(reward=>Legacy(reward.Template!)).ToArray();
        Check.Equal(25,rows.Length);
        foreach(var row in rows)
        {
            var restored=recovery.Restore(row);
            Check.True(LocalItemRules.Same(row with {Attributes=row.Attributes with {EpicExchangeInstance=true}},restored),
                "The exact reviewed legacy quest acquisition must restore eligibility only: "+row.Template.TemplateId);
            Check.True(LocalItemRules.Same(restored,recovery.Restore(restored)));
        }
        var source=rows.Single(row=>row.Template.TemplateId==400170163);
        var upgraded=LocalEquipmentCraftRules.WithAttributes(source,source.Attributes with
            {Reinforcement=12,AmplificationType=2,AmplificationValue=321,Enchantment=12345,EnchantUpgradeCount=2});
        Check.True(LocalItemRules.Same(upgraded with {Attributes=upgraded.Attributes with {EpicExchangeInstance=true}},recovery.Restore(upgraded)));
        var selected=Legacy(gifts.Templates[400170163],oldTemplate:false);
        selected=selected with {Raw119=selected.Raw119.SetItem(114,3)};
        Check.True(LocalItemRules.Same(selected with {Attributes=selected.Attributes with {EpicExchangeInstance=true}},recovery.Restore(selected)));
        var untypedSelected=source with {Raw119=source.Raw119.SetItem(114,2)};
        Check.True(untypedSelected.Template.OzmaFilmVariants is null);
        Check.True(LocalItemRules.Same(untypedSelected with {Attributes=untypedSelected.Attributes with {EpicExchangeInstance=true}},recovery.Restore(untypedSelected)));
        Check.True(LocalItemRules.Same(source,LocalCondensedChaosLegacyRecovery.Prepare(provider,null).Restore(source)));
        Check.True(LocalItemRules.Same(source,LocalCondensedChaosLegacyRecovery.Prepare(provider,new('F',64)).Restore(source)));
        using var unverified=Provider(verified:false);
        Check.True(LocalItemRules.Same(source,LocalCondensedChaosLegacyRecovery.Prepare(unverified,ReviewedArchive).Restore(source)));
        var unknown=Legacy(gifts.Templates[400170164]);
        var rejected=new[]{unknown,source with {InstanceId=Guid.Empty},source with {Count=2},source with {Detail=[1]},
            source with {Template=source.Template with {ResourceHash=new('F',64)}},
            source with {Template=source.Template with {MaximumDurability=(ushort)(source.Template.MaximumDurability+1)}},
            source with {Template=source.Template with {PvfGiftItem=!source.Template.PvfGiftItem}},
            source with {Template=source.Template with {OzmaFilmVariants=new(1,2,4)}},
            source with {Attributes=source.Attributes with {DisjointRestricted=false,BanTransportStone=false}},
            source with {Attributes=source.Attributes with {DisjointRestricted=false}},
            source with {Attributes=source.Attributes with {BanTransportStone=false}},
            source with {Attributes=source.Attributes with {Amalgamation=new(100100843)}},
            source with {Attributes=source.Attributes with {Inherited=true}},
            source with {Attributes=source.Attributes with {Locked=true}},
            source with {Attributes=source.Attributes with {ExpiresAt=1}},
            source with {Attributes=source.Attributes with {Binding=1},Raw119=source.Raw119.SetItem(13,1)},
            source with {Raw119=source.Raw119.SetItem(39,1)},source with {Raw119=source.Raw119.SetItem(114,4)}};
        foreach(var row in rejected)Check.True(LocalItemRules.Same(row,recovery.Restore(row)),"Ambiguous saved assets must remain unchanged");
        return Task.CompletedTask;
    }

    internal static async Task MySqlRestoration()
    {
        using var provider=Provider();var gifts=new LocalPvfGiftBoxCatalog(provider);gifts.Prepare([490021465,400170164]);
        var recovery=LocalCondensedChaosLegacyRecovery.Prepare(provider,ReviewedArchive);
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var f=await EquipmentCraftTests.Seed("legacy-condensed-chaos",database:database);
        await f.Save(f.Account.Selected! with {Level=100});
        var old=Legacy(gifts.Templates[400170163]);var current=Legacy(gifts.Templates[400170163],oldTemplate:false);
        current=current with {Raw119=current.Raw119.SetItem(114,2)};
        var unrelated=Legacy(gifts.Templates[400170164]);
        var granted=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],new[]{old,current,unrelated}.Select(row=>
            new LocalAssetGrant(row.Template,1,row.Attributes,row.Raw119,row.Detail)).ToImmutableArray(),new());
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,granted,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var upgraded=LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==400170163&&row.Template.OzmaFilmVariants is not null);
        upgraded=LocalEquipmentCraftRules.WithAttributes(upgraded,upgraded.Attributes with {Reinforcement=11,Enchantment=12345});
        upgraded=upgraded with {Template=upgraded.Template with {OzmaFilmVariants=null}};
        // Only this random temporary schema receives the historical enhanced
        // row. The ordinary read itself must never perform such a write.
        await using(var patch=await database.Factory.OpenAsync(default))
        {
            using var update=patch.CreateCommand();update.CommandText="UPDATE local_item_assets SET template_json=@template,attributes_json=@attrs,raw119=@raw WHERE instance_id=@uid";
            update.Parameters.AddWithValue("@template",JsonSerializer.SerializeToUtf8Bytes(upgraded.Template));
            update.Parameters.AddWithValue("@attrs",JsonSerializer.SerializeToUtf8Bytes(upgraded.Attributes));
            update.Parameters.AddWithValue("@raw",upgraded.Raw119.ToArray());
            update.Parameters.AddWithValue("@uid",System.Text.Encoding.UTF8.GetBytes(upgraded.InstanceId.ToString("N")));
            Check.Equal(1,await update.ExecuteNonQueryAsync());
        }
        f.Assets=await f.AssetsStore.ReadAssetsAsync(f.Account,default);
        var film=f.Assets.Items.Where(row=>row.Template.TemplateId==400170163).OrderBy(row=>row.Slot).ToArray();
        var wearing=LocalAssetsRules.PlanContainerMove(f.Account,f.Assets,
            new(1,0,film[0].Slot,400170163,1,3,15,0,0,uint.MaxValue,0,0));
        using(var write=await f.AssetsStore.PrepareAssetsAsync(f.Account,f.Assets,wearing.Next,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var originals=LocalItemRules.All(f.Assets).ToDictionary(row=>row.InstanceId);string untouched=await Rows(database);
        var store=(MySqlStateStore)f.AssetsStore;store.BindCondensedChaosLegacyRecovery(recovery);store.BindCondensedChaosLegacyRecovery(recovery);
        await Check.ThrowsAsync<InvalidOperationException>(()=>Task.Run(()=>store.BindCondensedChaosLegacyRecovery(
            LocalCondensedChaosLegacyRecovery.Prepare(provider,null))));
        var account=await store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        var restored=await store.ReadAssetsAsync(account,default);
        var cold=await f.ColdMySqlStoreAsync();cold.BindCondensedChaosLegacyRecovery(recovery);
        var coldAccount=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.True(LocalItemRules.SameAssets(restored,await cold.ReadAssetsAsync(coldAccount,default)));
        Check.Equal(untouched,await Rows(database));
        foreach(var row in LocalItemRules.All(restored))
        {
            var original=originals[row.InstanceId];
            var expected=row.Template.TemplateId==400170163?original with {Attributes=original.Attributes with {EpicExchangeInstance=true}}:original;
            Check.True(LocalItemRules.Same(expected,row));
            if(row.Template.TemplateId!=400170163)continue;
            var native=LocalAssetsPackets.ItemRow(LocalAssetsModule.ItemView(row));Check.Equal((byte)1,(byte)(native[119]&1));
            Check.Equal((byte)1,native[109]);Check.Equal((byte)1,(byte)(native[123]&1));
            if(row.Location==3)
            {
                Check.True(LocalItemRules.Same(row,account.Selected!.Worn.Single(item=>item.InstanceId==row.InstanceId)));
                Check.True(LocalItemRules.Same(row,coldAccount.Selected!.Worn.Single(item=>item.InstanceId==row.InstanceId)));
            }
        }
        // Normal writer revalidation uses the same restored view. No bespoke
        // migration or background write is involved, and other rows stay intact.
        var source=LocalItemRules.All(restored).Single(row=>row.Template.TemplateId==400170163&&row.Location==0);
        Check.True(source.Template.OzmaFilmVariants is null);Check.Equal((byte)2,source.Raw119[114]);
        string others=await Rows(database,source.InstanceId);
        ushort slot=Enumerable.Range(9,56).Select(value=>(ushort)value)
            .First(value=>!LocalItemRules.All(restored).Any(row=>row.Location==0&&row.Slot==value));
        var move=LocalAssetsRules.PlanContainerMove(account,restored,new(2,0,source.Slot,source.Template.TemplateId,1,0,slot,0,0,uint.MaxValue,0,0));
        using(var write=await store.PrepareAssetsAsync(account,restored,move.Next,default))
        {write.Commit();account=write.ProposedAccount;restored=write.ProposedAssets;}
        Check.Equal(others,await Rows(database,source.InstanceId));
        Check.True(LocalItemRules.SameAssets(restored,await cold.ReadAssetsAsync(account,default)));
        await using var connection=await database.Factory.OpenAsync(default);using var read=connection.CreateCommand();
        read.CommandText="SELECT attributes_json,raw119 FROM local_item_assets WHERE instance_id=@uid";
        read.Parameters.AddWithValue("@uid",System.Text.Encoding.UTF8.GetBytes(source.InstanceId.ToString("N")));
        await using var rows=await read.ExecuteReaderAsync();Check.True(await rows.ReadAsync());
        Check.True(JsonSerializer.Deserialize<LocalItemAttributes>((byte[])rows.GetValue(0))!.EpicExchangeInstance);
        var persisted=(byte[])rows.GetValue(1);Check.Equal((byte)2,persisted[114]);
    }
    private static async Task<string> Rows(MySqlTestDatabase database,Guid? except=null)
    {
        await using var connection=await database.Factory.OpenAsync(default);using var command=connection.CreateCommand();
        command.CommandText="SELECT CONCAT_WS('|',HEX(instance_id),HEX(template_json),`count`,location,slot,HEX(attributes_json),HEX(raw119),HEX(detail)) FROM local_item_assets WHERE @except IS NULL OR instance_id<>@except ORDER BY instance_id";
        command.Parameters.AddWithValue("@except",except is {} id?System.Text.Encoding.UTF8.GetBytes(id.ToString("N")):DBNull.Value);
        await using var rows=await command.ExecuteReaderAsync();var values=new List<string>();
        while(await rows.ReadAsync())values.Add(rows.GetString(0));return string.Join('\n',values);
    }
}
