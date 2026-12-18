using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class RuneGiftTests
{
    private static Task RuneRestrictedGifts()
    {
        var product=LocalPvfGiftSpecialResources.Parse(100400002,RuneText,RuneHash);
        var reward=new LocalGiftBoxReward(100400002,1,null){SpecialProduct=product,AttachType=product.AttachType};
        var character=new LocalCharacter(1,0,"RUNE",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"")
            {Gameplay=LocalGameplayProfile.Empty with {Initialized=true}};
        var owner=Guid.NewGuid();var account=new LocalAccountSnapshot("local",owner,1,LocalEntryPhase.TownReady,[character],character);
        var sourceGrant=LocalGiftBoxRules.Grant(PersistenceBox,2,RuneNow);
        var source=new LocalItemAsset(Guid.NewGuid(),PersistenceBox,2,0,65,sourceGrant.Attributes,sourceGrant.Raw119,[]);
        var before=new LocalAssetsSnapshot(owner,1,1,character.Revision,[]){Items=[source]};
        foreach(var (disjoint,transport) in new[]{(true,false),(false,true),(true,true)})
        {
            var definition=new LocalGiftBoxDefinition(PersistenceBox,1,[new([reward],[])])
                {SetDisjointInstanceType=disjoint,SetBanTransportStone=transport};
            int draws=0;
            var plan=LocalGiftBoxRules.Plan(account,before,65,[new(reward.TemplateId,0)],definition,RuneNow,
                random:upper=>{Check.Equal(5UL-(ulong)draws,upper);draws++;return 0;});
            Check.Equal(3,draws);
            var rune=plan.Character.Gameplay.SpecialAssets.Items.Single();
            Check.Equal(disjoint,rune.Attributes.DisjointRestricted);Check.Equal(transport,rune.Attributes.BanTransportStone);
            Check.True(!rune.Attributes.EpicExchangeInstance);Check.Equal((byte)0,rune.Attributes.Binding);
            Check.Equal((byte)0,rune.Core153[13]);Check.Bytes([1,2,3],rune.Core153.AsSpan(114,3).ToArray());
            Check.True(rune.Rune is {DetailId:var detail}&&detail==Guid.Empty);
            var remainder=LocalItemRules.All(plan.Assets).Single();
            Check.True(LocalItemRules.Same(source with {Count=1},remainder));
            Check.Equal(1u,plan.Debits.Single().Count);
            LocalAssetsRules.ValidateGameplayPlan(account,before,plan.Character,plan.Assets);
            var saved=plan.Character.Gameplay.MaterializeSpecialAssets(Guid.NewGuid,()=>throw new Exception("Talisman allocated a pet serial"));
            var restored=JsonSerializer.Deserialize<LocalGameplayProfile>(JsonSerializer.Serialize(saved))!;
            Check.True(LocalSpecialAssetsRules.SameState(saved.SpecialAssets,restored.SpecialAssets));
            var changed=restored with {SpecialAssets=restored.SpecialAssets with {Items=[restored.SpecialAssets.Items.Single() with
                {Attributes=rune.Attributes with {DisjointRestricted=!disjoint}}]}};
            Check.Throws<InvalidDataException>(()=>LocalSpecialAssetsRules.ValidateSpecialTransition(restored,changed));
            foreach(var invalid in new[]{reward with {Template=PersistenceBox},reward with {Wallet=new(Gold:1)},
                reward with {UnavailableReason="Unavailable talisman"},
                reward with {SpecialProduct=product with {Template=product.Template with {Rune=null}}},
                reward with {SpecialProduct=new(SpecialAssetsTests.Template(LocalSpecialItemKind.Pet),ImmutableDictionary<byte,ushort>.Empty,0,0,1)}})
            {
                int invalidDraws=0;
                Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(account,before,65,[new(invalid.TemplateId,0)],
                    definition with {Categories=[new([invalid],[])]},RuneNow,random:_=>{invalidDraws++;return 0;}));
                Check.Equal(0,invalidDraws);
            }
        }
        return Task.CompletedTask;
    }
}
