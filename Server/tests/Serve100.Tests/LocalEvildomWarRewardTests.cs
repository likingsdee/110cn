using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static class LocalEvildomWarRewardTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Evildom reward draws preserve complete per-group card weights and empty outcomes",Weights);
        yield return("Evildom reward expansion uses actual container output while flag zero grants the original box",Expansion);
        yield return("Evildom reward preflight rejects any positive unavailable branch before the first random draw",Preflight);
        yield return("Evildom original rewards retain their actual source and admission rejects copied or decoded expansion plans",SourceProof);
        yield return("Evildom admission reserves capacity for every positive branch before drawing any reward",Capacity);
        yield return("Evildom four free talisman slots cannot filter a five talisman positive reward branch",RuneCapacity);
        yield return("Evildom carry weight is checked for the heaviest positive branch before drawing",WeightCapacity);
    }
    private static LocalItemTemplate Item(uint id)=>new(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,999,0,1,ushort.MaxValue,new('A',64)){PvfGiftItem=true};
    private static readonly DateTimeOffset Now=new(2026,11,13,10,0,0,TimeSpan.FromHours(8));
    private static LocalCharacter Character=>LocalEvildomWarAdmissionTests.Source().Account.Selected!;
    private static Task Weights()
    {
        var table=new LocalEvildomWarRewardTable(0,new('B',64),
        [new(0,0,0,false,100,4,5000,new(100,1,Item(100))),new(0,1,0,false,101,5,5000,new(101,1,Item(101))),
         new(0,2,3,false,-1,0,9372,null),new(0,3,3,false,102,1,500,new(102,1,Item(102))),
         new(1,0,0,false,103,1,1000,new(103,1,Item(103)))]);
        var seen=new List<ulong>();
        var bundle=LocalEvildomWarRewardRules.Freeze(table,Character,Now,upper=>{seen.Add(upper);return upper-1;});
        Check.True(seen.Take(3).SequenceEqual(new ulong[]{10000,9872,1000}));
        Check.Equal(3,bundle.Cards.Length);Check.Equal(1,bundle.Cards[0].Row);Check.Equal(9872UL,bundle.Cards[1].TotalWeight);
        Check.Equal(5U,bundle.Grants.Single(row=>row.Template.TemplateId==101).Count);
        var mode=Mode(table);LocalEvildomWarRewardRules.Validate(bundle,mode);
        Check.Throws<InvalidDataException>(()=>LocalEvildomWarRewardRules.Validate(bundle with {Cards=bundle.Cards.RemoveAt(0)},mode));
        Check.Throws<InvalidDataException>(()=>LocalEvildomWarRewardRules.Validate(bundle with
            {Cards=bundle.Cards.SetItem(0,bundle.Cards[0] with {Draw=0})},mode));
        var empty=LocalEvildomWarRewardRules.Freeze(table,Character,Now,_=>0);
        Check.True(empty.Cards.Any(row=>row.ItemId==-1&&row.Count==0));Check.True(empty.Grants.All(row=>row.Template.TemplateId!=102));
        return Task.CompletedTask;
    }
    private static Task Expansion()
    {
        var box=new LocalGiftBoxDefinition(Item(100),-1,[new([new(200,2,Item(200))],[])]){Usage=new(CooldownMilliseconds:100)};
        var table=new LocalEvildomWarRewardTable(2,new('B',64),
            [new(0,0,0,true,100,3,1,null){Container=box},new(0,1,1,false,100,7,1,new(100,1,Item(100)))]);
        var bundle=LocalEvildomWarRewardRules.Freeze(table,Character,Now,_=>0);
        Check.Equal(6U,bundle.Grants.Single(row=>row.Template.TemplateId==200).Count);
        Check.Equal(7U,bundle.Grants.Single(row=>row.Template.TemplateId==100).Count);
        Check.True(bundle.Specials.IsEmpty);Check.Equal(2,bundle.Cards.Length);
        return Task.CompletedTask;
    }
    private static Task Preflight()
    {
        var table=new LocalEvildomWarRewardTable(6,new('B',64),
            [new(0,0,0,false,100,1,9999,new(100,1,Item(100))),new(0,1,0,true,999,1,1,null)]);
        int draws=0;Check.Throws<InvalidDataException>(()=>LocalEvildomWarRewardRules.Freeze(table,Character,Now,upper=>{draws++;return 0;}));
        Check.Equal(0,draws);
        return Task.CompletedTask;
    }
    private static Task SourceProof()
    {
        var (account,assets)=LocalEvildomWarAdmissionTests.Source();
        var direct=new LocalEvildomWarRewardTable(2,new('B',64),[new(0,0,0,false,100,3,1,new(100,1,Item(100)))]);
        var bundle=LocalEvildomWarRewardRules.Freeze(direct,account.Selected!,Now,_=>0);
        var forged=bundle with {Cards=bundle.Cards.SetItem(0,bundle.Cards[0] with {Items=[new(0,999,99)]}),
            Grants=bundle.Grants.SetItem(0,bundle.Grants[0] with {Template=Item(999),Count=99})};
        Check.Throws<InvalidDataException>(()=>LocalEvildomWarRewardRules.Validate(forged,Mode(direct)));
        var box=new LocalGiftBoxDefinition(Item(100),-1,[new([new(200,2,Item(200))],[])]);
        var expanded=direct with {Rows=[new(0,0,0,true,100,3,1,null){Container=box}]};
        var original=LocalEvildomWarRewardRules.Freeze(expanded,account.Selected!,Now,_=>0);var mode=Mode(expanded);
        var context=LocalEvildomWarAdmissionTests.Context(account,mode) with {Rewards=original};
        _=LocalEvildomWarAdmissionRules.Plan(account,assets,context,mode,Now);
        var copied=original with {Cards=original.Cards.SetItem(0,original.Cards[0] with {Items=[new(0,999,99)]}),
            Grants=original.Grants.SetItem(0,original.Grants[0] with {Template=Item(999),Count=99})};
        Check.Throws<InvalidDataException>(()=>LocalEvildomWarAdmissionRules.Plan(account,assets,context with {Rewards=copied},mode,Now));
        var decoded=System.Text.Json.JsonSerializer.Deserialize<LocalEvildomWarRewardBundle>(System.Text.Json.JsonSerializer.Serialize(original))!;
        LocalEvildomWarRewardRules.Validate(decoded,mode);
        Check.Throws<InvalidDataException>(()=>LocalEvildomWarAdmissionRules.Plan(account,assets,context with {Rewards=decoded},mode,Now));
        return Task.CompletedTask;
    }
    private static Task Capacity()
    {
        var (account,original)=LocalEvildomWarAdmissionTests.Source();var empty=original with {BagExpansion=0};var item=Item(100) with {StackLimit=1};
        var grants=LocalGiftBoxRules.MaterializeSystemRewards(account.Selected!,[new(100,28,item)],Now,probe:true).Grants;
        var occupied=LocalAssetMutations.PlanChange(account,empty,[],grants,new());
        occupied=LocalItemRules.WithItems(occupied,LocalItemRules.All(occupied).Select((row,index)=>row with {InstanceId=Guid.NewGuid(),Slot=checked((ushort)(65+index))}));
        Check.Equal(28,LocalItemRules.All(occupied).Count());Check.Equal(0,occupied.BagExpansion);
        var table=new LocalEvildomWarRewardTable(2,new('B',64),
            [new(0,0,0,false,100,4,5000,new(100,1,item)),new(0,1,0,false,100,5,5000,new(100,1,item))]);
        int draws=0;
        Check.Throws<InvalidDataException>(()=>LocalEvildomWarRewardRules.FreezeForAdmission(table,account,occupied,Now,upper=>{draws++;return 0;}));
        Check.Equal(0,draws);
        var enough=LocalItemRules.WithItems(occupied,LocalItemRules.All(occupied).Skip(1));
        var reward=LocalEvildomWarRewardRules.FreezeForAdmission(table,account,enough,Now,upper=>{draws++;return 0;});
        Check.Equal(4U,reward.Grants.Single().Count);Check.Equal(1,draws);
        return Task.CompletedTask;
    }
    private static Task RuneCapacity()
    {
        var (source,assets)=LocalEvildomWarAdmissionTests.Source();
        var template=new LocalSpecialTemplate(100400002,LocalSpecialItemKind.RuneTotem,34,0,95,1,new('A',64)){Rune=new(0,1,3,1,9)};
        var product=new LocalGiftSpecialProduct(template,ImmutableDictionary<byte,ushort>.Empty,0,0,1);
        LocalGiftBoxReward Reward(uint count)=>new(100400002,count,null){SpecialProduct=product};
        var pending=LocalGiftBoxRules.MaterializeSystemRewards(source.Selected!,[Reward(76)],Now,probe:true);
        var profile=LocalSpecialAssetsRules.PlanGrant(source.Selected!.Gameplay,pending.Specials).MaterializeSpecialAssets(Guid.NewGuid,()=>1);
        var character=source.Selected! with {Gameplay=profile};var account=source with {Selected=character,Characters=[character]};
        var box=new LocalGiftBoxDefinition(Item(10310783),-1,[new([Reward(1)],[])]);
        var table=new LocalEvildomWarRewardTable(0,new('B',64),
            [new(0,0,0,true,10310783,4,5000,null){Container=box},new(0,1,0,true,10310783,5,5000,null){Container=box}]);
        var smaller=LocalEvildomWarRewardRules.Freeze(table,character,Now,_=>0);
        LocalEvildomWarRewardClaimRules.ProbeCapacity(account,assets,smaller);
        var larger=LocalEvildomWarRewardRules.Freeze(table,character,Now,upper=>upper-1);
        Check.Throws<InvalidDataException>(()=>LocalEvildomWarRewardClaimRules.ProbeCapacity(account,assets,larger));
        int draws=0;Check.Throws<InvalidDataException>(()=>LocalEvildomWarRewardRules.FreezeForAdmission(table,account,assets,Now,upper=>{draws++;return 0;}));
        Check.Equal(0,draws);
        var enough=character with {Gameplay=profile with {SpecialAssets=profile.SpecialAssets with {Items=profile.SpecialAssets.Items.RemoveAt(0)}}};
        var accepted=LocalEvildomWarRewardRules.FreezeForAdmission(table,account with {Selected=enough,Characters=[enough]},assets,Now,_=>0);
        Check.Equal(4,accepted.Specials.Length);return Task.CompletedTask;
    }
    private static Task WeightCapacity()
    {
        var (source,empty)=LocalEvildomWarAdmissionTests.Source();var character=source.Selected! with {Stats=new(ImmutableDictionary<string,long>.Empty.Add("inventory_limit",45))};
        var account=source with {Selected=character,Characters=[character]};var assets=empty with {BagExpansion=0,CarryLimits=new(new CarryPolicy(),45)};
        var table=new LocalEvildomWarRewardTable(2,new('B',64),
            [new(0,0,0,false,100,4,5000,new(100,1,Item(100))),new(0,1,0,false,100,5,5000,new(100,1,Item(100)))]);
        LocalEvildomWarRewardClaimRules.ProbeCapacity(account,assets,LocalEvildomWarRewardRules.Freeze(table,character,Now,_=>0));
        int draws=0;Check.Throws<InvalidDataException>(()=>LocalEvildomWarRewardRules.FreezeForAdmission(table,account,assets,Now,upper=>{draws++;return 0;}));Check.Equal(0,draws);
        var enough=character with {Stats=new(ImmutableDictionary<string,long>.Empty.Add("inventory_limit",50))};
        var accepted=LocalEvildomWarRewardRules.FreezeForAdmission(table,account with {Selected=enough,Characters=[enough]},assets with {CarryLimits=new(new CarryPolicy(),50)},Now,_=>0);
        Check.Equal(4U,accepted.Grants.Single().Count);return Task.CompletedTask;
    }
    private sealed class CarryPolicy:ILocalAssetCarryPolicy
    {public long GoldCarryLimit(byte level)=>long.MaxValue;public long ItemWeight(uint id)=>10;}
    private static LocalEvildomWarModeDefinition Mode(LocalEvildomWarRewardTable table)
    {
        var source=LocalEvildomWarAdmissionTests.Mode(table.Mode);
        var groups=table.Rows.GroupBy(row=>row.Group).Select(group=>new LocalEvildomWarRewardGroup(group.Key,
            group.Select(row=>ImmutableArray.Create((int)row.Card,row.Expand?1:0,row.ItemId,(int)row.Count,(int)row.Weight)).ToImmutableArray())).ToImmutableArray();
        return source with {SourceHash=table.ResourceHash,RewardGroupIds=groups.Select(group=>group.Id).ToImmutableArray(),
            Rules=source.Rules with {RewardGroups=groups}};
    }
}
