using System.Collections.Immutable;

namespace Serve100.Game;

public sealed partial class LocalWeiyangOddPlanner
{
    public const string RealCompoundPolicy="LocalWeiyangRealCompound/v2";
    public const string PositiveCompoundPolicy="LocalWeiyangRealCompound/110-v3";
    public const string ProtectedCompoundPolicy="LocalWeiyangRealCompound/110-v4";
    private LocalWeiyangOddPlan CompoundCore(LocalWeiyangOddInput first,LocalWeiyangOddInput second,int floor,bool onlyMaterial,Func<int,int> random,string? replayPolicy=null)
    {
        var context=new Context();var a=Input(first,context);var b=Input(second,context);
        if(a.SubType!=b.SubType)throw Bad("Odd compound inputs must share a subtype");
        bool legacy=replayPolicy==LocalWeiyangSampling.Policy;
        bool protect=a.SubType==0 && catalog.IsClient110 && replayPolicy is null or ProtectedCompoundPolicy;
        bool positive=protect || a.SubType==0 && catalog.IsClient110 && replayPolicy==PositiveCompoundPolicy;
        var options=Options(context);var pool=Floor(floor,context);var resource=catalog.GetCompoundResources();context.Add(resource.Source);
        var costs=new List<LocalWeiyangOddMaterial>();
        foreach(var input in new[]{a,b})
        {
            var cost=resource.Costs.SingleOrDefault(c=>c.OddType==Kind(input)&&c.Rarity==Rarity(input.Rarity))??throw Bad("Odd compound cost is missing");
            var rows=onlyMaterial?cost.OnlyMaterial:cost.Materials;if(rows.IsDefaultOrEmpty)throw Bad("Odd compound cost choice is missing");costs.AddRange(rows);
        }
        var transitions=a.SubType==0?resource.RealTransitions:resource.VirtualTransitions;
        int tradeIndex=Transition(transitions,"trade",first.TradeState,second.TradeState,random);
        string trade=tradeIndex switch {0=>"trade",1=>"seal",2=>"unseal",_=>throw Bad("Odd trade transition width is invalid")};
        LocalWeiyangOddCompoundOutput output;LocalWeiyangOddState state;
        if(a.SubType==0)
        {
            int rarityIndex=Transition(transitions,"rarity",Rarity(a.Rarity),Rarity(b.Rarity),random);
            // 品级代码并不递增，按真实词条数比较传说(6)和史诗(4)。
            if(protect)rarityIndex=Math.Max(rarityIndex,Math.Max(RealOptionCount(a.Rarity),RealOptionCount(b.Rarity))-1);
            var matches=resource.RealOutputs.Where(o=>o.TradeType==trade&&o.OptionCount==rarityIndex+1).ToArray();
            if(matches.Length!=1)throw Bad("Odd real output is absent or ambiguous");output=matches[0];
            var template=Template(output.TemplateId,context);
            byte rarity=rarityIndex switch {0=>2,1=>3,2=>6,3=>4,_=>throw Bad("Odd rarity transition width is invalid")};
            if(template.SubType!=0||template.Rarity!=rarity)throw Bad("Odd real output metadata conflicts with the recipe");
            if(legacy)
                state=State(Enumerable.Range(0,output.OptionCount).Select(_=>GenerateOption(template,"[real]",pool,context,random,false)).ToArray());
            else
            {
                var candidates=first.State.EnumerateOptions().Concat(second.State.EnumerateOptions()).ToList();
                if(candidates.Count<output.OptionCount)throw Bad("Odd real sources have too few options for the output rarity");
                var inherited=new List<LocalWeiyangOddOption>();
                // 以窗口发送的第一块玉为主玉。按来源位置移除，允许两块玉各自带有相同词条。
                if(protect)
                {
                    inherited.AddRange(first.State.EnumerateOptions().Take(Math.Min(2,(int)output.OptionCount)));
                    candidates.RemoveRange(0,inherited.Count);
                }
                while(inherited.Count<output.OptionCount)
                {
                    int index=random(candidates.Count);
                    inherited.Add(candidates[index]);candidates.RemoveAt(index);
                }
                // 先完成无放回抽取，再重掷被继承的负值，不改变后续词条的选取。
                if(positive)
                    for(int i=0;i<inherited.Count;i++)
                        if(inherited[i].Value<0)inherited[i]=PositiveJadeOption(inherited[i].TypeId,context,random);
                state=State(inherited);
            }
        }
        else
        {
            if(options.OddPowerSeparation!=10)throw Bad("Odd sampling v1 requires ten virtual grades");
            var strategy=resource.VirtualStrategies[LocalWeiyangSampling.Weighted(resource.VirtualStrategies.Select(s=>(ulong)s.Weight).ToArray(),random)];
            var left=first.State.EnumerateOptions().ToArray();var right=second.State.EnumerateOptions().ToArray();
            var selected=new List<LocalWeiyangOddOption>();
            switch(strategy.Strategy)
            {
                case "shuffle_2pick":
                    var all=left.Concat(right).ToList();
                    for(int i=0;i<2;i++){int at=random(all.Count);selected.Add(all[at]);all.RemoveAt(at);}break;
                case "divide_pick":selected.Add(left[random(left.Length)]);selected.Add(right[random(right.Length)]);break;
                case "random_1pick":
                    var colors=left.Concat(right).Select(o=>o.MountingId).Distinct().ToArray();byte color=colors[random(colors.Length)];
                    if(!pool.Pools.TryGetValue(Slot(color),out var bands))throw Bad("Odd compound color pool is missing");
                    var band=ChooseBand(bands,random);
                    if(!LocalWeiyangOddNativeTypes.TryGetTypeId(band.Key,out byte type))throw Bad("Odd compound pool type is unknown");
                    Definition(type,color,context);selected.Add(new(type,0,color));break;
                default:throw Bad("Odd compound option strategy is unsupported by the current policy");
            }
            var colorsWanted=selected.Select(o=>Slot(o.MountingId)).Order(StringComparer.Ordinal).ToArray();
            var matches=resource.VirtualOutputs.Where(o=>o.TradeType==trade&&o.OptionCount==selected.Count
                &&o.MountingSlots.Order(StringComparer.Ordinal).SequenceEqual(colorsWanted)).ToArray();
            if(matches.Length!=1)throw Bad("Odd virtual output is absent or ambiguous");output=matches[0];
            var template=Template(output.TemplateId,context);if(template.SubType!=1)throw Bad("Odd virtual output subtype conflicts");
            var grades=left.Concat(right).Select(o=>Grade(o,options.OddPowerSeparation,context)).ToArray();int low=grades.Min(),high=grades.Max();
            var ordered=new List<LocalWeiyangOddOption>();
            foreach(string slot in output.MountingSlots)
            {
                int at=selected.FindIndex(o=>Slot(o.MountingId)==slot);if(at<0)throw Bad("Odd output colors conflict with selected options");
                var original=selected[at];selected.RemoveAt(at);int grade=strategy.GradeStrategy switch
                {
                    "pick_grade"=>NonZero(low,high,random),
                    "pick_grade_p"=>Math.Min(10,NonZero(low,high,random)+1),
                    "pick_grade_m"=>Math.Max(1,NonZero(low,high,random)-1),
                    "random_grade"=>NonZero(1,10,random),
                    "random_grade_m"=>NonZero(1,low,random),
                    _=>throw Bad("Odd compound grade strategy is unsupported by the current policy")
                };
                var definition=Definition(original.TypeId,original.MountingId,context);var columns=definition.NativeColumns;
                if(columns[0]<0)throw Bad("Virtual compound definition has an unsupported negative value range");
                int minimum=columns[0]==columns[1]?columns[0]:checked(columns[0]+(grade-1)*columns[1]/10);
                int maximum=columns[0]==columns[1]?columns[1]:checked(grade*columns[1]/10);
                var result=OptionFromKey(definition.Key,original.MountingId,NonZero(minimum,maximum,random),context);
                if(Grade(result,10,context)!=grade)throw Bad("Odd compound grade cannot be represented by its definition");ordered.Add(result);
            }
            state=State(ordered);
        }
        Input(new(output.TemplateId,state,trade),context);
        string policy=protect?ProtectedCompoundPolicy:positive?PositiveCompoundPolicy:a.SubType==0&&!legacy?RealCompoundPolicy:LocalWeiyangSampling.Policy;
        return new(output.TemplateId,state,trade,Sum(costs),policy,[],LocalWeiyangOddOperation.Compound,floor,onlyMaterial,[first,second],context.Sources);
    }
    private static int Transition(ImmutableArray<LocalWeiyangOddTransition> transitions,string kind,string first,string second,Func<int,int> random)
    {
        var row=transitions.SingleOrDefault(r=>r.Kind==kind&&r.Inputs.Length==2
            &&(r.Inputs[0]==first&&r.Inputs[1]==second||r.Inputs[0]==second&&r.Inputs[1]==first))??throw Bad("Odd compound transition is missing");
        return LocalWeiyangSampling.Weighted(row.Weights.Select(w=>(ulong)w).ToArray(),random);
    }
    private int Grade(LocalWeiyangOddOption option,int separation,Context context)
    {
        var definition=Definition(option.TypeId,option.MountingId,context);
        int grade=LocalWeiyangOddNativeTypes.GetSealGrade(definition.NativeColumns[0],definition.NativeColumns[1],separation,option.Value);
        if(grade==0)throw Bad("Odd option has no grade in its definition");return grade;
    }
}
