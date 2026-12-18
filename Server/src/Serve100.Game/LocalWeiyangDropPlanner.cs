using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed record LocalWeiyangDropBonus(int OddPercent,int CompassPercent,int FragmentPercent)
{
    public static LocalWeiyangDropBonus? FromCompass(ILocalWeiyangDungeonCatalog catalog,LocalWeiyangCompassState? state)
    {
        if(state is null)return null;
        int odd=0,compass=0,fragment=0;
        foreach(byte id in state.BuffIds())
        {
            if(id is <173 or >178)continue;
            var buff=catalog.GetBuff(id)??throw new InvalidDataException("Weiyang drop affix resource is missing");
            if(buff.NativeTokens.Length!=4||buff.NativeTokens[0]!=buff.Kind||
                !int.TryParse(buff.NativeTokens[1],NumberStyles.None,CultureInfo.InvariantCulture,out int percent)||percent is not (25 or 50))
                throw new InvalidDataException("Weiyang drop affix has invalid operands");
            switch(buff.Kind)
            {
                case "OddAdditionalDrop": odd+=percent;break;
                case "CompassAdditionalDrop": compass+=percent;break;
                case "PartyCompassAdditionalDrop": fragment+=percent;break;
                default: throw new InvalidDataException("Weiyang drop affix has an unknown kind");
            }
        }
        return odd+compass+fragment==0?null:new(odd,compass,fragment);
    }
    public static uint FragmentForFloor(byte floor)=>floor switch
    {
        >=1 and <=5 =>490017334, >=6 and <=8 =>490017335, >=9 and <=13 =>490017336, >=14 and <=18 =>490017337,
        _=>throw new InvalidDataException("Weiyang fragment has no grade for this floor")
    };
    internal void RequireValid()
    {
        static bool Rate(int value)=>value is >=0 and <=400&&value%25==0;
        if(!Rate(OddPercent)||!Rate(CompassPercent)||!Rate(FragmentPercent)||OddPercent+CompassPercent+FragmentPercent==0
            ||(OddPercent+49)/50+(CompassPercent+49)/50+(FragmentPercent+49)/50>8)
            throw new InvalidDataException("Weiyang drop bonuses exceed the eight compass options");
    }
}

public sealed record LocalWeiyangDropGroupOutcome(int GroupIndex,string Tag,ulong TotalWeight,bool Included,int Count);
public sealed record LocalWeiyangDropRoll(int GroupIndex,string GroupTag,int Ordinal,int EntryIndex,uint TemplateId,ulong Weight);
// This is a resource sampling result, not authority to award an item. The death
// owner must bind role/run/actor and persist complete generated assets with it.
public sealed record LocalWeiyangDropPlan(string Policy,string CatalogHash,byte Floor,string Role,byte PartyMemberCount,
    LocalWeiyangDungeonSource Source,ImmutableArray<LocalWeiyangDropGroupOutcome> Groups,
    ImmutableArray<LocalWeiyangDropRoll> Rolls,ImmutableArray<LocalWeiyangRandomSample> Samples,string Hash)
{
    [JsonIgnore] public ImmutableArray<uint> TemplateIds=>Rolls.Select(row=>row.TemplateId).ToImmutableArray();
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public LocalWeiyangDropBonus? Bonus {get;init;}
}

public static class LocalWeiyangDropPlanner
{
    public const ulong WeightUnit=100000;
    private const string CompassPolicy="LocalWeiyangDrop/110-solo-compass-v2";
    private const string ClimbPolicy="LocalWeiyangDrop/110-solo-climb-v3";
    private const string ClimbGroup="solo next floor";
    internal static bool SupportsPolicy(LocalWeiyangDropPlan plan)=>plan.Policy==LocalWeiyangSampling.Policy
        ||plan is {Policy:CompassPolicy,Role:"boss",PartyMemberCount:1}
        ||plan is {Policy:ClimbPolicy,Role:"boss",PartyMemberCount:1,Floor:>=12 and <=16};
    private const string FragmentGroup="party compass fragment";
    private sealed record PreparedGroup(LocalWeiyangDropGroup Group,bool Included,ulong RawTotal,ulong[] Weights,ulong Total,ulong Unit);

