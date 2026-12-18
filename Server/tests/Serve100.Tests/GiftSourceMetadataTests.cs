using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class GiftSourceMetadataTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Gift source value remains sale metadata and never becomes an opening fee",Value);
        yield return("Gift duplicate gift restrictions preserve native idempotence without admitting conflicting blocks",DuplicateRestrictions);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Actual gift source sale-value metadata opens invitation box and retains missing meteorite reward refusal",Actual);
        yield return("Actual gift restricted equipment uses canonical templates and preserves every acquisition marker",ActualRestrictions);
    }
    private static Task Value()
    {
        string original=CashGiftCatalogTests.Definition(CashGiftCatalogTests.Box);
        foreach(string value in new[]{"0","150000000","2147483647"})
        {
            var catalog=CashGiftCatalogTests.Catalog(boxDefinition:original+"[value]\n"+value+"\n");
            var box=catalog.FindGiftBox(CashGiftCatalogTests.Box)??throw new Exception("Valid sale value rejected");
            VerifyNoFee(box);
        }
        foreach(string suffix in new[]{"[value]\n-1\n","[value]\n1 2\n","[value]\n4294967296\n","[value]\n","[value]\n1\n[value]\n1\n"})
        {
            bool rejected=false;
            try{rejected=CashGiftCatalogTests.Catalog(boxDefinition:original+suffix).FindGiftBox(CashGiftCatalogTests.Box) is null;}
            catch(InvalidDataException){rejected=true;}
            Check.True(rejected,"Malformed sale value must be rejected");
        }
        return Task.CompletedTask;
    }
    private static Task DuplicateRestrictions()
    {
        string original=CashGiftCatalogTests.Definition(CashGiftCatalogTests.Box);
        const string block="[impossible contents]\n`gift`\n[/impossible contents]\n";
        var box=CashGiftCatalogTests.Catalog(boxDefinition:original+block+block).FindGiftBox(CashGiftCatalogTests.Box);
        Check.True(box is not null);VerifyNoFee(box!);
        foreach(string suffix in new[]{block+block.Replace("`gift`","`ban redeemitem`"),block+"[impossible contents]\n`gift`\n",
            block+block+"[/impossible contents]\n",block+block.Replace("[/impossible contents]","[unexpected]"),block+block+"unexpected\n"})
            Check.True(CashGiftCatalogTests.Catalog(boxDefinition:original+suffix).FindGiftBox(CashGiftCatalogTests.Box) is null);
        return Task.CompletedTask;
    }
    private static void VerifyNoFee(LocalGiftBoxDefinition box)
    {
        var now=DateTimeOffset.Parse("2026-10-26T23:00:00+08:00");
        var character=new LocalCharacter(1,0,"GIFT",0,100,0,0,new CommerceIntegrationTests.Characters().Get(0)!.Stats,38,0,0,0,0,0,box.Template.ResourceHash);
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character,0);
        var grant=LocalGiftBoxRules.Grant(box.Template,1,now);
        var source=new LocalItemAsset(Guid.NewGuid(),box.Template,1,0,65,grant.Attributes,grant.Raw119,[]);
        var before=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,character.Id,character.Revision,[]){Items=[source]};
        Check.Equal(0,box.Materials.Length);
        var after=LocalGiftBoxRules.Plan(account,before,65,[],box,now,random:_=>0);
        Check.Equal(before.Gold,after.Assets.Gold);Check.Equal(before.Cera,after.Assets.Cera);
        Check.True(after.Assets.Items.All(row=>row.InstanceId!=source.InstanceId));
        Check.True(after.Rewards.Length>0);
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalPvfGiftBoxCatalog(resources);catalog.Prepare([8562,10002501]);
        foreach(uint id in new uint[]{8562,10002501})
        {
            var box=catalog.Get(id)??throw new Exception($"Gift {id}: {catalog.UnavailableReasons.GetValueOrDefault(id)}");
            if(id==8562)VerifyNoFee(box);
            else Check.True(box.RandomPools.SelectMany(pool=>pool.Entries).Any(entry=>entry.Reward.TemplateId==10002505&&entry.Reward.UnavailableReason is not null));
        }
        return Task.CompletedTask;
    }
    private static Task ActualRestrictions()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        uint[] ids=[10313457,490708226,490708227,490708228];
        var catalog=new LocalPvfGiftBoxCatalog(resources);catalog.Prepare(ids);
        var now=DateTimeOffset.Parse("2026-10-26T23:00:00+08:00");
        int canonical=0,granted=0;
        foreach(uint id in ids)
        {
            var box=catalog.Get(id)??throw new Exception($"Restricted gift {id}: {catalog.UnavailableReasons.GetValueOrDefault(id)}");
            Check.True(box.SetDisjointInstanceType);
            if(id==10313457)Check.True(box.SetBanTransportStone);
            var character=new LocalCharacter(1,0,"GIFT",0,100,0,0,new CommerceIntegrationTests.Characters().Get(0)!.Stats,38,0,0,0,0,0,box.Template.ResourceHash);
            var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character,0);
            var sourceGrant=LocalGiftBoxRules.Grant(box.Template,1,now);
            var source=new LocalItemAsset(Guid.NewGuid(),box.Template,1,0,65,sourceGrant.Attributes,sourceGrant.Raw119,[]);
            var before=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,character.Id,character.Revision,[]){Items=[source]};
            foreach(var category in box.Categories.Where(c=>c.UnavailableReason is null&&!c.Rewards.IsEmpty))
            {
                var choices=category.Rewards.Take(box.SelectionCount>0?box.SelectionCount:category.Rewards.Length)
                    .Select(r=>new LocalGiftBoxSelection(r.TemplateId,0)).ToImmutableArray();
                var plan=LocalGiftBoxRules.Plan(account,before,65,choices,box,now,category.Index,category.SubIndex);
                LocalAssetsRules.ValidateGameplayPlan(account,before,plan.Character,plan.Assets);
                foreach(var row in LocalItemRules.All(plan.Assets))
                {
                    Check.True(row.Attributes.DisjointRestricted);
                    Check.Equal(box.SetBanTransportStone,row.Attributes.BanTransportStone);
                    Check.True(LocalItemRules.SupportedNew(row));
                    Check.Equal(catalog.Templates[row.Template.TemplateId],row.Template);
                    if(!row.Template.PvfGiftItem)canonical++;
                    granted++;
                }
            }
        }
        Check.True(granted>0&&canonical>0);
        return Task.CompletedTask;
    }
}
