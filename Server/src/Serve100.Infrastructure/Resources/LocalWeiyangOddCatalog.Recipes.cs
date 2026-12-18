using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalWeiyangOddCatalog
{
    private static bool OddType(string type)=>type is "odd real" or "odd virtual";
    private static bool Rarity(string rarity)=>rarity is "rare" or "unique" or "legendary" or "epic";
    private static bool Trade(string trade)=>trade is "trade" or "seal" or "unseal";
    private static ImmutableArray<LocalWeiyangOddMaterial> Materials(ImmutableArray<string> values)
    {
        if(values.IsEmpty||values.Length%2!=0)throw new InvalidDataException("Weiyang material row is incomplete");
        var rows=ImmutableArray.CreateBuilder<LocalWeiyangOddMaterial>();var ids=new HashSet<uint>();
        for(int n=0;n<values.Length;n+=2)
        {
            uint id=UInt(values[n]),count=UInt(values[n+1]);
            if(id==uint.MaxValue||count==0||!ids.Add(id))throw new InvalidDataException("Weiyang material identity or count is invalid");
            rows.Add(new(id,count));
        }
        return rows.ToImmutable();
    }
    private static ImmutableArray<LocalWeiyangOddTransition> Transitions(Script scope)
    {
        var result=ImmutableArray.CreateBuilder<LocalWeiyangOddTransition>();var keys=new HashSet<(string,string,string)>();
        foreach(var rates in scope.Blocks("rate info"))
        {
            string kind=OneString(rates,"compound type");int width=kind switch{"rarity"=>4,"trade"=>3,_=>throw new InvalidDataException("Unknown Weiyang transition axis")};
            foreach(var row in rates.Blocks("key"))
            {
                var inputs=row.Value("key");Count(inputs,2,"transition key");var names=inputs.Select(String).ToImmutableArray();
                if(names.Any(n=>kind=="rarity"?!Rarity(n):!Trade(n))||!keys.Add((kind,names[0],names[1])))throw new InvalidDataException("Weiyang transition input is invalid or repeated");
                var values=row.ClosedValue("result rate");Count(values,width,"transition results");var weights=values.Select(UInt).ToImmutableArray();
                Weights(weights,1000000,"compound transition");result.Add(new(kind,names,weights));
            }
        }
        if(result.Count==0)throw new InvalidDataException("Weiyang compound transitions are absent");return result.ToImmutable();
    }
    private static ImmutableArray<LocalWeiyangOddCompoundOutput> Outputs(ImmutableArray<string> values,bool real)
    {
        var rows=ImmutableArray.CreateBuilder<LocalWeiyangOddCompoundOutput>();var keys=new HashSet<(uint,string)>();
        for(int n=0;n<values.Length;)
        {
            if(n+3>values.Length)throw new InvalidDataException("Weiyang compound output row is incomplete");
            uint template=UInt(values[n++]);string trade=String(values[n++]);int count=Int(values[n++]);
            if(template is 0 or uint.MaxValue||!Trade(trade)||count<1||count>(real?4:2)||!keys.Add((template,trade)))
                throw new InvalidDataException("Weiyang compound output identity is invalid or repeated");
            var slots=ImmutableArray<string>.Empty;
            if(!real)
            {
                if(n+count>values.Length)throw new InvalidDataException("Weiyang compound output colors are incomplete");
                slots=values.Skip(n).Take(count).Select(String).ToImmutableArray();n+=count;
                if(slots.Any(s=>!Slots.Contains(s)||s=="[real]"))throw new InvalidDataException("Weiyang compound output color is invalid");
            }
            rows.Add(new(template,trade,count,slots));
        }
        if(rows.Count==0)throw new InvalidDataException("Weiyang compound outputs are absent");return rows.ToImmutable();
    }
    private static LocalWeiyangOddCompoundResources ParseCompound(Script script,Func<uint,byte?>? stackableRarity=null)
    {
        var costs=ImmutableArray.CreateBuilder<LocalWeiyangOddCompoundCost>();var costKeys=new HashSet<(string,string)>();
        foreach(var row in script.Block("compound cost info").Blocks("cost info"))
        {
            string type=OneString(row,"odd type"),rarity=OneString(row,"rarity");
            if(!OddType(type)||!Rarity(rarity)||!costKeys.Add((type,rarity)))throw new InvalidDataException("Weiyang compound cost key is invalid or repeated");
            costs.Add(new(type,rarity,Materials(row.ClosedValue("only material")),Materials(row.ClosedValue("materials"))));
        }
        if(costs.Count==0)throw new InvalidDataException("Weiyang compound costs are absent");
        var real=script.Block("odd real compound rate info");var virtuals=script.Block("odd virtual compound rate info");
        var strategies=virtuals.ClosedValue("virtual compound rate");if(strategies.IsEmpty||strategies.Length%3!=0)throw new InvalidDataException("Weiyang virtual compound strategy row is incomplete");
        var strategyRows=ImmutableArray.CreateBuilder<LocalWeiyangOddCompoundStrategy>();var strategyKeys=new HashSet<(string,string)>();
        for(int n=0;n<strategies.Length;n+=3)
        {
            string strategy=String(strategies[n+1]),grade=String(strategies[n+2]);
            if(strategy.Length==0||grade.Length==0||!strategyKeys.Add((strategy,grade)))throw new InvalidDataException("Weiyang virtual compound strategy is invalid or repeated");
            strategyRows.Add(new(UInt(strategies[n]),strategy,grade));
        }
        Weights(strategyRows.Select(r=>r.Weight),1000000,"virtual compound strategies");
        var compassTrade=script.Block("compass trade type fusion").ClosedValue("rate info");Count(compassTrade,3,"compass trade fusion");
        var tradeWeights=compassTrade.Select(UInt).ToImmutableArray();Weights(tradeWeights,1000000,"compass trade fusion");
        var fusion=script.Block("compass real odd fusion info");
        var single=fusion.ClosedValue("single additional option list").Select(Int).ToImmutableArray();
        var party=fusion.ClosedValue("party additional option list").Select(Int).ToImmutableArray();
        if(single.IsEmpty||party.IsEmpty||single.Any(i=>i<0)||party.Any(i=>i<0))throw new InvalidDataException("Weiyang compass fusion option list is invalid");
        var fusionValues=fusion.Value("fusion rate info",nativeRepeatedEnd:true);
        if(fusionValues.IsEmpty||fusionValues.Length%2!=0)throw new InvalidDataException("Weiyang real fusion rates are incomplete");
        var fusionRows=ImmutableArray.CreateBuilder<LocalWeiyangOddRarityWeight>();var rarityKeys=new HashSet<string>();
        for(int n=0;n<fusionValues.Length;n+=2)
        {
            string rarity=String(fusionValues[n]);uint weight=UInt(fusionValues[n+1]);
            if(!Rarity(rarity)||weight>1000000||!rarityKeys.Add(rarity))throw new InvalidDataException("Weiyang real fusion rarity rate is invalid");
            fusionRows.Add(new(rarity,weight));
        }
        var fusionMaterialRarities=ImmutableDictionary.CreateBuilder<uint,string>();
        if(fusion.Fields.Any(f=>f.Name=="fusion material index"))
        {
            var materialIds=fusion.ClosedValue("fusion material index").Select(UInt).ToImmutableArray();
            string[] fallbackOrder=["epic","legendary","unique","rare"];
            for(int i=0;i<materialIds.Length;i++)
            {
                uint matId=materialIds[i];
                if(matId is 0 or uint.MaxValue)continue;
                string? rarityName=null;
                if(stackableRarity?.Invoke(matId) is {} rarityCode)
                {
                    rarityName=rarityCode switch {2=>"rare",3=>"unique",6=>"legendary",4=>"epic",_=>null};
                }
                rarityName??=fallbackOrder[i%fallbackOrder.Length];
                fusionMaterialRarities[matId]=rarityName;
            }
        }
        return new(costs.ToImmutable(),Transitions(real),Transitions(virtuals),strategyRows.ToImmutable(),Outputs(real.ClosedValue("real odd list"),true),
            Outputs(virtuals.ClosedValue("virtual odd list"),false),tradeWeights,single,party,fusionRows.ToImmutable(),script.Source)
            {FusionMaterialRarities=fusionMaterialRarities.ToImmutable()};
    }
    private static LocalWeiyangOddSealResources ParseSeal(Script script)
    {
        var exceptions=ImmutableArray.CreateBuilder<LocalWeiyangOddSealException>();var grades=ImmutableArray.CreateBuilder<LocalWeiyangOddSealGrades>();
        var exceptionKeys=new HashSet<string>();var gradeKeys=new HashSet<string>();
        foreach(var row in script.Block("odd sealing exception cost info").Blocks("cost by option type"))
        {
            var values=row.Value("cost by option type");if(values.Length<4||values.Length%2!=0)throw new InvalidDataException("Weiyang sealing exception row is incomplete");
            string type=String(values[0]);uint material=UInt(values[1]);var costs=ImmutableDictionary.CreateBuilder<string,uint>();
            if(!OddType(type)||material is 0 or uint.MaxValue||!exceptionKeys.Add(type))throw new InvalidDataException("Weiyang sealing exception type is invalid");
            for(int n=2;n<values.Length;n+=2)
            {string key=String(values[n]);uint count=UInt(values[n+1]);if(count==0||!costs.TryAdd(key,count))throw new InvalidDataException("Weiyang sealing exception cost is invalid");}
            exceptions.Add(new(type,material,costs.ToImmutable()));
        }
        foreach(var row in script.Block("odd sealing cost info").Blocks("cost by grade"))
        {
            var values=row.Value("cost by grade");if(values.Length<4||values.Length%2!=0)throw new InvalidDataException("Weiyang sealing grade row is incomplete");
            string type=String(values[0]);uint material=UInt(values[1]);var costs=ImmutableDictionary.CreateBuilder<int,uint>();
            if(!OddType(type)||material is 0 or uint.MaxValue||!gradeKeys.Add(type))throw new InvalidDataException("Weiyang sealing grade type is invalid");
            for(int n=2;n<values.Length;n+=2)
            {int grade=Int(values[n]);uint count=UInt(values[n+1]);if(grade<=0||count==0||!costs.TryAdd(grade,count))throw new InvalidDataException("Weiyang sealing grade cost is invalid");}
            grades.Add(new(type,material,costs.ToImmutable()));
        }
        if(exceptions.Count==0||grades.Count==0)throw new InvalidDataException("Weiyang sealing costs are absent");
        return new(exceptions.ToImmutable(),grades.ToImmutable(),script.Source);
    }
    private static LocalWeiyangOddDisjointResources ParseDisjoint(Script script)
    {
        var rows=ImmutableArray.CreateBuilder<LocalWeiyangOddDisjointReward>();var keys=new HashSet<(string,string)>();
        foreach(var (field,type) in new[]{("real odd disjoint result","odd real"),("virtual odd disjoint result","odd virtual")})
        {
            var values=script.ClosedValue(field);if(values.IsEmpty||values.Length%3!=0)throw new InvalidDataException("Weiyang disjoint row is incomplete");
            for(int n=0;n<values.Length;n+=3)
            {
                string rarity=String(values[n]);uint template=UInt(values[n+1]),count=UInt(values[n+2]);
                if(!Rarity(rarity)||template is 0 or uint.MaxValue||count==0||!keys.Add((type,rarity)))throw new InvalidDataException("Weiyang disjoint result is invalid");
                rows.Add(new(type,rarity,new(template,count)));
            }
        }
        return new(rows.ToImmutable(),script.Source);
    }
}
