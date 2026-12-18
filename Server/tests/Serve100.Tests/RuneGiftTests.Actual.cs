using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class RuneGiftTests
{
    internal static IEnumerable<(string,Func<Task>)> ActualCases()
    {yield return("Rune gift actual selection boxes grant every complete reward and prepare regional random sources",RuneActualGifts);}
    private static Task RuneActualGifts()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        uint[] ids=[490708141,490708142,490708236,490708321,490708740,490708878,490708924,490708995,
            490709027,490709519,490017512,490020435,490021281,490014161,
            490019755,490022649,490023598,490023599,490709319,490709406];
        var catalog=new LocalPvfGiftBoxCatalog(provider);catalog.Prepare(ids);
        foreach(uint id in ids)Check.True(catalog.Get(id) is not null,$"Gift {id}: "+(catalog.UnavailableReasons.GetValueOrDefault(id)??"definition missing"));
        Check.Equal(100u,catalog.Get(490709027)!.Usage!.CooldownMilliseconds);
        foreach(var (id,count) in new (uint,int)[]{(490708995,310),(490709519,310),(490019755,434),(490022649,434),
            (490023598,434),(490023599,434),(490709319,7),(490709406,434)})
        {
            var definition=catalog.Get(id)!;Check.Equal(count,definition.Categories.Sum(c=>c.Rewards.Length));
            bool restricted=id is not (490708995 or 490709519);
            Check.Equal(restricted,definition.SetDisjointInstanceType);Check.True(!definition.SetBanTransportStone);
            // Box490709319 declares only [at swordman]; the other sources allow all jobs.
            byte job=checked((byte)Enumerable.Range(0,16).First(value=>(definition.Template.UsableJobs&(1<<value))!=0));
            var character=new LocalCharacter(1,0,"RUNE",job,100,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"")
                {Gameplay=LocalGameplayProfile.Empty with {Initialized=true}};
            var owner=Guid.NewGuid();var account=new LocalAccountSnapshot("local",owner,1,LocalEntryPhase.TownReady,[character],character);
            var source=LocalGiftBoxRules.Grant(definition.Template,1,RuneNow);
            var before=new LocalAssetsSnapshot(owner,1,1,character.Revision,[])
                {Items=[new(Guid.NewGuid(),definition.Template,1,0,65,source.Attributes,source.Raw119,[])]};
            foreach(var category in definition.Categories)
            foreach(var candidate in category.Rewards)
            {
                Check.True(candidate.UnavailableReason is null,candidate.UnavailableReason??"Reward unavailable");
                Check.Equal(LocalSpecialItemKind.RuneTotem,candidate.SpecialProduct!.Template.Kind);
                Check.Equal(restricted?(byte)2:(byte)1,candidate.SpecialProduct.Template.Rune!.Group);
                Check.Equal((byte)1,candidate.AttachType);
                int draws=0;
                var plan=LocalGiftBoxRules.Plan(account,before,65,[new(candidate.TemplateId,0)],definition,RuneNow,
                    category.Index,category.SubIndex,random:upper=>{Check.Equal(restricted?(ulong)(5-draws):3UL,upper);draws++;return 2;},
                    runes:restricted?[]:[new(candidate.TemplateId,1,2,0)]);
                Check.True(LocalItemRules.All(plan.Assets).All(row=>row.Template.TemplateId!=id));
                var rune=plan.Character.Gameplay.SpecialAssets.Items.Single();
                Check.Equal(candidate.TemplateId,rune.Template.TemplateId);Check.Equal((byte)46,rune.Location);
                Check.Equal(restricted?3:1,draws);
                Check.Bytes(restricted?[3,4,5]:[1,2,5],rune.Core153.AsSpan(114,3).ToArray());
                Check.Equal(restricted,rune.Attributes.DisjointRestricted);Check.True(!rune.Attributes.BanTransportStone);
                Check.Equal((byte)0,rune.Attributes.Binding);Check.Equal((byte)0,rune.Core153[13]);
                Check.True(rune.Attributes.ExpiresAt is null);Check.Equal(1,plan.Debits.Length);
                LocalAssetsRules.ValidateGameplayPlan(account,before,plan.Character,plan.Assets);
            }
        }
        return Task.CompletedTask;
    }
}
