using System.Collections.Immutable;
using System.Globalization;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalEquipmentCraftCatalog
{
    private DestructionRules? _destructionRules;
    private ImmutableDictionary<uint,DestructionDefinition> _destructionDefinitions=ImmutableDictionary<uint,DestructionDefinition>.Empty;
    private sealed record DestructionPreparation(bool Supported,uint CubeCount,bool SuppressSoul,ImmutableDictionary<uint,uint>? Fixed);
    public ImmutableArray<uint> DestructionTemplateIds=>_destructionDefinitions.Values.SelectMany(d=>d.OutputIds).Distinct().Order().ToImmutableArray();

    public void PrepareDestruction(IEnumerable<uint> ids)
    {
        bool isClient110=_resources.BudgetPolicy.IsClient110;
        var rules=_destructionRules??=ParseDestructionRules(_resources.Text("etc/disjoint.etc"),_resources.Text("equipment/pricetable.tbl"),
            _resources.Text("etc/epicpieceinfo.etc"),isClient110);
        string cacheNamespace=isClient110?"craft-destruction-110-v3":"craft-destruction-v2";
        var next=_destructionDefinitions.ToBuilder();
        var pending=new List<(uint Id,LocalEquipmentCraftEquipmentDefinition Equipment,string Path)>();
        foreach(uint id in ids.Distinct())
        {
            if(next.ContainsKey(id) || !_equipment.TryGetValue(id,out var equipment))continue;
            pending.Add((id,equipment,_resources.Resolve("equipment",id)));
        }
        if(pending.Count==0)return;
        (uint Id,LocalEquipmentCraftEquipmentDefinition Equipment,DestructionPreparation Prepared) LoadOne((uint Id,LocalEquipmentCraftEquipmentDefinition Equipment,string Path) row)
            =>(row.Id,row.Equipment,_resources.Cached(cacheNamespace,row.Id.ToString(CultureInfo.InvariantCulture)+"|"+row.Path,
                ()=>ReadDestruction(rules,row.Equipment,row.Path)));
        void Merge((uint Id,LocalEquipmentCraftEquipmentDefinition Equipment,DestructionPreparation Prepared) row)
        {
            if(row.Prepared.Supported)
                next.Add(row.Id,new(row.Equipment,rules.CubeId,row.Prepared.CubeCount,rules.Rows[row.Equipment.Rarity],row.Prepared.SuppressSoul,
                    row.Prepared.Fixed,rules.EpicPieceItems));
        }
        if(pending.Count>128)ResourcePreparationBatch.Run(pending,LoadOne,Merge);
        else foreach(var row in pending)Merge(LoadOne(row));
        _destructionDefinitions=next.ToImmutable();
    }

    private DestructionPreparation ReadDestruction(DestructionRules rules,LocalEquipmentCraftEquipmentDefinition equipment,string path)
    {
        string text=_resources.Text(path);
        try
        {
            var parsed=rules.Prepare(equipment,text);
            return new(true,parsed.CubeCount,parsed.SuppressSoul,parsed.Fixed);
        }
        catch(InvalidDataException){return new(false,0,false,null);} // Incomplete recipes cannot authorize destruction.
    }

    public ImmutableDictionary<uint,uint> DestructionRewards(LocalEquipmentCraftEquipmentDefinition equipment,int seed)
    {
        if(!_destructionDefinitions.TryGetValue(equipment.TemplateId,out var definition) || definition.Equipment!=equipment)
            throw new InvalidDataException("Equipment lacks a complete prepared native100 destruction recipe");
        return definition.Roll(new Random(seed));
    }

    public ImmutableArray<ImmutableDictionary<uint,uint>> DestructionCapacityOptions(LocalEquipmentCraftEquipmentDefinition equipment)
    {
        if(!_destructionDefinitions.TryGetValue(equipment.TemplateId,out var definition) || definition.Equipment!=equipment)
            throw new InvalidDataException("Equipment lacks a complete prepared native100 destruction recipe");
        return definition.CapacityOptions();
    }

    internal sealed record DestructionRow(double CubeMultiplier,ImmutableArray<uint> Additional,double GreatDivisor,double NormalDivisor,
        double AdditionalGreatChance,double AdditionalNormalChance,uint SoulId,double SoulDivisor,double SoulGreatChance,double SoulNormalChance);
    internal sealed record DestructionDefinition(LocalEquipmentCraftEquipmentDefinition Equipment,uint CubeId,uint CubeCount,DestructionRow Row,
        bool SuppressSoul,ImmutableDictionary<uint,uint>? Fixed,ImmutableHashSet<uint> EpicPieceItems)
    {
        internal IEnumerable<uint> OutputIds=>(Fixed is {} fixedOutputs?fixedOutputs.Keys:
            Row.Additional.Append(CubeId).Concat(!SuppressSoul && Row.SoulId!=0 && Row.SoulNormalChance>0?[Row.SoulId]:[]))
            .Where(id=>!EpicPieceItems.Contains(id));
        internal ImmutableArray<ImmutableDictionary<uint,uint>> CapacityOptions()
        {
            if(Fixed is {} fixedOutputs)return [fixedOutputs.RemoveRange(EpicPieceItems)];
            uint additionalCount=0,soulCount=0;
            if(Row.Additional.Length>0)
            {
                // Native100 always chooses one additional item. AdditionalNormalChance is not a presence gate.
                if(Row.AdditionalGreatChance>0 && Row.GreatDivisor>0)
                    additionalCount=MaximumCount(Equipment.MinimumLevel,Row.GreatDivisor);
                if(Row.AdditionalGreatChance<100 || Row.GreatDivisor<=0)
                    additionalCount=Math.Max(additionalCount,MaximumCount(Equipment.MinimumLevel,Row.NormalDivisor));
            }
            if(!SuppressSoul && Row.SoulId!=0 && Row.SoulNormalChance>0)
                soulCount=checked(MaximumCount(Equipment.MinimumLevel,Row.SoulDivisor)+(Row.SoulGreatChance>0?1u:0u));
            uint[] choices=Row.Additional.Length==0?[0u]:Row.Additional.Distinct().ToArray();
            var options=ImmutableArray.CreateBuilder<ImmutableDictionary<uint,uint>>(choices.Length);
            foreach(uint candidate in choices)
            {
                var result=ImmutableDictionary.CreateBuilder<uint,uint>();
                Add(CubeId,CubeCount);Add(candidate,additionalCount);Add(Row.SoulId,soulCount);
                options.Add(result.ToImmutable());
                void Add(uint id,uint count){if(id!=0 && count!=0 && !EpicPieceItems.Contains(id))result[id]=checked(result.GetValueOrDefault(id)+count);}
            }
            // A missing soul is dominated by the same candidate's maximum vector, so it needs no extra option.
            return options.MoveToImmutable();
        }
        private static uint MaximumCount(int minimumLevel,double divisor)
        {
            if(divisor<=0)return 1;
            double value=Math.Max(1,minimumLevel)/divisor;
            if(!double.IsFinite(value) || value>=int.MaxValue)throw new InvalidDataException("Destruction material capacity overflows");
            return Math.Max(1u,checked((uint)Math.Ceiling(value)));
        }
        internal ImmutableDictionary<uint,uint> Roll(Random random)
        {
            if(Fixed is {} fixedOutputs)return fixedOutputs.RemoveRange(EpicPieceItems);
            var result=ImmutableDictionary.CreateBuilder<uint,uint>();Add(CubeId,CubeCount);
            if(Row.Additional.Length>0)
            {
                uint material=Row.Additional[Row.Additional.Length==1?0:random.Next(Row.Additional.Length)];
                double divisor=random.Next(1000000)/10000d<Row.AdditionalGreatChance && Row.GreatDivisor>0?Row.GreatDivisor:Row.NormalDivisor;
                Add(material,FractionalCount(Equipment.MinimumLevel,divisor,random));
            }
            if(!SuppressSoul && Row.SoulId!=0 && random.Next(1000000)/10000d<Row.SoulNormalChance)
            {
                uint count=FractionalCount(Equipment.MinimumLevel,Row.SoulDivisor,random);
                if(random.Next(1000000)/10000d<Row.SoulGreatChance)count=checked(count+1);
                Add(Row.SoulId,count);
            }
            return result.ToImmutable();
            void Add(uint id,uint count){if(id!=0 && count!=0 && !EpicPieceItems.Contains(id))result[id]=checked(result.GetValueOrDefault(id)+count);}
        }
        private static uint FractionalCount(int minimumLevel,double divisor,Random random)
        {
            if(divisor<=0)return 1;
            double value=Math.Max(1,minimumLevel)/divisor,whole=Math.Floor(value);
            if(!double.IsFinite(value) || whole>=int.MaxValue)throw new InvalidDataException("Destruction material count overflows");
            if(random.Next(1000000)/1000000d<value-whole)whole++;
            return Math.Max(1u,checked((uint)whole));
        }
    }
    internal sealed record DestructionRules(uint CubeId,double CubeBase,int EquipmentSellRate,ImmutableArray<DestructionRow> Rows,
        ImmutableHashSet<uint> ExcludeSouls,ImmutableDictionary<uint,ImmutableDictionary<uint,uint>?> Specific,
        ImmutableHashSet<uint> EpicPieceItems,int MaximumEquipmentLevel=100)
    {
        internal DestructionDefinition Prepare(LocalEquipmentCraftEquipmentDefinition equipment,string item)
        {
            CraftEquipment(equipment,0,MaximumEquipmentLevel);var script=CraftScript(item);
            var impossible=CraftTokens(CraftField(script,"impossible contents",true));
            if(impossible.Any(t=>t.Length<3 || t[0]!='`' || t[^1]!='`'))throw new InvalidDataException("Malformed destruction exclusion list");
            bool prohibited=impossible.Any(t=>t.Trim('`','[',']',' ').Equals("disjoint",StringComparison.OrdinalIgnoreCase)) ||
                CraftField(script,"attach type",true).Trim()=="`[trade delete]`";
            var row=Rows[equipment.Rarity];
            if(prohibited)return new(equipment,CubeId,0,row,true,ImmutableDictionary<uint,uint>.Empty,EpicPieceItems);
            if(Specific.TryGetValue(equipment.TemplateId,out var specific))
                return specific is not null?new(equipment,CubeId,0,row,true,specific,EpicPieceItems):
                    throw new InvalidDataException("Weighted or multiple-outcome destruction recipe is unsupported");
            // The server policy omits epic-piece wallet rewards while preserving ordinary destruction returns.
            double rawValue=CommerceResourceTexts.ItemValue(item);
            if(!double.IsFinite(rawValue) || rawValue<0 || rawValue>int.MaxValue || rawValue!=Math.Truncate(rawValue))
                throw new InvalidDataException("Equipment destruction monetary value is invalid");
            long sale=checked((long)rawValue*EquipmentSellRate)/1000;
            if(sale>int.MaxValue)throw new InvalidDataException("Equipment destruction sale value overflows");
            double cubes=Math.Floor(Math.Max(1,sale)*row.CubeMultiplier/CubeBase);
            if(!double.IsFinite(cubes) || cubes>int.MaxValue)throw new InvalidDataException("Equipment destruction cube count overflows");
            return new(equipment,CubeId,Math.Max(1u,(uint)cubes),row,ExcludeSouls.Contains(equipment.TemplateId),null,EpicPieceItems);
        }
    }

    internal static DestructionRules ParseDestructionRules(string disjoint,string price,string pieces,bool isClient110=false)
    {
        var script=CraftScript(disjoint);var cubeSections=script.Fields.Where(f=>f.Name=="cube index")
            .Select(f=>CraftTokens(f.Value)).Where(t=>t.Length>0 && t[0]=="`[no element]`").ToArray();
        if(cubeSections.Length!=1 || cubeSections[0].Length!=11)throw new InvalidDataException("Destruction requires one complete no-element cube index");
        var cubeIds=cubeSections[0].Skip(1).Select(v=>(uint)CraftInt(v,int.MaxValue)).ToArray();
        if(cubeIds.Any(id=>id==0) || cubeIds.Distinct().Count()!=1)throw new InvalidDataException("Destruction no-element cube index is inconsistent");
        var cube=CraftFloatArray(script,"cube creation const",9);
        if(cube[0]<=0)throw new InvalidDataException("Destruction cube base must be positive");
        var additional=DestructionRows(CraftTokens(CraftField(script,"additional result")));
        var souls=DestructionRows(CraftTokens(CraftField(script,"additional result expand")));
        var additionalValues=CraftNumbers(CraftField(script,"additional result const"));int addAt=0;
        var soulValues=CraftNumbers(CraftField(script,"additional result expand const"));int soulAt=0;
        double Next(string[] values,ref int index)=>index<values.Length?CraftFloat(values[index++]):throw new InvalidDataException("Truncated destruction constants");
        var rows=ImmutableArray.CreateBuilder<DestructionRow>(8);
        for(int rarity=0;rarity<8;rarity++)
        {
            double great=Next(additionalValues,ref addAt),normal=0,greatChance=0,normalChance=0;
            if(great!=0){normal=Next(additionalValues,ref addAt);greatChance=Next(additionalValues,ref addAt);normalChance=Next(additionalValues,ref addAt);}
            if(greatChance>100 || normalChance>100 || additional[rarity].Length>0 && (great<=0 || normal<=0))
                throw new InvalidDataException("Invalid destruction additional material constants");
            double divisor=Next(soulValues,ref soulAt),soulGreat=0,soulNormal=0;
            if(divisor!=0){soulGreat=Next(soulValues,ref soulAt);soulNormal=Next(soulValues,ref soulAt);}
            if(soulGreat>100 || soulNormal>100 || souls[rarity].Length!=(divisor==0?0:1))
                throw new InvalidDataException("Invalid destruction soul constants");
            rows.Add(new(cube[rarity+1],additional[rarity],great,normal,greatChance,normalChance,
                divisor==0?0:souls[rarity][0],divisor,soulGreat,soulNormal));
        }
        if(addAt!=additionalValues.Length || soulAt!=soulValues.Length)throw new InvalidDataException("Trailing destruction constants");
        var rate=CraftTokens(CraftField(CraftScript(price),"rate"));
        if(rate.Length!=3 || rate.Any(v=>CraftInt(v,int.MaxValue)==0))throw new InvalidDataException("Destruction sale rate requires three positive integers");
        var exclude=DestructionIds(CraftTokens(CraftField(script,"exclude additional result expand")));
        var specific=ImmutableDictionary.CreateBuilder<uint,ImmutableDictionary<uint,uint>?>();
        void Specific(uint id,ImmutableDictionary<uint,uint>? result)
        {
            if(specific.TryGetValue(id,out var before) && (before is null?result is not null:result is null ||
                before.Count!=result.Count || before.Any(p=>result.GetValueOrDefault(p.Key)!=p.Value)))
                throw new InvalidDataException("Conflicting dedicated destruction outputs");
            specific[id]=result;
        }
        var fields=script.Fields;
        for(int i=0;i<fields.Count;i++)
        {
            if(fields[i].Name!="particular item")continue;
            int end=i+1;while(end<fields.Count && fields[end].Name!="/particular item")
            {if(fields[end].Name=="particular item")throw new InvalidDataException("Nested destruction recipe");end++;}
            if(end==fields.Count)throw new InvalidDataException("Unclosed dedicated destruction recipe");
            var block=fields.Skip(i+1).Take(end-i-1).ToArray();
            string Field(string name)
            {var found=block.Where(f=>f.Name==name).ToArray();return found.Length==1?found[0].Value:throw new InvalidDataException("Ambiguous dedicated destruction field");}
            var inputs=DestructionIds(CraftTokens(Field("input index")));
            var output=CraftTokens(Field("output index"));ImmutableDictionary<uint,uint>? result=null;
            if(LocalDisassemblyConfiguration.FixedOutput(output) is {} reward)
                result=ImmutableDictionary<uint,uint>.Empty.Add(reward.Item,reward.Count);
            foreach(uint id in inputs)Specific(id,result);i=end;
        }
        var events=CraftTokens(CraftField(script,"event result"));
        if(events.Length%3!=0)throw new InvalidDataException("Dedicated destruction events require triples");
        for(int i=0;i<events.Length;i+=3)
        {
            uint source=(uint)CraftInt(events[i],int.MaxValue),output=(uint)CraftInt(events[i+1],int.MaxValue),count=(uint)CraftInt(events[i+2],int.MaxValue);
            if(source==0 || output==0 || count==0)throw new InvalidDataException("Dedicated destruction event has an invalid identity or count");
            Specific(source,ImmutableDictionary<uint,uint>.Empty.Add(output,count));
        }
        var pieceScript=CraftScript(pieces);var pieceFields=pieceScript.Fields;
        var pieceLists=pieceFields.Where(f=>f.Name=="piece list").ToArray();
        var opens=pieceFields.Select((f,i)=>(f.Name,i)).Where(f=>f.Name=="equipment piece drop info").Select(f=>f.i).ToArray();
        var closes=pieceFields.Select((f,i)=>(f.Name,i)).Where(f=>f.Name=="/equipment piece drop info").Select(f=>f.i).ToArray();
        int listAt=pieceFields.ToList().FindIndex(f=>f.Name=="piece list");
        if(pieceLists.Length!=1 || opens.Length!=1 || closes.Length!=1 || listAt<=opens[0] || listAt+1>=closes[0] ||
            pieceFields[listAt+1].Name!="/piece list")throw new InvalidDataException("Destruction epic-piece exclusion catalog is incomplete");
        var pieceValues=CraftTokens(pieceLists[0].Value);
        if(pieceValues.Length==0 || pieceValues.Length%2!=0)throw new InvalidDataException("Epic-piece exclusions require equipment/piece pairs");
        var pieceEquipment=ImmutableHashSet.CreateBuilder<uint>();var pieceIds=new HashSet<uint>();
        for(int i=0;i<pieceValues.Length;i+=2)
        {
            uint equipment=(uint)CraftInt(pieceValues[i],int.MaxValue),piece=(uint)CraftInt(pieceValues[i+1],int.MaxValue);
            if(equipment==0 || piece==0 || !pieceEquipment.Add(equipment) || !pieceIds.Add(piece))throw new InvalidDataException("Invalid or duplicate epic-piece exclusion identity");
        }
        return new(cubeIds[0],cube[0],CraftInt(rate[0],int.MaxValue),rows.MoveToImmutable(),exclude,specific.ToImmutable(),
            pieceIds.ToImmutableHashSet(),isClient110?110:100);
    }

    private static ImmutableArray<ImmutableArray<uint>> DestructionRows(string[] values)
    {
        int at=0;var result=ImmutableArray.CreateBuilder<ImmutableArray<uint>>(8);
        for(int rarity=0;rarity<8;rarity++)
        {
            if(at>=values.Length)throw new InvalidDataException("Missing destruction rarity row");
            int count=CraftInt(values[at++],64);
            if(values.Length-at<count)throw new InvalidDataException("Truncated destruction item row");
            var ids=values.Skip(at).Take(count).Select(v=>(uint)CraftInt(v,int.MaxValue)).ToImmutableArray();
            if(ids.Any(id=>id==0))throw new InvalidDataException("Invalid destruction item identity");
            result.Add(ids);at+=count;
        }
        if(at!=values.Length)throw new InvalidDataException("Trailing destruction item row operands");return result.MoveToImmutable();
    }
    private static ImmutableHashSet<uint> DestructionIds(string[] values)
    {
        var ids=values.Select(v=>(uint)CraftInt(v,int.MaxValue)).ToImmutableHashSet();
        if(ids.Contains(0))throw new InvalidDataException("Invalid destruction exclusion identity");return ids;
    }
}
