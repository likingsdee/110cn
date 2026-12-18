using MySqlConnector;
using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private const string WeeklyMaterial="[name]\n`Synthetic weekly material`\n[stackable type]\n`[material]` 0\n[attach type]\n`[trade]`\n[usable job]\n`[all]`\n[/usable job]\n[weekly delete item]\n";
    private static Task GiftWeeklyCalendar()
    {
        var monday=DateTimeOffset.Parse("2026-10-19T06:00:00+08:00");
        for(byte day=0;day<7;day++)
        {
            var expected=monday.AddDays(day==0?6:day-1);
            var material=LocalPvfGiftItemTemplates.Parse(GiftMaterialId,false,WeeklyMaterial+day+"\n",Hash);
            Check.Equal(day,material.WeeklyDeletionDay!.Value);
            var special=LocalPvfGiftSpecialResources.Parse(700007,"[equipment type]\n`[creature]` 0\n[attach type]\n`[trade]`\n[usable job]\n`[all]`\n[weekly delete item]\n"+day+"\n",Hash);
            Check.Equal(day,special.Template.WeeklyDeletionDay!.Value);
            foreach(var now in new[]{expected.AddSeconds(-1),expected,expected.AddSeconds(1)})
            {
                long deadline=(now<expected?expected:expected.AddDays(7)).ToUnixTimeSeconds();
                var grant=LocalGiftBoxRules.Grant(material,20,now);
                Check.Equal(deadline,grant.Attributes.ExpiresAt!.Value);
                Check.Equal(deadline,(long)BinaryPrimitives.ReadInt32LittleEndian(grant.Raw119.AsSpan(56,4)));
                var pet=LocalGiftSpecialRewards.Create(special,0,now);
                Check.Equal(deadline,pet.Attributes.ExpiresAt!.Value);
                Check.Equal(deadline,(long)BinaryPrimitives.ReadInt32LittleEndian(pet.Core153.AsSpan(56,4)));
            }
        }
        foreach(string invalid in new[]{"-1","7","256","1 2","","[weekly delete item]\n4"})
            Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(GiftMaterialId,false,WeeklyMaterial+invalid,Hash));
        var current=LocalPvfGiftItemTemplates.Parse(GiftMaterialId,false,WeeklyMaterial+"0",Hash);
        var legacy=current with {WeeklyDeletionDay=4,WeaponQualification=LocalWeaponQualification.Unknown};
        Check.True(LocalItemRules.SameBoxSourceTemplate(legacy,current));
        Check.Equal((byte)4,legacy.WeeklyDeletionDay!.Value);
        Check.True(!LocalItemRules.SameBoxSourceTemplate(legacy,current with {ResourceHash=new string('B',64)}));
        Check.True(!LocalItemRules.SameBoxSourceTemplate(legacy,current with {TemplateId=GiftMaterialId+1}));
        Check.True(!LocalItemRules.SameBoxSourceTemplate(legacy,current with {WeeklyDeletionDay=1}));
        Check.True(!LocalItemRules.SameBoxSourceTemplate(current,legacy));
        return Task.CompletedTask;
    }

    private static async Task GiftWeeklyMaterialStorage()
    {
        await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);
        var store=(await path.OpenStoreAsync());var now=DateTimeOffset.Parse("2026-10-21T23:00:00+08:00");
        long deadline=DateTimeOffset.Parse("2026-10-22T06:00:00+08:00").ToUnixTimeSeconds();
        var material=LocalPvfGiftItemTemplates.Parse(GiftMaterialId,false,WeeklyMaterial+"4",Hash);
        var box=UsageGift(null,new LocalGiftBoxReward(GiftMaterialId,20,material));
        GameSession CalendarOwner(MySqlStateStore database)=>new(8,new LocalCommerceExecutor(database,new GiftCatalog(box),
            new GiftTemplates(),new LocalEntryExecutor(database,new Characters()),clock:()=>now));
        LocalItemAsset saved;
        await using(var owner=CalendarOwner(store))
        {
            await Enter(owner);var purchase=await Run(owner,new LocalCashBuyCommand(1100,900001));
            Check.Equal(LocalCommerceStatus.CashBought,purchase.Result);
            var request=new LocalCashPackageOpenCommand(1101,purchase.Assets!.Items.Single().Slot);
            string facts=CashCartFacts(path);
            Sql(path,"CREATE TRIGGER reject_weekly_material BEFORE INSERT ON local_item_assets FOR EACH ROW BEGIN IF json_extract(CONVERT(NEW.template_json USING utf8mb4),'$.TemplateId')="+GiftMaterialId+" THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='weekly material rollback'; END IF; END");
            Check.Equal(LocalCommerceStatus.PersistenceFailure,(await Run(owner,request)).Result);Check.Equal(facts,CashCartFacts(path));
            Sql(path,"DROP TRIGGER reject_weekly_material");
            var opened=await Run(owner,request);Check.Equal(LocalCommerceStatus.PackageOpened,opened.Result);
            saved=opened.Assets!.Items.Single(row=>row.Template.TemplateId==GiftMaterialId);
            Check.Equal(20u,saved.Count);Check.Equal(deadline,saved.Attributes.ExpiresAt!.Value);
            Check.Equal(LocalCommerceStatus.Replayed,(await Run(owner,request)).Result);
            await owner.SubmitAsync(new LocalExitCommand(0));
        }
        now=now.AddHours(2);var reopened=(await path.RestartStoreAsync());await reopened.InitializeLocalEntryAsync(default);
        await using var connected=CalendarOwner(reopened);await Enter(connected);
        var restored=await reopened.ReadAssetsAsync(Account(connected),default);
        Check.True(LocalItemRules.Same(saved,restored.Items.Single(row=>row.Template.TemplateId==GiftMaterialId)));
    }

    internal static Task ActualWeeklyGiftMaterial()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var gifts=new LocalPvfGiftBoxCatalog(provider);gifts.Prepare([490709069]);
        var box=gifts.Get(490709069)??throw new Exception("Actual weekly material box is unavailable");
        var material=gifts.Templates[490709084];Check.Equal((byte)4,material.WeeklyDeletionDay!.Value);
        Check.Equal("9A9FB9C3F77AD64045D6C71645E072828F7BA08D537EC70D6DB37DEAE0E73E21",material.ResourceHash);
        var state=GiftState(box.Template);
        // Source debit also checks real UTC; select a future Wednesday 23:00
        // CST so this weekly boundary vector never acquires an expired source.
        var wall=DateTimeOffset.UtcNow;
        var now=DateTimeOffset.FromUnixTimeSeconds(LocalCashPurchaseLimits.WeekStart(wall))
            .ToOffset(TimeSpan.FromHours(8)).AddDays(2).AddHours(17);
        if(now<=wall)now=now.AddDays(7);
        Check.Equal(DayOfWeek.Wednesday,now.DayOfWeek);Check.Equal(23,now.Hour);
        var grant=LocalGiftBoxRules.Grant(box.Template,1,now);
        var source=state.Assets.Items.Single() with {Attributes=grant.Attributes,Raw119=grant.Raw119};
        var character=state.Account.Selected! with {Level=box.Template.MinimumLevel};
        var account=state.Account with {Selected=character,Characters=[character]};
        var plan=LocalGiftBoxRules.Plan(account,state.Assets with {Items=[source]},65,[],box,now);
        var reward=plan.Assets.Items.Single(row=>row.Template.TemplateId==490709084);
        Check.Equal(20u,reward.Count);Check.Equal(now.AddHours(7).ToUnixTimeSeconds(),reward.Attributes.ExpiresAt!.Value);
        Check.True(plan.Assets.Items.All(row=>row.Template.TemplateId!=490709069));
        return Task.CompletedTask;
    }
}
