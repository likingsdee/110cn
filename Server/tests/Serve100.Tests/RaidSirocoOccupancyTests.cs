using System.Collections.Immutable;
using Serve100.Game;
namespace Serve100.Tests;
internal static partial class RaidSirocoOccupancyTests
{
    internal static StageProgram Program()
    {
        var p=RaidPreyBattleClearSources.Fixture(6,4);var phase=p.Stages[0];var at=phase.Source;
        var dungeons=phase.Dungeons.Select((d,n)=>d with {Id=new(100000231+n),TypeRaw="gate of rule"}).ToImmutableArray();
        var rules=dungeons.Select((d,n)=>new StageRule(n,new StageDungeonEvent(StageDungeonEventKind.GaveUp,d.Id,at),
            [new StageDungeonTypeInCountEquals("gate of rule",0,at)],[new StageResetTimer(new(StageTimerFamily.Ordinary,7,99999),at)],at)).ToImmutableArray();
        return p with {Stages=p.Stages.SetItem(0,phase with {Dungeons=dungeons,Rules=rules})};
    }
    private static string LegacyIdentity(StageProgram p,StageExecutionState s)
    {
        using var bytes=new MemoryStream();using(var w=new BinaryWriter(bytes,System.Text.Encoding.UTF8,true))
        {w.Write("local-raid-mechanics-bindings/v6-siroco-shared-prefix");w.Write(s.Scope.SourceIdentity);w.Write(LocalRaidVmSymbolBindings.Freeze(p).Identity);for(int n=0;n<11;n++)w.Write("");}
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes.ToArray()));
    }
    public static IEnumerable<(string,Func<Task>)> Cases()=>DefinitionCases().Concat(CapsuleCases()).Concat(LifecycleCases()).Concat(CallerBoundaryCases());
    private static Task Sync(Action action){action();return Task.CompletedTask;}
    private static IEnumerable<(string,Func<Task>)> DefinitionCases()
    {
        yield return("Hard gate occupancy freezes only its own four GaveUp zero-count predicates",()=>Sync(()=>
        {
            var(p,_)=SirocoHardGateResourceFixture.Make();var phase=p.Stages[0];var at=phase.Source;
            var rules=phase.Dungeons.Select((d,n)=>new StageRule(n,new StageDungeonEvent(StageDungeonEventKind.GaveUp,d.Id,at),
                [new StageDungeonTypeInCountEquals("gate of rule",0,at)],[new StageResetTimer(new(StageTimerFamily.Ordinary,7,99999),at)],at)).ToImmutableArray();
            p=p with{Stages=p.Stages.SetItem(0,phase with{Rules=rules})};var definition=LocalRaidSirocoOccupancyDefinition.Freeze(p);
            Check.Equal(4,definition.Predicates.Length);Check.True(definition.Predicates.Select(row=>row.Dungeon.Value).SequenceEqual(Enumerable.Range(100000343,4)));
            Check.Equal(StageRuntimeKernel.SourceIdentity(p),definition.SourceIdentity);
            Check.Throws<InvalidDataException>(()=>LocalRaidSirocoOccupancyDefinition.Freeze(p with{Mode=LocalRaidMode.Normal}));
            Check.Throws<InvalidDataException>(()=>LocalRaidSirocoOccupancyDefinition.Freeze(p with{Mode=LocalRaidMode.Guide}));
            var first=rules[0];Check.Throws<InvalidDataException>(()=>LocalRaidSirocoOccupancyDefinition.Freeze(p with{Stages=p.Stages.SetItem(0,p.Stages[0] with{
                Rules=rules.SetItem(0,first with{EventFilter=new StageDungeonEvent(StageDungeonEventKind.GaveUp,new(100000231),at)})})}));
        }));
        yield return("no capsule retains exact legacy six and seven argument binding identity",()=>Sync(()=>{var p=Program();var s=StageRuntimeKernel.Create(p,new(Guid.NewGuid(),1,Guid.NewGuid(),6,0,1,StageRuntimeKernel.SourceIdentity(p)));var before=new LocalRaidMechanicsSnapshot(s.Scope,[23]);Check.Equal(LegacyIdentity(p,s),new LocalRaidMechanicsPlanner(p,s,before,Guid.NewGuid(),1,2000).Identity);Check.Equal(LegacyIdentity(p,s),new LocalRaidMechanicsPlanner(p,s,before,Guid.NewGuid(),1,2000,null).Identity);}));
        yield return("four source predicates freeze exact ordinary gate table",()=>Sync(()=>{var p=Program();var frozen=LocalRaidSirocoOccupancyDefinition.Freeze(p);Check.True(LocalRaidSirocoOccupancyDefinition.Requires(p));Check.True(!LocalRaidSirocoOccupancyDefinition.Requires(p with {Stages=p.Stages.SetItem(0,p.Stages[0] with {Rules=[]})}));Check.Equal(4,frozen.Predicates.Length);Check.Equal(StageRuntimeKernel.SourceIdentity(p),frozen.SourceIdentity);Check.True(frozen.Identity.Length==64);Check.True(frozen.Predicates.Select(x=>x.Dungeon.Value).SequenceEqual(Enumerable.Range(100000231,4)));}));
        yield return("wrong count type event scope and duplicate predicate are rejected",()=>Sync(()=>{var p=Program();var phase=p.Stages[0];var r=phase.Rules[0];var at=r.Source;var wrong=new[]{r with {AllPredicates=[new StageDungeonTypeInCountEquals("gate of rule",1,at)]},r with {AllPredicates=[new StageDungeonTypeInCountEquals("Gate of rule",0,at)]},r with {EventFilter=new StageDungeonEvent(StageDungeonEventKind.Cleared,new(100000231),at)},r with {AllPredicates=r.AllPredicates.Add(r.AllPredicates[0])}};foreach(var rule in wrong)Check.Throws<InvalidDataException>(()=>LocalRaidSirocoOccupancyDefinition.Freeze(p with {Stages=p.Stages.SetItem(0,phase with {Rules=phase.Rules.SetItem(0,rule)})}));Check.Throws<InvalidDataException>(()=>LocalRaidSirocoOccupancyDefinition.Freeze(p with {RaidType=3}));}));
        yield return("missing foreign and malformed source witnesses reject",()=>Sync(()=>{var p=Program();var phase=p.Stages[0];var at=phase.Source;Check.Throws<InvalidDataException>(()=>LocalRaidSirocoOccupancyDefinition.Freeze(p with {Stages=p.Stages.SetItem(0,phase with {Rules=phase.Rules.RemoveAt(3)})}));foreach(var span in new[]{at with {ResourcePath="foreign.etc"},at with {StartLine=0},at with {NormalizedLfUtf8Sha256="bad"}}){var r=phase.Rules[0] with {AllPredicates=[new StageDungeonTypeInCountEquals("gate of rule",0,span)]};Check.Throws<InvalidDataException>(()=>LocalRaidSirocoOccupancyDefinition.Freeze(p with {Stages=p.Stages.SetItem(0,phase with {Rules=phase.Rules.SetItem(0,r)})}));}Check.Throws<InvalidDataException>(()=>LocalRaidSirocoOccupancyDefinition.Freeze(p with {Source=p.Source with {Archive=null}}));}));
        yield return("future phase count and extra gate aliases are rejected",()=>Sync(()=>{var p=Program();var p1=p.Stages[1];var at=p1.Source;Check.Throws<InvalidDataException>(()=>LocalRaidSirocoOccupancyDefinition.Freeze(p with {Stages=p.Stages.SetItem(1,p1 with {Rules=[new(0,null,[new StageDungeonTypeInCountEquals("gate of rule",0,at)],[],at)]})}));var phase=p.Stages[0];var d=phase.Dungeons[0] with {Id=new(100000235)};Check.Throws<InvalidDataException>(()=>LocalRaidSirocoOccupancyDefinition.Freeze(p with {Stages=p.Stages.SetItem(0,phase with {Dungeons=phase.Dungeons.Add(d)})}));}));
        yield return("definition identity binds consumed typed dungeon metadata and spans",()=>Sync(()=>{var p=Program();var frozen=LocalRaidSirocoOccupancyDefinition.Freeze(p);var phase=p.Stages[0];var d=phase.Dungeons[0];var changed=p with {Stages=p.Stages.SetItem(0,phase with {Dungeons=phase.Dungeons.SetItem(0,d with {Source=d.Source with {NormalizedLfUtf8Sha256=new('0',64)}})})};Check.Equal(StageRuntimeKernel.SourceIdentity(p),StageRuntimeKernel.SourceIdentity(changed));Check.True(frozen.Identity!=LocalRaidSirocoOccupancyDefinition.Freeze(changed).Identity);using var cancelled=new CancellationTokenSource();cancelled.Cancel();Check.Throws<OperationCanceledException>(()=>LocalRaidSirocoOccupancyDefinition.Freeze(p,cancelled.Token));}));
    }
}