    public static LocalWeiyangDropPlan Plan(ILocalWeiyangDungeonCatalog catalog,byte floor,string role,byte partyMemberCount,
        Func<int,int> random,LocalWeiyangDropBonus? bonus=null)
    {
        bool solo=catalog.IsClient110&&role=="boss"&&partyMemberCount==1;
        return PlanCore(catalog,floor,role,partyMemberCount,random,bonus,solo,solo&&floor is >=12 and <=16);
    }
    private static LocalWeiyangDropPlan PlanCore(ILocalWeiyangDungeonCatalog catalog,byte floor,string role,byte partyMemberCount,
        Func<int,int> random,LocalWeiyangDropBonus? bonus,bool boostCompass,bool climb)
    {
        bonus?.RequireValid();
        var source=catalog.GetDropResources(floor)??throw new InvalidDataException("Weiyang floor drop resource is absent");
        if(!LocalWeiyangSampling.IsHash(catalog.Hash)||!LocalWeiyangSampling.IsHash(source.Source.Sha256)||source.Floor!=floor
            ||partyMemberCount is <1 or >4||source.Roles.IsDefault)
            throw new InvalidDataException("Weiyang drop source identity or party size is invalid");
        var roles=source.Roles.Where(row=>row.Tag==role).ToArray();
        if(roles.Length!=1||roles[0].Groups.IsDefault||roles[0].Groups.Length>32)throw new InvalidDataException("Weiyang drop role is missing or ambiguous");
        var prepared=new List<PreparedGroup>();
        foreach(var group in roles[0].Groups)
        {
            if(group.Tag is not ("group" or "group single play")||group.Entries.IsDefault||group.Entries.Length>512)
                throw new InvalidDataException("Weiyang drop group shape is invalid");
            prepared.Add(PrepareGroup(catalog,group,group.Tag=="group"||partyMemberCount==1,bonus,boostCompass&&group.Tag=="group single play"));
        }
        // The floor tables contain no fragment row. On this server the frozen ticket
        // adds a separate Boss roll per party member; it never opens the solo table.
        if(partyMemberCount>1&&role=="boss"&&bonus is {FragmentPercent:>0})
        {
            ulong weight=WeightUnit*(uint)bonus.FragmentPercent/100;
            var group=new LocalWeiyangDropGroup(FragmentGroup,[new(LocalWeiyangDropBonus.FragmentForFloor(floor),weight)]);
            prepared.Add(new(group,true,weight,[weight],weight,WeightUnit));
        }
        if((climb?1:0)+prepared.Where(p=>p.Included).Sum(p=>(long)((p.Total+p.Unit-1)/p.Unit))>LocalDungeonDropRules.MaximumDropsPerDeath)
            throw new InvalidDataException("Weiyang adjusted drop groups exceed one death's ground capacity");
        var draw=new LocalWeiyangSampling.Draw(random);var outcomes=ImmutableArray.CreateBuilder<LocalWeiyangDropGroupOutcome>();
        var rolls=ImmutableArray.CreateBuilder<LocalWeiyangDropRoll>();
        for(int index=0;index<prepared.Count;index++)
        {
            var p=prepared[index];int count=0;
            if(p.Included)
            {
                count=(int)(p.Total/p.Unit);ulong remainder=p.Total%p.Unit;
                if(remainder!=0&&(ulong)draw.Next((int)p.Unit)<remainder)count++;
                for(int ordinal=0;ordinal<count;ordinal++)
                {
                    int entryIndex=LocalWeiyangSampling.Weighted(p.Weights,draw.Next);
                    var entry=p.Group.Entries[entryIndex];rolls.Add(new(index,p.Group.Tag,ordinal,entryIndex,entry.ItemId,entry.Weight));
                }
            }
            outcomes.Add(new(index,p.Group.Tag,p.RawTotal,p.Included,count));
        }
        // 常规掉落先独立抽完。已有下一阶单人票即兑现保底，不把组队票、越阶票或破损票当作替代。
        if(climb&&!rolls.Any(r=>NextSolo(catalog,floor,r.TemplateId)))
        {
            var choices=ClimbChoices(catalog,floor,roles[0]);
            var weights=choices.Select(e=>e.Weight).ToArray();
            int selected=LocalWeiyangSampling.Weighted(weights,draw.Next);
            var entry=choices[selected];
            rolls.Add(new(outcomes.Count,ClimbGroup,0,selected,entry.ItemId,entry.Weight));
            outcomes.Add(new(outcomes.Count,ClimbGroup,weights.Aggregate(0UL,(a,b)=>a+b),true,1));
        }
        var plan=new LocalWeiyangDropPlan(climb?ClimbPolicy:boostCompass?CompassPolicy:LocalWeiyangSampling.Policy,catalog.Hash,floor,role,partyMemberCount,source.Source,
            outcomes.ToImmutable(),rolls.ToImmutable(),draw.Samples,""){Bonus=bonus};return plan with {Hash=Signature(plan)};
    }
    internal static LocalWeiyangDropEntry[] ClimbChoices(ILocalWeiyangDungeonCatalog catalog,byte floor,LocalWeiyangMonsterDropGroups boss)
    {
        var choices=boss.Groups.Where(g=>g.Tag=="group single play").SelectMany(g=>g.Entries)
            .Where(e=>e.Weight>0 && NextSolo(catalog,floor,e.ItemId)
                && catalog.GetCompassTemplate(e.ItemId)!.UpgradeValues is [_,_,0,0,_,0,0]).ToArray();
        if(choices.Length==0)throw new InvalidDataException("Missing account-bound next-floor solo compass");
        return choices;
    }
    private static bool NextSolo(ILocalWeiyangDungeonCatalog catalog,byte floor,uint item)
        =>catalog.GetCompassTemplate(item) is {} compass && compass.Floor==floor+1
            &&catalog.GetDungeonResource(compass.DungeonId) is {PartyLimit:1,Type:"miang devil palace"};

