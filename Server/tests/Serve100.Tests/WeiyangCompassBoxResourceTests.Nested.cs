using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class WeiyangCompassBoxResourceTests
{
    private static Task Nested()
    {
        foreach(uint inner in new uint[]{490707519,490707958,490708567,490708842,490709358,490017505})
        {
            var outer=Source.Replace("1 101 25000 1 102 25000 1 103 25000 1 104 25000 1",$"1 {inner} 1 1",StringComparison.Ordinal);
            var texts=new Dictionary<string,string>{{"stackable/outer.stk",outer},{"stackable/inner.stk",Source}};
            var indices=new Dictionary<string,IReadOnlyDictionary<long,string>>
                {{"equipment",new Dictionary<long,string>()},{"stackable",new Dictionary<long,string>{{8001,"stackable/outer.stk"},{inner,"stackable/inner.stk"}}}};
            var catalog=new LocalPvfGiftBoxCatalog(new CommerceResourceTexts(texts,indices));catalog.Prepare([8001]);
            var box=catalog.Get(8001)??throw new InvalidDataException(catalog.UnavailableReasons.GetValueOrDefault(8001U));
            var reward=box.RandomPools.Single().Entries.Single().Reward;
            Check.Equal(inner,reward.TemplateId);Check.True(reward.UnavailableReason is null);
            Check.True(reward.Template is {Kind:LocalItemKind.Stackable,PvfGiftItem:true});
            var character=new LocalCharacter(1,0,"NESTED",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,100,100,5,0,new('A',64));
            var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character);
            var grant=LocalGiftBoxRules.Grant(box.Template,1,DateTimeOffset.UnixEpoch.AddYears(56));
            var source=new LocalItemAsset(Guid.NewGuid(),box.Template,1,0,65,grant.Attributes,grant.Raw119,[]);
            var before=new LocalAssetsSnapshot(account.OwnerGuid,1,1,0,[]){Items=[source]};
            var plan=LocalGiftBoxRules.Plan(account,before,65,[],box,DateTimeOffset.UnixEpoch.AddYears(56),random:_=>0);
            var acquired=plan.Assets.Items.Single();
            Check.Equal(inner,acquired.Template.TemplateId);Check.Equal((byte)0,acquired.Location);
            Check.Equal(1U,acquired.Count);Check.True(acquired.Attributes.WeiyangCompass is null);
        }
        return Task.CompletedTask;
    }
}
