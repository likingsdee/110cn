using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static class RaidPreySourceTests
{
    private static readonly (string? Type,int Raw)[] Types=[("boss",6),("normal",0),(null,0),("garden",2),
        ("slenikon defence",5),("magic tower",1),("sanctuary",4),("big garden",3)];
    private static StageProgram Source()
    {
        var at=new StageSourceSpan("synthetic/prey.etc",10,20,new('C',64));
        StageDefinition Phase(byte phase)=>new(phase,"SYNTHETIC TYPE SOURCE",new("synthetic.img",0),null,
            Types.Select((type,index)=>new StageDungeonDefinition(new(100+phase*10+index),type.Type,
                new(new(200+phase*10+index,"hp"+phase+index),10000),StageDungeonState.Open,1,null,null,null,null,
                at with {StartLine=phase*200+30+index*10,EndLine=phase*200+39+index*10})).ToImmutableArray(),[],[],[],[],[],[],
                at with {StartLine=phase*200+1,EndLine=(phase+1)*200});
        return new(3,new("synthetic/prey.etc",new('A',64),new('B',64),"synthetic/prey.symbol",new('D',64),new('E',64))
            {Archive=new(new('F',64),1234)},ImmutableDictionary<string,StageSymbol>.Empty,
            new(2,[3600,3600],null,300,3,[0,0,0,0],null,12,3,1,[59,2],300,[]),new(null,[],[],[],[],[]),[Phase(0),Phase(1)],[]);
    }
    private static StageProgram Dungeons(StageProgram source,Func<StageDungeonDefinition,StageDungeonDefinition> edit)
        =>source with {Stages=source.Stages.SetItem(0,source.Stages[0] with {Dungeons=source.Stages[0].Dungeons.SetItem(0,edit(source.Stages[0].Dungeons[0]))})};
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Prey source TYPE exact native values preserve declared normal and missing type separately",()=>
        {
            var source=Source();var frozen=PreyDungeonTypeBindings.Freeze(source);
            Check.Equal(StageRuntimeKernel.SourceIdentity(source),frozen.SourceIdentity);
            Check.Equal(16,frozen.Entries.Length);
            foreach(var phase in source.Stages)
            foreach(var (type,index) in Types.Select((type,index)=>(type,index)))
            {
                var row=frozen.Entries.Single(entry=>entry.StageIndex==phase.WireIndex&&entry.Dungeon==phase.Dungeons[index].Id);
                Check.Equal(type.Type,row.DeclaredTypeRaw);Check.Equal(type.Raw,row.NativeTypeRaw);
                Check.Equal(type.Type is not null,row.HasDeclaration);Check.Equal(phase.Dungeons[index].Source,row.Source);
            }
            Check.Equal(frozen.Identity,PreyDungeonTypeBindings.Freeze(source).Identity);
            return Task.CompletedTask;
        });
        yield return("Prey source TYPE rejects unknown text rather than converting it to native normal",()=>
        {
            foreach(var type in new[]{"","Boss","boss "," magic tower","unknown", "19"})
                Check.Throws<InvalidDataException>(()=>PreyDungeonTypeBindings.Freeze(Dungeons(Source(),d=>d with {TypeRaw=type})));
            return Task.CompletedTask;
        });
        yield return("Prey source TYPE identity binds actual archive explicit declaration and dungeon span",()=>
        {
            var source=Source();string original=PreyDungeonTypeBindings.Freeze(source).Identity;
            foreach(var changed in new[]{source with {Source=source.Source with {Archive=new(new('9',64),1234)}},
                Dungeons(source,d=>d with {TypeRaw="normal"}),Dungeons(source,d=>d with {Source=d.Source with {StartLine=d.Source.StartLine+1}})})
                Check.True(original!=PreyDungeonTypeBindings.Freeze(changed).Identity);
            var missing=Dungeons(source,d=>d with {TypeRaw=null});var declared=Dungeons(source,d=>d with {TypeRaw="normal"});
            Check.True(PreyDungeonTypeBindings.Freeze(missing).Identity!=PreyDungeonTypeBindings.Freeze(declared).Identity);
            return Task.CompletedTask;
        });
        yield return("Prey source TYPE rejects malformed scope duplicate dungeon and incomplete source",()=>
        {
            var source=Source();
            foreach(var malformed in new[]{source with {RaidType=6},source with {Stages=[source.Stages[0]]},
                source with {Stages=[source.Stages[0],source.Stages[1] with {WireIndex=0}]},
                source with {Stages=source.Stages.SetItem(0,source.Stages[0] with {Dungeons=source.Stages[0].Dungeons.Add(source.Stages[0].Dungeons[0])})},
                source with {Source=source.Source with {RuleEntrySha256="bad"}},
                Dungeons(source,d=>d with {Id=new(0)}),Dungeons(source,d=>d with {Source=d.Source with {StartLine=0}}),
                Dungeons(source,d=>d with {Source=d.Source with {EndLine=d.Source.StartLine-1}}),
                Dungeons(source,d=>d with {Source=d.Source with {NormalizedLfUtf8Sha256="bad"}})})
                Check.Throws<InvalidDataException>(()=>PreyDungeonTypeBindings.Freeze(malformed));
            return Task.CompletedTask;
        });
    }
}
