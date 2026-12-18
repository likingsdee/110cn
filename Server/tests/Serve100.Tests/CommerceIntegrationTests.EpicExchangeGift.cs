using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private const string EpicExchangeFlag="[set epic exchange instance type]\n";
    private static Task GiftEpicExchangeRules()
    {
        const string purchase="[need material]\n700003 300\n[/need material]\n";
        var definition=UpgradeDefinition(UpgradeSource+EpicExchangeFlag+purchase);
        var (account,before)=GiftState();
        Check.True(definition.SetEpicExchangeInstanceType);
        Check.True(definition.Materials.IsEmpty);
        Check.True(LocalItemRules.All(LocalGiftBoxRules.Plan(account,before,65,[new(20,0)],definition,GiftNow,random:_=>0).Assets)
            .Single().Attributes.EpicExchangeInstance);
        var material=GiftRow(GiftTemplate(GiftMaterialId),121,300);
        before=before with {Items=before.Items.Add(material)};
        var plan=LocalGiftBoxRules.Plan(account,before,65,[new(20,0)],definition,GiftNow,random:_=>0);
        var reward=LocalItemRules.All(plan.Assets).Single(r=>r.Template.TemplateId==20);
        Check.True(reward.Attributes.EpicExchangeInstance);Check.True(LocalItemRules.SupportedNew(reward));
        Check.Equal(1,plan.Debits.Length);Check.True(LocalItemRules.Same(material,plan.Assets.Items.Single()));
        LocalAssetsRules.ValidateGameplayPlan(account,before,plan.Character,plan.Assets);
        Check.True(!LocalItemRules.OrdinaryNew(material with {Attributes=material.Attributes with {EpicExchangeInstance=true}}));
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(account,before,65,[new(GiftStackId,0)],definition,GiftNow));
        var mixed=definition with {SelectionCount=1,Categories=[new([new(GiftStackId,1,GiftTemplate(GiftStackId))],[])]};
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(account,before,65,[new(GiftStackId,0)],mixed,GiftNow));
        foreach(string tail in new[]{EpicExchangeFlag+"1\n",EpicExchangeFlag+"0\n",EpicExchangeFlag+EpicExchangeFlag})
            Check.Throws<InvalidDataException>(()=>UpgradeDefinition(UpgradeSource+tail));
        foreach(string invalid in new[]{purchase.Replace("300","0"),purchase.Replace("700003 300","700003"),
            purchase.Replace("[/need material]\n",""),purchase+purchase})
            Check.Throws<InvalidDataException>(()=>UpgradeDefinition(UpgradeSource+EpicExchangeFlag+invalid));
        Check.Throws<InvalidDataException>(()=>LocalPvfGiftBoxCatalog.Parse(GiftTemplate(GiftBoxId),
            "[stackable type]\n`[usable cera package]` 0\n[package data]\n20 1\n[/package data]\n"+EpicExchangeFlag,
            (id,count,reason)=>new(id,count,UpgradeEquipment,reason)));
        var ordinary=UpgradeDefinition();
        Check.True(!LocalItemRules.All(LocalGiftBoxRules.Plan(account,before,65,[new(20,0)],ordinary,GiftNow,random:_=>0).Assets)
            .Single(r=>r.Template.TemplateId==20).Attributes.EpicExchangeInstance);
        // Purchase-price parsing is shared by fixed, selected and random boxes.
        foreach(string text in new[]{
            "[stackable type]\n`[usable cera package]` 0\n[package data]\n20 1\n[/package data]\n",
            "[stackable type]\n`[booster]` 0\n[booster info]\n[equipment]\n1 20 100 1\n[/equipment]\n[/booster info]\n",
            "[stackable type]\n`[booster selection]` 0\n[booster selection num]\n1\n[booster select category]\n0 0\n[equipment]\n20 1\n[/equipment]\n[/booster select category]\n"})
        {
            var parsed=LocalPvfGiftBoxCatalog.Parse(GiftTemplate(GiftBoxId),text+purchase,
                (id,count,reason)=>new(id,count,GiftTemplate(id),reason));
            Check.True(parsed.Materials.IsEmpty);
            var opened=LocalGiftBoxRules.Plan(account,before,65,parsed.SelectionCount<0?[]:[new(20,0)],parsed,GiftNow,random:_=>0);
            Check.Equal(1,opened.Debits.Length);Check.True(LocalItemRules.Same(material,opened.Assets.Items.Single()));
        }
        return Task.CompletedTask;
    }

    internal static void ActualEpicExchangeGift(PvfResourceProvider resources)
    {
        var catalog=new LocalPvfGiftBoxCatalog(resources);catalog.Prepare([490023478]);
        var definition=catalog.Get(490023478);
        Check.True(definition is not null,catalog.UnavailableReasons.GetValueOrDefault(490023478u)??"Gift definition missing");
        Check.True(definition!.SetEpicExchangeInstanceType);Check.Equal(1,definition.SelectionCount);
        Check.Equal(15,definition.Categories.Length);Check.Equal(4,definition.Categories.Count(c=>c.Rewards.IsEmpty));
        Check.Equal(135,definition.Categories.Sum(c=>c.Rewards.Length));
        Check.True(definition.Materials.IsEmpty);
        var (account,before)=GiftState(definition.Template);
        account=account with {Selected=account.Selected! with {Level=100}};
        // Observed native request: slot73, category0/0, 100050882, no attribute rows.
        var request=LocalCommercePackets.ReadGiftBoxUse(Convert.FromHexString("4900010000000000C2A7F6050000"));
        Check.Equal(100050882u,request.Candidates.Single().Items.Single());
        var source=before.Items.Single() with {Slot=request.Slot};
        before=before with {Items=[source]};
        foreach(var category in definition.Categories.Where(c=>!c.Rewards.IsEmpty))
        {
            Check.True(category.UnavailableReason is null,category.UnavailableReason??"Category unavailable");
            foreach(var candidate in category.Rewards)
            {
                var plan=LocalGiftBoxRules.Plan(account,before,request.Slot,[new(candidate.TemplateId,0)],definition,GiftNow,category.Index,category.SubIndex);
                var item=LocalItemRules.All(plan.Assets).Single();
                Check.Equal(candidate.TemplateId,item.Template.TemplateId);Check.Equal(1u,item.Count);
                Check.True(item.Attributes.EpicExchangeInstance);Check.True(LocalItemRules.SupportedNew(item));
                Check.True(item.Attributes.ExpiresAt is null);Check.Equal(candidate.Template!.MaximumDurability,item.Attributes.Durability);
                Check.Equal(1,plan.Debits.Length);Check.Equal(source.InstanceId,plan.Debits.Single().InstanceId);
                LocalAssetsRules.ValidateGameplayPlan(account,before,plan.Character,plan.Assets);
            }
        }
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(account,before,request.Slot,[new(100050882,0)],definition,GiftNow,1,3));
    }
}
