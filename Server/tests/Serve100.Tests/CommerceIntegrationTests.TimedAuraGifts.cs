using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private static Task TimedAuraModels()
    {
        const string rows="[avatar type select]\n7 0 0 1500 0 0 0\n364 0 0 3000 0 0 0\n120 0 0 3000 0 0 0\n0 0 0 6500 0 0 2 `[C socket]` `[C socket]`\n[/avatar type select]\n";
        foreach(var (model,days) in new[]{(1u,7u),(2u,364u),(3u,120u),(4u,0u)})
        {
            var product=LocalPvfGiftSpecialResources.Parse(990124,BaseGiftAura+rows,Hash,model);
            var created=LocalGiftSpecialRewards.Create(product,0,GiftNow,123);
            Check.Equal(days*86400,product.Template.RelativeLifetimeSeconds);
            Check.Equal(days==0?(long?)null:GiftNow.ToUnixTimeSeconds()+days*86400,created.Attributes.ExpiresAt);
            Check.Equal(days==0?30:0,created.Avatar!.Sockets.Length);
        }
        Check.Throws<InvalidDataException>(()=>LocalPvfGiftSpecialResources.Parse(990124,BaseGiftAura+rows.Replace("364 ","24856 "),Hash,2));
        Check.Throws<InvalidDataException>(()=>LocalPvfGiftSpecialResources.Parse(990124,BaseGiftAura+rows,Hash,2,resourcePeriod:120));
        Check.Throws<InvalidDataException>(()=>LocalPvfGiftSpecialResources.Parse(990124,BaseGiftAura+rows,Hash,2,verifiedLifetimeSeconds:120*86400));
        const string source="[stackable type]\n`[booster selection]` 0\n[attach type]\n`[trade]`\n[usable job]\n`[all]`\n[/usable job]\n";
        var once=LocalPvfGiftItemTemplates.Parse(990125,false,source,Hash);
        Check.Equal(once,LocalPvfGiftItemTemplates.Parse(990125,false,source+"[attach type]\n`[trade]`\n",Hash));
        Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(990125,false,source+"[attach type]\n`[account]`\n",Hash));
        Check.Throws<InvalidDataException>(()=>new GiftResourceScript(source+"[stack limit]\n1\n[stack limit]\n1\n").Section("stack limit"));
        // The gift reader permits identical attachment declarations. The
        // generic commerce reader has no field-specific duplicate exception.
        Check.Equal("`[trade]`",CommerceResourceTexts.Section(source,"attach type").Trim());
        Check.Throws<InvalidDataException>(()=>CommerceResourceTexts.Section(source+"[attach type]\n`[trade]`\n","attach type"));
        Check.Throws<InvalidDataException>(()=>CommerceResourceTexts.Section(source+"[attach type]\n`[account]`\n","attach type"));
        Check.Throws<InvalidDataException>(()=>CommerceResourceTexts.Section(source+"[stack limit]\n1\n[stack limit]\n1\n","stack limit"));
        return Task.CompletedTask;
    }
    private static async Task ActualTimedAuraGifts()
    {
        if(string.IsNullOrWhiteSpace(Program.ExternalFixtures))throw new InvalidDataException("Explicit read-only PVF evidence is required");
        using var provider=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var catalog=new LocalPvfGiftBoxCatalog(provider);catalog.Prepare([2683226,490019082,10302222]);
        var items=new LocalPvfItemTemplates(provider);items.RegisterGiftTemplates(catalog.Templates.Values);
        foreach(var template in catalog.Templates.Values)Check.Equal(template,items.Get(template.TemplateId)!);
        var mail=new LocalPlayerMailPolicy(provider,items);mail.Prepare(catalog.TemplateIds);
        var outer=catalog.Get(2683226)??throw new InvalidDataException(catalog.UnavailableReasons.GetValueOrDefault(2683226u));
        Check.Equal(12,outer.RandomPools.Length);
        var innerIds=outer.RandomPools.SelectMany(p=>p.Entries).Select(e=>e.Reward.TemplateId).Distinct().ToArray();Check.Equal(10,innerIds.Length);
        foreach(var pool in outer.RandomPools)
        {
            var entry=pool.Entries.Single();Check.True(entry.Reward.UnavailableReason is null,entry.Reward.UnavailableReason??"");
            var (account,assets)=GiftState(outer.Template);
            byte job=(byte)Enumerable.Range(0,16).First(j=>(pool.UsableJobs&(1<<j))!=0);
            var character=account.Selected! with {Job=job};account=account with {Selected=character,Characters=[character]};
            var plan=LocalGiftBoxRules.Plan(account,assets,65,[],outer,GiftNow,random:_=>0);
            Check.Equal(entry.Reward.TemplateId,plan.Assets.Items.Single().Template.TemplateId);
        }
        foreach(uint id in innerIds)
        {
            var definition=catalog.Get(id)??throw new InvalidDataException(catalog.UnavailableReasons.GetValueOrDefault(id));
            var rewards=definition.Categories.Single().Rewards;Check.Equal(4,rewards.Length);
            foreach(var reward in rewards)
            {
                Check.True(reward.UnavailableReason is null,reward.UnavailableReason??"");
                var grant=LocalGiftSpecialRewards.Create(reward.SpecialProduct!,0,GiftNow,123);Check.True(grant.Attributes.ExpiresAt is null);
                Check.Equal((ushort)9,grant.Template.WornSlot);Check.Equal(0,grant.Avatar!.Sockets.Length);
            }
        }
        await VerifyAuraGiftTcp(outer,outer.RandomPools[0].Entries.Single().Reward);
        await VerifyAuraGiftTcp(catalog.Get(2683229)!,catalog.Get(2683229)!.Categories.Single().Rewards[0]);
        foreach(var (id,days) in new[]{(490019082u,364u),(10302222u,120u)})
        {
            var definition=catalog.Get(id)??throw new InvalidDataException(catalog.UnavailableReasons.GetValueOrDefault(id));
            var reward=definition.Categories.Single().Rewards.Single();Check.True(reward.UnavailableReason is null,reward.UnavailableReason??"");
            var product=reward.SpecialProduct!;Check.Equal((long)days,product.ResourcePeriod);Check.Equal(days*86400,product.Template.RelativeLifetimeSeconds);
            var created=LocalGiftSpecialRewards.Create(product,0,GiftNow,123);Check.Equal(GiftNow.ToUnixTimeSeconds()+days*86400,created.Attributes.ExpiresAt!.Value);
            await VerifyAuraGiftTcp(definition,reward,days*86400);
        }
    }
}
