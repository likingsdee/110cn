using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class WeiyangDropPlannerTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Weiyang solo floors 12-16 retain ordinary rolls and fill only missing next-floor tickets",Climb);
        yield return("Weiyang drop policy freezes guaranteed remainder independent solo and replacement draws",Draws);
        yield return("Weiyang drop policy rejects forged samples groups party and impossible ground capacity",Invalid);
        yield return("Weiyang affixes preserve category odds fractional bounds party fragments and original receipts",Affixes);
        yield return("Weiyang drop 110 solo compass multiplier preserves mixed entries, affixes and prior rolls",SoloCompass);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual Weiyang eighteen floor role groups preserve local expected-count drop policy",Actual);}
    private sealed class Catalog:ILocalWeiyangDungeonCatalog
    {
        public bool IsClient110 {get;init;}
        public string Hash=>new('A',64);
        public ImmutableArray<LocalWeiyangFloorResource> Floors=>[];
        public ImmutableArray<LocalWeiyangCompassTemplate> Compasses=>[];
        public ImmutableArray<LocalWeiyangDungeonResource> Dungeons=>[];
        public ImmutableArray<LocalWeiyangBuffResource> Buffs=>[];
        public LocalWeiyangDropResources Drop {get;set;}=new(1,[new("boss",
            [new("group",[new(201,0),new(202,75000),new(203,60000)]),new("group",[]),new("group single play",[new(204,100000)])])],new("test/drop.etc",new('B',64)));
        public LocalWeiyangFloorResource? GetFloor(byte floor)=>null;
        public LocalWeiyangCompassTemplate? GetCompassTemplate(uint item)=>item switch
        {
            204=>new(204,1,1,0,1,[],Drop.Source),
            205 or 206 or 207=>new(item,item,13,0,1,[item,item,item==206?1:0,0,0,0,item==207?1:0],Drop.Source),
            _=>null
        };
        public LocalWeiyangDungeonResource? GetDungeonResource(uint dungeon)=>dungeon is 205 or 206 or 207
            ?new(dungeon,"miang devil palace",100,100,1,dungeon==206?null:1,4,1,null,null,true,[],
                ImmutableDictionary<string,int>.Empty,ImmutableDictionary<string,ImmutableArray<uint>>.Empty,[],Drop.Source,Hash)
            :null;
        public LocalWeiyangDropResources? GetDropResources(byte floor)=>floor==Drop.Floor?Drop:null;
        public LocalWeiyangBuffResource? GetBuff(int id)=>null;
    }
    private static LocalWeiyangDropPlan Plan(Catalog catalog,byte party,params int[] values)
    {int at=0;var result=LocalWeiyangDropPlanner.Plan(catalog,1,"boss",party,bound=>values[at++]);Check.Equal(values.Length,at);return result;}
    private static Task Climb()
    {
        var catalog=new Catalog{IsClient110=true};
        var table=catalog.Drop with {Floor=12,Roles=[new("boss",[new("group single play",
            [new(205,10000),new(206,10000),new(207,10000)])])]};
        catalog.Drop=table;
        LocalWeiyangDropPlan Roll(int index)=>LocalWeiyangDropPlanner.Plan(catalog,12,"boss",1,n=>n==360000?index:0);
        var missed=LocalWeiyangDropPlanner.Plan(catalog,12,"boss",1,n=>n-1);
        Check.True(missed.TemplateIds.SequenceEqual(new uint[]{205}));
        Check.True(Roll(0).TemplateIds.SequenceEqual(new uint[]{205}));
        Check.True(Roll(120000).TemplateIds.SequenceEqual(new uint[]{206,205}));
        Check.True(Roll(240000).TemplateIds.SequenceEqual(new uint[]{207}));
        Check.True(LocalWeiyangDropPlanner.Plan(catalog,12,"boss",2,_=>0).Rolls.IsEmpty);
        var previous=LocalWeiyangDropPlanner.Plan(new Catalog{Drop=table},12,"boss",1,n=>n-1);
        Check.True(previous.Rolls.IsEmpty);
        LocalWeiyangDropPlanner.Validate(previous,catalog);
        LocalWeiyangDropPlanner.Validate(missed,catalog);
        Check.Throws<InvalidDataException>(()=>LocalWeiyangDropPlanner.Validate(missed with {Policy=previous.Policy},catalog));
        catalog.Drop=table with {Roles=[new("boss",[new("group single play",[new(206,10000)])])]};
        Check.Throws<InvalidDataException>(()=>Roll(0));
        return Task.CompletedTask;
    }
    private static Task Draws()
    {
        var catalog=new Catalog();var plan=Plan(catalog,1,34999,0,75000,0);
        Check.Equal(LocalWeiyangSampling.Policy,plan.Policy);Check.True(plan.TemplateIds.SequenceEqual(new uint[]{202,203,204}));
        Check.True(plan.Samples.Select(s=>s.Bound).SequenceEqual(new[]{100000,135000,135000,100000}));
        Check.True(plan.Rolls.Select(s=>s.GroupIndex).SequenceEqual(new[]{0,0,2}));Check.Equal("group single play",plan.Rolls[2].GroupTag);
        Check.Equal(135000UL,plan.Groups[0].TotalWeight);Check.Equal(2,plan.Groups[0].Count);Check.Equal(0,plan.Groups[1].Count);
        Check.True(Plan(catalog,2,35000,74999).TemplateIds.SequenceEqual(new uint[]{202}));
        Check.True(Plan(catalog,1,0,0,0,0).TemplateIds.SequenceEqual(new uint[]{202,202,204}));
        Check.Equal(plan.Hash,LocalWeiyangDropPlanner.Validate(plan,catalog).Hash);return Task.CompletedTask;
    }
    private static Task SoloCompass()
    {
        var old=new Catalog();
        var current=new Catalog{IsClient110=true};
        var saved=Plan(old,1,0,0,0,0);
        Check.Equal(saved.Hash,LocalWeiyangDropPlanner.Validate(saved,current).Hash);
        Check.Equal(Plan(old,2,35000,0).Hash,Plan(current,2,35000,0).Hash);
        var boosted=Plan(current,1,35000,0,399999,0,0);
        Check.True(boosted.TemplateIds.SequenceEqual(new uint[]{202,204,204}));
        Check.True(Plan(current,1,35000,0,400000,0).TemplateIds.SequenceEqual(new uint[]{202,204}));
        Check.Equal(boosted.Hash,LocalWeiyangDropPlanner.Validate(boosted,current).Hash);
        Check.Throws<InvalidDataException>(()=>LocalWeiyangDropPlanner.Validate(boosted,old));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangDropPlanner.Validate(boosted with {Policy=saved.Policy},current));
        // 一个玉和一张司南各重 1。司南再带 25% 词条时，权重分别为 8 和 15。
        current.Drop=current.Drop with {Roles=[new("boss",[new("group single play",[new(203,1),new(204,1)])])]};
        LocalWeiyangDropPlan Roll(int threshold,int pick)=>LocalWeiyangDropPlanner.Plan(current,1,"boss",1,
            bound=>bound==800000?threshold:pick,new(0,25,0));
        Check.Equal(203U,Roll(22,7).TemplateIds.Single());
        Check.Equal(204U,Roll(22,8).TemplateIds.Single());
        Check.True(Roll(23,0).Rolls.IsEmpty);
        current.Drop=current.Drop with {Roles=[new("boss",[new("group single play",[new(204,1100000)])])]};
        Check.Throws<InvalidDataException>(()=>Plan(current,1));
        return Task.CompletedTask;
    }
    private static Task Invalid()
    {
        var catalog=new Catalog();Check.Throws<InvalidDataException>(()=>LocalWeiyangDropPlanner.Plan(catalog,1,"boss",0,_=>0));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangDropPlanner.Plan(catalog,1,"common",1,_=>0));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangDropPlanner.Plan(catalog,1,"boss",1,bound=>bound));
        var plan=Plan(catalog,1,0,0,0,0);
        Check.Throws<InvalidDataException>(()=>LocalWeiyangDropPlanner.Validate(plan with {Rolls=plan.Rolls.SetItem(0,plan.Rolls[0] with {TemplateId=999})},catalog));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangDropPlanner.Validate(plan with {Samples=plan.Samples.RemoveAt(0)},catalog));
        catalog.Drop=catalog.Drop with {Roles=[new("boss",[new("group",[new(201,1700000)])])]};
        Check.Throws<InvalidDataException>(()=>LocalWeiyangDropPlanner.Plan(catalog,1,"boss",1,_=>0));return Task.CompletedTask;
    }
    private static Task Affixes()
    {
        var catalog=new Catalog();var old=Plan(catalog,1,0,0,0,0);
        Check.Equal("C07E468FA643D8DBFE159D79A2BF0ACDC8F7C57EC998D9F974AD005C6B9DEB4B",old.Hash);
        Check.True(!System.Text.Json.JsonSerializer.Serialize(old).Contains("Bonus",StringComparison.Ordinal));
        catalog.Drop=catalog.Drop with {Roles=[new("boss",[new("group",[new(203,1),new(204,1)])]),
            new("common",[new("group",[new(203,1)])])]};
        LocalWeiyangDropPlan Roll(LocalWeiyangDropBonus bonus,int remainder,int selection)=>
            LocalWeiyangDropPlanner.Plan(catalog,1,"boss",1,bound=>bound==400000?remainder:selection,bonus);
        // A +25% affix on one of two 1/100000 entries gives exactly 9 quarters of total weight.
        var odd=new LocalWeiyangDropBonus(25,0,0);var compass=new LocalWeiyangDropBonus(0,25,0);
        Check.Equal(203U,Roll(odd,8,4).TemplateIds.Single());Check.Equal(204U,Roll(odd,8,5).TemplateIds.Single());
        Check.Equal(204U,Roll(compass,8,4).TemplateIds.Single());Check.True(Roll(compass,9,0).Rolls.IsEmpty);
        Check.Equal(Roll(odd,8,5).Hash,LocalWeiyangDropPlanner.Validate(Roll(odd,8,5),catalog).Hash);
        var fragments=new LocalWeiyangDropBonus(0,0,150);
        LocalWeiyangDropPlan Fragments(byte party,string role,int remainder)=>LocalWeiyangDropPlanner.Plan(catalog,1,role,party,
            bound=>bound==100000?remainder:0,fragments);
        Check.True(Fragments(1,"boss",49999).Rolls.IsEmpty);
        Check.True(Fragments(2,"common",49999).Rolls.IsEmpty);
        Check.True(Fragments(2,"boss",49999).TemplateIds.SequenceEqual(new uint[]{490017334,490017334}));
        var one=Fragments(2,"boss",50000);Check.Equal(490017334U,one.TemplateIds.Single());
        Check.Equal(one.Hash,LocalWeiyangDropPlanner.Validate(one,catalog).Hash);
        Check.Throws<InvalidDataException>(()=>LocalWeiyangDropPlanner.Validate(one with {Bonus=compass},catalog));
        Check.Throws<InvalidDataException>(()=>Roll(new(375,25,0),0,0));
        Check.Throws<InvalidDataException>(()=>Roll(new(0,0,26),0,0));
        return Task.CompletedTask;
    }
    private static Task Actual()
    {
        if(string.IsNullOrWhiteSpace(Program.ExternalFixtures))throw new InvalidDataException("Explicit read-only PVF directory is required");
        using var provider=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var catalog=new LocalWeiyangDungeonCatalog(provider);catalog.Prepare();
        foreach(byte floor in Enumerable.Range(1,18).Select(n=>(byte)n))foreach(string role in new[]{"common","follower","villain","boss"})
        {
            var plan=LocalWeiyangDropPlanner.Plan(catalog,floor,role,1,_=>0);
            Check.True(plan.TemplateIds.Length<=LocalDungeonDropRules.MaximumDropsPerDeath);Check.Equal(plan.Hash,LocalWeiyangDropPlanner.Validate(plan,catalog).Hash);
        }
        var solo=LocalWeiyangDropBonus.FromCompass(catalog,new(173,174,175,176,7));
        var party=LocalWeiyangDropBonus.FromCompass(catalog,new(173,174,177,178,174));
        Check.Equal(new LocalWeiyangDropBonus(75,75,0),solo);
        Check.Equal(new LocalWeiyangDropBonus(125,0,75),party);
        Check.True(LocalWeiyangDropBonus.FromCompass(catalog,new(1,41,146)) is null);
        LocalWeiyangDropBonus[] maxima=[new(400,0,0),new(0,400,0),new(0,0,400)];
        foreach(byte floor in Enumerable.Range(1,18).Select(n=>(byte)n))
        {
            foreach(byte members in new byte[]{1,2})
            {
                foreach(var maximum in maxima)
                {
                    var extreme=LocalWeiyangDropPlanner.Plan(catalog,floor,"boss",members,_=>0,maximum);
                    Check.True(extreme.Rolls.Length<=LocalDungeonDropRules.MaximumDropsPerDeath);
                }
                var fragment=LocalWeiyangDropPlanner.Plan(catalog,floor,"boss",members,_=>0,party);
                uint expected=floor<=5?490017334U:floor<=8?490017335U:floor<=13?490017336U:490017337U;
                Check.Equal(members==2?1:0,fragment.TemplateIds.Count(id=>id==expected));
            }
        }
        var boss=LocalWeiyangDropPlanner.Plan(catalog,18,"boss",1,_=>0);Check.Equal(4,boss.TemplateIds.Length);Check.Equal(135000UL,boss.Groups[0].TotalWeight);
        return Task.CompletedTask;
    }
}
