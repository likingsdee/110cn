using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class WeiyangOddPlannerTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Weiyang odd generation freezes weighted nonzero values sources and replay",Generation);
        yield return ("Weiyang real odd generation derives 1 2 3 4 option positions from rarity rather than mounting labels",RealGenerationRarity);
        yield return ("Weiyang virtual odd generation preserves repeated colors and compound output color order",VirtualGenerationShape);
        yield return ("Weiyang new generation accepts only verified extra rare variants and rejects inconsistent outputs",GenerationMetadata);
        yield return ("Weiyang generation versions replay old saved recipes without upgrading their attributes",GenerationCompatibility);
        yield return ("Weiyang real 110 jade rolls upper positive values and replays earlier recipes",PositiveJade);
        if(Environment.GetEnvironmentVariable("PRIVATE110_PVF") is not null)
            yield return ("Private110 jade preserves the type of every weighted band across all 18 floors",PositiveJadeResources);
        yield return ("Weiyang real odd compound follows PVF rarity trade output and both input costs",RealCompound);
        yield return ("Weiyang real compound inherits complete source options without replacement including duplicate types",RealCompoundInheritance);
        yield return ("Weiyang virtual odd compound applies all approved strategies and output color order",VirtualCompound);
        yield return ("Weiyang odd sealing and disjoint preserve holes and reject missing executable facts",SealAndDisjoint);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return ("Actual PVF Weiyang odd generation all floors and registered recipe combinations",Actual);}
    internal sealed class Fixture:ILocalWeiyangOddCatalog
    {
        public bool IsClient110 {get;init;}
        public readonly Dictionary<uint,LocalWeiyangOddTemplate> Templates=[];
        public LocalWeiyangOddOptionResources Options;
        public LocalWeiyangOddFloorPool Pool;
        public LocalWeiyangOddCompoundResources Compound;
        public LocalWeiyangOddSealResources Seal;
        public LocalWeiyangOddDisjointResources Disjoint;
        public Fixture()
        {
            LocalWeiyangOddSource Source(string name)=>new(name,new string('A',64));
            void Template(uint id,byte sub,byte rarity,string attach,params string[] slots)=>Templates[id]=new(id,sub,rarity,attach,slots.ToImmutableArray(),Source("template/"+id));
            Template(100,0,2,"[sealing]","[real]");Template(101,0,3,"[sealing]","[real]","[real]");Template(102,0,2,"[trade]","[real]");
            Template(200,1,2,"[sealing]","[virtual_red]");Template(201,1,2,"[sealing]","[virtual_blue]");Template(202,1,2,"[sealing]","[virtual_green]");
            Template(203,1,3,"[sealing]","[virtual_blue]","[virtual_green]");Template(204,1,3,"[sealing]","[virtual_red]");
            var definitions=ImmutableDictionary.CreateBuilder<(string,string),LocalWeiyangOddOptionDefinition>();
            void Define(string key,string slot,int min,int max,int pmin=0,int pmax=0)=>definitions[(key,slot)]=new(key,slot,[min,max,pmin,pmax,1,300001117,0],Source("odddata"));
            Define("skill attack bonus amplify","[real]",-30,30);Define("hp max","[real]",-10,10);
            Define("skill attack bonus amplify","[virtual_red]",1,100,1,100);Define("speed","[virtual_red]",1,50,1,100);
            Define("hp max","[virtual_blue]",1,200,1,100);Define("super armor","[virtual_green]",1,100,1,100);
            Options=new(10,1500,definitions.ToImmutable(),Source("odddata"));
            Pool=new(1,new Dictionary<string,ImmutableArray<LocalWeiyangOddOptionBand>>
            {
                ["[real]"]=[new("skill attack bonus amplify",-1,1,10),new("hp max",2,3,0)],
                ["[virtual_red]"]=[new("skill attack bonus amplify",1,100,10),new("speed",1,50,0)],
                ["[virtual_blue]"]=[new("hp max",1,200,10)],["[virtual_green]"]=[new("super armor",1,100,10)]
            }.ToImmutableDictionary(),new([0,1000000],[new("speed",10,10,10)]),Source("floor1"));
            ImmutableArray<LocalWeiyangOddTransition> trades=[new("trade",["seal","seal"],[0,10,0]),new("trade",["seal","unseal"],[0,0,10]),new("trade",["trade","trade"],[10,0,0])];
            Compound=new([
                new("odd real","rare",[new(11,2)],[new(11,1),new(0,5000)]),new("odd real","unique",[new(11,4)],[new(11,2),new(0,10000)]),
                new("odd virtual","rare",[new(12,3)],[new(12,2),new(0,2500)]),new("odd virtual","unique",[new(12,6)],[new(12,4),new(0,5000)])],
                [..trades,new("rarity",["rare","rare"],[10,0,0,0]),new("rarity",["rare","unique"],[0,10,0,0])],trades,[new(10,"divide_pick","pick_grade")],
                [new(100,"seal",1,[]),new(100,"unseal",1,[]),new(101,"seal",2,[]),new(101,"unseal",2,[]),new(102,"trade",1,[])],
                [new(200,"seal",1,["[virtual_red]"]),new(201,"seal",1,["[virtual_blue]"]),new(202,"seal",1,["[virtual_green]"]),new(203,"seal",2,["[virtual_green]","[virtual_blue]"]),new(204,"seal",2,["[virtual_red]","[virtual_red]"])],
                [10,0,0],[],[],[],Source("compound"));
            Seal=new([new("odd real",11,new Dictionary<string,uint>{{"skill attack bonus amplify",200},{"future unknown",999}}.ToImmutableDictionary())],
                [new("odd real",11,Enumerable.Range(1,10).ToImmutableDictionary(g=>g,g=>(uint)(g*50))),new("odd virtual",12,Enumerable.Range(1,10).ToImmutableDictionary(g=>g,g=>(uint)(g*50)))],Source("seal"));
            Disjoint=new([new("odd real","rare",new(11,3)),new("odd real","unique",new(11,6)),new("odd virtual","rare",new(12,3)),new("odd virtual","unique",new(12,6))],Source("disjoint"));
        }
        public LocalWeiyangOddTemplate? GetTemplate(uint id)=>Templates.GetValueOrDefault(id);
        public LocalWeiyangOddOptionDefinition? GetOption(string key,string slot)=>Options.Definitions.GetValueOrDefault((key,slot));
        public LocalWeiyangOddOptionResources GetOptionResources()=>Options;
        public LocalWeiyangOddFloorPool? GetFloorPool(int floor)=>floor==1?Pool:null;
        public LocalWeiyangOddCompoundResources GetCompoundResources()=>Compound;
        public LocalWeiyangOddSealResources GetSealResources()=>Seal;
        public LocalWeiyangOddDisjointResources GetDisjointResources()=>Disjoint;
    }
    private static LocalWeiyangOddOption Option(string key,int value,byte mounting)
    {Check.True(LocalWeiyangOddNativeTypes.TryGetTypeId(key,out byte id));return new(id,value,mounting);}
    private static Task Generation()
    {
        var fixture=new Fixture();var planner=new LocalWeiyangOddPlanner(fixture);var plan=planner.Generate(100,1,_=>0);
        Check.Equal(100u,plan.TemplateId);Check.Equal(-1,plan.State.First!.Value);Check.Equal("seal",plan.TradeState);
        Check.Equal(LocalWeiyangOddPlanner.GenerationPolicy,plan.Policy);Check.True(plan.Costs.IsEmpty&&plan.Inputs.IsEmpty);
        Check.True(plan.Sources.Any(s=>s.Path=="floor1")&&plan.Sources.Any(s=>s.Path=="odddata"));planner.Revalidate(plan);
        planner.Revalidate(JsonSerializer.Deserialize<LocalWeiyangOddPlan>(JsonSerializer.Serialize(plan))!);
        Check.Throws<InvalidDataException>(()=>planner.Revalidate(plan with {State=plan.State with {First=plan.State.First! with {Value=30}}}));
        Check.Throws<InvalidDataException>(()=>planner.Revalidate(plan with {Samples=plan.Samples.Add(new(1,0))}));
        Check.Throws<InvalidDataException>(()=>planner.Revalidate(plan with {Samples=plan.Samples.SetItem(plan.Samples.Length-1,new(plan.Samples[^1].Bound,plan.Samples[^1].Bound))}));
        Check.Throws<InvalidDataException>(()=>planner.Generate(999,1,_=>0));Check.Throws<InvalidDataException>(()=>planner.Generate(100,19,_=>0));Check.Throws<InvalidDataException>(()=>planner.Generate(100,1,n=>n));
        fixture.Pool=fixture.Pool with {SpecialRed=new([1,1],[new("speed",10,10,10)])};var special=planner.Generate(200,1,_=>0);
        Check.True(LocalWeiyangOddNativeTypes.TryGetTypeId("speed",out byte speed));Check.Equal(speed,special.State.First!.TypeId);Check.Equal(10,special.State.First.Value);
        fixture.Pool=fixture.Pool with {SpecialRed=new([2,1],[new("speed",10,10,10)])};Check.Throws<InvalidDataException>(()=>planner.Generate(200,1,_=>0));return Task.CompletedTask;
    }
    private static Task RealGenerationRarity()
    {
        var fixture=new Fixture();var planner=new LocalWeiyangOddPlanner(fixture);
        foreach(var (rarity,count) in new (byte,int)[]{(2,1),(3,2),(6,3),(4,4)})
        {
            uint id=checked((uint)(110+count));
            // Every registered real equ declares one [real] mounting label.
            // The four PVF real compound rarity columns define its 1/2/3/4 positions.
            fixture.Templates[id]=new(id,0,rarity,"[sealing]",["[real]"],fixture.Templates[100].Source);
            fixture.Compound=fixture.Compound with {RealOutputs=fixture.Compound.RealOutputs.Add(new(id,"seal",count,[]))};
            var plan=planner.Generate(id,1,_=>0);var options=plan.State.EnumerateOptions().ToArray();
            Check.Equal(count,options.Length);
            Check.True(options.All(option=>option.Value==-1&&option.MountingId==0));
            Check.Equal(count==4,plan.State.Fourth is not null);
            planner.Revalidate(plan);
            planner.Revalidate(JsonSerializer.Deserialize<LocalWeiyangOddPlan>(JsonSerializer.Serialize(plan))!);
        }
        return Task.CompletedTask;
    }
    private static Task VirtualGenerationShape()
    {
        var fixture=new Fixture();var planner=new LocalWeiyangOddPlanner(fixture);
        // Template204 declares one red label, while its actual output has two red positions.
        var mono=planner.Generate(204,1,_=>0);var red=mono.State.EnumerateOptions().ToArray();
        Check.Equal(2,red.Length);Check.True(red.All(option=>option.MountingId==1&&option.Value==1));
        Check.True(mono.State.Third is null&&mono.State.Fourth is null);planner.Revalidate(mono);
        // Template203 labels blue/green, but the compound resource orders green/blue.
        var dual=planner.Generate(203,1,_=>0);var mixed=dual.State.EnumerateOptions().ToArray();
        Check.Equal(2,mixed.Length);Check.Equal((byte)3,mixed[0].MountingId);Check.Equal((byte)2,mixed[1].MountingId);
        Check.True(dual.State.Third is null&&dual.State.Fourth is null);planner.Revalidate(dual);
        planner.Revalidate(JsonSerializer.Deserialize<LocalWeiyangOddPlan>(JsonSerializer.Serialize(dual))!);
        Check.True(mono.Sources.Contains(fixture.Compound.Source)&&dual.Sources.Contains(fixture.Compound.Source));
        return Task.CompletedTask;
    }
    private static Task GenerationMetadata()
    {
        var fixture=new Fixture();var planner=new LocalWeiyangOddPlanner(fixture);
        foreach(var (id,label,mounting) in new (uint,string,byte)[]
            {(400410188,"[virtual_red]",1),(400410189,"[virtual_green]",3),(400410190,"[virtual_blue]",2)})
        {
            fixture.Templates[id]=new(id,1,2,"[trade]",[label],fixture.Templates[200].Source);
            var plan=planner.Generate(id,1,_=>0);Check.Equal("trade",plan.TradeState);
            Check.Equal(1,plan.State.EnumerateOptions().Count());Check.Equal(mounting,plan.State.First!.MountingId);
            planner.Revalidate(plan);
        }
        fixture.Templates[300]=new(300,0,4,"[trade]",["[real]"],fixture.Templates[100].Source);
        var additionalReal=planner.Generate(300,1,_=>0);Check.Equal(4,additionalReal.State.EnumerateOptions().Count());planner.Revalidate(additionalReal);
        fixture.Templates[301]=new(301,1,2,"[trade]",["[virtual_red]"],fixture.Templates[200].Source);
        Check.Throws<InvalidDataException>(()=>planner.Generate(301,1,_=>0));
        fixture.Templates[400410188]=fixture.Templates[400410188] with {MountingSlots=["[virtual_green]"]};
        Check.Throws<InvalidDataException>(()=>planner.Generate(400410188,1,_=>0));
        fixture.Compound=fixture.Compound with {VirtualOutputs=fixture.Compound.VirtualOutputs.Add(fixture.Compound.VirtualOutputs.Single(output=>output.TemplateId==204))};
        Check.Throws<InvalidDataException>(()=>planner.Generate(204,1,_=>0));
        fixture.Compound=fixture.Compound with {RealOutputs=fixture.Compound.RealOutputs.SetItem(0,fixture.Compound.RealOutputs[0] with {OptionCount=2})};
        Check.Throws<InvalidDataException>(()=>planner.Generate(100,1,_=>0));
        return Task.CompletedTask;
    }
    private static Task GenerationCompatibility()
    {
        var fixture=new Fixture();var planner=new LocalWeiyangOddPlanner(fixture);
        var template=new LocalWeiyangOddTemplate(300,0,4,"[sealing]",["[real]"],new("template/300",new('A',64)));
        fixture.Templates[300]=template;
        // Frozen legacy recipe: one real label generated one option, including on an epic template.
        // The two independent samples select the sole positive band and the -1 value from {-1,1}.
        var legacy=new LocalWeiyangOddPlan(300,new(Option("skill attack bonus amplify",-1,0)),"seal",[],
            LocalWeiyangSampling.Policy,[new(10,0),new(2,0)],LocalWeiyangOddOperation.Generate,1,false,[],
            new[]{fixture.Options.Source,fixture.Pool.Source,template.Source}.OrderBy(source=>source.Path,StringComparer.Ordinal).ToImmutableArray());
        planner.Revalidate(legacy);
        planner.Revalidate(JsonSerializer.Deserialize<LocalWeiyangOddPlan>(JsonSerializer.Serialize(legacy))!);
        var current=planner.Generate(300,1,_=>0);Check.Equal(LocalWeiyangOddPlanner.GenerationPolicy,current.Policy);
        Check.Equal(4,current.State.EnumerateOptions().Count());Check.Equal(1,legacy.State.EnumerateOptions().Count());planner.Revalidate(current);
        Check.Throws<InvalidDataException>(()=>planner.Revalidate(legacy with {Policy=LocalWeiyangOddPlanner.GenerationPolicy}));
        Check.Throws<InvalidDataException>(()=>planner.Revalidate(current with {Policy=LocalWeiyangSampling.Policy}));
        Check.Throws<InvalidDataException>(()=>planner.Revalidate(current with {Policy="LocalWeiyangOddGeneration/v3"}));
        var input=new LocalWeiyangOddInput(100,new(Option("skill attack bonus amplify",1,0)),"seal");
        var compound=planner.Compound(input,input,1,true,_=>0);Check.Equal(LocalWeiyangOddPlanner.RealCompoundPolicy,compound.Policy);planner.Revalidate(compound);
        Check.Throws<InvalidDataException>(()=>planner.Revalidate(compound with {Policy=LocalWeiyangOddPlanner.GenerationPolicy}));
        fixture.Compound=fixture.Compound with {Source=fixture.Compound.Source with {Hash=new('B',64)}};
        planner.Revalidate(legacy);Check.Throws<InvalidDataException>(()=>planner.Revalidate(current));
        return Task.CompletedTask;
    }
    private static Task PositiveJade()
    {
        var previous=new LocalWeiyangOddPlanner(new Fixture());
        var planner=new LocalWeiyangOddPlanner(new Fixture{IsClient110=true});
        var old=previous.Generate(100,1,_=>0);
        Check.Equal(-1,old.State.First!.Value);
        planner.Revalidate(old);
        var low=planner.Generate(100,1,_=>0);
        Check.Equal(LocalWeiyangOddPlanner.PositiveGenerationPolicy,low.Policy);
        Check.Equal(16,low.State.First!.Value);
        Check.Equal(30,planner.Generate(100,1,n=>n-1).State.First!.Value);
        Check.Throws<InvalidDataException>(()=>planner.Revalidate(low with {State=old.State}));
        Check.Throws<InvalidDataException>(()=>planner.Revalidate(low with {Policy=old.Policy}));
        var virtualJade=planner.Generate(200,1,_=>0);
        Check.Equal(LocalWeiyangOddPlanner.GenerationPolicy,virtualJade.Policy);
        previous.Revalidate(virtualJade);
        var first=new LocalWeiyangOddInput(100,new(Option("skill attack bonus amplify",-4,0)),"seal");
        var second=new LocalWeiyangOddInput(101,new(Option("hp max",2,0),Option("hp max",-3,0)),"seal");
        var saved=previous.Compound(first,second,1,true,_=>0);
        planner.Revalidate(saved);
        var result=planner.Compound(first,second,1,true,_=>0);
        Check.Equal(LocalWeiyangOddPlanner.ProtectedCompoundPolicy,result.Policy);
        Check.Equal(Option("skill attack bonus amplify",16,0),result.State.First!);
        Check.Equal(second.State.First!,result.State.Second!);
        Check.Equal(-4,first.State.First!.Value);
        Check.True(result.Costs.SequenceEqual(saved.Costs));
        // v3 先从三条中抽两条，再把第一条负数转正。旧记录必须仍可复核。
        var v3=result with {Policy=LocalWeiyangOddPlanner.PositiveCompoundPolicy,Samples=[..saved.Samples,result.Samples[^1]]};
        planner.Revalidate(v3);
        Check.Throws<InvalidDataException>(()=>planner.Revalidate(v3 with {Policy=result.Policy}));
        var reversed=planner.Compound(second,first,1,true,n=>n-1);
        Check.Equal(second.State.First!,reversed.State.First!);
        Check.Equal(second.State.Second!.TypeId,reversed.State.Second!.TypeId);
        Check.True(reversed.State.Second!.Value>0);
        planner.Revalidate(reversed);
        planner.Revalidate(JsonSerializer.Deserialize<LocalWeiyangOddPlan>(JsonSerializer.Serialize(result))!);
        Check.Throws<InvalidDataException>(()=>planner.Revalidate(result with {State=saved.State}));
        return Task.CompletedTask;
    }
    private static Task PositiveJadeResources()
    {
        using var provider=new PvfResourceProvider(Environment.GetEnvironmentVariable("PRIVATE110_PVF")!,
            Path.GetFullPath("Server/Data/Client110Profile.json"),budgetPolicy:ResourceBudgetPolicy.Client110);
        var catalog=new LocalWeiyangOddCatalog(provider);
        catalog.Prepare();
        var planner=new LocalWeiyangOddPlanner(catalog);
        for(int floor=1;floor<=18;floor++)
        {
            int offset=0;
            foreach(var band in catalog.GetFloorPool(floor)!.Pools["[real]"].Where(b=>b.Weight>0))
            {
                var range=catalog.GetOption(band.Key,"[real]")!.NativeColumns;
                int max=range[1],min=(Math.Max(1,range[0])+max+1)/2;
                foreach(bool upper in new[]{false,true})
                {
                    int call=0;
                    int Draw(int bound)=>call++==0 ? offset+(upper?(int)band.Weight-1:0) : upper?bound-1:0;
                    var plan=planner.Generate(400410171,floor,Draw);
                    Check.Equal(Option(band.Key,upper?max:min,0),plan.State.First!);
                    planner.Revalidate(plan);
                }
                offset+=checked((int)band.Weight);
            }
            Check.Equal(10_000_000,offset);
            var epic=planner.Generate(400410174,floor,_=>0);
            Check.Equal(4,epic.State.EnumerateOptions().Count(o=>o.Value>0));
            planner.Revalidate(epic);
        }
        // 顺序由合成窗口决定，覆盖四种品级的所有顺序组合和抽签边界。
        LocalWeiyangOddInput Jade(int grade,bool last)
        {
            var plan=planner.Generate((uint)(400410170+grade),12,n=>last?n-1:0);
            return new(plan.TemplateId,plan.State,plan.TradeState);
        }
        foreach(int left in Enumerable.Range(1,4))
        foreach(int right in Enumerable.Range(1,4))
        foreach(bool high in new[]{false,true})
        {
            var main=Jade(left,false);var material=Jade(right,true);
            var plan=planner.Compound(main,material,12,high,n=>high?n-1:0);
            Check.Equal(LocalWeiyangOddPlanner.ProtectedCompoundPolicy,plan.Policy);
            var result=plan.State.EnumerateOptions().ToArray();
            Check.Equal(Math.Max(left,right),result.Length);
            Check.True(result.Take(Math.Min(2,left)).SequenceEqual(main.State.EnumerateOptions().Take(2)));
            var remaining=main.State.EnumerateOptions().Concat(material.State.EnumerateOptions()).ToList();
            foreach(var option in result)Check.True(remaining.Remove(option));
            planner.Revalidate(plan);
        }
        return Task.CompletedTask;
    }
    private static Task RealCompound()
    {
        var fixture=new Fixture();var planner=new LocalWeiyangOddPlanner(fixture);
        var first=new LocalWeiyangOddInput(100,new(Option("skill attack bonus amplify",1,0)),"seal");var second=new LocalWeiyangOddInput(101,new(Option("skill attack bonus amplify",2,0),Option("hp max",2,0)),"unseal");
        var plan=planner.Compound(first,second,1,false,_=>0);Check.Equal(101u,plan.TemplateId);Check.Equal("unseal",plan.TradeState);Check.Equal(2,plan.State.EnumerateOptions().Count());
        Check.True(plan.Costs.Contains(new(11,3))&&plan.Costs.Contains(new(0,15000)));Check.Equal(2,plan.Inputs.Length);planner.Revalidate(plan);
        var only=planner.Compound(first,second,1,true,_=>0);Check.Equal(new LocalWeiyangOddMaterial(11,6),only.Costs.Single());
        Check.Throws<InvalidDataException>(()=>planner.Compound(first,new(201,new(Option("hp max",100,2)),"seal"),1,true,_=>0));
        Check.Throws<InvalidDataException>(()=>planner.Compound(first with {TradeState="trade"},second,1,true,_=>0));return Task.CompletedTask;
    }
    private static Task RealCompoundInheritance()
    {
        var fixture=new Fixture();var planner=new LocalWeiyangOddPlanner(fixture);
        var first=new LocalWeiyangOddInput(100,new(Option("hp max",7,0)),"seal");
        var second=new LocalWeiyangOddInput(101,new(Option("hp max",-4,0),Option("skill attack bonus amplify",23,0)),"seal");
        for(int pick=0;pick<3;pick++)
        {
            int call=0;
            int Draw(int bound)=>call++==2?pick:0;
            var plan=planner.Compound(first,second,1,true,Draw);
            var available=first.State.EnumerateOptions().Concat(second.State.EnumerateOptions()).ToList();
            var inherited=plan.State.EnumerateOptions().ToArray();
            Check.Equal(2,inherited.Length);
            Check.Equal(available[pick],inherited[0]);
            foreach(var option in inherited)
            {
                Check.True(available.Remove(option),"Compound introduced or duplicated a source option");
            }
            planner.Revalidate(JsonSerializer.Deserialize<LocalWeiyangOddPlan>(JsonSerializer.Serialize(plan))!);
            Check.Throws<InvalidDataException>(()=>planner.Revalidate(plan with {State=new(Option("hp max",8,0),inherited[1])}));
        }
        var duplicate=first with {State=new(Option("hp max",7,0),Option("hp max",7,0))};
        var same=planner.Compound(first,duplicate with {TemplateId=101},1,true,_=>0);
        Check.True(same.State.EnumerateOptions().SequenceEqual(new[]{first.State.First!,first.State.First!}));
        var legacy=new LocalWeiyangOddPlan(101,new(Option("skill attack bonus amplify",-1,0),Option("skill attack bonus amplify",-1,0)),
            "seal",[new(11,6)],LocalWeiyangSampling.Policy,[new(10,0),new(10,0),new(10,0),new(2,0),new(10,0),new(2,0)],
            LocalWeiyangOddOperation.Compound,1,true,[first,second],
            new[]{fixture.Options.Source,fixture.Pool.Source,fixture.Compound.Source,fixture.Templates[100].Source,fixture.Templates[101].Source}
                .OrderBy(source=>source.Path,StringComparer.Ordinal).ToImmutableArray());
        planner.Revalidate(JsonSerializer.Deserialize<LocalWeiyangOddPlan>(JsonSerializer.Serialize(legacy))!);
        Check.Throws<InvalidDataException>(()=>planner.Revalidate(legacy with {Policy=LocalWeiyangOddPlanner.RealCompoundPolicy}));
        return Task.CompletedTask;
    }
    private static Task VirtualCompound()
    {
        var fixture=new Fixture();var planner=new LocalWeiyangOddPlanner(fixture);var blue=new LocalWeiyangOddInput(201,new(Option("hp max",100,2)),"seal");var green=new LocalWeiyangOddInput(202,new(Option("super armor",100,3)),"seal");
        foreach(var (strategy,grade) in new[]{("shuffle_2pick","pick_grade"),("shuffle_2pick","pick_grade_m"),("divide_pick","pick_grade_p"),("divide_pick","pick_grade"),("divide_pick","pick_grade_m"),("random_1pick","random_grade"),("random_1pick","random_grade_m")})
        {
            fixture.Compound=fixture.Compound with {VirtualStrategies=[new(10,strategy,grade)]};var plan=planner.Compound(blue,green,1,true,_=>0);planner.Revalidate(plan);
            if(strategy=="random_1pick"){Check.Equal(201u,plan.TemplateId);Check.Equal(1,plan.State.First!.Value);}
            else {Check.Equal(203u,plan.TemplateId);Check.Equal((byte)3,plan.State.First!.MountingId);Check.Equal((byte)2,plan.State.Second!.MountingId);int expected=grade=="pick_grade_p"?51:grade=="pick_grade_m"?31:41;Check.Equal(expected,plan.State.First.Value);Check.Equal(2*expected-1,plan.State.Second.Value);}
        }
        fixture.Compound=fixture.Compound with {VirtualStrategies=[new(10,"divide_pick","pick_grade")]};var red=new LocalWeiyangOddInput(200,new(Option("skill attack bonus amplify",1,1)),"seal");var red2=red with {State=new(Option("speed",1,1))};
        var duplicate=planner.Compound(red,red2,1,true,_=>0);Check.Equal(204u,duplicate.TemplateId);Check.Equal(2,duplicate.State.EnumerateOptions().Count());
        fixture.Compound=fixture.Compound with {VirtualStrategies=[new(10,"unknown","pick_grade")]};Check.Throws<InvalidDataException>(()=>planner.Compound(blue,green,1,true,_=>0));return Task.CompletedTask;
    }
    private static Task SealAndDisjoint()
    {
        var fixture=new Fixture();var planner=new LocalWeiyangOddPlanner(fixture);var input=new LocalWeiyangOddInput(101,new(null,Option("skill attack bonus amplify",30,0),null,Option("hp max",10,0)),"unseal");
        var plan=planner.Seal(input);Check.Equal(input.State,plan.State);Check.Equal("seal",plan.TradeState);Check.True(plan.Samples.IsEmpty);Check.Equal(new LocalWeiyangOddMaterial(11,700),plan.Costs.Single());planner.Revalidate(plan);
        Check.Throws<InvalidDataException>(()=>planner.Seal(input with {TradeState="seal"}));var disjoint=planner.Disjoint(input);Check.Equal(new LocalWeiyangOddMaterial(11,6),disjoint.Rewards.Single());planner.RevalidateDisjoint(disjoint);
        Check.Throws<InvalidDataException>(()=>planner.RevalidateDisjoint(disjoint with {Rewards=[new(11,7)]}));Check.Throws<InvalidDataException>(()=>planner.Seal(input with {State=new(new(48,1,0))}));Check.Throws<InvalidDataException>(()=>planner.Seal(input with {State=new(Option("hp max",0,0))}));
        fixture.Options=fixture.Options with {Source=fixture.Options.Source with {Hash=new string('B',64)}};Check.Throws<InvalidDataException>(()=>planner.Revalidate(plan));return Task.CompletedTask;
    }
    private static Task Actual()
    {
        if(string.IsNullOrWhiteSpace(Program.ExternalFixtures))throw new InvalidDataException("Explicit read-only PVF directory is required");
        using var provider=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));var catalog=new LocalWeiyangOddCatalog(provider);catalog.Prepare();var planner=new LocalWeiyangOddPlanner(catalog);
        uint[] ids=provider.ReadCommerceIndex("equipment").Entries.Where(e=>e.Value.StartsWith(LocalWeiyangOddCatalog.TemplateRoot,StringComparison.OrdinalIgnoreCase)).Select(e=>checked((uint)e.Key)).Order().ToArray();var random=new Random(20261111);Check.Equal(37,ids.Length);
        var outputs=catalog.GetCompoundResources();
        foreach(int floor in Enumerable.Range(1,18))foreach(uint id in ids)
        {
            var template=catalog.GetTemplate(id)!;var plan=planner.Generate(id,floor,random.Next);planner.Revalidate(plan);
            var generated=plan.State.EnumerateOptions().ToArray();Check.True(generated.All(o=>o.Value!=0));
            Check.Equal(LocalWeiyangOddPlanner.GenerationPolicy,plan.Policy);
            if(template.SubType==0)
            {
                int count=template.Rarity switch{2=>1,3=>2,6=>3,4=>4,_=>throw new InvalidDataException("Unexpected real rarity")};
                Check.Equal(count,generated.Length);Check.True(generated.All(o=>o.MountingId==0));
            }
            else
            {
                var output=outputs.VirtualOutputs.SingleOrDefault(o=>o.TemplateId==id&&o.TradeType==plan.TradeState);
                var colors=output?.MountingSlots??template.MountingSlots;
                Check.Equal(output?.OptionCount??1,generated.Length);
                Check.True(colors.Select(color=>color switch{"[virtual_red]"=>(byte)1,"[virtual_blue]"=>(byte)2,"[virtual_green]"=>(byte)3,
                    _=>throw new InvalidDataException("Unexpected virtual color")}).SequenceEqual(generated.Select(o=>o.MountingId)));
            }
        }
        var inputs=ids.Select(id=>{var q=planner.Generate(id,18,random.Next);return new LocalWeiyangOddInput(q.TemplateId,q.State,q.TradeState);}).ToArray();
        foreach(var first in inputs)
        {
            var disjoint=planner.Disjoint(first);planner.RevalidateDisjoint(disjoint);if(first.TradeState=="seal"){var q=planner.Seal(first with {TradeState="unseal"});planner.Revalidate(q);}
            foreach(var second in inputs.Where(i=>catalog.GetTemplate(i.TemplateId)!.SubType==catalog.GetTemplate(first.TemplateId)!.SubType)){var q=planner.Compound(first,second,18,true,random.Next);planner.Revalidate(q);Check.True(catalog.GetTemplate(q.TemplateId) is not null);}
        }
        return Task.CompletedTask;
    }
}
