using MySqlConnector;
using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private static IEnumerable<(string,Func<Task>)> GiftLifetimeCases()
    {
        yield return("Gift acquisition daily weekly expiry boundaries and sealed complete core invariants",GiftLifecycleRules);
        yield return("Gift native weekly calendar covers all weekdays malformed fields and narrow legacy compatibility",GiftWeeklyCalendar);
        yield return("Gift weapon frozen templates retain complete metadata and reject canonical column substitution",GiftWeaponTemplates);
    }
    private static LocalItemTemplate GiftEquipment(uint id=700005)=>new(id,LocalItemKind.Equipment,9,64,14,1,45,1,ushort.MaxValue,Hash)
        {WornSlotIsNative=true,PvfGiftItem=true};
    private static Task GiftLifecycleRules()
    {
        var before=DateTimeOffset.Parse("2026-10-16T05:59:59+08:00");var boundary=before.AddSeconds(1);
        void Ordinary(LocalItemTemplate template,DateTimeOffset now,DateTimeOffset expected)
        {
            var grant=LocalGiftBoxRules.Grant(template,1,now);Check.Equal(expected.ToUnixTimeSeconds(),grant.Attributes.ExpiresAt!.Value);
            Check.Equal(expected.ToUnixTimeSeconds(),(long)BinaryPrimitives.ReadInt32LittleEndian(grant.Raw119.AsSpan(56,4)));
            Check.True(LocalItemRules.OrdinaryNew(new(Guid.Empty,template,1,0,9,grant.Attributes,grant.Raw119,[])));
        }
        Ordinary(GiftEquipment() with {DailyDeletion=true},before,boundary);
        Ordinary(GiftEquipment() with {DailyDeletion=true},boundary,boundary.AddDays(1));
        Ordinary(GiftEquipment() with {DailyDeletion=true,RelativeLifetimeSeconds=30},boundary,boundary.AddSeconds(30));
        Ordinary(GiftEquipment() with {DailyDeletion=true,ResourceExpiration=boundary.AddSeconds(15).ToUnixTimeSeconds()},boundary,boundary.AddSeconds(15));
        var saturday=DateTimeOffset.Parse("2026-10-17T06:00:00+08:00");
        Ordinary(GiftEquipment() with {WeeklyDeletionDay=6},saturday.AddSeconds(-1),saturday);
        Ordinary(GiftEquipment() with {WeeklyDeletionDay=6},saturday,saturday.AddDays(7));
        var thursday=DateTimeOffset.Parse("2026-10-22T06:00:00+08:00");
        Ordinary(GiftEquipment() with {WeeklyDeletionDay=4},thursday.AddSeconds(-1),thursday);
        Ordinary(GiftEquipment() with {WeeklyDeletionDay=4},thursday,thursday.AddDays(7));
        const string oculusRecovery="[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[stackable type]\n`[waste]` 0\n[stack limit]\n5\n[weekly delete item]\n4\n";
        var oculus=LocalPvfGiftItemTemplates.Parse(10312870,false,oculusRecovery,Hash);
        Check.Equal((byte)4,oculus.WeeklyDeletionDay!.Value);Check.Equal(5u,oculus.StackLimit);
        Check.Equal((ushort)65,oculus.FirstBagSlot);Check.True(oculus.PvfGiftItem);
        Ordinary(oculus,thursday.AddSeconds(-1),thursday);Ordinary(oculus,thursday,thursday.AddDays(7));
        foreach(string invalidDay in new[]{"-1","7","4 6"})
            Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(10312870,false,
                oculusRecovery.Replace("[weekly delete item]\n4","[weekly delete item]\n"+invalidDay,StringComparison.Ordinal),Hash));
        var sealedTemplate=GiftEquipment() with {InitialSealed=true};var sealedGrant=LocalGiftBoxRules.Grant(sealedTemplate,1,GiftNow);
        var sealedRow=new LocalItemAsset(Guid.Empty,sealedTemplate,1,0,9,sealedGrant.Attributes,sealedGrant.Raw119,[]);
        Check.Equal((byte)1,sealedGrant.Attributes.Binding);Check.Equal((byte)1,sealedGrant.Raw119[13]);Check.Equal((byte)0,sealedGrant.Raw119[89]);
        Check.True(LocalItemRules.OrdinaryNew(sealedRow));
        Check.True(!LocalItemRules.OrdinaryNew(sealedRow with {Attributes=sealedRow.Attributes with {Binding=0}}));
        Check.True(!LocalItemRules.OrdinaryNew(sealedRow with {Raw119=sealedRow.Raw119.SetItem(13,0)}));
        Check.True(!LocalItemRules.OrdinaryNew(sealedRow with {Raw119=sealedRow.Raw119.SetItem(89,1)}));
        var sealedStack=GiftTemplate(GiftStackId) with {InitialSealed=true};
        Check.True(LocalItemRules.ValidTemplate(sealedStack));
        Check.True(!LocalItemRules.ValidTemplate(sealedStack with {PvfGiftItem=false}));
        var stackGrant=LocalGiftBoxRules.Grant(sealedStack,2,GiftNow);
        var stackRow=new LocalItemAsset(Guid.Empty,sealedStack,2,0,sealedStack.FirstBagSlot,stackGrant.Attributes,stackGrant.Raw119,[]);
        Check.Equal((byte)1,stackGrant.Attributes.Binding);Check.Equal((byte)1,stackGrant.Raw119[13]);Check.Equal((byte)0,stackGrant.Raw119[89]);
        Check.True(LocalItemRules.OrdinaryNew(stackRow));
        Check.True(!LocalItemRules.OrdinaryNew(stackRow with {Attributes=stackRow.Attributes with {Binding=0}}));
        foreach(string attach in new[]{"sealing","sealing trade"})
        {
            string definition="[equipment type]\n`[creature]` 0\n[attach type]\n`["+attach+"]`\n[usable job]\n`[all]`\n[daily delete item]\n1\n";
            var product=LocalPvfGiftSpecialResources.Parse(700007,definition,Hash);Check.Equal(attach=="sealing"?(byte)3:(byte)4,product.AttachType);
            Check.True(product.Template.InitialSealed);Check.True(product.Template.DailyDeletion);
            var grant=LocalGiftSpecialRewards.Create(product,0,before);Check.Equal(boundary.ToUnixTimeSeconds(),grant.Attributes.ExpiresAt!.Value);
            Check.Equal((byte)1,grant.Attributes.Binding);Check.Equal((byte)1,grant.Core153[13]);Check.Equal((byte)0,grant.Core153[89]);
            _=LocalSpecialAssetsRules.PlanGrant(LocalGameplayProfile.Empty,[grant]);
            Check.Throws<InvalidDataException>(()=>LocalSpecialAssetsRules.PlanGrant(LocalGameplayProfile.Empty,[grant with {Core153=grant.Core153.SetItem(13,0)}]));
            var weekly=LocalPvfGiftSpecialResources.Parse(700007,definition.Replace("[daily delete item]\n1","[weekly delete item]\n6",StringComparison.Ordinal),Hash);
            Check.Equal((byte)6,weekly.Template.WeeklyDeletionDay!.Value);
            Check.Equal(saturday.AddDays(7).ToUnixTimeSeconds(),LocalGiftSpecialRewards.Create(weekly,0,saturday).Attributes.ExpiresAt!.Value);
            var weekly4=LocalPvfGiftSpecialResources.Parse(700007,definition.Replace("[daily delete item]\n1","[weekly delete item]\n4",StringComparison.Ordinal),Hash);
            Check.Equal((byte)4,weekly4.Template.WeeklyDeletionDay!.Value);
            foreach(var time in new[]{thursday.AddSeconds(-1),thursday})
            {
                long expected=(time<thursday?thursday:thursday.AddDays(7)).ToUnixTimeSeconds();
                var timed=LocalGiftSpecialRewards.Create(weekly4,0,time);
                Check.Equal(expected,timed.Attributes.ExpiresAt!.Value);
                Check.Equal(expected,(long)BinaryPrimitives.ReadInt32LittleEndian(timed.Core153.AsSpan(56,4)));
            }
            Check.Throws<InvalidDataException>(()=>LocalPvfGiftSpecialResources.Parse(700007,
                definition.Replace("[daily delete item]\n1","[weekly delete item]\n7",StringComparison.Ordinal),Hash));
            Check.Throws<InvalidDataException>(()=>LocalPvfGiftSpecialResources.Parse(700007,definition+"[weekly delete item]\n6\n",Hash));
            Check.Throws<InvalidDataException>(()=>LocalPvfGiftSpecialResources.Parse(700007,definition+"[monthly delete item]\n1\n",Hash));
        }
        return Task.CompletedTask;
    }
    private static Task GiftWeaponTemplates()
    {
        var canonical=GiftTemplate(20);var template=canonical with {PvfGiftItem=true,RelativeLifetimeSeconds=3600,
            ResourceExpiration=GiftExpiry,DailyDeletion=true,InitialSealed=true};
        var grant=LocalGiftBoxRules.Grant(template,1,GiftNow);
        var row=new LocalItemAsset(Guid.NewGuid(),template,1,0,9,grant.Attributes,grant.Raw119,[]);
        var weapon=LocalItemRules.ToWeapon(row);Check.Equal(template,weapon.FrozenTemplate!);Check.True(LocalItemRules.Same(row,LocalItemRules.FromWeapon(weapon)));
        foreach(var invalid in new[]{template with {TemplateId=21},template with {Kind=LocalItemKind.Equipment},template with {ResourceHash=new string('B',64)},
            template with {MaximumDurability=46},template with {MinimumLevel=2},template with {UsableJobs=1},template with {FirstBagSlot=10}})
            Check.Throws<InvalidDataException>(()=>LocalItemRules.FromWeapon(weapon with {FrozenTemplate=invalid}));
        var plain=LocalItemRules.ToWeapon(row with {Template=canonical});Check.True(plain.FrozenTemplate is null);
        Check.Equal(canonical,LocalItemRules.FromWeapon(plain).Template);
        var weekly=template with {DailyDeletion=false,WeeklyDeletionDay=6};
        Check.Equal(weekly,LocalItemRules.FromWeapon(LocalItemRules.ToWeapon(row with {Template=weekly})).Template);
        const string definition="[equipment type]\n`[weapon]`\n[usable job]\n`[all]`\n[minimum level]\n1\n[durability]\n45\n";
        Check.Equal(LocalPvfItemTemplates.Parse(20,true,definition,Hash),LocalPvfGiftItemTemplates.Parse(20,true,definition,Hash));
        var relative=LocalPvfGiftItemTemplates.Parse(20,true,definition+"[usable period]\n7\n",Hash);
        Check.Equal(LocalItemKind.Weapon,relative.Kind);Check.True(relative.PvfGiftItem);Check.Equal(7u*86400,relative.RelativeLifetimeSeconds);
        var absolute=LocalPvfGiftItemTemplates.Parse(20,true,definition+"[expiration date]\n`2030-10-28 06:00:00`\n",Hash);
        Check.Equal(GiftExpiry,absolute.ResourceExpiration!.Value);Check.True(absolute.PvfGiftItem);
        var sealedWeapon=LocalPvfGiftItemTemplates.Parse(20,true,definition+"[attach type]\n`[sealing]`\n",Hash);
        Check.True(sealedWeapon.InitialSealed);Check.True(sealedWeapon.PvfGiftItem);
        return Task.CompletedTask;
    }
    private static async Task GiftEquipmentLifetimeStorage()
    {
        await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);var store=(await path.OpenStoreAsync());
        var now=DateTimeOffset.Parse("2030-01-04T05:59:59+08:00");var firstNow=now;
        var equipment=GiftEquipment() with {DailyDeletion=true};
        var weapon=GiftTemplate(20) with {PvfGiftItem=true,RelativeLifetimeSeconds=3600,WeeklyDeletionDay=6,InitialSealed=true,WeaponQualification=LocalWeaponQualification.None};
        var legacy=GiftTemplate(20) with {TemplateId=700006};
        var definition=UsageGift(null,new(equipment.TemplateId,1,equipment),new(weapon.TemplateId,1,weapon),new(legacy.TemplateId,1,legacy));
        GameSession LifetimeOwner(MySqlStateStore database)=>new(8,new LocalCommerceExecutor(database,new GiftCatalog(definition),new GiftTemplates(),
            new LocalAssetsExecutor(database,new LocalEntryExecutor(database,new Characters())),clock:()=>now));
        LocalAssetsSnapshot committed;Guid weaponId;long equipmentExpiry;
        await using(var owner=LifetimeOwner(store))
        {
            await Enter(owner);var bought=await Run(owner,new LocalCashBuyCommand(1040,900001));var source=bought.Assets!.Items.Single();
            string before=CashCartFacts(path);var request=new LocalCashPackageOpenCommand(1041,source.Slot);
            Sql(path,"CREATE TRIGGER reject_timed_weapon BEFORE INSERT ON local_weapon_assets FOR EACH ROW BEGIN IF NEW.template_id=20 THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='timed weapon rollback'; END IF; END");
            Check.Equal(LocalCommerceStatus.PersistenceFailure,(await Run(owner,request)).Result);Check.Equal(before,CashCartFacts(path));
            Sql(path,"DROP TRIGGER reject_timed_weapon");var opened=await Run(owner,request);Check.Equal(LocalCommerceStatus.PackageOpened,opened.Result);
            var actualWeapon=LocalItemRules.All(opened.Assets!).Single(row=>row.Template.TemplateId==20);weaponId=actualWeapon.InstanceId;
            Check.Equal(weapon,actualWeapon.Template);Check.Equal(firstNow.ToUnixTimeSeconds()+3600,actualWeapon.Attributes.ExpiresAt!.Value);
            Check.Equal((byte)1,actualWeapon.Attributes.Binding);Check.Equal((byte)1,actualWeapon.Raw119[13]);
            var actualEquipment=opened.Assets!.Items.Single();equipmentExpiry=firstNow.AddSeconds(1).ToUnixTimeSeconds();
            Check.Equal(equipment,actualEquipment.Template);Check.Equal(equipmentExpiry,actualEquipment.Attributes.ExpiresAt!.Value);
            var move=new LocalAssetMove(1042,0,actualWeapon.Slot,20,0,3,12,0,0,uint.MaxValue,0,0);
            var worn=(LocalAssetsOutcome)(await owner.SubmitAsync(new LocalAssetsMoveCommand(move))).Outcome!;
            Check.Equal(LocalAssetsStatus.Moved,worn.Result);committed=worn.Assets!;
            Check.Equal(weapon,Account(owner).Selected!.Worn.Single().Template);Check.Equal(weaponId,committed.Worn.Single().InstanceId);
            using(var db=Open(path))using(var sql=db.CreateCommand())
            {
                sql.CommandText="SELECT JSON_TYPE(JSON_EXTRACT(CONVERT(attributes_json USING utf8mb4),'$.FrozenWeaponTemplate')) FROM local_weapon_assets WHERE template_id=20";
                Check.Equal("OBJECT",(string)sql.ExecuteScalar()!);
                sql.CommandText="SELECT JSON_TYPE(JSON_EXTRACT(CONVERT(attributes_json USING utf8mb4),'$.FrozenWeaponTemplate')) FROM local_weapon_assets WHERE template_id=700006";
                Check.True(sql.ExecuteScalar() is DBNull);
            }
            await owner.SubmitAsync(new LocalExitCommand(0));
        }
        now=now.AddDays(2);var reopened=(await path.RestartStoreAsync());await reopened.InitializeLocalEntryAsync(default);
        await using var reconnected=LifetimeOwner(reopened);await Enter(reconnected);var account=Account(reconnected);
        var restored=await reopened.ReadAssetsAsync(account,default);Check.True(LocalItemRules.SameAssets(committed,restored));
        Check.Equal(weapon,account.Selected!.Worn.Single().Template);Check.Equal(weaponId,account.Selected.Worn.Single().InstanceId);
        Check.Equal(firstNow.ToUnixTimeSeconds()+3600,restored.Worn.Single().Attributes.ExpiresAt!.Value);
        Check.Equal(equipmentExpiry,restored.Items.Single().Attributes.ExpiresAt!.Value);
        Check.True(restored.Weapons.Single(row=>row.Weapon.TemplateId==700006).FrozenTemplate is null);
        Sql(path,"UPDATE local_weapon_assets SET attributes_json=json_set(CONVERT(attributes_json USING utf8mb4),'$.FrozenWeaponTemplate.Kind',1) WHERE template_id=20");
        await Check.ThrowsAsync<InvalidDataException>(async()=>await reopened.ReadAssetsAsync(account,default));
        Sql(path,"UPDATE local_weapon_assets SET attributes_json=json_set(CONVERT(attributes_json USING utf8mb4),'$.FrozenWeaponTemplate.Kind',0,'$.FrozenWeaponTemplate.ResourceHash','"+new string('B',64)+"') WHERE template_id=20");
        await Check.ThrowsAsync<InvalidDataException>(async()=>await reopened.ReadAssetsAsync(account,default));
    }
}