    private static PreparedGroup PrepareGroup(ILocalWeiyangDungeonCatalog catalog,LocalWeiyangDropGroup group,bool included,LocalWeiyangDropBonus? bonus,bool boostCompass)
    {
        var weights=new ulong[group.Entries.Length];ulong rawTotal=0;
        for(int i=0;i<weights.Length;i++)
        {
            var entry=group.Entries[i];
            if(entry.ItemId==0||entry.Weight>int.MaxValue||rawTotal>(ulong)int.MaxValue-entry.Weight)
                throw new InvalidDataException("Weiyang drop item or raw weight exceeds planning bounds");
            rawTotal+=entry.Weight;
            weights[i]=entry.Weight;
        }
        if(!included||(!boostCompass && bonus is null or {OddPercent:0,CompassPercent:0}))
            return new(group,included,rawTotal,weights,rawTotal,WeightUnit);
        // 每 25% 词条占一个四分单位。单人领主专属组再细分为八分单位，
        // 仅司南乘 3/2，避免按物品取整改变各阶占比，碎片仍由独立组处理。
        ulong scale=boostCompass?8UL:4UL;
        ulong adjustedTotal=0;
        for(int i=0;i<weights.Length;i++)
        {
            if(weights[i]==0)continue;
            bool compass=catalog.GetCompassTemplate(group.Entries[i].ItemId) is not null;
            int percent=(compass?bonus?.CompassPercent:bonus?.OddPercent)??0;
            ulong multiplier=scale*(uint)(4+percent/25)/4;
            if(boostCompass&&compass)multiplier=multiplier*3/2;
            weights[i]*=multiplier;
            adjustedTotal+=weights[i];
        }
        if(adjustedTotal==scale*rawTotal)
        {
            for(int i=0;i<weights.Length;i++)weights[i]=group.Entries[i].Weight;
            return new(group,included,rawTotal,weights,rawTotal,WeightUnit);
        }
        if(adjustedTotal>int.MaxValue)throw new InvalidDataException("Weiyang adjusted weights exceed the supported random bound");
        return new(group,included,rawTotal,weights,adjustedTotal,WeightUnit*scale);
    }
    public static LocalWeiyangDropPlan Validate(LocalWeiyangDropPlan plan,ILocalWeiyangDungeonCatalog catalog)
    {
        if(!SupportsPolicy(plan)||Signature(plan)!=plan.Hash)throw new InvalidDataException("Weiyang frozen drop policy or payload is inconsistent");
        var replay=new LocalWeiyangSampling.Replay(plan.Samples);
        var expected=PlanCore(catalog,plan.Floor,plan.Role,plan.PartyMemberCount,replay.Next,plan.Bonus,
            catalog.IsClient110&&plan.Policy is CompassPolicy or ClimbPolicy,catalog.IsClient110&&plan.Policy==ClimbPolicy);
        replay.Complete();
        if(plan.Hash!=expected.Hash)throw new InvalidDataException("Weiyang frozen drops differ from their resource source and retained random input");
        return expected;
    }
    private static string Signature(LocalWeiyangDropPlan plan)=>LocalWeiyangSampling.Hash(JsonSerializer.Serialize(plan with {Hash=""}));
}
