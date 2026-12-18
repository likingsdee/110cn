using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static class LocalDungeonCompletionRewardTests
{
    private const uint Item=LocalDungeonCompletionRewardRules.TimeGuideStone;
    private static readonly LocalItemTemplate Template=new(Item,LocalItemKind.Stackable,121,176,ushort.MaxValue,28,0,1,ushort.MaxValue,
        new string('A',64));
    private static readonly LocalItemTemplate Equipment=new(408030089,LocalItemKind.Equipment,121,176,21,1,45,1,ushort.MaxValue,
        new string('D',64)){WornSlotIsNative=true,WeaponQualification=LocalWeaponQualification.None};

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Dungeon completion accepts PVF quantities without a fixed total or stack split",NativeQuantity);
        yield return("Dungeon completion actual grants accept the frozen PVF item quantities and reject an altered total",GrantIdentity);
        yield return("Dungeon completion validates every supported PVF item instead of assuming time-guide stone",MixedItems);
        yield return("Dungeon completion accepts a native one-item equipment row",EquipmentItem);
    }

    private static LocalDungeonCompletionRewardPlan Plan(uint total)
    {
        var rows=ImmutableArray.CreateBuilder<LocalDungeonCompletionItemReward>();
        for(uint left=total;left>0;)
        {
            uint count=Math.Min(Template.StackLimit,left);
            rows.Add(new(Template,count,new(0,0),new byte[119].ToImmutableArray(),[]));left-=count;
        }
        var plan=new LocalDungeonCompletionRewardPlan(LocalDungeonCompletionRewardRules.Policy,new string('B',64),100000002,0,1,total,rows.ToImmutable());
        LocalDungeonCompletionRewardRules.Validate(plan);return plan;
    }

    private static Task NativeQuantity()
    {
        var low=Plan(23);var high=Plan(28);
        Check.Equal(1,low.Items.Length);Check.Equal(1,high.Items.Length);
        Check.True(low.Items.All(item=>item.Count<=Template.StackLimit));Check.True(high.Items.All(item=>item.Count<=Template.StackLimit));
        Check.Equal((uint)23,low.Items.Aggregate(0U,(sum,item)=>sum+item.Count));
        Check.Equal((uint)28,high.Items.Aggregate(0U,(sum,item)=>sum+item.Count));
        Check.Throws<InvalidDataException>(()=>LocalDungeonSpecialRewardRules.ValidateGrants(null,LocalDungeonCompletionRewardRules.Grants(low)
            .Select((_,index)=>new LocalAssetGrantResult(Guid.NewGuid(),Item,0,(ushort)(121+index),5)).ToImmutableArray()));
        return Task.CompletedTask;
    }

    private static Task GrantIdentity()
    {
        var plan=Plan(26);var actual=plan.Items.Select((item,index)=>new LocalAssetGrantResult(Guid.NewGuid(),Item,0,(ushort)(121+index),item.Count)).ToImmutableArray();
        LocalDungeonCompletionRewardRules.ValidateCombinedGrants(null,plan,actual);
        Check.Throws<InvalidDataException>(()=>LocalDungeonCompletionRewardRules.ValidateCombinedGrants(null,plan,
            actual.SetItem(0,actual[0] with {Granted=actual[0].Granted+1})));
        return Task.CompletedTask;
    }

    private static Task MixedItems()
    {
        var other=Template with {TemplateId=10313056};
        var rows=ImmutableArray.Create(
            new LocalDungeonCompletionItemReward(Template,5,new(0,0),new byte[119].ToImmutableArray(),[]),
            new LocalDungeonCompletionItemReward(other,4,new(0,0),new byte[119].ToImmutableArray(),[]));
        var plan=new LocalDungeonCompletionRewardPlan(LocalDungeonCompletionRewardRules.Policy,new string('C',64),100000002,0,1,9,rows);
        LocalDungeonCompletionRewardRules.Validate(plan);
        var actual=ImmutableArray.Create(
            new LocalAssetGrantResult(Guid.NewGuid(),Template.TemplateId,0,121,5),
            new LocalAssetGrantResult(Guid.NewGuid(),other.TemplateId,0,122,4));
        LocalDungeonCompletionRewardRules.ValidateCombinedGrants(null,plan,actual);
        Check.Throws<InvalidDataException>(()=>LocalDungeonCompletionRewardRules.ValidateCombinedGrants(null,plan,
            actual.SetItem(1,actual[1] with {Granted=3})));
        return Task.CompletedTask;
    }

    private static Task EquipmentItem()
    {
        var raw=new byte[119].ToImmutableArray();
        var plan=new LocalDungeonCompletionRewardPlan(LocalDungeonCompletionRewardRules.Policy,new string('E',64),100000002,0,1,1,
            [new(Equipment,1,new(123456,45),raw,[])]);
        LocalDungeonCompletionRewardRules.Validate(plan);
        var actual=ImmutableArray.Create(new LocalAssetGrantResult(Guid.NewGuid(),Equipment.TemplateId,0,121,1));
        LocalDungeonCompletionRewardRules.ValidateCombinedGrants(null,plan,actual);
        Check.Throws<InvalidDataException>(()=>LocalDungeonCompletionRewardRules.ValidateCombinedGrants(null,plan,
            actual.SetItem(0,actual[0] with {Slot=3})));
        return Task.CompletedTask;
    }
}
