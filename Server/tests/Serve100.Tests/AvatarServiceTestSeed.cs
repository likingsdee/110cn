using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static class AvatarServiceTestSeed
{
    internal static (LocalAccountSnapshot Account,LocalAssetsSnapshot Assets) Empty()
    {
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)!;
        var profile=new LocalGameplayProfile([],new(0,13,0,0,156,156,0,100,80),
            LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(3156,1)},true);
        var character=new LocalCharacter(1,0,"Cinema",template.Job,22,1,2,template.Stats,39,0,2000,240,5,0,template.SourceHash)
            {Gameplay=profile};
        var owner=Guid.NewGuid();
        var account=new LocalAccountSnapshot("local",owner,1,LocalEntryPhase.TownReady,[character],character);
        return(account,new(owner,1,character.Id,character.Revision,[]){BagExpansion=0});
    }

    internal static (LocalGameplayProfile Profile,LocalAssetsSnapshot Assets) PlanGrant(
        LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalItemTemplate source,ushort? slot=null)
    {
        var template=SpecialAssetsTests.Template(LocalSpecialItemKind.Avatar);
        var now=DateTimeOffset.UtcNow;
        var avatar=LocalGiftSpecialRewards.Avatar(new(template,ImmutableDictionary<byte,ushort>.Empty.Add(2,ushort.MaxValue)),2,now);
        var profile=LocalSpecialAssetsRules.PlanGrant(account.Selected!.Gameplay,[avatar]);
        var next=LocalAssetsRules.PlanGrant(account,assets,LocalGiftBoxRules.Grant(source,3,now));
        if(slot is ushort fixedSlot)
            next=next with {Items=next.Items.Select(row=>row with {Slot=fixedSlot}).ToImmutableArray()};
        return(profile,next);
    }

    internal static (LocalAccountSnapshot Account,LocalAssetsSnapshot Assets) Materialized(LocalItemTemplate source,ushort? slot=null)
    {
        var (account,assets)=Empty();
        var planned=PlanGrant(account,assets,source,slot);
        var profile=planned.Profile.MaterializeSpecialAssets(Guid.NewGuid,
            ()=>throw new InvalidOperationException("An avatar seed cannot allocate a pet serial."));
        var character=account.Selected! with {Gameplay=profile};
        var items=LocalItemRules.WithItems(planned.Assets,LocalItemRules.All(planned.Assets)
            .Select(row=>row with {InstanceId=Guid.NewGuid()}));
        return(account with {Selected=character,Characters=[character]},items);
    }
}
