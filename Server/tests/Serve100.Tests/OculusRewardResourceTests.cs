using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class OculusRewardResourceTests
{
    private const string Hash="AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private static readonly uint[] Dungeons=[LocalOculusRewardRules.Normal,LocalOculusRewardRules.Guide,LocalOculusRewardRules.Single];
    private static readonly DateTimeOffset Now=DateTimeOffset.Parse("2026-10-18T00:00:00Z");
    private static readonly (uint Id,int Index)[] Cards=[(10312955,526),(10312957,527),(10312959,528),
        (10312985,530),(10312987,529),(10312989,532),(10312991,531),(10312993,533),(10312995,534)];
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Oculus reward resources retain every raw kind weight and canonical identity without choosing a period",Pools);
        yield return("Oculus reward planning preserves weighted boundaries complete gear quality and defers durable UIDs",Planning);
        yield return("Oculus double reward rounds independently select rows items and gear quality without multiplying leaf counts",DoubleRounds);
        yield return("Oculus reward graph rejects unsupported unchosen outcomes aliases cycles and random ranges",Rejects);
        yield return("Oculus nine monster cards retain profession storage fresh trade metadata and strict resource identity",MonsterCards);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual Oculus PVF prepares every cycle1 pool container recipe card material and complete grant",ActualResources);}

    private static Task Pools()
    {
        var catalog=Catalog();Check.Equal(3,catalog.Prepared.Length);
        foreach(uint id in Dungeons)
        {
            var source=catalog.Get(id)!;Check.Equal(id,source.DungeonId);Check.Equal(LocalOculusRewardRules.Normal,source.CounterDungeonId);
            Check.Equal((byte)1,source.Limit);Check.Equal(1,source.CycleRaw);Check.Equal(5,source.Rows.Length);
            Check.Equal((byte)1,source.RoundCount);
            Check.True(source.Rows.Select(row=>row.Weight).SequenceEqual(new uint[]{2,1,10000,10000,10000}));
            Check.True(source.Rows.Select(row=>row.Pool.Kind).SequenceEqual(new byte[]{0,0,4,1,1}));
            Check.True(source.Rows[3].RawColumns.SequenceEqual(new[]{103,1,4,10000,0,1,1}));
            Check.True(source.Rows[4].RawColumns.SequenceEqual(new[]{104,1,4,10000,0,1,2}));
            Check.Equal(5,source.Containers.Count);Check.Equal(2,source.Templates.Count);
        }
        Check.Equal(3,catalog.Prepared.Select(row=>row.ResourceHash).Distinct().Count());
        Check.True(catalog.Get(100000179) is null);
        return Task.CompletedTask;
    }
    private static Task Planning()
    {
        var catalog=Catalog();var definition=catalog.Get(LocalOculusRewardRules.Normal)!.Definitions[0];
        var values=new Queue<uint>(new uint[]{0,3,777});
        var plan=catalog.Plan(definition,new(0,4),upper=>values.Dequeue(),Now);
        Check.Equal(0,values.Count);Check.Equal((byte)1,plan.RoundCount);Check.Equal(1,plan.Rounds.Length);
        Check.Equal(100U,plan.Rounds.Single().Container);Check.Equal(600U,plan.Items.Single().Template.TemplateId);
        var gear=plan.Items.Single();Check.Equal(778U,gear.Attributes.QualitySeed);Check.Equal((ushort)16,gear.Attributes.Durability);
        Check.Equal(119,gear.Raw119.Length);Check.True(gear.Detail.IsEmpty);LocalOculusRewardRules.Validate(plan);
        var replayValues=new Queue<uint>(new uint[]{0,3,777});
        Check.Equal(JsonSerializer.Serialize(plan),JsonSerializer.Serialize(catalog.Plan(definition,new(0,4),_=>replayValues.Dequeue(),Now)));
        Check.Equal(101U,catalog.Plan(definition,new(0,4),upper=>upper-1,Now).Rounds.Single().Container);
        Check.Equal(102U,catalog.Plan(definition,new(4,4),_=>0,Now).Rounds.Single().Container);
        Check.Equal(103U,catalog.Plan(definition,new(1,4,1),_=>0,Now).Rounds.Single().Container);
        Check.Equal(104U,catalog.Plan(definition,new(1,4,2),_=>0,Now).Rounds.Single().Container);
        Check.True(LocalOculusRewardRules.Grants(plan).All(grant=>grant.PreserveIdentity==Guid.Empty));
        var character=TownRouteCatalogTests.Character(100);var owner=Guid.Parse("76543210-1234-1234-1234-123456789012");
        var account=new LocalAccountSnapshot("oculus",owner,1,LocalEntryPhase.TownReady,[character],character);
        var assets=new LocalAssetsSnapshot(owner,1,character.Id,character.Revision,[]);
        var proposed=LocalAssetMutations.PlanChange(account,assets,[],LocalOculusRewardRules.Grants(plan),new());
        Check.True(LocalItemRules.All(proposed).All(item=>item.InstanceId==Guid.Empty));
        return Task.CompletedTask;
    }
    private static Task DoubleRounds()
    {
        string doubled=Special()+DoubleList("100000007 400000389 100002669");
        var catalog=Catalog(special:doubled);var source=catalog.Get(LocalOculusRewardRules.Normal)!;
        foreach(var prepared in catalog.Prepared)
        {Check.Equal((byte)2,prepared.RoundCount);Check.Equal((byte)1,prepared.Limit);Check.Equal(1,prepared.CycleRaw);}
        // Independent random contract: round0 selects row0/container100 and
        // gear600 with quality778; round1 redraws row1/container101 and material3.
        var rowDraws=new RandomScript((3,0),(4,3),(999999998,777),(3,2),(1,0));
        var plan=catalog.Plan(source.Definitions[0],new(0,4),rowDraws.Next,Now);rowDraws.End();
        Check.Equal((byte)2,plan.RoundCount);Check.Equal(2,plan.Rounds.Length);
        Check.True(plan.Rounds.Select(round=>round.SelectedRow).SequenceEqual(new[]{0,1}));
        Check.True(plan.Rounds.Select(round=>round.Container).SequenceEqual(new uint[]{100,101}));
        Check.True(plan.Items.Select(item=>item.Template.TemplateId).SequenceEqual(new uint[]{600,500}));
        Check.True(plan.Items.Select(item=>item.Count).SequenceEqual(new uint[]{1,3}));
        Check.Equal(778U,plan.Rounds[0].Items.Single().Attributes.QualitySeed);
        Check.Equal((ushort)16,plan.Rounds[0].Items.Single().Attributes.Durability);
        Check.Equal((byte)1,plan.Limit);Check.Equal(1,plan.CycleRaw);
        using(var json=JsonDocument.Parse(JsonSerializer.Serialize(plan)))
        {
            Check.Equal(2,json.RootElement.GetProperty("Rounds").GetArrayLength());
            Check.True(!json.RootElement.TryGetProperty("Items",out _));
        }
        // Listing only guide must leave normal/single as original single draws;
        // an unrelated positive dungeon ID must not double any Oculus mode.
        var guideOnly=Catalog(special:Special()+DoubleList("400000389 100000179"));
        Check.Equal((byte)1,guideOnly.Get(LocalOculusRewardRules.Normal)!.RoundCount);
        Check.Equal((byte)2,guideOnly.Get(LocalOculusRewardRules.Guide)!.RoundCount);
        Check.Equal((byte)1,guideOnly.Get(LocalOculusRewardRules.Single)!.RoundCount);

        var multi=Catalog(special:doubled,read:id=>id==100?Source(id) with {Text=
            "[stackable type]\n`[booster]` 0\n[booster info]\n[etc]\n2 500 3 2 600 1 1\n[/etc]\n"
            +"[etc]\n1 500 1 7\n[/etc]\n[/booster info]\n"}:Source(id));
        var multiSource=multi.Get(LocalOculusRewardRules.Normal)!;
        Check.Equal((byte)2,multiSource.Containers[100].Groups[0].DrawCount);
        Check.Equal((byte)1,multiSource.Containers[100].Groups[1].DrawCount);
        // Two rounds x (two first-group draws + one second-group draw) = six
        // leaf records. Distinct qualities11/21/31 prove fresh per-instance draws.
        var groupDraws=new RandomScript((3,0),(4,0),(4,3),(999999998,10),(1,0),
            (3,1),(4,3),(999999998,20),(4,3),(999999998,30),(1,0));
        var grouped=multi.Plan(multiSource.Definitions[0],new(0,4),groupDraws.Next,Now);groupDraws.End();
        Check.Equal(2,grouped.Rounds.Length);Check.True(grouped.Rounds.All(round=>round.Items.Length==3));
        Check.True(grouped.Rounds[0].Items.Select(item=>item.Template.TemplateId).SequenceEqual(new uint[]{500,600,500}));
        Check.True(grouped.Rounds[1].Items.Select(item=>item.Template.TemplateId).SequenceEqual(new uint[]{600,600,500}));
        Check.True(grouped.Rounds[0].Items.Select(item=>item.Count).SequenceEqual(new uint[]{2,1,7}));
        Check.True(grouped.Rounds[1].Items.Select(item=>item.Count).SequenceEqual(new uint[]{1,1,7}));
        Check.True(grouped.Items.Where(item=>item.Template.TemplateId==600).Select(item=>item.Attributes.QualitySeed)
            .SequenceEqual(new uint[]{11,21,31}));
        Check.Equal(16UL,grouped.Items.Where(item=>item.Template.TemplateId==500).Aggregate(0UL,(sum,item)=>sum+item.Count));
        var grants=LocalOculusRewardRules.Grants(grouped);Check.Equal(6,grants.Length);
        Check.True(grants.All(grant=>grant.PreserveIdentity==Guid.Empty&&grant.Raw119.Length==119));
        return Task.CompletedTask;
    }
    private static Task Rejects()
    {
        string text=Special();
        foreach(string changed in new[]{text.Replace("0 1 1\n","0 1 0\n",StringComparison.Ordinal),
            text.Replace("0 1 1\n","0 2 1\n",StringComparison.Ordinal),
            text.Replace("400000389 100000007","400000389 100002669",StringComparison.Ordinal),
            text.Replace("100 0 4 2 0 1","100 0 4 2 0",StringComparison.Ordinal)})
            Check.Throws<InvalidDataException>(()=>Catalog(special:changed));
        // The bad item need never win: preparation still rejects the whole original graph.
        Check.Throws<InvalidDataException>(()=>Catalog(read:id=>id==600?Source(id) with
            {Text=Source(id).Text+"[random option]\n1\n"}:Source(id)));
        Check.Throws<InvalidDataException>(()=>Catalog(read:id=>id==600?throw new InvalidDataException("Missing equipment script"):Source(id)));
        Check.Throws<InvalidDataException>(()=>Catalog(read:id=>id==104?Source(id) with
            {Text="[stackable type]\n`[booster]` 0\n[booster info]\n[equipment]\n1 600 1 1\n[/equipment]\n[/booster info]\n"}:Source(id)));
        var catalog=Catalog();var dungeon=catalog.Get(LocalOculusRewardRules.Normal)!.Definitions[0];int calls=0;
        Check.Throws<InvalidDataException>(()=>catalog.Plan(dungeon with {ResourceHash=new string('B',64)},new(0,4),_=>{calls++;return 0;},Now));
        Check.Equal(0,calls);
        Check.Throws<InvalidDataException>(()=>catalog.Plan(dungeon,new(1,4,3),_=>0,Now));
        Check.Throws<InvalidDataException>(()=>catalog.Plan(dungeon,new(0,4),upper=>upper,Now));
        foreach(string list in new[]{DoubleList("100000007 100000007"),DoubleList("0"),DoubleList("-1"),
            DoubleList("100000007")+DoubleList("400000389"),DoubleList(string.Join(" ",Enumerable.Range(1,1025)))})
            Check.Throws<InvalidDataException>(()=>Catalog(special:text+list));
        var emptyList=Catalog(special:text+DoubleList(""));
        Check.True(emptyList.Prepared.All(source=>source.RoundCount==1));
        var doubled=Catalog(special:text+DoubleList("100000007"));
        var doubleDungeon=doubled.Get(LocalOculusRewardRules.Normal)!.Definitions[0];
        var two=doubled.Plan(doubleDungeon,new(0,4),_=>0,Now);
        foreach(var invalid in new[]{two with {RoundCount=0},two with {RoundCount=3},two with {RoundCount=255},
            two with {RoundCount=1},two with {Rounds=default},two with {Rounds=[]},
            two with {Rounds=[two.Rounds[0]]},two with {Rounds=[two.Rounds[0],null!]},
            two with {Rounds=[two.Rounds[0],two.Rounds[1] with {SelectedRow=-1}]},
            two with {Rounds=[two.Rounds[0],two.Rounds[1] with {Container=0}]},
            two with {Rounds=[two.Rounds[0],two.Rounds[1] with {Items=[]}]}})
            Check.Throws<InvalidDataException>(()=>LocalOculusRewardRules.Validate(invalid));
        var secondRound=new RandomScript((3,0),(4,0),(3,3));
        Check.Throws<InvalidDataException>(()=>doubled.Plan(doubleDungeon,new(0,4),secondRound.Next,Now));secondRound.End();
        return Task.CompletedTask;
    }
    private static Task MonsterCards()
    {
        foreach(var (id,index) in Cards)
        {
            string text=Card(index);var template=LocalPvfGiftItemTemplates.Parse(id,false,text,Hash);
            Check.Equal((ushort)233,template.FirstBagSlot);Check.Equal((ushort)288,template.LastBagSlot);
            Check.True(template.PvfGiftItem&&template.AccountAfterFirstTrade);
            var grant=LocalGiftBoxRules.Grant(template,1,Now);Check.True(grant.Raw119.All(value=>value==0));
            foreach(string changed in new[]{text.Replace($"{index}\n[/int data]","999\n[/int data]",StringComparison.Ordinal),
                text.Replace("`[material expert job]` 1","`[material expert job]` 0",StringComparison.Ordinal),
                text.Replace("`[material expert job]` 1","`[waste]` 0",StringComparison.Ordinal),
                text.Replace("1 `[account]`","2 `[account]`",StringComparison.Ordinal),
                text+"[usable period]\n7\n",text+"[daily delete item]\n1\n",
                text+"[weekly delete item]\n0\n",text+"[trade limit max]\n1\n"})
                Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(id,false,changed,Hash));
        }
        Check.True(LocalItemRules.ValidTemplate(LocalPvfGiftItemTemplates.Parse(10312954,false,Card(526),Hash)));
        return Task.CompletedTask;
    }

    private static Task ActualResources()
    {
        // Full only: the caller explicitly supplies Program.Root; no fixtures or historical DLL substitute for current PVF.
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),
            Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var modes=new LocalOculusCatalog(resources);Check.Equal(3,modes.Prepare());
        var catalog=new LocalOculusRewardCatalog(resources,new LocalPvfItemTemplates(resources));
        Check.Equal(21,catalog.Prepare(modes.Modes));var visited=new HashSet<uint>();
        HashSet<uint>[] visitedByRound=[new(),new()];var evidence=new List<object>();
        foreach(uint id in Dungeons)
        {
            var source=catalog.Get(id)!;bool guide=id==LocalOculusRewardRules.Guide;
            uint[] expected=guide?new uint[]{8100,1000,500,395,5,10000,10000,10000}
                :new uint[]{3000,3000,3000,300,195,500,5,10000,10000,10000};
            Check.True(source.Rows.Select(row=>row.Weight).SequenceEqual(expected));Check.Equal((byte)1,source.Limit);
            Check.Equal(1,source.CycleRaw);Check.Equal(LocalOculusRewardRules.Normal,source.CounterDungeonId);
            Check.Equal((byte)2,source.RoundCount);HashSet<uint>[] modeVisitedByRound=[new(),new()];
            var definition=modes.Modes.Single(mode=>mode.Dungeon.Id==id).Dungeon;
            foreach(var row in source.Rows)
            {
                uint topTicket=checked((uint)source.Rows.Where(candidate=>candidate.Pool==row.Pool&&candidate.Index<row.Index)
                    .Sum(candidate=>(long)candidate.Weight));
                var groups=source.Containers[row.Container].Groups;
                for(int groupIndex=0;groupIndex<groups.Length;groupIndex++)
                    for(int choiceIndex=0;choiceIndex<groups[groupIndex].Choices.Length;choiceIndex++)
                    {
                        uint innerTicket=checked((uint)groups[groupIndex].Choices.Take(choiceIndex).Sum(choice=>(long)choice.Weight));
                        var target=groups[groupIndex].Choices[choiceIndex];Check.True(target.Weight>0);
                        uint poolWeight=checked((uint)source.Rows.Where(candidate=>candidate.Pool==row.Pool).Sum(candidate=>(long)candidate.Weight));
                        var requests=new List<(uint Upper,uint Value)>();
                        // Select this raw row/leaf once in each independent
                        // resource-authorized round. Other draws choose their
                        // first positive choice; gear also consumes a quality draw.
                        for(int round=0;round<2;round++)
                        {
                            requests.Add((poolWeight,topTicket));
                            for(int group=0;group<groups.Length;group++)
                                for(int draw=0;draw<groups[group].DrawCount;draw++)
                                {
                                    bool targeted=group==groupIndex&&draw==0;
                                    var choice=targeted?target:groups[group].Choices.First(candidate=>candidate.Weight>0);
                                    requests.Add((checked((uint)groups[group].Choices.Sum(candidate=>(long)candidate.Weight)),targeted?innerTicket:0));
                                    if(source.Templates[choice.TemplateId].Kind!=LocalItemKind.Stackable)requests.Add((999999998,0));
                                }
                        }
                        var script=new RandomScript(requests.ToArray());
                        var plan=catalog.Plan(definition,row.Pool,script.Next,Now);script.End();
                        LocalOculusRewardRules.Validate(plan);Check.Equal((byte)2,plan.RoundCount);Check.Equal(2,plan.Rounds.Length);
                        Check.True(LocalOculusRewardRules.Grants(plan).All(grant=>grant.PreserveIdentity==Guid.Empty));
                        int targetOffset=groups.Take(groupIndex).Sum(group=>(int)group.DrawCount);
                        for(int round=0;round<2;round++)
                        {
                            var result=plan.Rounds[round];Check.Equal(row.Index,result.SelectedRow);Check.Equal(row.Container,result.Container);
                            Check.Equal(groups.Sum(group=>(int)group.DrawCount),result.Items.Length);
                            Check.Equal(target.TemplateId,result.Items[targetOffset].Template.TemplateId);
                            Check.Equal(target.Count,result.Items[targetOffset].Count);
                            foreach(var item in result.Items)
                            {
                                visited.Add(item.Template.TemplateId);visitedByRound[round].Add(item.Template.TemplateId);
                                modeVisitedByRound[round].Add(item.Template.TemplateId);Check.Equal(119,item.Raw119.Length);
                                if(Cards.Any(card=>card.Id==item.Template.TemplateId))
                                {
                                    Check.Equal((ushort)233,item.Template.FirstBagSlot);Check.Equal((ushort)288,item.Template.LastBagSlot);
                                    Check.True(item.Template.PvfGiftItem&&item.Template.AccountAfterFirstTrade&&item.Raw119.All(value=>value==0));
                                }
                            }
                        }
                    }
            }
            Check.True(modeVisitedByRound.All(ids=>ids.SetEquals(source.Templates.Keys)));
            evidence.Add(new{source.DungeonId,source.CounterDungeonId,source.Limit,source.CycleRaw,source.RoundCount,source.ResourceHash,
                Rows=source.Rows,Containers=source.Containers.Values,TemplateIds=source.Templates.Keys.Order().ToArray(),ClientUI="NOT_OBSERVED"});
        }
        Check.Equal(21,visited.Count);Check.True(Cards.All(card=>visited.Contains(card.Id)));
        foreach(var round in visitedByRound){Check.Equal(21,round.Count);Check.True(round.SetEquals(visited));}
        Check.True(Enumerable.Range(10313442,8).All(id=>visited.Contains((uint)id)));
        Check.True(new uint[]{10313058,10313061,490023245,490023246}.All(visited.Contains));
        Check.Equal(21,catalog.Prepare(modes.Modes));
        File.WriteAllText(Path.Combine(Program.Work,"oculus-reward-resource-evidence.json"),JsonSerializer.Serialize(evidence,new JsonSerializerOptions{WriteIndented=true}));
        return Task.CompletedTask;
    }

    private static LocalOculusRewardCatalog Catalog(string? special=null,Func<uint,LocalOculusRewardCatalog.Source>? read=null)
        =>LocalOculusRewardCatalog.Parse(special??Special(),Definitions(),read??Source);
    private static LocalDungeonDefinition[] Definitions()=>Dungeons.Select(id=>new LocalDungeonDefinition(id,100,0,0,0,new(0,0,1,[]))
        {Difficulty=4,SelectableDifficulties=[4],ResourceHash=Hash,UsesOrdinaryRewards=false,DisableClearReward=true}).ToArray();
    private static string Special()=>"[dungeon special reward add]\n"+string.Concat(Dungeons.Select(id=>$"[dungeon]\n{id} 0 1 1\n"
        +"100 0 4 2 0 1 101 0 4 1 1 1 102 4 4 10000 0 1 103 1 4 10000 0 1 1 104 1 4 10000 0 1 2\n[/dungeon]\n"))
        +"[/dungeon special reward add]\n[dungeon special reward count share]\n400000389 100000007 100002669 100000007\n[/dungeon special reward count share]\n";
    private static string DoubleList(string ids)=>"[double reward dungeon list]\n"+ids+"\n[/double reward dungeon list]\n";
    private sealed class RandomScript(params (uint Upper,uint Value)[] steps)
    {
        private int _at;
        public uint Next(uint upper)
        {
            Check.True(_at<steps.Length,"Oculus planner requested an unexpected extra random draw");
            var step=steps[_at++];Check.Equal(step.Upper,upper);return step.Value;
        }
        public void End()=>Check.Equal(steps.Length,_at);
    }
    private static LocalOculusRewardCatalog.Source Source(uint id)=>id switch
    {
        >=100 and <=104=>new(false,$"stackable/synthetic-{id}.stk","[stackable type]\n`[booster]` 0\n[booster info]\n[etc]\n1 "
            +(id==100?"500 3 2 600 1 1":"500 1 3")+"\n[/etc]\n[/booster info]\n",Hash),
        500=>new(false,"stackable/material.stk","[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[stackable type]\n`[material]` 0\n",Hash),
        600=>new(true,"equipment/coat.equ","[minimum level]\n100\n[usable job]\n`[all]`\n[/usable job]\n[equipment type]\n`[coat]`\n[durability]\n16\n",Hash),
        _=>throw new InvalidDataException("Unknown synthetic Oculus dependency "+id)
    };
    private static string Card(int index)=>$"[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n"
        +$"[stackable type]\n`[material expert job]` 1\n[sub type]\n1\n[int data]\n{index}\n[/int data]\n"
        +"[item category]\n`monster card`\n[/item category]\n[trade limit]\n1 `[account]`\n";
}
