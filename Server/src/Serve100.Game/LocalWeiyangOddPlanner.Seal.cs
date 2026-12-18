using System.Collections.Immutable;

namespace Serve100.Game;

public sealed partial class LocalWeiyangOddPlanner
{
    public LocalWeiyangOddPlan Seal(LocalWeiyangOddInput input)
    {
        var context=new Context();var template=Input(input,context);var options=Options(context);
        if(input.TradeState!="unseal")throw Bad("Only an unsealed odd can be sealed");
        var resource=catalog.GetSealResources();context.Add(resource.Source);string kind=Kind(template);
        var exceptions=resource.Exceptions.SingleOrDefault(r=>r.OddType==kind);
        var grades=resource.Grades.SingleOrDefault(r=>r.OddType==kind);var costs=new List<LocalWeiyangOddMaterial>();
        foreach(var option in input.State.EnumerateOptions())
        {
            var definition=Definition(option.TypeId,option.MountingId,context);
            if(exceptions is not null&&exceptions.Costs.TryGetValue(definition.Key,out uint special))costs.Add(new(exceptions.Material,special));
            else
            {
                int grade=LocalWeiyangOddNativeTypes.GetSealGrade(definition.NativeColumns[0],definition.NativeColumns[1],options.OddPowerSeparation,option.Value);
                if(grades is null||grade==0||!grades.Costs.TryGetValue(grade,out uint cost))throw Bad("Odd sealing grade cost is missing");
                costs.Add(new(grades.Material,cost));
            }
        }
        return new(input.TemplateId,input.State,"seal",Sum(costs),LocalWeiyangSampling.Policy,[],LocalWeiyangOddOperation.Seal,0,false,[input],context.Sources);
    }
    public LocalWeiyangOddDisjointPlan Disjoint(LocalWeiyangOddInput input)
    {
        var context=new Context();var template=Input(input,context);var resource=catalog.GetDisjointResources();context.Add(resource.Source);
        var reward=resource.Rewards.SingleOrDefault(r=>r.OddType==Kind(template)&&r.Rarity==Rarity(template.Rarity))??throw Bad("Odd disjoint reward is missing");
        return new(input,Sum([reward.Reward]),LocalWeiyangSampling.Policy,context.Sources);
    }
    public void RevalidateDisjoint(LocalWeiyangOddDisjointPlan plan)
    {
        if(plan.Policy!=LocalWeiyangSampling.Policy||plan.Rewards.IsDefault||plan.Sources.IsDefault)throw Bad("Odd disjoint plan is incomplete");
        var expected=Disjoint(plan.Input);
        if(!expected.Rewards.SequenceEqual(plan.Rewards)||!expected.Sources.SequenceEqual(plan.Sources))throw Bad("Odd disjoint frozen facts conflict");
    }
}
